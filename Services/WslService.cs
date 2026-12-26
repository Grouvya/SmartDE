using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace GrouvyaDesktop.Services
{
    public class WslDistroInfo
    {
        public string Name { get; set; } = "";
        public string State { get; set; } = "";
        public string Version { get; set; } = "2";
        public bool IsDefault { get; set; }
        public override string ToString() => Name;
    }

    public static class WslService
    {
        private const uint SC_MANAGER_CONNECT = 0x0001;
        private const uint SERVICE_QUERY_STATUS = 0x0004;
        private const uint SERVICE_START = 0x0010;
        private const uint SERVICE_RUNNING = 0x00000004;
        private const uint SERVICE_START_PENDING = 0x00000002;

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

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenSCManager(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenService(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool StartService(IntPtr hService, int dwNumServiceArgs, string[]? lpServiceArgVectors);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr hSCObject);

        public static string GetWslExePath()
        {
            string msStoreWsl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WSL", "wsl.exe");
            if (File.Exists(msStoreWsl)) return msStoreWsl;

            string sysWsl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe");
            if (File.Exists(sysWsl)) return sysWsl;

            return "wsl.exe";
        }

        public static (bool Exists, bool IsRunning, string ServiceName, string StatusText) GetServiceStatus()
        {
            string[] candidates = { "WSLService", "LxssManager" };
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero)
                return (false, false, "WSLService", "SCM Unavailable");

            try
            {
                foreach (var svcName in candidates)
                {
                    IntPtr svc = OpenService(scm, svcName, SERVICE_QUERY_STATUS);
                    if (svc != IntPtr.Zero)
                    {
                        try
                        {
                            if (QueryServiceStatus(svc, out var status))
                            {
                                bool running = status.dwCurrentState == SERVICE_RUNNING || status.dwCurrentState == SERVICE_START_PENDING;
                                return (true, running, svcName, running ? "Running" : "Stopped");
                            }
                        }
                        finally { CloseServiceHandle(svc); }
                    }
                }
                return (false, false, "WSLService", "Not Installed");
            }
            finally { CloseServiceHandle(scm); }
        }

        public static bool EnsureServiceRunning()
        {
            var (exists, isRunning, svcName, _) = GetServiceStatus();
            if (!exists) return false;
            if (isRunning) return true;

            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm != IntPtr.Zero)
            {
                try
                {
                    IntPtr svc = OpenService(scm, svcName, SERVICE_START | SERVICE_QUERY_STATUS);
                    if (svc != IntPtr.Zero)
                    {
                        try
                        {
                            if (StartService(svc, 0, null))
                                return true;
                        }
                        finally { CloseServiceHandle(svc); }
                    }
                }
                finally { CloseServiceHandle(scm); }
            }

            // Fallback: elevated sc start if standard user lacks SERVICE_START permission
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = $"start {svcName}",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using var p = Process.Start(psi);
                p?.WaitForExit(5000);
                return GetServiceStatus().IsRunning;
            }
            catch
            {
                return false;
            }
        }

        public static List<WslDistroInfo> GetDistros()
        {
            var list = new List<WslDistroInfo>();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    Arguments = "--list --verbose",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.Unicode
                };
                using var proc = Process.Start(psi);
                if (proc == null) return list;
                string output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(4000);

                var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var raw in lines.Skip(1)) // skip header "NAME STATE VERSION"
                {
                    string clean = new string(raw.Where(c => !char.IsControl(c) && c != '\uFEFF' && c != '\0').ToArray()).Trim();
                    if (string.IsNullOrWhiteSpace(clean)) continue;

                    bool isDefault = clean.StartsWith("*");
                    if (isDefault) clean = clean.TrimStart('*').Trim();

                    var parts = clean.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 1)
                    {
                        list.Add(new WslDistroInfo
                        {
                            Name = parts[0],
                            State = parts.Length >= 2 ? parts[1] : "Unknown",
                            Version = parts.Length >= 3 ? parts[2] : "2",
                            IsDefault = isDefault
                        });
                    }
                }
            }
            catch { }
            return list;
        }

        public static void ShutdownAll()
        {
            try
            {
                Win32ShellService.Launch(GetWslExePath(), "--shutdown");
            }
            catch { }
        }
    }
}
