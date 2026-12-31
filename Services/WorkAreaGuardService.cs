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
    /// 19.8.3 — the maximize flicker loop fix: the 19.8.2 guard
    /// restore→maximized overlapping MAXIMIZED windows (and SetWindowPos'd
    /// them in the resize-clamp path). Both de-maximize the window; the
    /// app re-maximizes; the guard fires again — an endless visible
    /// maximize→restore→maximize loop. Now a maximized window is NEVER
    /// moved or resized by the guard: if one overlaps, the guard logs it
    /// once per window and asks the shell to re-assert the AppBar
    /// positions (ABM_SETPOS via Win32ShellService.AppBarReassertRequested)
    /// so FUTURE maximizes land in the work area. Floating-window clamps
    /// are rate-limited per window (≥ 2 s between clamps; 3 clamps within
    /// 10 s → the window is left alone for the rest of the session), so
    /// the guard cannot fight a floating app either. Every action is
    /// logged to app.log with a "WorkAreaGuard:" prefix (window title +
    /// process) so a false positive is diagnosable later.
    ///
    /// Enforcement itself: a floating window is moved — and shrunk when
    /// it is taller than the free strip. All the long-standing exclusions
    /// stand: our own windows, popups/owned windows, cloaked
    /// (virtual-desktop) windows, other monitors, and anything mid-drag.
    ///
    /// 19.9.0 — the "windows shake" fix. Nia reported other apps' windows
    /// visibly shaking/jittering while Smart DE runs. Code inspection
    /// confirmed three cooperating causes (see CHANGES.md §19):
    ///   1. NO DEAD ZONE: Enforce clamped on ANY intrusion, even 1 px,
    ///      and placed the window exactly ON the boundary — so the very
    ///      next LOCATIONCHANGE (including the one the guard's own
    ///      SetWindowPos generates) could find it "intruding" again.
    ///      Now: intrusions of ≤ DeadZonePx (4 physical px) are treated
    ///      as compliant, and a clamp places the window ClearancePx
    ///      (2 px) INSIDE the usable rect, so the next check is a
    ///      guaranteed no-op.
    ///   2. IMMEDIATE ENFORCEMENT: LOCATIONCHANGE used to call Enforce
    ///      synchronously on every event — during an app's own resize
    ///      animation, and mid-drag whenever the left-button check
    ///      raced. Now EVERY event (location, show, foreground,
    ///      move/size-end) is funnelled through the 250 ms deferred
    ///      queue, so transient positions settle before anyone acts.
    ///   3. DRAG BLINDNESS: only VK_LBUTTON was polled, in the callers
    ///      but not in Enforce. Now the guard tracks real move/size
    ///      sessions (EVENT_SYSTEM_MOVESIZESTART/END, the same pattern
    ///      SnapAssistService uses) plus all three mouse buttons, and
    ///      Enforce itself refuses to run while any of them is active.
    /// The strike system is generalised accordingly: repeat intrusions
    /// during the post-clamp cooldown count as fighting, a failed
    /// SetWindowPos counts as a strike, and maximized-overlap AppBar
    /// re-assert requests have their own per-window budget (3 per 30 s,
    /// then session backoff) — previously the periodic sweep re-issued
    /// a re-assert every ~7 s forever for a single overlapping
    /// maximized window, and each re-assert fully unregistered and
    /// re-registered the Dock AppBar (see Win32ShellService /
    /// DockWindow 19.9.0 notes), churning the work area twice per
    /// cycle and making every maximized window breathe.
    /// </summary>
    public static class WorkAreaGuardService
    {
        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        private const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A;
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

        // 19.8.3 anti-loop bookkeeping. The 19.8.2 guard fought apps in a
        // visible maximize flicker loop: it restore→maximized MAXIMIZED
        // windows, SetWindowPos on a maximized window de-maximizes it, the
        // app re-maximized, the guard clamped again. Now:
        //   • maximized windows are NEVER moved/resized (see Enforce) —
        //     the guard only re-asserts the AppBar positions so future
        //     maximizes land in the work area;
        //   • floating-window clamps are rate-limited per window: at most
        //     one clamp per window per 2 s (cooldown), and after 3 clamps
        //     of the same window within 10 s the window is left alone for
        //     the rest of the session (strike rule);
        //   • a maximized-overlap is logged once per window, not per event.
        private static readonly HashSet<IntPtr> _loggedMaximizedOverlap = new();
        private static readonly Dictionary<IntPtr, List<DateTime>> _clampTimes = new();
        private static readonly Dictionary<IntPtr, DateTime> _lastClampUtc = new();
        private static readonly HashSet<IntPtr> _sessionBanned = new();
        private static readonly Dictionary<IntPtr, (uint Pid, int Count, DateTime RetryAt)> _failedMoves = new();
        internal static bool RetryPlacement(int error, int failures) =>
            error != 5 /* access denied */ && error != 1400 /* invalid HWND */ && failures < 3;
        private static DateTime _lastAppBarReassertUtc = DateTime.MinValue;
        private static readonly TimeSpan ClampCooldown = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan AppBarReassertThrottle = TimeSpan.FromSeconds(3);

        // 19.9.0 anti-shake state (see class header):
        //  • Dead zone / clearance, in physical pixels. An intrusion of
        //    at most DeadZonePx is compliant (DPI rounding and invisible
        //    resize borders live in this range); a clamp lands the
        //    window ClearancePx inside the usable rect so the follow-up
        //    check sees zero intrusion.
        private const int DeadZonePx = 4;
        private const int ClearancePx = 2;
        //  • Windows currently inside a user move/size session
        //    (MOVESIZESTART seen, MOVESIZEEND not yet). Guarded by
        //    _moveSizeLock — WinEvent callbacks and the timers can race.
        private static readonly Dictionary<IntPtr, DateTime> _moveSizeActive = new();
        private static readonly object _moveSizeLock = new();
        //  • Intrusions observed while the post-clamp cooldown is still
        //    running. After a successful clamp the window sits fully
        //    clear, so an intrusion inside the cooldown means the app
        //    moved itself back — fighting. 3 within 10 s → session ban.
        private static readonly Dictionary<IntPtr, List<DateTime>> _cooldownIntrusions = new();
        //  • Maximized-overlap AppBar re-assert budget per window:
        //    3 requests within 30 s, then the window is left alone for
        //    the session (the re-assert fixes FUTURE maximizes; nagging
        //    the shell about a window that stays maximized-overlapping
        //    only churns the work area).
        private static readonly Dictionary<IntPtr, List<DateTime>> _maximizedReassertTimes = new();
        private static readonly HashSet<IntPtr> _maximizedReassertBanned = new();

        public static void Start()
        {
            if (_started) return;
            _started = true;
            try
            {
                _hookProc = OnWinEvent;
                AddHook(EVENT_SYSTEM_MOVESIZESTART);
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
                    if (++_sweepTick % 2 == 0) UpdateBarsForFullscreen();
                    if (_sweepTick % 28 == 0) SweepAllWindows();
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
                SetBarsBehind(IntPtr.Zero);
                foreach (var hook in _hooks) UnhookWinEvent(hook);
                _hooks.Clear();
                _sweepTimer?.Stop();
                _sweepTimer = null;
                _drainTimer?.Stop();
                _drainTimer = null;
                lock (_pendingLock) _pendingWindows.Clear();
                lock (_moveSizeLock) _moveSizeActive.Clear();
                _loggedMaximizedOverlap.Clear();
                _clampTimes.Clear();
                _lastClampUtc.Clear();
                _sessionBanned.Clear();
                _failedMoves.Clear();
                _cooldownIntrusions.Clear();
                _maximizedReassertTimes.Clear();
                _maximizedReassertBanned.Clear();
            }
            catch { }
        }

        /// <summary>Supplies the always-on-top bars that should yield to fullscreen apps.</summary>
        internal static Func<System.Windows.Window?[]>? BarsProvider;
        private static IntPtr _fullscreenWindow;
        private static readonly List<IntPtr> _loweredBars = new();
        private const uint ZOrderOnly = 0x0001 | 0x0002 | SWP_NOACTIVATE | 0x0200; // NOSIZE, NOMOVE, NOOWNERZORDER

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder name, int max);

        private static void UpdateBarsForFullscreen()
        {
            if (BarsProvider == null) return;
            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return;
                SetBarsBehind(IsForegroundFullscreenApp(fg) ? fg : IntPtr.Zero);
            }
            catch { SetBarsBehind(IntPtr.Zero); }
        }

        private static bool IsForegroundFullscreenApp(IntPtr hwnd)
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)Environment.ProcessId || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            // Skip tool windows and click-through overlays.
            if ((exStyle & WS_EX_TOOLWINDOW) != 0 || (exStyle & 0x20L) != 0) return false;
            if (!Win32ShellService.IsGameOrFixedFullscreen(hwnd)) return false;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), ref mi)) return false;
            var cls = new System.Text.StringBuilder(128);
            GetClassName(hwnd, cls, cls.Capacity);
            return cls.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "XamlExplorerHostIslandWindow"
                or "MultitaskingViewFrame" or "ForegroundStaging" or "Windows.UI.Core.CoreWindow");
        }

        private static void SetBarsBehind(IntPtr fullscreen)
        {
            if (fullscreen == IntPtr.Zero)
            {
                foreach (var bar in _loweredBars)
                    if (IsWindow(bar)) SetWindowPos(bar, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, ZOrderOnly);
                _loweredBars.Clear();
                _fullscreenWindow = IntPtr.Zero;
                return;
            }
            bool changed = fullscreen != _fullscreenWindow;
            bool gameTopmost = (GetWindowLongPtr(fullscreen, GWL_EXSTYLE).ToInt64() & 0x8L) != 0;
            _fullscreenWindow = fullscreen;
            IntPtr fullscreenMonitor = fullscreen == IntPtr.Zero ? IntPtr.Zero : MonitorFromWindow(fullscreen, MONITOR_DEFAULTTONEAREST);
            foreach (var window in BarsProvider!())
            {
                if (window == null) continue;
                IntPtr bar = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                if (bar == IntPtr.Zero) continue;
                if (fullscreenMonitor != IntPtr.Zero && MonitorFromWindow(bar, MONITOR_DEFAULTTONEAREST) != fullscreenMonitor) continue;
                bool barTopmost = (GetWindowLongPtr(bar, GWL_EXSTYLE).ToInt64() & 0x8L) != 0;
                if (!changed && !barTopmost) continue;
                if (!_loweredBars.Contains(bar)) _loweredBars.Add(bar);
                SetWindowPos(bar, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, ZOrderOnly);
                if (!gameTopmost) SetWindowPos(bar, fullscreen, 0, 0, 0, 0, ZOrderOnly);
            }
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

                // 19.9.0: track real user move/size sessions. While a
                // session is active the window belongs to the user (and
                // to the app's own drag logic) — the guard never touches
                // it, and LOCATIONCHANGE events from the drag are dropped
                // rather than queued (MOVESIZEEND queues the final rect).
                if (eventType == EVENT_SYSTEM_MOVESIZESTART)
                {
                    lock (_moveSizeLock) _moveSizeActive[hwnd] = DateTime.UtcNow;
                    lock (_pendingLock) _pendingWindows.Remove(hwnd);
                    return;
                }
                if (eventType == EVENT_SYSTEM_MOVESIZEEND)
                {
                    lock (_moveSizeLock) _moveSizeActive.Remove(hwnd);
                    lock (_pendingLock) _pendingWindows.Add(hwnd);
                    return;
                }
                if (eventType == EVENT_OBJECT_LOCATIONCHANGE && IsInMoveSizeSession(hwnd))
                    return;

                lock (_pendingLock) _pendingWindows.Add(hwnd);
            }
            catch { }
        }

        private static bool AnyMouseButtonDown() =>
            (GetAsyncKeyState(0x01) & 0x8000) != 0   // VK_LBUTTON
            || (GetAsyncKeyState(0x02) & 0x8000) != 0 // VK_RBUTTON
            || (GetAsyncKeyState(0x04) & 0x8000) != 0; // VK_MBUTTON

        private static void PruneStaleMoveSizeSessionsLocked()
        {
            if (_moveSizeActive.Count == 0) return;
            bool mouseDown = AnyMouseButtonDown();
            DateTime now = DateTime.UtcNow;
            List<IntPtr>? stale = null;
            foreach (var kv in _moveSizeActive)
            {
                // Prune destroyed/hidden windows (e.g. Chrome/VS Code tab tear-off or crash mid-drag)
                // or sessions with no mouse button held after 3s (or hard 30s timeout).
                if (!IsWindow(kv.Key) || !IsWindowVisible(kv.Key) ||
                    (!mouseDown && (now - kv.Value).TotalSeconds > 3.0) ||
                    (now - kv.Value).TotalSeconds > 30.0)
                {
                    stale ??= new List<IntPtr>();
                    stale.Add(kv.Key);
                }
            }
            if (stale != null)
            {
                foreach (var h in stale) _moveSizeActive.Remove(h);
            }
        }

        private static bool IsInMoveSizeSession(IntPtr hwnd)
        {
            lock (_moveSizeLock)
            {
                PruneStaleMoveSizeSessionsLocked();
                return _moveSizeActive.ContainsKey(hwnd);
            }
        }

        private static bool IsUserInteracting()
        {
            lock (_moveSizeLock)
            {
                PruneStaleMoveSizeSessionsLocked();
                if (_moveSizeActive.Count > 0) return true;
            }
            return AnyMouseButtonDown();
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
                if (IsUserInteracting())
                {
                    // Mid-drag/resize: keep the windows queued for the next drain.
                    lock (_pendingLock) foreach (var h in batch) _pendingWindows.Add(h);
                    return;
                }
                foreach (var hwnd in batch) Enforce(hwnd, allowResizeClamp: true);
            }
            catch { }
        }

        private static void PruneDeadTrackedWindows()
        {
            _loggedMaximizedOverlap.RemoveWhere(h => !IsWindow(h));
            _sessionBanned.RemoveWhere(h => !IsWindow(h));
            foreach (var h in new List<IntPtr>(_failedMoves.Keys)) if (!IsWindow(h)) _failedMoves.Remove(h);
            _maximizedReassertBanned.RemoveWhere(h => !IsWindow(h));
            foreach (var h in new List<IntPtr>(_clampTimes.Keys)) if (!IsWindow(h)) _clampTimes.Remove(h);
            foreach (var h in new List<IntPtr>(_lastClampUtc.Keys)) if (!IsWindow(h)) _lastClampUtc.Remove(h);
            foreach (var h in new List<IntPtr>(_cooldownIntrusions.Keys)) if (!IsWindow(h)) _cooldownIntrusions.Remove(h);
            foreach (var h in new List<IntPtr>(_maximizedReassertTimes.Keys)) if (!IsWindow(h)) _maximizedReassertTimes.Remove(h);
        }

        private static void SweepAllWindows()
        {
            try
            {
                PruneDeadTrackedWindows();
                if (IsUserInteracting()) return; // mid-drag/resize — next sweep retries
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
                // 19.9.0: Enforce itself refuses to run mid-interaction
                // (previously only some callers checked one mouse button).
                if (IsUserInteracting()) return;
                if (!IsWindow(hwnd) || !IsWindowVisible(hwnd)) return;
                if (IsHungAppWindow(hwnd)) return;
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == (uint)Environment.ProcessId) return; // our own shell windows
                if (WslAppHostService.IsHosted(hwnd)) return; // guarded via WslAppHostWindow
                if (Win32ShellService.IsWslgWindow(hwnd)) return; // WSLg Weston tracks workArea via ClientSysparam; direct SetWindowPos fights RAIL_WINDOW geometry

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

                // Use DWM extended frame bounds for visible-edge intrusion checks so Windows'
                // ~7px invisible resize borders on snapped windows do not trigger false clamps.
                RECT vis = r;
                if (DwmGetWindowAttributeRect(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT extRect, Marshal.SizeOf<RECT>()) == 0 &&
                    extRect.Width > 0 && extRect.Height > 0)
                {
                    vis = extRect;
                }
                int framePadTop = Math.Max(0, vis.Top - r.Top);
                int framePadBottom = Math.Max(0, r.Bottom - vis.Bottom);

                IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor == IntPtr.Zero) return;
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfo(monitor, ref mi)) return;
                // Secondary monitors also have Smart DE bars and docks, so clamp them too.

                int topReserved = TopReservedPx(mi);
                int bottomReserved = BottomReservedPx(mi);
                int usableTop = mi.rcMonitor.Top + topReserved;
                int usableBottom = mi.rcMonitor.Bottom - bottomReserved;
                int usableHeight = usableBottom - usableTop;
                if (usableHeight < 100) return;

                bool coversMonitor = vis.Left <= mi.rcMonitor.Left && vis.Top <= mi.rcMonitor.Top &&
                                     vis.Right >= mi.rcMonitor.Right && vis.Bottom >= mi.rcMonitor.Bottom;
                bool borderless = !hasCaption;

                // Only guard the reserved Top Bar and Dock strips vertically; leave horizontal
                // placement alone so snapped windows and windows straddling secondary monitors work freely.
                int topIntrusion = usableTop - vis.Top;
                int bottomIntrusion = vis.Bottom - usableBottom;
                bool beyondTop = topReserved > 0 && topIntrusion > DeadZonePx && vis.Bottom > mi.rcMonitor.Top;
                bool beyondBottom = bottomReserved > 0 && bottomIntrusion > DeadZonePx && vis.Top < mi.rcMonitor.Bottom;
                if (!beyondTop && !beyondBottom)
                {
                    _loggedMaximizedOverlap.Remove(hwnd);
                    _maximizedReassertTimes.Remove(hwnd);
                    _maximizedReassertBanned.Remove(hwnd);
                    _cooldownIntrusions.Remove(hwnd);
                    return;
                }

                // -------------------------------------------------------
                // 19.8.3 — MAXIMIZED WINDOWS ARE NEVER TOUCHED.
                //
                // The 19.8.2 guard restore→maximized (or SetWindowPos'd)
                // maximized windows that overlapped a strip. Both actions
                // de-maximize the window; the app promptly re-maximizes;
                // the guard clamped again — an endless, very visible
                // maximize→restore→maximize flicker loop with a glitchy
                // screen, exactly what Nia reported. The anti-fight
                // pin-down never got a chance because each cycle also
                // fired fresh move/size events.
                //
                // A maximized window's rectangle is owned by the window
                // manager + the app's own maximize logic, computed from
                // the system work area. If it overlaps, the WORK AREA is
                // wrong (AppBar registration lost/stale), not the window.
                // So: log once per window, ask the shell to re-assert the
                // Top Bar / Dock AppBar positions (ABM_SETPOS) so future
                // maximizes land correctly, and leave the window alone.
                // -------------------------------------------------------
                if (IsZoomed(hwnd))
                {
                    if (_loggedMaximizedOverlap.Add(hwnd))
                        LogClamp(hwnd, pid, "maximized window overlaps a reserved strip — left alone (19.8.3); AppBar positions re-asserted");
                    RequestAppBarReassertForWindow(hwnd, pid);
                    return;
                }

                // TRUE fullscreen (games, fullscreen video) keeps the whole
                // screen. 19.8.2: geometry alone no longer proves it — the
                // window must also be borderless, have no system menu, be
                // the foreground window, and the shell must report a
                // D3D-fullscreen / presentation session. Borderless-
                // windowed apps that merely cover the monitor fail one of
                // those checks and get clamped below.
                if (coversMonitor && borderless && (IsTrueFullscreen(hwnd) || Win32ShellService.IsGameOrFixedFullscreen(hwnd))) return;

                // 19.9.0 CLEARANCE LANDING: the target rect is clamped
                // into the usable rect INSET by ClearancePx on every
                // side (shrinking the window when it is larger than the
                // inset area). The window therefore comes to rest fully
                // clear of every reserved strip — the next check, from
                // any trigger, measures zero intrusion and does nothing.
                // (Pre-19.9.0 the window was placed exactly ON the
                // boundary, one rounding step away from "intruding".)
                int maxVisH = Math.Max(1, usableHeight - 2 * ClearancePx);
                int targetVisH = Math.Min(vis.Height, maxVisH);
                int targetVisY = Math.Clamp(vis.Top, usableTop + ClearancePx, usableBottom - ClearancePx - targetVisH);
                int newX = r.Left;
                int newW = r.Width;
                int newY = targetVisY - framePadTop;
                int newH = targetVisH + framePadTop + framePadBottom;

                // Floating window overlapping a reserved strip: move (and
                // shrink when taller than the free strip) it back inside —
                // rate-limited so the guard can never fight an app that
                // keeps moving itself back (cooldown + strike rule).
                if (newX != r.Left || newY != r.Top || newW != r.Width || newH != r.Height)
                {
                    if (_sessionBanned.Contains(hwnd)) return;
                    DateTime now = DateTime.UtcNow;
                    int failures = 0;
                    if (_failedMoves.TryGetValue(hwnd, out var prior) && prior.Pid == pid)
                    {
                        if (now < prior.RetryAt) return;
                        failures = prior.Count;
                    }

                    if (_lastClampUtc.TryGetValue(hwnd, out var last) && now - last < ClampCooldown)
                    {
                        // 19.9.0: an intrusion DURING the cooldown means
                        // the app moved itself back after our clamp (a
                        // successful clamp leaves it fully clear). Count
                        // these as fighting: 3 within 10 s → session ban,
                        // same strike rule as repeat clamps.
                        if (!_cooldownIntrusions.TryGetValue(hwnd, out var intrusions))
                        {
                            intrusions = new List<DateTime>();
                            _cooldownIntrusions[hwnd] = intrusions;
                        }
                        intrusions.RemoveAll(t => now - t > TimeSpan.FromSeconds(10));
                        intrusions.Add(now);
                        if (intrusions.Count >= 3)
                        {
                            _sessionBanned.Add(hwnd);
                            LogClamp(hwnd, pid, "re-intruded 3× within 10 s during post-clamp cooldown (app is fighting the clamp) — leaving this window alone for the rest of the session (strike rule)");
                        }
                        return;
                    }

                    if (!_clampTimes.TryGetValue(hwnd, out var times))
                    {
                        times = new List<DateTime>();
                        _clampTimes[hwnd] = times;
                    }
                    times.RemoveAll(t => now - t > TimeSpan.FromSeconds(10));
                    times.Add(now);
                    _lastClampUtc[hwnd] = now;
                    if (times.Count >= 3)
                    {
                        _sessionBanned.Add(hwnd);
                        LogClamp(hwnd, pid, "clamped 3× within 10 s — leaving this window alone for the rest of the session (strike rule)");
                        return;
                    }

                    bool placed = SetWindowPos(hwnd, IntPtr.Zero, newX, newY, newW, newH,
                        SWP_NOZORDER | SWP_NOACTIVATE | 0x4000 /* SWP_ASYNCWINDOWPOS */);
                    if (!placed)
                    {
                        int error = Marshal.GetLastWin32Error();
                        // A failed request isn't a successful move that the app reversed.
                        times.RemoveAt(times.Count - 1);
                        _lastClampUtc.Remove(hwnd);
                        bool retry = RetryPlacement(error, ++failures);
                        _failedMoves[hwnd] = (pid, failures, retry ? now.AddSeconds(5 * failures) : DateTime.MaxValue);
                        LogClamp(hwnd, pid, $"SetWindowPos failed (Windows error {error}, attempt {failures}). " +
                            (retry ? "Will retry on a later sweep." : "No further attempts for this window."));
                        return;
                    }
                    _failedMoves.Remove(hwnd);
                    LogClamp(hwnd, pid, "move/clamp into work area (19.9.0 clearance landing)");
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

        /// <summary>Asks the shell (via Win32ShellService) to re-assert the
        /// Top Bar / Dock AppBar positions — the correct response to a
        /// maximized window landing outside the work area. Two limiters:
        /// a global throttle (a burst of overlapping maximized windows
        /// needs one re-assert, not fifty) and, since 19.9.0, a
        /// per-window budget: at most 3 requests within 30 s for the
        /// same window, then session backoff. Pre-19.9.0 only the global
        /// throttle existed, so ONE maximized window that stayed
        /// overlapping (it is never moved, by the 19.8.3 rule) made the
        /// periodic sweep re-issue a re-assert every ~7 s for as long as
        /// it stayed open — and each re-assert churned the work area.
        /// The budget is cleared when the window is seen compliant.</summary>
        private static void RequestAppBarReassertForWindow(IntPtr hwnd, uint pid)
        {
            try
            {
                if (_maximizedReassertBanned.Contains(hwnd)) return;
                DateTime now = DateTime.UtcNow;
                if (!_maximizedReassertTimes.TryGetValue(hwnd, out var times))
                {
                    times = new List<DateTime>();
                    _maximizedReassertTimes[hwnd] = times;
                }
                times.RemoveAll(t => now - t > TimeSpan.FromSeconds(30));
                times.Add(now);
                if (times.Count > 3)
                {
                    _maximizedReassertBanned.Add(hwnd);
                    LogClamp(hwnd, pid, "maximized overlap requested 3 AppBar re-asserts within 30 s — backing off for this window for the rest of the session (strike rule)");
                    return;
                }
                if (now - _lastAppBarReassertUtc < AppBarReassertThrottle) return;
                _lastAppBarReassertUtc = now;
                Win32ShellService.RequestAppBarReassert();
            }
            catch { }
        }

        /// <summary>Reserved strip at the top of the primary monitor, in
        /// physical pixels: the Top Bar's CURRENT height — the shared value
        /// the bar publishes (since 19.8.3 always base height × 2, the bar
        /// is permanently two rows) — converted with the primary DPI
        /// scale. Falls back to the same two-row formula before the bar
        /// first publishes.</summary>
        private static int TopReservedPx(MONITORINFO mi)
        {
            try
            {
                double scale = GetPrimaryScale(mi);
                bool primary = (mi.dwFlags & 1) != 0;
                int dip = primary ? Win32ShellService.CurrentTopBarHeightDip : 48;
                if (primary && dip <= 0)
                {
                    double widthDip = mi.rcMonitor.Width / scale;
                    bool compact = ConfigService.Current.CompactTopBar || widthDip < 1440;
                    dip = (compact ? 34 : 40) * 2; // always two rows (19.8.3)
                }
                return (int)Math.Round(dip * scale);
            }
            catch { return 80; }
        }

        /// <summary>Reserved strip at the bottom: the Dock (82 DIP) unless
        /// it is hidden or in auto-hide mode — an auto-hide Dock is
        /// supposed to slide over windows.</summary>
        private static int BottomReservedPx(MONITORINFO mi)
        {
            try
            {
                if (ConfigService.Current.AutoHideDock) return 0;
                double scale = GetPrimaryScale(mi);
                bool primary = (mi.dwFlags & 1) != 0;
                return (int)Math.Round((primary ? 82 : 80) * scale);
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
                try { using var pr = Process.GetProcessById((int)pid); process = pr.ProcessName; } catch { }
                AppLog.Write($"WorkAreaGuard: {action} — '{title}' ({process}, pid {pid})");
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
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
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

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr hWndInsertAfter, int X, int Y,
            int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsHungAppWindow(IntPtr hwnd);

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

        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int DwmGetWindowAttributeRect(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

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
