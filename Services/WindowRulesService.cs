using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    public static class WindowRulesService
    {
        private static readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
        private static readonly HashSet<IntPtr> _processedWindows = new();
        private static EventHandler? _tickHandler;
        private static bool _started = false;
        private static bool _autoFullscreenGameActive = false;

        public static event Action<int>? SwitchWorkspaceRequested;

        public static void Start()
        {
            if (_started) return;
            _started = true;
            _tickHandler = (_, _) => EvaluateRules();
            _timer.Tick += _tickHandler;
            _timer.Start();
        }

        public static void Stop()
        {
            _started = false;
            try { _timer.Stop(); } catch { }
            if (_tickHandler != null)
            {
                _timer.Tick -= _tickHandler;
                _tickHandler = null;
            }
            if (_autoFullscreenGameActive)
            {
                _autoFullscreenGameActive = false;
                try
                {
                    if (PowerPlanService.IsGameModeActive)
                        PowerPlanService.ToggleGameMode();
                }
                catch { }
            }
        }

        public static void EvaluateRules()
        {
            if (ConfigService.Current.AutoGameModeOnFullscreen)
            {
                try
                {
                    IntPtr fg = Win32ShellService.GetForegroundWindowHandle();
                    bool isFs = fg != IntPtr.Zero && IsFullscreenAppWindow(fg);
                    if (isFs && !_autoFullscreenGameActive && !PowerPlanService.IsGameModeActive)
                    {
                        _autoFullscreenGameActive = true;
                        _ = System.Threading.Tasks.Task.Run(() => PowerPlanService.ToggleGameMode());
                    }
                    else if (!isFs && _autoFullscreenGameActive)
                    {
                        _autoFullscreenGameActive = false;
                        if (PowerPlanService.IsGameModeActive)
                            _ = System.Threading.Tasks.Task.Run(() => PowerPlanService.ToggleGameMode());
                    }
                }
                catch { }
            }

            var rules = ConfigService.Current.WindowRules;
            if (rules == null || rules.Count == 0) return;

            var open = Win32ShellService.GetOpenWindows(includeIcons: false);
            var openSet = open.Select(w => w.Hwnd).ToHashSet();
            _processedWindows.RemoveWhere(h => !openSet.Contains(h));

            foreach (var win in open)
            {
                if (_processedWindows.Contains(win.Hwnd)) continue;
                _processedWindows.Add(win.Hwnd);

                var rule = rules.FirstOrDefault(r =>
                    !string.IsNullOrWhiteSpace(r.ProcessName) &&
                    (win.ProcessName.Contains(r.ProcessName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                     (Win32ShellService.IsWslgWindow(win.Hwnd) &&
                      win.Title.Contains(r.ProcessName.Trim(), StringComparison.OrdinalIgnoreCase))));

                if (rule == null) continue;

                if (rule.AlwaysOnTop)
                    Win32ShellService.SetWindowTopMost(win.Hwnd, true);

                if (rule.OpacityPercent is >= 25 and < 100)
                    Win32ShellService.SetWindowOpacity(win.Hwnd, rule.OpacityPercent);

                if (rule.SnapZone.Equals("Left", StringComparison.OrdinalIgnoreCase))
                    Win32ShellService.SnapWindowLeft(win.Hwnd);
                else if (rule.SnapZone.Equals("Right", StringComparison.OrdinalIgnoreCase))
                    Win32ShellService.SnapWindowRight(win.Hwnd);
                else if (rule.SnapZone.Equals("Maximize", StringComparison.OrdinalIgnoreCase))
                    Win32ShellService.MaximizeOrRestoreWindow(win.Hwnd);

                if (rule.TargetWorkspace > 0)
                    SwitchWorkspaceRequested?.Invoke(rule.TargetWorkspace);
            }
        }

        private const int GWL_STYLE = -16;
        private const long WS_CAPTION = 0x00C00000;
        private const long WS_THICKFRAME = 0x00040000;
        private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
        private const int QUNS_PRESENTATION_MODE = 4;

        private static bool IsFullscreenAppWindow(IntPtr hwnd)
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId) return false;

            // Exclude Windows desktop & taskbar shell windows
            var cls = new StringBuilder(64);
            if (GetClassName(hwnd, cls, cls.Capacity) > 0)
            {
                string c = cls.ToString();
                if (c.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
                    c.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
                    c.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
                    c.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            // Exclude normal maximized windowed apps (e.g. Chrome/VS Code maximized on a secondary monitor)
            long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
            bool hasWindowChrome = (style & WS_CAPTION) == WS_CAPTION || (style & WS_THICKFRAME) != 0;
            if (IsZoomed(hwnd) && hasWindowChrome) return false;

            if (!GetWindowRectAndCompare(hwnd)) return false;

            // Prefer D3D fullscreen / presentation state, or true borderless fullscreen
            try
            {
                if (SHQueryUserNotificationState(out int quns) == 0 &&
                    (quns == QUNS_RUNNING_D3D_FULL_SCREEN || quns == QUNS_PRESENTATION_MODE))
                    return true;
            }
            catch { }

            return !hasWindowChrome;
        }

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private static bool GetWindowRectAndCompare(IntPtr hwnd)
        {
            if (!GetWindowRect(hwnd, out var r)) return false;
            var scr = System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
            return r.Left <= scr.Left && r.Top <= scr.Top && r.Right >= scr.Right && r.Bottom >= scr.Bottom;
        }

        public static void ToggleActiveAlwaysOnTop()
        {
            var hwnd = Win32ShellService.GetForegroundWindowHandle();
            if (hwnd == IntPtr.Zero) return;
            bool isTop = Win32ShellService.ToggleAlwaysOnTop(hwnd);
            NotificationService.AddToast("Window Manager", isTop ? "Pinned Always on Top" : "Unpinned Always on Top",
                isTop ? "Active window will stay above other windows." : "Active window restored to normal z-order.");
        }
    }
}
