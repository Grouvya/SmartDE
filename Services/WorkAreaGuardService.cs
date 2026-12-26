using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Enforcement layer on top of the AppBar space reservations.
    ///
    /// AppBars only *ask* Windows to shrink the work area: windows that were
    /// already maximized, windows that ignore the work area, and windows the
    /// user drags by hand can still end up covering the Top Bar or sliding
    /// under the Dock. This service watches top-level window moves/resizes
    /// with WinEvent hooks (the same mechanism SnapAssistService uses) and
    /// nudges offending windows back into the usable area of the primary
    /// monitor:
    ///
    ///   usable area = primary monitor bounds
    ///                 minus the Top Bar strip (40 DIP, 34 in compact mode)
    ///                 minus the Dock strip (82 DIP, only when the Dock is NOT
    ///                 in auto-hide mode — an auto-hide Dock is *supposed* to
    ///                 slide over windows, like an auto-hidden taskbar).
    ///
    /// Deliberately NOT touched:
    ///   • Smart DE's own windows (the hooks skip our process, and the PID is
    ///     double-checked) — bars, menus, dropdowns, popups, the desktop layer.
    ///   • Owned windows (menus, tooltips, dropdowns of other apps), invisible
    ///     or cloaked windows, minimized windows, the desktop / taskbar classes.
    ///   • Fullscreen windows (rect == whole monitor and no caption/border):
    ///     games and fullscreen video keep the entire screen.
    ///   • Windows on secondary monitors.
    ///   • Any window while the user is actively dragging it (left button
    ///     down) — the clamp lands on MOVESIZEEND instead of fighting the drag.
    ///
    /// Maximized windows can't be moved with SetWindowPos; if one overlaps a
    /// reserved strip (usually because it was maximized before the AppBar was
    /// registered, or Explorer restarted and the registration was lost), the
    /// guard cycles it restore → maximize once so it re-reads the current
    /// work area.
    /// </summary>
    public static class WorkAreaGuardService
    {
        private delegate void WinEventDelegate(
            IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(
            uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hwnd, uint uCmd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
        private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
        private const int OBJID_WINDOW = 0;
        private const uint GA_ROOT = 2;
        private const uint GW_OWNER = 4;
        private const int GWL_STYLE = -16;
        private const int WS_CAPTION = 0x00C00000;
        private const int DWMWA_CLOAKED = 14;
        private const int SW_RESTORE = 9;
        private const int SW_MAXIMIZE = 3;
        private const int VK_LBUTTON = 0x01;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
            "Windows.UI.Core.CoreWindow", "ApplicationFrameWindow"
        };

        private static WinEventDelegate? _hookDelegate;
        private static IntPtr _moveSizeHook;
        private static IntPtr _locationHook;
        private static bool _running;
        private static readonly Dictionary<IntPtr, DateTime> _lastCheckUtc = new();
        private static readonly Dictionary<IntPtr, DateTime> _lastRemaxUtc = new();

        public static void Start()
        {
            if (_running) return;
            _hookDelegate = WinEventCallback;
            uint flags = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS;
            _moveSizeHook = SetWinEventHook(EVENT_SYSTEM_MOVESIZEEND, EVENT_SYSTEM_MOVESIZEEND,
                IntPtr.Zero, _hookDelegate, 0, 0, flags);
            _locationHook = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE,
                IntPtr.Zero, _hookDelegate, 0, 0, flags);
            _running = _moveSizeHook != IntPtr.Zero || _locationHook != IntPtr.Zero;
        }

        public static void Stop()
        {
            try { if (_moveSizeHook != IntPtr.Zero) UnhookWinEvent(_moveSizeHook); } catch { }
            try { if (_locationHook != IntPtr.Zero) UnhookWinEvent(_locationHook); } catch { }
            _moveSizeHook = IntPtr.Zero;
            _locationHook = IntPtr.Zero;
            _running = false;
            _lastCheckUtc.Clear();
            _lastRemaxUtc.Clear();
        }

        private static void WinEventCallback(
            IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            try
            {
                if (hwnd == IntPtr.Zero || idObject != OBJID_WINDOW || idChild != 0) return;
                bool isMoveSizeEnd = eventType == EVENT_SYSTEM_MOVESIZEEND;

                // Throttle the (very chatty) location-change stream per window.
                var now = DateTime.UtcNow;
                if (!isMoveSizeEnd)
                {
                    if (_lastCheckUtc.TryGetValue(hwnd, out var last) &&
                        (now - last).TotalMilliseconds < 120) return;
                    // Never fight an active drag; MOVESIZEEND applies the clamp.
                    if ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0) return;
                }
                _lastCheckUtc[hwnd] = now;

                Enforce(hwnd, isMoveSizeEnd);
            }
            catch { }
        }

        private static void Enforce(IntPtr hwnd, bool allowResizeClamp)
        {
            // --- exclusions -------------------------------------------------
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)Environment.ProcessId) return;              // our own windows
            if (GetAncestor(hwnd, GA_ROOT) != hwnd) return;              // top-level only
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return;       // hidden / minimized
            if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return;       // owned: menus, popups, dropdowns
            var classBuf = new System.Text.StringBuilder(256);
            if (GetClassName(hwnd, classBuf, classBuf.Capacity) > 0 &&
                IgnoredClasses.Contains(classBuf.ToString())) return;    // desktop layer, taskbar, shell windows
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return;                                                  // cloaked (other virtual desktop / UWP background)

            if (!GetWindowRect(hwnd, out RECT r)) return;

            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);

            // Only police windows that live on the primary monitor: the
            // window's center must be on it (a window spanning two monitors
            // belongs to the monitor holding its center).
            var rect = System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            if (!rect.IntersectsWith(bounds)) return;
            int centerX = (r.Left + r.Right) / 2, centerY = (r.Top + r.Bottom) / 2;
            if (centerX < bounds.Left || centerX >= bounds.Right || centerY < bounds.Top || centerY >= bounds.Bottom) return;

            // --- fullscreen: leave completely alone --------------------------
            int style = GetWindowLong(hwnd, GWL_STYLE);
            bool coversMonitor = r.Left <= bounds.Left && r.Top <= bounds.Top &&
                                 r.Right >= bounds.Right && r.Bottom >= bounds.Bottom;
            bool borderless = (style & WS_CAPTION) != WS_CAPTION;
            if (coversMonitor && borderless) return; // fullscreen game / video

            // --- allowed rect -------------------------------------------------
            double scale = GetDpiForSystem() / 96.0;
            if (scale <= 0) scale = 1.0;
            bool compact = ConfigService.Current.CompactTopBar || (bounds.Width / scale) < 1440;
            int topReserved = (int)Math.Round((compact ? 34 : 40) * scale);
            int bottomReserved = ConfigService.Current.AutoHideDock ? 0 : (int)Math.Round(82 * scale);

            int aLeft = bounds.Left, aRight = bounds.Right;
            int aTop = bounds.Top + topReserved;
            int aBottom = bounds.Bottom - bottomReserved;
            if (aBottom - aTop < 50) return; // degenerate — don't police a sliver

            bool overlaps = r.Top < aTop || r.Bottom > aBottom || r.Left < aLeft || r.Right > aRight;
            if (!overlaps) return;

            // --- maximized: cycle restore→maximize so it re-reads the work area
            if (IsZoomed(hwnd))
            {
                if (_lastRemaxUtc.TryGetValue(hwnd, out var lastRemax) &&
                    (DateTime.UtcNow - lastRemax).TotalSeconds < 2) return;
                _lastRemaxUtc[hwnd] = DateTime.UtcNow;
                ShowWindow(hwnd, SW_RESTORE);
                ShowWindow(hwnd, SW_MAXIMIZE);
                return;
            }

            // --- normal window: clamp position (and size on move/size end) ----
            int width = r.Right - r.Left;
            int height = r.Bottom - r.Top;
            int newWidth = width, newHeight = height;
            if (allowResizeClamp)
            {
                if (newWidth > aRight - aLeft) newWidth = aRight - aLeft;
                if (newHeight > aBottom - aTop) newHeight = aBottom - aTop;
            }
            int x = r.Left, y = r.Top;
            if (x + newWidth > aRight) x = aRight - newWidth;
            if (x < aLeft) x = aLeft;
            if (y + newHeight > aBottom) y = aBottom - newHeight;
            if (y < aTop) y = aTop;

            uint flags = SWP_NOZORDER | SWP_NOACTIVATE;
            if (newWidth == width && newHeight == height) flags |= SWP_NOSIZE;
            if (x != r.Left || y != r.Top || (flags & SWP_NOSIZE) == 0)
                SetWindowPos(hwnd, IntPtr.Zero, x, y, newWidth, newHeight, flags);
        }
    }
}
