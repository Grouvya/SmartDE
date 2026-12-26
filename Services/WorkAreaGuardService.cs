using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Safety net for the Top Bar / Dock AppBar reservations.
    ///
    /// Well-behaved apps honour the work area Windows computes from the
    /// registered AppBars. Some don't: apps that were already maximized
    /// before Smart DE started, borderless / custom-frame apps (Chrome,
    /// Electron) that maximize to the full monitor rect, and windows that
    /// restore themselves into a remembered position all slide UNDER the
    /// Top Bar (or over the Dock) because nothing ever tells them to move.
    ///
    /// This service watches window lifecycle events and clamps offenders
    /// back into the free strip of their monitor:
    ///   • WinEvent hooks: EVENT_SYSTEM_MOVESIZEEND and
    ///     EVENT_OBJECT_LOCATIONCHANGE (the original triggers),
    ///     EVENT_OBJECT_SHOW and EVENT_SYSTEM_FOREGROUND (added 19.8.2 —
    ///     newly shown / newly foregrounded windows are checked too),
    ///   • an initial sweep over every existing top-level window at
    ///     startup (windows that were already overlapping when Smart DE
    ///     launched — the biggest 19.8.1 gap), and
    ///   • a light periodic sweep (~every 7 s) as the last-resort net.
    /// Show/foreground events are funnelled through a 250 ms deferred
    /// queue so a burst of events costs one enumeration, and enforcement
    /// is skipped while the user is mid-drag (the window is re-queued and
    /// checked when the button comes up).
    ///
    /// Fullscreen handling (19.8.2): a window is only left alone as
    /// "true fullscreen" when it covers its monitor AND is borderless AND
    /// has no system menu AND SHQueryUserNotificationState reports a
    /// D3D-fullscreen or presentation session AND it is the foreground
    /// window. A borderless window that merely covers the monitor
    /// (borderless-windowed games, kiosk-style apps, Electron apps
    /// maximized to the full rect) fails that test and gets clamped into
    /// the work area. If the notification-state call fails, the guard
    /// falls back to the pre-19.8.2 behaviour (geometric fullscreen =
    /// exempt) so a broken API can never make it fight a real game.
    ///
    /// A window that keeps re-maximizing over the strips gets at most two
    /// restore→maximize cycles; after that it is restored and clamped
    /// into the work area ("pinned down") so the guard and the app can
    /// never fight forever. Every clamp is logged to app.log with a
    /// "WorkAreaGuard:" prefix (window title + process) so a false
    /// positive is diagnosable later.
    ///
    /// Enforcement itself: a maximized window is restored and re-maximized
    /// (or clamped, see above); a floating window is moved — and shrunk
    /// when it is taller than the free strip. All the long-standing
    /// exclusions stand: our own windows, popups/owned windows, cloaked
    /// (virtual-desktop) windows, other monitors, and anything mid-drag.
    /// </summary>
    public static class WorkAreaGuardService
    {
        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
        private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
        private const uint EVENT_OBJECT_SHOW = 0x8002;
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const int OBJID_WINDOW = 0;

        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const long WS_CHILD = 0x40000000L;
        private const long WS_POPUP = 0x80000000L;
        private const long WS_CAPTION = 0x00C00000L;
        private const long WS_SYSMENU = 0x00080000L;
        private const long WS_EX_TOOLWINDOW = 0x00000080L;
        private const long WS_EX_APPWINDOW = 0x00040000L;

        private const int SW_RESTORE = 9;
        private const int SW_MAXIMIZE = 3;

        private const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;
        private const int QUNS_PRESENTATION_MODE = 4;

        private static WinEventDelegate? _hookProc; // keep the delegate alive
        private static readonly List<IntPtr> _hooks = new();
        private static DispatcherTimer? _sweepTimer;
        private static int _sweepTick;
        private static bool _started;

        // Deferred enforcement queue for SHOW / FOREGROUND events.
        private static readonly HashSet<IntPtr> _pendingWindows = new();
        private static readonly object _pendingLock = new();
        private static DispatcherTimer? _drainTimer;

        // restore→maximize attempts per window (anti-fight bookkeeping).
        private static readonly Dictionary<IntPtr, int> _remaxAttempts = new();

        public static void Start()
        {
            if (_started) return;
            _started = true;
            try
            {
                _hookProc = OnWinEvent;
                AddHook(EVENT_SYSTEM_MOVESIZEEND);
                AddHook(EVENT_OBJECT_LOCATIONCHANGE);
                AddHook(EVENT_OBJECT_SHOW);
                AddHook(EVENT_SYSTEM_FOREGROUND);

                // Initial sweep: windows that were ALREADY maximized /
                // overlapping when Smart DE started never fire a move
                // event — without this they stayed under the Top Bar
                // until the user happened to move them (the main
                // 19.8.1 gap).
                SweepAllWindows();

                _drainTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _drainTimer.Tick += (_, _) => DrainPending();
                _drainTimer.Start();

                // Periodic re-check (~7 s): cheap EnumWindows pass that
                // only acts on actual overlaps.
                _sweepTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _sweepTimer.Tick += (_, _) =>
                {
                    if (++_sweepTick % 28 == 0) SweepAllWindows();
                };
                _sweepTimer.Start();
            }
            catch { }
        }

        public static void Stop()
        {
            _started = false;
            try
            {
                foreach (var hook in _hooks) UnhookWinEvent(hook);
                _hooks.Clear();
                _sweepTimer?.Stop();
                _sweepTimer = null;
                _drainTimer?.Stop();
                _drainTimer = null;
                lock (_pendingLock) _pendingWindows.Clear();
                _remaxAttempts.Clear();
            }
            catch { }
        }

        private static void AddHook(uint eventType)
        {
            if (_hookProc == null) return;
            var hook = SetWinEventHook(eventType, eventType, IntPtr.Zero, _hookProc,
                0, 0, WINEVENT_OUTOFCONTEXT);
            if (hook != IntPtr.Zero) _hooks.Add(hook);
        }

        private static void OnWinEvent(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            try
            {
                if (hwnd == IntPtr.Zero || idObject != OBJID_WINDOW || idChild != 0) return;
                if (eventType == EVENT_OBJECT_SHOW || eventType == EVENT_SYSTEM_FOREGROUND)
                {
                    // Deferred: bursts of show/foreground events collapse
                    // into one drain pass 250 ms later.
                    lock (_pendingLock) _pendingWindows.Add(hwnd);
                    return;
                }
                // MOVESIZEEND / LOCATIONCHANGE: enforce immediately, as
                // before — but never mid-drag (the user is holding the
                // window; the move-size-end event will follow).
                if ((GetAsyncKeyState(0x01) & 0x8000) != 0) return;
                Enforce(hwnd, allowResizeClamp: false);
            }
            catch { }
        }

        private static void DrainPending()
        {
            try
            {
                List<IntPtr> batch;
                lock (_pendingLock)
                {
                    if (_pendingWindows.Count == 0) return;
                    batch = new List<IntPtr>(_pendingWindows);
                    _pendingWindows.Clear();
                }
                if ((GetAsyncKeyState(0x01) & 0x8000) != 0)
                {
                    // Mid-drag: keep the windows queued for the next drain.
                    lock (_pendingLock) foreach (var h in batch) _pendingWindows.Add(h);
                    return;
                }
                foreach (var hwnd in batch) Enforce(hwnd, allowResizeClamp: true);
            }
            catch { }
        }

        private static void SweepAllWindows()
        {
            try
            {
                if ((GetAsyncKeyState(0x01) & 0x8000) != 0) return; // mid-drag
                var windows = new List<IntPtr>();
                EnumWindows((hwnd, _) => { windows.Add(hwnd); return true; }, IntPtr.Zero);
                foreach (var hwnd in windows) Enforce(hwnd, allowResizeClamp: true);
            }
            catch { }
        }

        private static void Enforce(IntPtr hwnd, bool allowResizeClamp)
        {
            try
            {
                if (!IsWindow(hwnd) || !IsWindowVisible(hwnd)) return;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == (uint)Environment.ProcessId) return; // our own shell windows

                long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
                long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
                if ((style & WS_CHILD) != 0) return;
                bool hasCaption = (style & WS_CAPTION) == WS_CAPTION;
                bool hasSysMenu = (style & WS_SYSMENU) != 0;
                // Popups (menus, tooltips, dropdowns) are never app windows —
                // unless they explicitly demand an app-window presence.
                if ((style & WS_POPUP) != 0 && (exStyle & WS_EX_APPWINDOW) == 0) return;
                if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0) return;
                if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return; // owned → dialog/tool
                if (IsIconic(hwnd)) return;
                if (DwmIsWindowCloaked(hwnd)) return;

                if (!GetWindowRect(hwnd, out RECT r)) return;
                if (r.Width <= 0 || r.Height <= 0) return;

                IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor == IntPtr.Zero) return;
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfo(monitor, ref mi)) return;
                if (!mi.rcMonitor.Equals(PrimaryMonitorRect())) return; // primary monitor only

                int topReserved = TopReservedPx(mi);
                int bottomReserved = BottomReservedPx();
                int usableTop = mi.rcMonitor.Top + topReserved;
                int usableBottom = mi.rcMonitor.Bottom - bottomReserved;
                if (usableBottom - usableTop < 100) return;

                bool coversMonitor = r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top &&
                                     r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
                bool borderless = !hasCaption;
                bool overlapsTop = r.Top < usableTop && r.Bottom > mi.rcMonitor.Top;
                bool overlapsBottom = r.Bottom > usableBottom && r.Top < mi.rcMonitor.Bottom;
                if (!overlapsTop && !overlapsBottom) { _remaxAttempts.Remove(hwnd); return; }

                // TRUE fullscreen (games, fullscreen video) keeps the whole
                // screen. 19.8.2: geometry alone no longer proves it — the
                // window must also be borderless, have no system menu, be
                // the foreground window, and the shell must report a
                // D3D-fullscreen / presentation session. Borderless-
                // windowed apps that merely cover the monitor fail one of
                // those checks and get clamped below.
                if (coversMonitor && borderless && IsTrueFullscreen(hwnd))
                {
                    _remaxAttempts.Remove(hwnd);
                    return;
                }

                bool maximized = IsZoomed(hwnd);
                // The resize-clamp (SetWindowPos with an explicit smaller
                // rect) applies to windows that ignore the work area:
                // full-monitor windows even on move events, and anything
                // reached via the sweep / show / foreground paths.
                bool resizeClamp = allowResizeClamp || coversMonitor;

                int newX = Math.Max(r.Left, mi.rcMonitor.Left);
                int newY = Math.Max(r.Top, usableTop);
                int newW = r.Width;
                int newH = r.Height;
                if (r.Right > mi.rcMonitor.Right) newW = mi.rcMonitor.Right - newX;
                if (r.Bottom > usableBottom) newH = usableBottom - newY;
                if (newY + newH > usableBottom) newH = usableBottom - newY;

                if (maximized && !resizeClamp)
                {
                    // Classic path (move/resize events): the app honours
                    // the work area when asked properly — restore +
                    // re-maximize and Windows places it under the Top Bar.
                    LogClamp(hwnd, pid, "restore+remaximize");
                    ShowWindow(hwnd, SW_RESTORE);
                    Thread.Sleep(30);
                    ShowWindow(hwnd, SW_MAXIMIZE);
                    return;
                }

                if (maximized && resizeClamp)
                {
                    _remaxAttempts.TryGetValue(hwnd, out int attempts);
                    if (attempts >= 2)
                    {
                        // The app keeps re-maximizing over the strips:
                        // pin it down — restore and clamp it into the work
                        // area as a normal window instead of cycling.
                        LogClamp(hwnd, pid, "pin-down (restore+clamp after repeated re-maximize)");
                        ShowWindow(hwnd, SW_RESTORE);
                        Thread.Sleep(30);
                        if (GetWindowRect(hwnd, out RECT rr))
                            SetWindowPos(hwnd, IntPtr.Zero,
                                Math.Max(rr.Left, mi.rcMonitor.Left), Math.Max(rr.Top, usableTop),
                                Math.Min(rr.Width, mi.rcMonitor.Width),
                                Math.Min(rr.Height, usableBottom - usableTop),
                                SWP_NOZORDER | SWP_NOACTIVATE);
                        return;
                    }
                    _remaxAttempts[hwnd] = attempts + 1;
                    LogClamp(hwnd, pid, "restore+remaximize (work-area-ignoring)");
                    ShowWindow(hwnd, SW_RESTORE);
                    Thread.Sleep(30);
                    ShowWindow(hwnd, SW_MAXIMIZE);
                    // If the app re-maximized into the work area this time,
                    // the next check finds no overlap and clears the count.
                    return;
                }

                // Floating window overlapping a reserved strip: move (and
                // shrink when taller than the free strip) it back inside.
                if (newX != r.Left || newY != r.Top || newW != r.Width || newH != r.Height)
                {
                    LogClamp(hwnd, pid, "move/clamp into work area");
                    SetWindowPos(hwnd, IntPtr.Zero, newX, newY, newW, newH,
                        SWP_NOZORDER | SWP_NOACTIVATE);
                }
            }
            catch { }
        }

        /// <summary>Distinguishes a real fullscreen app from a borderless
        /// window that merely covers the monitor. Falls back to the
        /// pre-19.8.2 geometric behaviour when the shell query fails.</summary>
        private static bool IsTrueFullscreen(IntPtr hwnd)
        {
            long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
            if ((style & WS_SYSMENU) != 0) return false; // has a system menu → a window, not fullscreen
            if (GetForegroundWindow() != hwnd) return false;
            try
            {
                int hr = SHQueryUserNotificationState(out int state);
                if (hr != 0) return true; // query failed → old behaviour: exempt
                return state == QUNS_RUNNING_D3D_FULL_SCREEN || state == QUNS_PRESENTATION_MODE;
            }
            catch { return true; }
        }

        /// <summary>Reserved strip at the top of the primary monitor, in
        /// physical pixels: the Top Bar's CURRENT height — the shared value
        /// the bar publishes (base height × 2 while the two-row overflow
        /// layout is active) — converted with the primary DPI scale. Falls
        /// back to the config/width formula before the bar first
        /// publishes.</summary>
        private static int TopReservedPx(MONITORINFO mi)
        {
            try
            {
                double scale = GetPrimaryScale(mi);
                int dip = Win32ShellService.CurrentTopBarHeightDip;
                if (dip <= 0)
                {
                    double widthDip = mi.rcMonitor.Width / scale;
                    bool compact = ConfigService.Current.CompactTopBar || widthDip < 1440;
                    dip = compact ? 34 : 40;
                }
                return (int)Math.Round(dip * scale);
            }
            catch { return 40; }
        }

        /// <summary>Reserved strip at the bottom: the Dock (82 DIP) unless
        /// it is hidden or in auto-hide mode — an auto-hide Dock is
        /// supposed to slide over windows.</summary>
        private static int BottomReservedPx()
        {
            try
            {
                if (ConfigService.Current.AutoHideDock) return 0;
                double scale = GetPrimaryScale(null);
                return (int)Math.Round(82 * scale);
            }
            catch { return 0; }
        }

        private static double GetPrimaryScale(MONITORINFO? mi)
        {
            try
            {
                if (mi.HasValue)
                {
                    var rect = mi.Value.rcMonitor;
                    IntPtr mon = MonitorFromRect(ref rect, MONITOR_DEFAULTTOPRIMARY);
                    if (mon != IntPtr.Zero &&
                        GetDpiForMonitor(mon, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
                        return dpiX / 96.0;
                }
            }
            catch { }
            try
            {
                IntPtr hdc = GetDC(IntPtr.Zero);
                if (hdc != IntPtr.Zero)
                {
                    int dpi = GetDeviceCaps(hdc, LOGPIXELSX);
                    ReleaseDC(IntPtr.Zero, hdc);
                    if (dpi > 0) return dpi / 96.0;
                }
            }
            catch { }
            return 1.0;
        }

        private static RECT PrimaryMonitorRect()
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            IntPtr mon = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
            if (mon != IntPtr.Zero && GetMonitorInfo(mon, ref mi)) return mi.rcMonitor;
            return new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        }

        private static bool DwmIsWindowCloaked(IntPtr hwnd)
        {
            try
            {
                int hr = DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int));
                return hr == 0 && cloaked != 0;
            }
            catch { return false; }
        }

        private static void LogClamp(IntPtr hwnd, uint pid, string action)
        {
            try
            {
                string title = "";
                try
                {
                    int len = GetWindowTextLength(hwnd);
                    if (len > 0)
                    {
                        var sb = new System.Text.StringBuilder(len + 1);
                        GetWindowText(hwnd, sb, sb.Capacity);
                        title = sb.ToString();
                    }
                }
                catch { }
                string process = "";
                try { process = Process.GetProcessById((int)pid).ProcessName; } catch { }
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "app.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] WorkAreaGuard: {action} — '{title}' ({process}, pid {pid}){Environment.NewLine}");
            }
            catch { }
        }

        // ---------------------------------------------------------------
        // Win32
        // ---------------------------------------------------------------
        private const uint GW_OWNER = 4;
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const uint MONITOR_DEFAULTTOPRIMARY = 1;
        private const int MDT_EFFECTIVE_DPI = 0;
        private const int DWMWA_CLOAKED = 14;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint lpdwProcessId);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hwnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr hWndInsertAfter, int X, int Y,
            int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextLength(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref RECT lprc, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        private const int LOGPIXELSX = 88;

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

        [DllImport("Shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int pquns);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT : IEquatable<RECT>
        {
            public int Left, Top, Right, Bottom;
            public int Width => Right - Left;
            public int Height => Bottom - Top;
            public bool Equals(RECT other) =>
                Left == other.Left && Top == other.Top && Right == other.Right && Bottom == other.Bottom;
            public override bool Equals(object? obj) => obj is RECT other && Equals(other);
            public override int GetHashCode() => HashCode.Combine(Left, Top, Right, Bottom);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }
    }
}
