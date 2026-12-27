using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Shared settings between the Smart DE UI process and the Smart DE watchdog
    /// service process. The service runs as LocalSystem (Session 0), so it cannot
    /// read the per-user config in %AppData%; the UI mirrors the two values the
    /// service needs into %ProgramData%\GrouvyaDesktop\service.json.
    /// </summary>
    public class ServiceSharedConfig
    {
        public bool RestartOnCrash { get; set; } = true;
        public string UiExePath { get; set; } = "";
    }

    public enum SmartDeServiceState
    {
        NotInstalled,
        Stopped,
        StartPending,
        StopPending,
        Running,
        Paused,
        Unknown
    }

    /// <summary>
    /// Install / uninstall / start / stop / status for the Smart DE watchdog
    /// Windows service, implemented directly on the Service Control Manager API
    /// (advapi32) so the app needs no extra NuGet packages. Install, uninstall,
    /// start and stop require an elevated (administrator) process; the UI helpers
    /// here detect that and relaunch the exe elevated with a mode argument
    /// (handled in Program.Main) when needed.
    /// </summary>
    public static class ServiceManager
    {
        public const string ServiceName = "GrouvyaSmartDE";
        public const string ServiceDisplayName = "Smart DE Watchdog Service";
        public const string ServiceDescription =
            "Starts Smart DE when a user signs in and restarts the Smart DE shell if it crashes. The shell UI itself runs in the user session, never inside the service.";

        public static string DataDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GrouvyaDesktop");

        public static string SharedConfigPath => Path.Combine(DataDir, "service.json");
        public static string ServiceLogPath => Path.Combine(DataDir, "service.log");

        public static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                File.AppendAllText(ServiceLogPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        public static bool IsAdministrator()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------
        // Shared config (UI writes, service reads)
        // ---------------------------------------------------------------

        public static void WriteSharedConfig()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                var cfg = new ServiceSharedConfig
                {
                    RestartOnCrash = ConfigService.Current.ServiceKeepRunning,
                    UiExePath = Environment.ProcessPath ?? ""
                };
                File.WriteAllText(SharedConfigPath,
                    JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) { Log($"WriteSharedConfig failed: {ex.Message}"); }
        }

        public static ServiceSharedConfig ReadSharedConfig()
        {
            try
            {
                if (File.Exists(SharedConfigPath))
                {
                    var cfg = JsonSerializer.Deserialize<ServiceSharedConfig>(File.ReadAllText(SharedConfigPath));
                    if (cfg != null) return cfg;
                }
            }
            catch { }
            return new ServiceSharedConfig();
        }

        // ---------------------------------------------------------------
        // Elevation helper (used by Settings when not running as admin)
        // ---------------------------------------------------------------

        /// <summary>
        /// Relaunches this exe elevated with the given mode argument
        /// (e.g. "--install-service"). Returns false when the user cancels UAC.
        /// </summary>
        public static bool RunElevatedMode(string modeArg)
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return false;
                var psi = new ProcessStartInfo(exe, modeArg)
                {
                    UseShellExecute = true,
                    Verb = "runas"
                };
                using var _ = Process.Start(psi);
                return true;
            }
            catch { return false; } // UAC cancelled or denied
        }

        // ---------------------------------------------------------------
        // SCM operations
        // ---------------------------------------------------------------

        public static SmartDeServiceState GetState()
        {
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return SmartDeServiceState.Unknown;
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero)
                    return Marshal.GetLastWin32Error() == ERROR_SERVICE_DOES_NOT_EXIST
                        ? SmartDeServiceState.NotInstalled
                        : SmartDeServiceState.Unknown;
                try
                {
                    var status = new SERVICE_STATUS_PROCESS();
                    if (!QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, out status, Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _))
                        return SmartDeServiceState.Unknown;
                    return status.dwCurrentState switch
                    {
                        SERVICE_STOPPED => SmartDeServiceState.Stopped,
                        SERVICE_START_PENDING => SmartDeServiceState.StartPending,
                        SERVICE_STOP_PENDING => SmartDeServiceState.StopPending,
                        SERVICE_RUNNING => SmartDeServiceState.Running,
                        SERVICE_PAUSED => SmartDeServiceState.Paused,
                        _ => SmartDeServiceState.Unknown
                    };
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        public static bool IsInstalled() => GetState() != SmartDeServiceState.NotInstalled;

        public static (bool Ok, string Error) Install()
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return (false, "Could not determine the Smart DE executable path.");
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CREATE_SERVICE | SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return (false, ScmError("open the Service Control Manager"));
            try
            {
                string binPath = $"\"{exe}\" --service";
                IntPtr svc = CreateService(scm, ServiceName, ServiceDisplayName,
                    SERVICE_ALL_ACCESS, SERVICE_WIN32_OWN_PROCESS, SERVICE_AUTO_START,
                    SERVICE_ERROR_NORMAL, binPath, null, IntPtr.Zero, null, null, null);
                if (svc == IntPtr.Zero)
                {
                    if (Marshal.GetLastWin32Error() == ERROR_SERVICE_EXISTS)
                        return (true, ""); // already installed — treat as success
                    return (false, ScmError("create the service"));
                }
                try
                {
                    var desc = new SERVICE_DESCRIPTION { lpDescription = ServiceDescription };
                    ChangeServiceConfig2(svc, SERVICE_CONFIG_DESCRIPTION, ref desc);
                }
                finally { CloseServiceHandle(svc); }
                Log($"Service installed: {binPath}");
                return (true, "");
            }
            finally { CloseServiceHandle(scm); }
        }

        public static (bool Ok, string Error) Uninstall()
        {
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return (false, ScmError("open the Service Control Manager"));
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, SERVICE_STOP | SERVICE_QUERY_STATUS | DELETE);
                if (svc == IntPtr.Zero)
                {
                    return Marshal.GetLastWin32Error() == ERROR_SERVICE_DOES_NOT_EXIST
                        ? (true, "")
                        : (false, ScmError("open the service"));
                }
                try
                {
                    // Best effort stop before delete.
                    var st = new SERVICE_STATUS();
                    ControlService(svc, SERVICE_CONTROL_STOP, ref st);
                    for (int i = 0; i < 20; i++)
                    {
                        var q = new SERVICE_STATUS_PROCESS();
                        if (!QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, out q, Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _)) break;
                        if (q.dwCurrentState == SERVICE_STOPPED) break;
                        System.Threading.Thread.Sleep(250);
                    }
                    if (!DeleteService(svc)) return (false, ScmError("delete the service"));
                }
                finally { CloseServiceHandle(svc); }
                Log("Service uninstalled.");
                return (true, "");
            }
            finally { CloseServiceHandle(scm); }
        }

        public static (bool Ok, string Error) Start()
        {
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return (false, ScmError("open the Service Control Manager"));
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, SERVICE_START | SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero) return (false, ScmError("open the service"));
                try
                {
                    var q = new SERVICE_STATUS_PROCESS();
                    if (QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, out q, Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _) &&
                        q.dwCurrentState == SERVICE_RUNNING)
                        return (true, "");
                    if (!StartService(svc, 0, null))
                    {
                        if (Marshal.GetLastWin32Error() == ERROR_SERVICE_ALREADY_RUNNING) return (true, "");
                        return (false, ScmError("start the service"));
                    }
                    Log("Service start requested.");
                    return (true, "");
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        public static (bool Ok, string Error) Stop()
        {
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return (false, ScmError("open the Service Control Manager"));
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero)
                {
                    return Marshal.GetLastWin32Error() == ERROR_SERVICE_DOES_NOT_EXIST
                        ? (true, "")
                        : (false, ScmError("open the service"));
                }
                try
                {
                    var st = new SERVICE_STATUS();
                    if (!ControlService(svc, SERVICE_CONTROL_STOP, ref st))
                    {
                        if (Marshal.GetLastWin32Error() == ERROR_SERVICE_NOT_ACTIVE) return (true, "");
                        return (false, ScmError("stop the service"));
                    }
                    Log("Service stop requested.");
                    return (true, "");
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        private static string ScmError(string action)
        {
            int err = Marshal.GetLastWin32Error();
            string hint = err == ERROR_ACCESS_DENIED
                ? " Access was denied — this action needs an administrator (elevated) process."
                : "";
            return $"Could not {action} (Windows error {err}).{hint}";
        }

        // ---------------------------------------------------------------
        // advapi32 P/Invoke
        // ---------------------------------------------------------------

        private const uint SC_MANAGER_CONNECT = 0x0001;
        private const uint SC_MANAGER_CREATE_SERVICE = 0x0002;
        private const uint SERVICE_QUERY_STATUS = 0x0004;
        private const uint SERVICE_START = 0x0010;
        private const uint SERVICE_STOP = 0x0020;
        private const uint DELETE = 0x00010000;
        private const uint SERVICE_ALL_ACCESS = 0xF01FF;
        private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
        private const uint SERVICE_AUTO_START = 0x00000002;
        private const uint SERVICE_ERROR_NORMAL = 0x00000001;
        private const uint SERVICE_CONTROL_STOP = 0x00000001;
        private const int SC_STATUS_PROCESS_INFO = 0;
        private const int SERVICE_CONFIG_DESCRIPTION = 1;

        private const int SERVICE_STOPPED = 1;
        private const int SERVICE_START_PENDING = 2;
        private const int SERVICE_STOP_PENDING = 3;
        private const int SERVICE_RUNNING = 4;
        private const int SERVICE_PAUSED = 7;

        private const int ERROR_ACCESS_DENIED = 5;
        private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;
        private const int ERROR_SERVICE_NOT_ACTIVE = 1062;
        private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;
        private const int ERROR_SERVICE_EXISTS = 1073;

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

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS_PROCESS
        {
            public uint dwServiceType;
            public uint dwCurrentState;
            public uint dwControlsAccepted;
            public uint dwWin32ExitCode;
            public uint dwServiceSpecificExitCode;
            public uint dwCheckPoint;
            public uint dwWaitHint;
            public uint dwProcessId;
            public uint dwServiceFlags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SERVICE_DESCRIPTION
        {
            public string? lpDescription;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenSCManager(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenService(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateService(IntPtr hSCManager, string lpServiceName, string lpDisplayName,
            uint dwDesiredAccess, uint dwServiceType, uint dwStartType, uint dwErrorControl,
            string lpBinaryPathName, string? lpLoadOrderGroup, IntPtr lpdwTagId, string? lpDependencies,
            string? lpServiceStartName, string? lpPassword);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DeleteService(IntPtr hService);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool StartService(IntPtr hService, int dwNumServiceArgs, string[]? lpServiceArgVectors);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ControlService(IntPtr hService, uint dwControl, ref SERVICE_STATUS lpServiceStatus);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatusEx(IntPtr hService, int InfoLevel,
            out SERVICE_STATUS_PROCESS lpBuffer, int cbBufSize, out int pcbBytesNeeded);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool ChangeServiceConfig2(IntPtr hService, int dwInfoLevel, ref SERVICE_DESCRIPTION lpInfo);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr hSCObject);
    }
}
