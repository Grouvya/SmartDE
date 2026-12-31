using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace GrouvyaDesktop.Services
{
    /// <summary>Runs Windows power commands and reports failures to the user.</summary>
    public static class PowerActionService
    {
        internal const int ErrorShutdownInProgress = 1115;
        internal const int ErrorNoShutdownInProgress = 1116;
        internal const int ErrorShutdownIsScheduled = 1190;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct TokenPrivileges { public int Count; public long Luid; public int Attributes; }

        [DllImport("powrprof.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate,
            [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool disableWakeEvent);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state, int length, IntPtr previous, IntPtr returnLength);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        // SetSuspendState requires this privilege to be enabled; Windows leaves it disabled by default.
        internal static bool EnableShutdownPrivilege()
        {
            if (!OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008, out IntPtr token)) return false;
            try
            {
                if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out long luid)) return false;
                var state = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 2 };
                return AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero) &&
                       Marshal.GetLastWin32Error() == 0;
            }
            finally { CloseHandle(token); }
        }

        public static void Sleep() => _ = Task.Run(() =>
        {
            EnableShutdownPrivilege();
            if (!SetSuspendState(false, false, false))
                Report("Could Not Sleep", Marshal.GetLastWin32Error());
        });

        public static void Hibernate() => Run("/h", "Could Not Hibernate", null);
        public static void Restart() => Run("/r /t 0", "Could Not Restart", null);
        public static void Shutdown() => Run("/s /t 0", "Could Not Shut Down", null);

        public static void ScheduleShutdown() => Run("/s /t 1800", "Could Not Schedule Shutdown", () =>
            NotificationService.AddToast("Power Timer", "Shutdown Scheduled",
                "PC will shut down in 30 minutes. Windows closes open apps at that time, so save your work."));

        public static void CancelScheduledShutdown() => Run("/a", "Could Not Cancel Timer", () =>
            NotificationService.AddToast("Power Timer", "Timer Cancelled", "Scheduled shutdown cancelled."));

        internal static string DescribeError(int code) => code switch
        {
            ErrorShutdownInProgress or ErrorShutdownIsScheduled => "A shutdown is already scheduled. Cancel the timer first.",
            ErrorNoShutdownInProgress => "There is no scheduled shutdown to cancel.",
            50 => "This power option is not available or is turned off on this PC.",
            _ => new Win32Exception(code).Message
        };

        private static void Report(string title, int code)
        {
            AppLog.Write($"PowerActionService: {title} ({code})");
            NotificationService.AddToast("Power", title, DescribeError(code));
        }

        private static void Run(string arguments, string failureTitle, Action? onSuccess) => _ = Task.Run(() =>
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), arguments)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
                if (process == null) { Report(failureTitle, 1); return; }
                // shutdown /h may not return until the PC wakes up.
                if (!process.WaitForExit(onSuccess == null ? 5000 : 15000))
                {
                    if (arguments.StartsWith("/h", StringComparison.Ordinal)) return;
                    AppLog.Write($"PowerActionService: {failureTitle} (timed out)");
                    NotificationService.AddToast("Power", failureTitle, "Windows did not finish the power request in time.");
                    return;
                }
                if (process.ExitCode == 0) onSuccess?.Invoke();
                else Report(failureTitle, process.ExitCode);
            }
            catch (Exception ex)
            {
                AppLog.Write($"PowerActionService: {failureTitle}: {ex.Message}");
                NotificationService.AddToast("Power", failureTitle, ex.Message);
            }
        });
    }
}
