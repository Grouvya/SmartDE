using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Quit / force-kill for Top Bar tray apps (19.9.0). A tray item already
    /// knows its process (TrayIconService matched the NotifyIconSettings
    /// entry to a running process and stored its PID + main-window handle),
    /// so quitting works on that process directly:
    ///   • Graceful quit: CloseMainWindow() when the app has a main window,
    ///     otherwise WM_CLOSE posted to the tray item's window; then an
    ///     async wait of up to ~3 s (never on the UI thread's critical path).
    ///   • Force kill: Process.Kill(), only ever after the caller's
    ///     confirmation dialog.
    /// Protected processes (Windows-critical, Explorer, Smart DE itself) can
    /// never be quit or killed through here — the service refuses and the
    /// tray menu shows "Protected system process" instead of the actions.
    /// (TrayIconService already excludes Explorer and GrouvyaDesktop from
    /// the tray list entirely; these checks are defence in depth.)
    /// Every attempt and outcome is written to app.log.
    /// </summary>
    public static class TrayAppControlService
    {
        private const int WM_CLOSE = 0x0010;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Registry", "Idle", "Memory Compression",
            "smss", "csrss", "wininit", "winlogon", "services", "lsass",
            "svchost", "dwm", "fontdrvhost",
            "explorer", "GrouvyaDesktop"
        };

        public static bool IsProtected(TrayAppItem item)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(item.ProcessName) &&
                    ProtectedProcessNames.Contains(item.ProcessName))
                    return true;
                string exeName = Path.GetFileNameWithoutExtension(item.ExecutablePath ?? "");
                if (!string.IsNullOrWhiteSpace(exeName) && ProtectedProcessNames.Contains(exeName))
                    return true;
                if (item.ProcessId <= 4) return true; // System / Idle pseudo-processes
                if (item.ProcessId == Environment.ProcessId) return true;
            }
            catch { return true; } // when in doubt, protect
            return false;
        }

        /// <summary>Best-effort responsiveness check. Only meaningful for
        /// processes with a main window; windowless tray apps report true
        /// (unknown), in which case the menu still offers Force Kill.</summary>
        public static bool IsResponding(TrayAppItem item)
        {
            try
            {
                using var p = Process.GetProcessById(item.ProcessId);
                if (p.HasExited) return true;
                if (!MatchesItemIdentity(p, item)) return true;
                return p.MainWindowHandle == IntPtr.Zero || p.Responding;
            }
            catch { return true; }
        }

        public enum QuitOutcome { Exited, StillRunning, NotRunning, Protected, Failed }

        /// <summary>
        /// Graceful quit, then wait up to ~3 s for the process to exit.
        /// Runs the wait on a background task — the UI never blocks.
        /// </summary>
        public static async Task<QuitOutcome> QuitGracefullyAsync(TrayAppItem item)
        {
            if (IsProtected(item))
            {
                Log(item, "graceful quit REFUSED (protected process)");
                return QuitOutcome.Protected;
            }

            Process? proc = null;
            try
            {
                proc = Process.GetProcessById(item.ProcessId);
                if (proc.HasExited || !MatchesItemIdentity(proc, item))
                {
                    Log(item, "graceful quit refused: the process is gone or no longer matches the tray item identity");
                    return QuitOutcome.NotRunning;
                }

                bool closeSent = false;
                try
                {
                    if (proc.MainWindowHandle != IntPtr.Zero)
                        closeSent = proc.CloseMainWindow();
                }
                catch { }

                if (!closeSent && IsWindowOwnedByProcess(item.Hwnd, proc.Id))
                {
                    try { closeSent = PostMessage(item.Hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); }
                    catch { }
                }

                Log(item, closeSent
                    ? "graceful quit: close requested, waiting up to 3 s"
                    : "graceful quit: no window to close (no main window, no tray window handle)");

                bool exited = await Task.Run(() =>
                {
                    try { return proc.WaitForExit(3000); } catch { return false; }
                });

                if (exited)
                {
                    Log(item, "graceful quit: process exited");
                    return QuitOutcome.Exited;
                }

                bool responding = true;
                try { responding = proc.MainWindowHandle == IntPtr.Zero || proc.Responding; } catch { }
                Log(item, $"graceful quit: still running after 3 s (responding: {responding}) — force kill offered");
                return QuitOutcome.StillRunning;
            }
            catch (Exception ex)
            {
                Log(item, $"graceful quit FAILED: {ex.Message}");
                return QuitOutcome.Failed;
            }
            finally
            {
                try { proc?.Dispose(); } catch { }
            }
        }

        /// <summary>Force-kill the tray app's process. The caller MUST have
        /// shown the confirmation dialog (app name + unsaved-work warning)
        /// before calling this.</summary>
        public static bool ForceKill(TrayAppItem item)
        {
            if (IsProtected(item))
            {
                Log(item, "force kill REFUSED (protected process)");
                return false;
            }
            try
            {
                using var proc = Process.GetProcessById(item.ProcessId);
                if (proc.HasExited)
                {
                    Log(item, "force kill: process already gone");
                    return true;
                }
                if (!MatchesItemIdentity(proc, item))
                {
                    Log(item, "force kill REFUSED (PID now belongs to a different process)");
                    return false;
                }
                proc.Kill();
                bool exited = false;
                try { exited = proc.WaitForExit(2000); } catch { }
                Log(item, exited ? "force kill: process terminated" : "force kill: Kill() issued, process not yet exited after 2 s");
                return exited;
            }
            catch (Exception ex)
            {
                Log(item, $"force kill FAILED: {ex.Message}");
                return false;
            }
        }

        private static bool MatchesItemIdentity(Process process, TrayAppItem item)
        {
            if (item.ProcessStartTimeUtcTicks <= 0 || string.IsNullOrWhiteSpace(item.ExecutablePath)) return false;
            try
            {
                if (!process.ProcessName.Equals(item.ProcessName, StringComparison.OrdinalIgnoreCase)) return false;
                if (process.StartTime.ToUniversalTime().Ticks != item.ProcessStartTimeUtcTicks) return false;
                string? executable = process.MainModule?.FileName;
                return !string.IsNullOrWhiteSpace(executable) &&
                       Path.GetFullPath(executable).Equals(Path.GetFullPath(item.ExecutablePath), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>Checks that a cached tray item still refers to the same
        /// process instance, not a new process that reused its PID.</summary>
        public static bool IsItemIdentityCurrent(TrayAppItem item)
        {
            try
            {
                using var process = Process.GetProcessById(item.ProcessId);
                return !process.HasExited && MatchesItemIdentity(process, item);
            }
            catch { return false; }
        }

        private static bool IsWindowOwnedByProcess(IntPtr hWnd, int processId)
        {
            try
            {
                return hWnd != IntPtr.Zero &&
                       GetWindowThreadProcessId(hWnd, out uint ownerPid) != 0 &&
                       ownerPid == (uint)processId;
            }
            catch { return false; }
        }

        private static void Log(TrayAppItem item, string message)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "app.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] TrayControl: '{item.Name}' (pid {item.ProcessId}) — {message}{Environment.NewLine}");
            }
            catch { }
        }
    }
}
