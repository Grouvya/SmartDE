using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Replaces Explorer's visible desktop icons while leaving Explorer and
    /// its desktop/taskbar shell infrastructure running. Original visibility
    /// is restored when the Smart DE shell surface is disabled or exits.
    /// </summary>
    public static class WindowsShellSurfaceService
    {
        private const int SW_HIDE = 0;
        private const int SW_SHOWNOACTIVATE = 4;
        private static readonly Dictionary<IntPtr, bool> OriginalVisibility = new();
        private static readonly object Sync = new();
        private static DispatcherTimer? _timer;

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? windowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);

        public static void Start()
        {
            try
            {
                if (_timer == null)
                {
                    _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    _timer.Tick += (_, _) => HideExplorerDesktopIcons();
                }
                HideExplorerDesktopIcons();
                _timer.Start();
            }
            catch (Exception ex)
            {
                AppLog.Write($"Windows shell surface: could not start desktop integration: {ex.Message}");
            }
        }

        public static void Stop()
        {
            try
            {
                if (_timer?.Dispatcher.CheckAccess() == true)
                    _timer.Stop();
                else if (_timer != null && !_timer.Dispatcher.HasShutdownStarted && !_timer.Dispatcher.HasShutdownFinished)
                    _timer.Dispatcher.Invoke(_timer.Stop, DispatcherPriority.Send, TimeSpan.FromMilliseconds(500));
            }
            catch { }
            lock (Sync)
            {
                foreach (var pair in OriginalVisibility)
                {
                    if (!IsWindow(pair.Key)) continue;
                    ShowWindow(pair.Key, pair.Value ? SW_SHOWNOACTIVATE : SW_HIDE);
                }
                OriginalVisibility.Clear();
            }
        }

        private static void HideExplorerDesktopIcons()
        {
            try
            {
                IntPtr iconList = FindDesktopIconList();
                if (iconList == IntPtr.Zero) return;

                lock (Sync)
                {
                    if (!OriginalVisibility.ContainsKey(iconList))
                        OriginalVisibility[iconList] = IsWindowVisible(iconList);
                    if (IsWindowVisible(iconList)) ShowWindow(iconList, SW_HIDE);
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"Windows shell surface: could not hide Explorer desktop icons: {ex.Message}");
            }
        }

        public static void RestoreExplorerDesktopIcons()
        {
            try
            {
                IntPtr iconList = FindDesktopIconList();
                if (iconList != IntPtr.Zero && IsWindow(iconList))
                    ShowWindow(iconList, SW_SHOWNOACTIVATE);
            }
            catch { }
        }

        private static IntPtr FindDesktopIconList()
        {
            IntPtr result = IntPtr.Zero;
            EnumWindows((topLevel, _) =>
            {
                // Only inspect Explorer's desktop host classes (Progman / WorkerW) so we
                // never accidentally hide SysListView32 inside Open/Save file dialogs.
                var cls = new System.Text.StringBuilder(32);
                if (GetClassName(topLevel, cls, cls.Capacity) <= 0) return true;
                string className = cls.ToString();
                if (!className.Equals("Progman", StringComparison.OrdinalIgnoreCase) &&
                    !className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase))
                    return true;

                IntPtr defView = FindWindowEx(topLevel, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView == IntPtr.Zero) return true;
                result = FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView");
                if (result == IntPtr.Zero)
                    result = FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
                return result == IntPtr.Zero;
            }, IntPtr.Zero);
            return result;
        }
    }
}
