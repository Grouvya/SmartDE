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

            SetStatus(SERVICE_STOP_PENDING, 8000);
            try { _worker.Join(7000); } catch { }
            SetStatus(SERVICE_STOPPED);
            ServiceManager.Log("Service stopped.");
        }

        private static uint HandlerEx(uint dwControl, uint dwEventType, IntPtr lpEventData, IntPtr lpContext)
        {
            switch (dwControl)
            {
                case SERVICE_CONTROL_STOP:
                case SERVICE_CONTROL_SHUTDOWN:
                    SetStatus(SERVICE_STOP_PENDING, 8000);
                    _stopEvent.Set();
                    return NO_ERROR;
                case SERVICE_CONTROL_INTERROGATE:
                    return NO_ERROR;
                case SERVICE_CONTROL_SESSIONCHANGE:
                    if (lpEventData != IntPtr.Zero)
                    {
                        uint sessionId = (uint)Marshal.ReadInt32(lpEventData, 4); // WTSSESSION_NOTIFICATION.dwSessionId
                        // An exception escaping a native callback would kill the watchdog.
                        try { HandleSessionChange(dwEventType, sessionId); }
                        catch (Exception ex) { ServiceManager.Log($"Session change error: {ex.Message}"); }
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
                    case WTS_REMOTE_CONNECT:
                    case WTS_SESSION_LOGON:
                    case WTS_SESSION_UNLOCK:
                        _watchedSessions.Add(sessionId);
                        // Unlocking while Smart DE is healthy must not cancel a pending restart backoff.
                        if (_uiProcesses.TryGetValue(sessionId, out var live) && !HasExitedSafe(live)) break;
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
                    case WTS_REMOTE_DISCONNECT:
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
                foreach (uint remote in ActiveSessions())
                    lock (_sessionLock) _watchedSessions.Add(remote);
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
            string uiExe = Environment.ProcessPath ?? "";
            if (string.IsNullOrWhiteSpace(uiExe) || !File.Exists(uiExe)) return;

            var launches = new List<(uint SessionId, bool SafeRecovery)>();
            var restores = new List<uint>();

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
                        _fastExitCounts.Remove(sessionId);
                        _safeRecoveryAttemptedSessions.Remove(sessionId);
                        _nextLaunchUtc.Remove(sessionId);
                        _uiProcesses[sessionId] = manuallyStartedUi;
                        _uiStartedUtc[sessionId] = DateTime.UtcNow;
                        ServiceManager.Log($"Session {sessionId}: tracking Smart DE restarted manually after a deliberate exit.");
                        continue;
                    }

                    if (_uiProcesses.TryGetValue(sessionId, out var tracked))
                    {
                        if (!HasExitedSafe(tracked)) continue;

                        int exitCode;
                        try { exitCode = tracked.ExitCode; } catch { exitCode = -1; }
                        DateTime started = _uiStartedUtc.TryGetValue(sessionId, out var st) ? st : DateTime.MinValue;
                        DateTime ended = DateTime.UtcNow;
                        try { ended = tracked.ExitTime.ToUniversalTime(); } catch { }
                        double aliveSeconds = Math.Max(0, (ended - started).TotalSeconds);
                        _uiProcesses.Remove(sessionId);
                        try { tracked.Dispose(); } catch { }
                        ServiceManager.Log($"Session {sessionId}: UI process exited (code {exitCode}, ran {aliveSeconds:F0}s).");

                        var replacementUi = FindUiProcessInSession(sessionId);
                        if (replacementUi != null)
                        {

                            _deliberateExitSessions.Remove(sessionId);
                            _uiProcesses[sessionId] = replacementUi;
                            _uiStartedUtc[sessionId] = DateTime.UtcNow;
                            ServiceManager.Log($"Session {sessionId}: adopted Smart DE replacement process (pid {replacementUi.Id}).");
                            continue;
                        }

                        if (exitCode == 0)
                        {
                            ServiceManager.Log($"Session {sessionId}: clean exit (code 0) — not restarting.");
                            _deliberateExitSessions.Add(sessionId);
                            // A clean exit in desktop mode leaves the taskbar to the watchdog.
                            restores.Add(sessionId);
                            continue;
                        }

                        int attempts = NextAttempt(aliveSeconds, _restartAttempts.TryGetValue(sessionId, out var previous) ? previous : 0);
                        _restartAttempts[sessionId] = attempts;
                        if (aliveSeconds >= StableRunSeconds) _safeRecoveryAttemptedSessions.Remove(sessionId);

                        var decision = DecideRecovery(aliveSeconds,
                            _fastExitCounts.TryGetValue(sessionId, out var c) ? c : 0, _safeRecoveryAttemptedSessions.Contains(sessionId));
                        _fastExitCounts[sessionId] = decision.FastExits;
                        if (decision.Action == RecoveryAction.SafeRecovery)
                        {
                            _safeRecoverySessions.Add(sessionId);
                            ServiceManager.Log($"Session {sessionId}: UI exited quickly {decision.FastExits} times in a row — scheduling one safe recovery launch.");
                            _deliberateExitSessions.Add(sessionId);
                            continue;
                        }
                        if (decision.Action == RecoveryAction.GiveUp)
                        {
                            ServiceManager.Log($"Session {sessionId}: UI still exits quickly after safe recovery — giving up until the next logon/unlock.");
                            _deliberateExitSessions.Add(sessionId);
                            restores.Add(sessionId);
                            continue;
                        }

                        int delaySeconds = attempts switch { 1 => 3, 2 => 6, 3 => 9, 4 => 15, _ => 30 };
                        // Windows uses this code while ending a session; give the logoff notice time to arrive.
                        if (exitCode == DbgTerminateProcess) delaySeconds = Math.Max(delaySeconds, 10);
                        else restores.Add(sessionId);
                        _nextLaunchUtc[sessionId] = DateTime.UtcNow.AddSeconds(delaySeconds);
                        ServiceManager.Log($"Session {sessionId}: restart scheduled in {delaySeconds}s after crash (retry {attempts}).");
                    }

                    var existingUi = FindUiProcessInSession(sessionId);
                    if (existingUi != null)
                    {
                        _uiProcesses[sessionId] = existingUi;
                        _uiStartedUtc[sessionId] = DateTime.UtcNow;
                        _nextLaunchUtc.Remove(sessionId);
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
            foreach (uint sessionId in restores)
            {
                if (_stopEvent.WaitOne(0)) return;
                // Restore the Windows taskbar right away instead of leaving none during the backoff.
                using var again = FindUiProcessInSession(sessionId);
                if (again == null && HasUserToken(sessionId))
                    LaunchSessionProcess(sessionId, uiExe, "--restore-taskbar", waitForExit: true, trackAsUi: false);
            }
            foreach (var (sessionId, safeRecovery) in launches)
            {
                if (_stopEvent.WaitOne(0)) return;
                LaunchUiInSession(sessionId, uiExe, safeRecovery);
            }
        }

        private const int DbgTerminateProcess = 0x40010004;
        // Real crash loops have lasted around 20 seconds per run, so the window must be wider than startup itself.
        internal const double CrashLoopSeconds = 60;
        private const double StableRunSeconds = 300;

        internal enum RecoveryAction { Restart, SafeRecovery, GiveUp }

        internal static int NextAttempt(double aliveSeconds, int previous) =>
            aliveSeconds >= CrashLoopSeconds ? 1 : previous + 1;

        internal static (RecoveryAction Action, int FastExits) DecideRecovery(double aliveSeconds, int previousFastExits, bool safeRecoveryTried)
        {
            if (aliveSeconds >= CrashLoopSeconds) return (RecoveryAction.Restart, 0);
            int count = previousFastExits + 1;
            if (safeRecoveryTried) return (count >= 2 ? RecoveryAction.GiveUp : RecoveryAction.Restart, count);
            return (count >= 3 ? RecoveryAction.SafeRecovery : RecoveryAction.Restart, count);
        }

        private static bool HasExitedSafe(Process p)
        {
            try { return p.HasExited; } catch { return true; }
        }

        private static readonly string[] HelperModes =
        {
            "--open-folder", "--restore-taskbar", "--restore-native-shell", "--enable-desktop-replacement",
            "--clean-user-data", "--install-wsl-connector", "--install-service", "--uninstall-service",
            "--start-service", "--stop-service", "--service", "--flipper-admin", "--smoke-test", "--stress-test"
        };

        /// <summary>True for one-off helper runs of the same exe, such as a standalone file manager window.</summary>
        internal static bool IsHelperCommandLine(string commandLine)
        {
            var args = commandLine.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(a => a.Trim('"'));
            return args.Any(a => HelperModes.Contains(a, StringComparer.OrdinalIgnoreCase));
        }

        internal static string ReadCommandLine(IntPtr process)
        {
            const int ProcessCommandLineInformation = 60;
            NtQueryInformationProcess(process, ProcessCommandLineInformation, IntPtr.Zero, 0, out int size);
            if (size <= 0 || size > 256 * 1024) return "";
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (NtQueryInformationProcess(process, ProcessCommandLineInformation, buffer, size, out _) != 0) return "";
                int bytes = (ushort)Marshal.ReadInt16(buffer);
                IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text, bytes / 2);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private static List<uint> ActiveSessions()
        {
            var result = new List<uint>();
            if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out IntPtr list, out int count)) return result;
            try
            {
                int size = Marshal.SizeOf<WTS_SESSION_INFO>();
                for (int i = 0; i < count; i++)
                {
                    var info = Marshal.PtrToStructure<WTS_SESSION_INFO>(list + i * size);
                    if (info.State == 0 /* WTSActive */ && info.SessionId != 0) result.Add(info.SessionId);
                }
            }
            finally { WTSFreeMemory(list); }
            return result;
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
                        if (found == null && (uint)p.SessionId == sessionId &&
                            string.Equals(p.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                        {
                            if (EventWaitHandle.TryOpenExisting($@"Global\SmartDE_FlipperHelper_{p.Id}", out var helper))
                            {
                                helper.Dispose();
                                p.Dispose();
                                continue;
                            }
                            // Hold a process handle while it is alive so ExitCode remains available.
                            if (p.HasExited || IsHelperCommandLine(ReadCommandLine(p.Handle)))
                            {
                                p.Dispose();
                                continue;
                            }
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
            if (_stopEvent.WaitOne(0)) return;
            lock (_sessionLock) if (!_watchedSessions.Contains(sessionId)) return;
            // The user may have started Smart DE while the taskbar was being restored.
            if (FindUiProcessInSession(sessionId) is { } manual)
            {
                lock (_sessionLock)
                {
                    _uiProcesses[sessionId] = manual;
                    _uiStartedUtc[sessionId] = DateTime.UtcNow;
                }
                return;
            }
            string arguments = safeRecovery ? "--from-service --safe-recovery" : "--from-service";
            if (LaunchSessionProcess(sessionId, uiExe, arguments, waitForExit: false, trackAsUi: true)) return;

            lock (_sessionLock)
            {
                int attempts = NextAttempt(0, _restartAttempts.TryGetValue(sessionId, out var prev) ? prev : 0);
                _restartAttempts[sessionId] = attempts;
                if (safeRecovery) _safeRecoveryAttemptedSessions.Remove(sessionId);
                int delay = Math.Min(60, 5 * attempts);
                _nextLaunchUtc[sessionId] = DateTime.UtcNow.AddSeconds(delay);
                ServiceManager.Log($"Session {sessionId}: launch failed — restart scheduled in {delay}s (retry {attempts}).");
            }
        }

        private static bool LaunchSessionProcess(uint sessionId, string uiExe, string arguments, bool waitForExit, bool trackAsUi)
        {
            if (string.IsNullOrWhiteSpace(uiExe) || !File.Exists(uiExe))
            {
                ServiceManager.Log($"Session {sessionId}: UI executable not found ('{uiExe}').");
                return false;
            }
            if (!WTSQueryUserToken(sessionId, out IntPtr userToken))
            {
                ServiceManager.Log($"Session {sessionId}: no user token (error {Marshal.GetLastWin32Error()}) — nobody signed in.");
                return false;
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
                    return false;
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
                    return false;
                }

                try
                {
                    if (waitForExit)
                    {
                        if (WaitForSingleObject(pi.hProcess, 5000) != 0)
                        {
                            TerminateProcess(pi.hProcess, 1);
                            ServiceManager.Log($"Session {sessionId}: taskbar restore helper timed out.");
                        }
                        else ServiceManager.Log($"Session {sessionId}: taskbar restore helper completed.");
                        return true;
                    }
                    var proc = Process.GetProcessById((int)pi.dwProcessId);
                    _ = proc.Handle;
                    lock (_sessionLock)
                    {
                        _uiProcesses[sessionId] = proc;
                        _uiStartedUtc[sessionId] = DateTime.UtcNow;
                    }
                    ServiceManager.Log($"Session {sessionId}: launched Smart DE UI (pid {pi.dwProcessId}).");
                    return true;
                }
                catch (Exception ex)
                {
                    ServiceManager.Log($"Session {sessionId}: launched process could not be tracked: {ex.Message}");
                    return false;
                }
                finally
                {
                    CloseHandle(pi.hThread);
                    CloseHandle(pi.hProcess);
                }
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
                dwControlsAccepted = state == SERVICE_RUNNING ? SERVICE_ACCEPT_STOP | SERVICE_ACCEPT_SHUTDOWN | SERVICE_ACCEPT_SESSIONCHANGE : 0,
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
        private const uint WTS_REMOTE_CONNECT = 3;
        private const uint WTS_REMOTE_DISCONNECT = 4;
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

        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr handle, uint ms);

        [DllImport("kernel32.dll")]
        private static extern bool TerminateProcess(IntPtr handle, uint exitCode);

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr info, int length, out int returned);

        [StructLayout(LayoutKind.Sequential)]
        private struct WTS_SESSION_INFO { public uint SessionId; public IntPtr WinStationName; public int State; }

        [DllImport("wtsapi32.dll", EntryPoint = "WTSEnumerateSessionsW", SetLastError = true)]
        private static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr info, out int count);

        [DllImport("wtsapi32.dll")]
        private static extern void WTSFreeMemory(IntPtr memory);
    }
}
