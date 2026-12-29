using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// The Smart DE watchdog Windows service (runs when the exe is started with
    /// "--service" by the Service Control Manager).
    ///
    /// IMPORTANT DESIGN NOTE: this process lives in Session 0 as LocalSystem and
    /// hosts NO user interface — a WPF shell cannot run inside a service session
    /// (Session 0 isolation). Its only jobs are:
    ///   1. Notice when an interactive user session becomes available
    ///      (service start, console connect, session logon / unlock).
    ///   2. Launch the normal Smart DE UI (this same exe, no arguments) into
    ///      that session with the user's token (WTSQueryUserToken +
    ///      CreateProcessAsUser).
    ///   3. Watch the UI process and relaunch it after a crash (non-zero exit),
    ///      unless the user exited deliberately (the UI writes an exit marker
    ///      file on a clean shutdown) or the "keep running" option is off.
    /// The service control protocol is implemented directly on advapi32
    /// (StartServiceCtrlDispatcher / RegisterServiceCtrlHandlerEx /
    /// SetServiceStatus) so no extra NuGet packages are needed.
    /// </summary>
    public static class SmartDeServiceHost
    {
        private static IntPtr _statusHandle;
        private static uint _checkPoint;
        private static readonly ManualResetEvent _stopEvent = new(false);
        private static Thread? _worker;

        // Kept in static fields so the GC never collects the delegates that
        // Windows holds raw function pointers to.
        private static ServiceMainDelegate? _mainDelegate;
        private static ServiceControlHandlerExDelegate? _handlerDelegate;

        private static readonly object _sessionLock = new();
        private static readonly HashSet<uint> _watchedSessions = new();
        private static readonly HashSet<uint> _deliberateExitSessions = new();
        private static readonly Dictionary<uint, Process> _uiProcesses = new();
        private static readonly Dictionary<uint, DateTime> _uiStartedUtc = new();
        private static readonly Dictionary<uint, int> _fastExitCounts = new();
        private static readonly HashSet<uint> _safeRecoverySessions = new();
        private static readonly HashSet<uint> _safeRecoveryAttemptedSessions = new();
        private static readonly Dictionary<uint, int> _restartAttempts = new();
        private static readonly Dictionary<uint, DateTime> _nextLaunchUtc = new();

        public static void Run()
        {
            ServiceManager.Log("Service host starting (Session 0 watchdog, no UI).");
            _mainDelegate = ServiceMain;
            _handlerDelegate = HandlerEx;
            var table = new[]
            {
                new SERVICE_TABLE_ENTRY { lpServiceName = ServiceManager.ServiceName, lpServiceProc = _mainDelegate },
                new SERVICE_TABLE_ENTRY { lpServiceName = null, lpServiceProc = null }
            };
            if (!StartServiceCtrlDispatcher(table))
            {
                ServiceManager.Log($"StartServiceCtrlDispatcher failed (error {Marshal.GetLastWin32Error()}). " +
                                 "The --service mode must be launched by the Service Control Manager.");
            }
        }

        private static void ServiceMain(uint dwArgc, IntPtr lpszArgv)
        {
            _statusHandle = RegisterServiceCtrlHandlerEx(ServiceManager.ServiceName, _handlerDelegate!, IntPtr.Zero);
            if (_statusHandle == IntPtr.Zero)
            {
                ServiceManager.Log($"RegisterServiceCtrlHandlerEx failed (error {Marshal.GetLastWin32Error()}).");
                return;
            }

            SetStatus(SERVICE_START_PENDING, 3000);
            _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "SmartDeServiceWatchdog" };
            _worker.Start();
            SetStatus(SERVICE_RUNNING);
            ServiceManager.Log("Service is running.");

            _stopEvent.WaitOne();

            SetStatus(SERVICE_STOP_PENDING, 3000);
            try { _worker.Join(4000); } catch { }
            SetStatus(SERVICE_STOPPED);
            ServiceManager.Log("Service stopped.");
        }

        private static uint HandlerEx(uint dwControl, uint dwEventType, IntPtr lpEventData, IntPtr lpContext)
        {
            switch (dwControl)
            {
                case SERVICE_CONTROL_STOP:
                case SERVICE_CONTROL_SHUTDOWN:
                    SetStatus(SERVICE_STOP_PENDING, 3000);
                    _stopEvent.Set();
                    return NO_ERROR;
                case SERVICE_CONTROL_INTERROGATE:
                    return NO_ERROR;
                case SERVICE_CONTROL_SESSIONCHANGE:
                    if (lpEventData != IntPtr.Zero)
                    {
                        uint sessionId = (uint)Marshal.ReadInt32(lpEventData, 4); // WTSSESSION_NOTIFICATION.dwSessionId
                        HandleSessionChange(dwEventType, sessionId);
                    }
                    return NO_ERROR;
                default:
                    return ERROR_CALL_NOT_IMPLEMENTED;
            }
        }

        private static void HandleSessionChange(uint eventType, uint sessionId)
        {
            lock (_sessionLock)
            {
                switch (eventType)
                {
                    case WTS_CONSOLE_CONNECT:
                    case WTS_SESSION_LOGON:
                    case WTS_SESSION_UNLOCK:
                        _watchedSessions.Add(sessionId);
                        _deliberateExitSessions.Remove(sessionId);
                        _fastExitCounts.Remove(sessionId);
                        _safeRecoverySessions.Remove(sessionId);
                        _safeRecoveryAttemptedSessions.Remove(sessionId);
                        _restartAttempts.Remove(sessionId);
                        _nextLaunchUtc.Remove(sessionId);
                        ServiceManager.Log($"Session {sessionId}: logon/unlock/connect (event {eventType}) — will ensure the UI is running.");
                        break;
                    case WTS_SESSION_LOGOFF:
                    case WTS_CONSOLE_DISCONNECT:
                        _watchedSessions.Remove(sessionId);
                        if (_uiProcesses.Remove(sessionId, out var disconnectedUi))
                        {
                            try { disconnectedUi.Dispose(); } catch { }
                        }
                        _uiStartedUtc.Remove(sessionId);
                        _fastExitCounts.Remove(sessionId);
                        _safeRecoverySessions.Remove(sessionId);
                        _safeRecoveryAttemptedSessions.Remove(sessionId);
                        _restartAttempts.Remove(sessionId);
                        _nextLaunchUtc.Remove(sessionId);
                        _deliberateExitSessions.Remove(sessionId);
                        ServiceManager.Log($"Session {sessionId}: logoff/disconnect (event {eventType}) — no longer watched.");
                        break;
                }
            }
        }

        private static void WorkerLoop()
        {
            // Cover "service starts while a user is already signed in".
            try
            {
                uint console = WTSGetActiveConsoleSessionId();
                if (console != 0xFFFFFFFF)
                {
                    lock (_sessionLock) _watchedSessions.Add(console);
                }
            }
            catch { }

            while (!_stopEvent.WaitOne(3000))
            {
                try { Tick(); }
                catch (Exception ex) { ServiceManager.Log($"Watchdog tick error: {ex.Message}"); }
            }
        }

        private static void Tick()
        {
            var shared = ServiceManager.ReadSharedConfig();
            // Security (C7): NEVER execute an arbitrary path from user-writable service.json
            // under LocalSystem. Only launch this service's own verified executable path.
            string uiExe = Environment.ProcessPath ?? "";
            if (string.IsNullOrWhiteSpace(uiExe) || !File.Exists(uiExe)) return;

            var launches = new List<(uint SessionId, bool SafeRecovery)>();

            lock (_sessionLock)
            {
                var sessions = _watchedSessions.ToList();

                // Always include the active console session if a user is present there.
                try
                {
                    uint console = WTSGetActiveConsoleSessionId();
                    if (console != 0xFFFFFFFF && !sessions.Contains(console) && HasUserToken(console))
                    {
                        _watchedSessions.Add(console);
                        sessions.Add(console);
                    }
                }
                catch { }

                foreach (uint sessionId in sessions)
                {
                    bool deliberate = _deliberateExitSessions.Contains(sessionId);
                    if (deliberate)
                    {
                        if (_safeRecoverySessions.Remove(sessionId))
                        {
                            _deliberateExitSessions.Remove(sessionId);
                            _safeRecoveryAttemptedSessions.Add(sessionId);
                            ServiceManager.Log($"Session {sessionId}: launching Smart DE once in safe recovery mode after repeated startup crashes.");
                            launches.Add((sessionId, true));
                            continue;
                        }

                        var manuallyStartedUi = FindUiProcessInSession(sessionId);
                        if (manuallyStartedUi == null) continue;
                        _deliberateExitSessions.Remove(sessionId);
                        _restartAttempts.Remove(sessionId);
                        _nextLaunchUtc.Remove(sessionId);
                        _uiProcesses[sessionId] = manuallyStartedUi;
                        _uiStartedUtc[sessionId] = DateTime.UtcNow;
                        ServiceManager.Log($"Session {sessionId}: tracking Smart DE restarted manually after a deliberate exit.");
                        continue;
                    }

                    if (_uiProcesses.TryGetValue(sessionId, out var tracked))
                    {
                        if (!tracked.HasExited) continue;

                        int exitCode;
                        try { exitCode = tracked.ExitCode; } catch { exitCode = -1; }
                        DateTime started = _uiStartedUtc.TryGetValue(sessionId, out var st) ? st : DateTime.MinValue;
                        double aliveSeconds = (DateTime.UtcNow - started).TotalSeconds;
                        _uiProcesses.Remove(sessionId);
                        try { tracked.Dispose(); } catch { }
                        ServiceManager.Log($"Session {sessionId}: UI process exited (code {exitCode}, ran {aliveSeconds:F0}s).");

                        var replacementUi = FindUiProcessInSession(sessionId);
                        if (replacementUi != null)
                        {
                            ConsumeDeliberateExitMarker(sessionId);
                            _deliberateExitSessions.Remove(sessionId);
                            _uiProcesses[sessionId] = replacementUi;
                            _uiStartedUtc[sessionId] = DateTime.UtcNow;
                            ServiceManager.Log($"Session {sessionId}: adopted Smart DE replacement process (pid {replacementUi.Id}).");
                            continue;
                        }

                        if (ConsumeDeliberateExitMarker(sessionId))
                        {
                            _deliberateExitSessions.Add(sessionId);
                            ServiceManager.Log($"Session {sessionId}: deliberate exit marker found — not restarting.");
                            continue;
                        }

                        if (!shared.RestartOnCrash)
                        {
                            _deliberateExitSessions.Add(sessionId);
                            ServiceManager.Log($"Session {sessionId}: RestartOnCrash is disabled — not restarting.");
                            continue;
                        }

                        if (aliveSeconds < 5)
                        {
                            int count = _fastExitCounts.TryGetValue(sessionId, out var c) ? c + 1 : 1;
                            _fastExitCounts[sessionId] = count;
                            if (count >= 3)
                            {
                                if (!_safeRecoveryAttemptedSessions.Contains(sessionId))
                                {
                                    _safeRecoverySessions.Add(sessionId);
                                    ServiceManager.Log($"Session {sessionId}: UI exited quickly {count} times in a row — scheduling one safe recovery launch.");
                                }
                                else
                                {
                                    ServiceManager.Log($"Session {sessionId}: UI still exits quickly after safe recovery — stopping automatic launches until the next logon/unlock.");
                                }
                                _deliberateExitSessions.Add(sessionId);
                                continue;
                            }
                        }
                        else _fastExitCounts.Remove(sessionId);

                        if (exitCode == 0)
                        {
                            ServiceManager.Log($"Session {sessionId}: clean exit (code 0) — not restarting.");
                            _deliberateExitSessions.Add(sessionId);
                            continue;
                        }

                        int attempts = aliveSeconds >= 30 ? 1 :
                            (_restartAttempts.TryGetValue(sessionId, out var previous) ? previous + 1 : 1);
                        _restartAttempts[sessionId] = attempts;
                        int delaySeconds = attempts switch { 1 => 3, 2 => 6, 3 => 9, 4 => 15, _ => 30 };
                        _nextLaunchUtc[sessionId] = DateTime.UtcNow.AddSeconds(delaySeconds);
                        ServiceManager.Log($"Session {sessionId}: restart scheduled in {delaySeconds}s after crash (retry {attempts}).");
                    }

                    var existingUi = FindUiProcessInSession(sessionId);
                    if (existingUi != null)
                    {
                        _uiProcesses[sessionId] = existingUi;
                        _uiStartedUtc[sessionId] = DateTime.UtcNow;
                        continue;
                    }
                    if (!HasUserToken(sessionId)) continue;

                    if (_nextLaunchUtc.TryGetValue(sessionId, out DateTime nextLaunch))
                    {
                        if (DateTime.UtcNow < nextLaunch) continue;
                        _nextLaunchUtc.Remove(sessionId);
                    }

                    launches.Add((sessionId, false));
                }
            }

            // Perform blocking process launches + taskbar restore waits OUTSIDE _sessionLock
            // so SCM HandlerEx session-change notifications never stall.
            foreach (var (sessionId, safeRecovery) in launches)
            {
                LaunchUiInSession(sessionId, uiExe, safeRecovery);
            }
        }

        private static bool ConsumeDeliberateExitMarker(uint sessionId)
        {
            try
            {
                string marker = Path.Combine(ServiceManager.DataDir, $"ui-exit-{sessionId}.flag");
                if (!File.Exists(marker)) return false;
                string text = File.ReadAllText(marker).Trim();
                File.Delete(marker);
                if (long.TryParse(text, out long ticks))
                {
                    var when = new DateTime(ticks, DateTimeKind.Utc);
                    return (DateTime.UtcNow - when).TotalSeconds < 60;
                }
                return true;
            }
            catch { return false; }
        }

        private static Process? FindUiProcessInSession(uint sessionId)
        {
            try
            {
                Process? found = null;
                foreach (var p in Process.GetProcessesByName("GrouvyaDesktop"))
                {
                    try
                    {
                        if (found == null && (uint)p.SessionId == sessionId)
                        {
                            found = p;
                            continue;
                        }
                    }
                    catch { }
                    try { p.Dispose(); } catch { }
                }
                return found;
            }
            catch { }
            return null;
        }

        private static bool HasUserToken(uint sessionId)
        {
            if (!WTSQueryUserToken(sessionId, out IntPtr token)) return false;
            CloseHandle(token);
            return true;
        }

        private static void LaunchUiInSession(uint sessionId, string uiExe, bool safeRecovery = false)
        {
            // Safe on a first launch (the Windows taskbar is already visible)
            // and guarantees recovery when an untracked or crashed UI left it hidden.
            LaunchSessionProcess(sessionId, uiExe, "--restore-taskbar", waitForExit: true, trackAsUi: false);
            string arguments = safeRecovery ? "--from-service --safe-recovery" : "--from-service";
            LaunchSessionProcess(sessionId, uiExe, arguments, waitForExit: false, trackAsUi: true);
        }

        private static void LaunchSessionProcess(uint sessionId, string uiExe, string arguments, bool waitForExit, bool trackAsUi)
        {
            if (string.IsNullOrWhiteSpace(uiExe) || !File.Exists(uiExe))
            {
                ServiceManager.Log($"Session {sessionId}: UI executable not found ('{uiExe}').");
                return;
            }
            if (!WTSQueryUserToken(sessionId, out IntPtr userToken))
            {
                ServiceManager.Log($"Session {sessionId}: no user token (error {Marshal.GetLastWin32Error()}) — nobody signed in.");
                return;
            }
            IntPtr primaryToken = IntPtr.Zero;
            IntPtr envBlock = IntPtr.Zero;
            try
            {
                // CreateProcessAsUser needs a primary token; duplicate the
                // session token to be safe (WTSQueryUserToken usually already
                // returns a primary token — fall back to it if duplication fails).
                if (!DuplicateTokenEx(userToken, TOKEN_ALL_ACCESS, IntPtr.Zero,
                        SECURITY_IMPERSONATION, TOKEN_PRIMARY, out primaryToken))
                {
                    primaryToken = userToken;
                    userToken = IntPtr.Zero; // ownership transferred
                }

                if (!CreateEnvironmentBlock(out envBlock, primaryToken, false))
                {
                    int environmentError = Marshal.GetLastWin32Error();
                    ServiceManager.Log($"Session {sessionId}: could not create the user's environment block (error {environmentError}); skipping launch rather than starting Smart DE with the LocalSystem environment.");
                    return;
                }

                var si = new STARTUPINFO();
                si.cb = Marshal.SizeOf<STARTUPINFO>();
                si.lpDesktop = @"winsta0\default";
                var cmdLine = new System.Text.StringBuilder($"\"{uiExe}\" {arguments}");
                string workDir = Path.GetDirectoryName(uiExe) ?? Environment.SystemDirectory;

                if (!CreateProcessAsUser(primaryToken, uiExe, cmdLine, IntPtr.Zero, IntPtr.Zero, false,
                        CREATE_UNICODE_ENVIRONMENT, envBlock, workDir, ref si, out PROCESS_INFORMATION pi))
                {
                    ServiceManager.Log($"Session {sessionId}: CreateProcessAsUser failed (error {Marshal.GetLastWin32Error()}).");
                    return;
                }

                try
                {
                    var proc = Process.GetProcessById((int)pi.dwProcessId);
                    if (waitForExit)
                    {
                        try
                        {
                            if (!proc.WaitForExit(5000))
                            {
                                try { proc.Kill(); } catch { }
                                ServiceManager.Log($"Session {sessionId}: taskbar restore helper timed out.");
                            }
                            else ServiceManager.Log($"Session {sessionId}: taskbar restore helper completed before Smart DE launch.");
                        }
                        finally { proc.Dispose(); }
                    }
                    else
                    {
                        lock (_sessionLock)
                        {
                            _uiProcesses[sessionId] = proc;
                            _uiStartedUtc[sessionId] = DateTime.UtcNow;
                        }
                        ServiceManager.Log($"Session {sessionId}: launched Smart DE UI (pid {pi.dwProcessId}).");
                    }
                }
                catch (Exception ex) { ServiceManager.Log($"Session {sessionId}: launched process could not be tracked: {ex.Message}"); }

                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
            }
            finally
            {
                if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
                if (primaryToken != IntPtr.Zero) CloseHandle(primaryToken);
                if (userToken != IntPtr.Zero) CloseHandle(userToken);
            }
        }

        private static void SetStatus(uint state, uint waitHint = 0)
        {
            var status = new SERVICE_STATUS
            {
                dwServiceType = SERVICE_WIN32_OWN_PROCESS,
                dwCurrentState = state,
                dwControlsAccepted = SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN | SERVICE_ACCEPT_SESSIONCHANGE,
                dwWin32ExitCode = 0,
                dwServiceSpecificExitCode = 0,
                dwCheckPoint = (state == SERVICE_START_PENDING || state == SERVICE_STOP_PENDING) ? ++_checkPoint : 0,
                dwWaitHint = waitHint
            };
            if (_statusHandle != IntPtr.Zero) SetServiceStatus(_statusHandle, ref status);
        }

        // ---------------------------------------------------------------
        // Constants
        // ---------------------------------------------------------------

        private const uint NO_ERROR = 0;
        private const uint ERROR_CALL_NOT_IMPLEMENTED = 120;

        private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
        private const uint SERVICE_STOPPED = 1;
        private const uint SERVICE_START_PENDING = 2;
        private const uint SERVICE_STOP_PENDING = 3;
        private const uint SERVICE_RUNNING = 4;
        private const uint SERVICE_ACCEPT_STOP = 0x00000001;
        private const uint SERVICE_ACCEPT_SHUTDOWN = 0x00000004;
        private const uint SERVICE_ACCEPT_SESSIONCHANGE = 0x00000080;

        private const uint SERVICE_CONTROL_STOP = 0x00000001;
        private const uint SERVICE_CONTROL_INTERROGATE = 0x00000004;
        private const uint SERVICE_CONTROL_SHUTDOWN = 0x00000005;
        private const uint SERVICE_CONTROL_SESSIONCHANGE = 0x0000000E;

        private const uint WTS_CONSOLE_CONNECT = 1;
        private const uint WTS_CONSOLE_DISCONNECT = 2;
        private const uint WTS_SESSION_LOGON = 5;
        private const uint WTS_SESSION_LOGOFF = 6;
        private const uint WTS_SESSION_UNLOCK = 8;

        private const uint TOKEN_ALL_ACCESS = 0x000F01FF;
        private const int SECURITY_IMPERSONATION = 2;
        private const int TOKEN_PRIMARY = 1;
        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

        // ---------------------------------------------------------------
        // P/Invoke
        // ---------------------------------------------------------------

        private delegate void ServiceMainDelegate(uint dwArgc, IntPtr lpszArgv);
        private delegate uint ServiceControlHandlerExDelegate(uint dwControl, uint dwEventType, IntPtr lpEventData, IntPtr lpContext);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SERVICE_TABLE_ENTRY
        {
            public string? lpServiceName;
            public ServiceMainDelegate? lpServiceProc;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS
        {
            public uint dwServiceType;
            public uint dwCurrentState;
            public uint dwControlsAccepted;
            public uint dwWin32ExitCode;
            public uint dwServiceSpecificExitCode;
            public uint dwCheckPoint;
            public uint dwWaitHint;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string? lpReserved;
            public string? lpDesktop;
            public string? lpTitle;
            public uint dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public ushort wShowWindow;
            public ushort cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public uint dwProcessId;
            public uint dwThreadId;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool StartServiceCtrlDispatcher(SERVICE_TABLE_ENTRY[] lpServiceTable);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr RegisterServiceCtrlHandlerEx(string lpServiceName, ServiceControlHandlerExDelegate lpHandlerProc, IntPtr lpContext);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool SetServiceStatus(IntPtr hServiceStatus, ref SERVICE_STATUS lpServiceStatus);

        [DllImport("wtsapi32.dll", SetLastError = true)]
        private static extern bool WTSQueryUserToken(uint SessionId, out IntPtr phToken);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WTSGetActiveConsoleSessionId();

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DuplicateTokenEx(IntPtr hExistingToken, uint dwDesiredAccess, IntPtr lpTokenAttributes,
            int ImpersonationLevel, int TokenType, out IntPtr phNewToken);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessAsUser(IntPtr hToken, string? lpApplicationName, System.Text.StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags,
            IntPtr lpEnvironment, string lpCurrentDirectory, ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
