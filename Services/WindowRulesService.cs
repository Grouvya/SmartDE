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
        private static readonly HashSet<(IntPtr, uint)> _processedWindows = new();
        private static readonly Dictionary<(IntPtr, uint), int> _pendingWorkspaceMoves = new();
        private static readonly HashSet<(IntPtr, uint)> _loggedMissingDesktop = new();
        private static string _rulesKey = "";
        private static bool _scanPending;
        private static int _generation;
        private static EventHandler? _tickHandler;
        private static bool _started = false;
        private static bool _autoFullscreenGameActive = false;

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
            _generation++;
            _processedWindows.Clear();
            _pendingWorkspaceMoves.Clear();
            _loggedMissingDesktop.Clear();
            _rulesKey = "";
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
                        PowerPlanService.SetGameMode(false);
                }
                catch { }
            }
        }

        public static async void EvaluateRules()
        {
            if (!_started || App.IsShuttingDown) return;
            if (!ConfigService.Current.AutoGameModeOnFullscreen && _autoFullscreenGameActive)
            {
                _autoFullscreenGameActive = false;
                if (PowerPlanService.IsGameModeActive)
                    _ = System.Threading.Tasks.Task.Run(() => PowerPlanService.SetGameMode(false));
            }
            if (ConfigService.Current.AutoGameModeOnFullscreen)
            {
                try
                {
                    IntPtr fg = Win32ShellService.GetForegroundWindowHandle();
                    bool isFs = fg != IntPtr.Zero && IsFullscreenAppWindow(fg);
                    // Keep game mode through momentary focus loss and Smart DE's own flyouts.
                    if (!isFs && _autoFullscreenGameActive &&
                        (fg == IntPtr.Zero || (GetWindowThreadProcessId(fg, out uint fgPid) != 0 && fgPid == (uint)Environment.ProcessId)))
                        isFs = true;
                    if (isFs && !_autoFullscreenGameActive && !PowerPlanService.IsGameModeActive)
                    {
                        _autoFullscreenGameActive = true;
                        _ = System.Threading.Tasks.Task.Run(() =>
                        {
                            if (_started && !App.IsShuttingDown) PowerPlanService.SetGameMode(true);
                        });
                    }
                    else if (!isFs && _autoFullscreenGameActive)
                    {
                        _autoFullscreenGameActive = false;
                        _ = System.Threading.Tasks.Task.Run(() => PowerPlanService.SetGameMode(false));
                    }
                }
                catch { }
            }

            if (_scanPending || !_started) return;
            if (ConfigService.Current.WindowRules.Count == 0)
            {
                _processedWindows.Clear();
                _pendingWorkspaceMoves.Clear();
                _rulesKey = "";
                return;
            }
            int generation = _generation;
            _scanPending = true;
            try
            {
                var open = await System.Threading.Tasks.Task.Run(() => Win32ShellService.GetOpenWindows(includeIcons: false));
                if (_started && generation == _generation && !App.IsShuttingDown) ApplyRules(open);
            }
            catch (Exception ex) { AppLog.Write($"Window rules failed: {ex.GetType().Name}"); }
            finally { _scanPending = false; }
        }

        /// <summary>Accepts both "chrome" and "chrome.exe".</summary>
        internal static string NormalizeProcess(string? name)
        {
            string n = (name ?? "").Trim();
            return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n;
        }

        /// <summary>
        /// Process names match exactly after normalization. WSLg windows all share one host process,
        /// so those rules match the window title.
        /// </summary>
        internal static bool RuleMatches(string? ruleProcess, string? processName, string? title, bool wslWindow)
        {
            string name = NormalizeProcess(ruleProcess);
            if (name.Length == 0) return false;
            if (NormalizeProcess(processName).Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            return wslWindow && (title ?? "").Contains(name, StringComparison.OrdinalIgnoreCase);
        }

        private static string RulesKey(IEnumerable<WindowRule> rules) =>
            string.Join("|", rules.Select(r =>
                $"{NormalizeProcess(r.ProcessName)}:{r.TargetWorkspace}:{r.AlwaysOnTop}:{r.OpacityPercent}:{r.SnapZone}"));

        private static void ApplyRules(List<RunningWindowInfo> open)
        {
            var rules = ConfigService.Current.WindowRules;
            string key = RulesKey(rules);
            if (!key.Equals(_rulesKey, StringComparison.Ordinal))
            {
                _rulesKey = key;
                _processedWindows.Clear();
                _pendingWorkspaceMoves.Clear();
                _loggedMissingDesktop.Clear();
            }

            // Windows on other virtual desktops drop out of the list but are still alive.
            _processedWindows.RemoveWhere(h => !Win32ShellService.IsValidWindow(h.Item1));
            foreach (var pending in _pendingWorkspaceMoves.Keys.ToList())
            {
                if (!Win32ShellService.IsValidWindow(pending.Item1))
                {
                    _pendingWorkspaceMoves.Remove(pending);
                    _loggedMissingDesktop.Remove(pending);
                }
            }
            RetryWorkspaceMoves();

            foreach (var win in open)
            {
                if (_processedWindows.Contains((win.Hwnd, win.ProcessId))) continue;

                bool wsl = Win32ShellService.IsWslgWindow(win.Hwnd);
                var rule = rules.FirstOrDefault(r => RuleMatches(r.ProcessName, win.ProcessName, win.Title, wsl));

                // Wait until a minimized window is restored.
                if (rule == null || win.IsMinimized || !Win32ShellService.IsUserFacingWindow(win.Hwnd, win.ProcessId) ||
                    Win32ShellService.IsWindowHung(win.Hwnd)) continue;
                _processedWindows.Add((win.Hwnd, win.ProcessId));

                if (rule.AlwaysOnTop)
                    Win32ShellService.SetWindowTopMost(win.Hwnd, true);

                if (rule.OpacityPercent is >= 25 and < 100)
                    Win32ShellService.SetWindowOpacity(win.Hwnd, rule.OpacityPercent);

                if (rule.SnapZone.Equals("Left", StringComparison.OrdinalIgnoreCase))
                    Win32ShellService.SnapWindowLeft(win.Hwnd);
                else if (rule.SnapZone.Equals("Right", StringComparison.OrdinalIgnoreCase))
                    Win32ShellService.SnapWindowRight(win.Hwnd);
                else if (rule.SnapZone.Equals("Maximize", StringComparison.OrdinalIgnoreCase))
                    Win32ShellService.MaximizeWindow(win.Hwnd);

                if (rule.TargetWorkspace > 0)
                    _pendingWorkspaceMoves[(win.Hwnd, win.ProcessId)] = rule.TargetWorkspace;
            }

            RetryWorkspaceMoves();
        }

        private static void RetryWorkspaceMoves()
        {
            foreach (var pending in _pendingWorkspaceMoves.ToList())
            {
                if (VirtualDesktopService.MoveWindowToWorkspace(pending.Key.Item1, pending.Value))
                {
                    _pendingWorkspaceMoves.Remove(pending.Key);
                    _loggedMissingDesktop.Remove(pending.Key);
                    continue;
                }

                if (!VirtualDesktopService.TryGetDesktopId(pending.Value, out _) &&
                    _loggedMissingDesktop.Add(pending.Key))
                    AppLog.Write($"Window rule workspace {pending.Value} is not available yet");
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
