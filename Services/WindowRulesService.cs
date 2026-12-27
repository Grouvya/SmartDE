using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    public static class WindowRulesService
    {
        private static readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
        private static readonly HashSet<IntPtr> _processedWindows = new();
        private static bool _started = false;
        private static bool _autoFullscreenGameActive = false;

        public static event Action<int>? SwitchWorkspaceRequested;

        public static void Start()
        {
            if (_started) return;
            _started = true;
            _timer.Tick += (_, _) => EvaluateRules();
            _timer.Start();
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

            var open = Win32ShellService.GetOpenWindows();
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

        private static bool IsFullscreenAppWindow(IntPtr hwnd)
        {
            var wins = Win32ShellService.GetOpenWindows();
            var w = wins.FirstOrDefault(x => x.Hwnd == hwnd);
            if (w == null || w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase)) return false;
            return GetWindowRectAndCompare(hwnd);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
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
