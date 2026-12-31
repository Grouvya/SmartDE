using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Ensures Smart DE windows adapt automatically to their content, DPI scale, and
    /// active monitor work area so buttons/text never clip off-screen or require manual resizing.
    /// Also handles WM_GETMINMAXINFO on frameless WindowStyle.None windows so maximizing
    /// respects the monitor work area (never covering Smart DE's Top Bar or leaving a gap).
    /// </summary>
    public static class ContentAwareWindowHelper
    {
        private const int WM_GETMINMAXINFO = 0x0024;
        private const int WM_SETTINGCHANGE = 0x001A;
        private const int WM_DISPLAYCHANGE = 0x007E;
        private const int SPI_SETWORKAREA = 0x002F;
        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const uint MONITORINFOF_PRIMARY = 1;
        private const double EdgeMargin = 8;
        private const double FitMargin = 12;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref RECT rect, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("Shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        private static bool TryGetMonitor(IntPtr monitor, out MONITORINFO info)
        {
            info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            return monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info);
        }

        private static IntPtr PrimaryMonitor => MonitorFromPoint(new POINT(), MONITOR_DEFAULTTONEAREST);

        private static (double X, double Y) GetScale(IntPtr monitor, Window? window)
        {
            // Window.Left/Top are expressed in the scale of that window.
            if (window != null && PresentationSource.FromVisual(window)?.CompositionTarget is { } target)
                return (target.TransformToDevice.M11, target.TransformToDevice.M22);
            try
            {
                if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out uint dpiX, out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
                    return (dpiX / 96.0, dpiY / 96.0);
            }
            catch { }
            if (Application.Current is { } app && app.Dispatcher.CheckAccess() && app.MainWindow != null &&
                PresentationSource.FromVisual(app.MainWindow)?.CompositionTarget is { } main)
                return (main.TransformToDevice.M11, main.TransformToDevice.M22);
            return (1.0, 1.0);
        }

        private static Rect ToDip(RECT r, (double X, double Y) scale) =>
            r.Right - r.Left > 200 && r.Bottom - r.Top > 200
                ? new Rect(r.Left / scale.X, r.Top / scale.Y, (r.Right - r.Left) / scale.X, (r.Bottom - r.Top) / scale.Y)
                : SystemParameters.WorkArea;

        private static IntPtr FindMonitor(Window? window)
        {
            if (window == null) return PrimaryMonitor;
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero) return MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (window.Owner != null && window.WindowStartupLocation != WindowStartupLocation.Manual)
                return FindMonitor(window.Owner);
            if (window.WindowStartupLocation == WindowStartupLocation.Manual && double.IsFinite(window.Left) && double.IsFinite(window.Top))
                return FindMonitor(new Rect(window.Left, window.Top, Positive(window.Width, 1), Positive(window.Height, 1)));
            return PrimaryMonitor;
        }

        private static IntPtr FindMonitor(Rect dip)
        {
            try
            {
                double cx = dip.Left + Math.Max(1, dip.Width) / 2;
                double cy = dip.Top + Math.Max(1, dip.Height) / 2;
                foreach (var screen in System.Windows.Forms.Screen.AllScreens)
                {
                    var (sx, sy) = GetScale(MonitorFromPoint(new POINT
                    {
                        X = screen.Bounds.Left + screen.Bounds.Width / 2,
                        Y = screen.Bounds.Top + screen.Bounds.Height / 2
                    }, MONITOR_DEFAULTTONEAREST), null);
                    int px = (int)Math.Round(cx * sx);
                    int py = (int)Math.Round(cy * sy);
                    if (screen.Bounds.Contains(px, py))
                    {
                        var hit = new RECT { Left = px, Top = py, Right = px + 1, Bottom = py + 1 };
                        return MonitorFromRect(ref hit, MONITOR_DEFAULTTONEAREST);
                    }
                }
            }
            catch { }
            var (fallbackX, fallbackY) = GetScale(PrimaryMonitor, null);
            var r = new RECT
            {
                Left = (int)Math.Round(dip.Left * fallbackX), Top = (int)Math.Round(dip.Top * fallbackY),
                Right = (int)Math.Round(dip.Right * fallbackX), Bottom = (int)Math.Round(dip.Bottom * fallbackY)
            };
            return MonitorFromRect(ref r, MONITOR_DEFAULTTONEAREST);
        }

        public static Rect GetWorkAreaDip(Window? window = null)
        {
            try
            {
                IntPtr monitor = FindMonitor(window);
                if (TryGetMonitor(monitor, out var info)) return ToDip(info.rcWork, GetScale(monitor, window));
            }
            catch { }
            return SystemParameters.WorkArea;
        }

        /// <summary>Work area of the monitor containing a point given in DIPs.</summary>
        public static Rect GetWorkAreaDipAt(double x, double y)
        {
            try
            {
                if (double.IsFinite(x) && double.IsFinite(y))
                {
                    IntPtr monitor = FindMonitor(new Rect(x, y, 1, 1));
                    if (TryGetMonitor(monitor, out var info)) return ToDip(info.rcWork, GetScale(monitor, null));
                }
            }
            catch { }
            return GetWorkAreaDip();
        }

        private static bool IsOnPrimary(Window window) =>
            !TryGetMonitor(FindMonitor(window), out var info) || (info.dwFlags & MONITORINFOF_PRIMARY) != 0;

        private static bool IsPrimaryAt(double x, double y) =>
            !double.IsFinite(x) || !double.IsFinite(y) ||
            !TryGetMonitor(FindMonitor(new Rect(x, y, 1, 1)), out var info) || (info.dwFlags & MONITORINFOF_PRIMARY) != 0;

        /// <summary>Work area below the Top Bar, which only reserves space on the primary monitor.</summary>
        internal static Rect GetUsableArea(Window window) => BelowTopBar(GetWorkAreaDip(window), IsOnPrimary(window));

        internal static Rect GetUsableAreaAt(double x, double y) => BelowTopBar(GetWorkAreaDipAt(x, y), IsPrimaryAt(x, y));

        internal static Rect BelowTopBar(Rect wa, bool onPrimary)
        {
            if (!onPrimary)
            {
                const double secondaryBar = 48;
                if (secondaryBar < wa.Height / 3)
                    return new Rect(wa.Left, wa.Top + secondaryBar, wa.Width, wa.Height - secondaryBar);
                return wa;
            }
            int bar = Win32ShellService.CurrentTopBarHeightDip;
            if (bar > wa.Top && bar - wa.Top < wa.Height / 3)
                return new Rect(wa.Left, bar, wa.Width, wa.Bottom - bar);
            return wa;
        }

        /// <summary>Sizes a panel that drops down from the Top Bar and returns the area it may occupy.</summary>
        internal static Rect SizeBelowTopBar(Window window, double width, double height, double margin)
        {
            if (window.WindowState != WindowState.Normal) window.WindowState = WindowState.Normal;
            // The Top Bar lives on the primary monitor, wherever this window was last shown.
            var wa = BelowTopBar(GetWorkAreaDip(), true);
            if (AttachedWindows.TryGetValue(window, out var state)) Guard(() => ApplyLimits(window, state, wa));
            double fitW = Math.Min(window.MaxWidth, FitLength(wa.Width, margin / 2, 320));
            double fitH = Math.Min(window.MaxHeight, FitLength(wa.Height, margin / 2, 240));
            window.Width = Math.Max(window.MinWidth, Math.Min(Positive(width, 800), fitW));
            window.Height = Math.Max(window.MinHeight, Math.Min(Positive(height, 600), fitH));
            return wa;
        }

        private sealed class State
        {
            public double PreferredWidth, PreferredHeight;
            public bool AutoGrow;
            public Func<bool>? ManagesOwnBounds;
            public Action? OnDisplayChanged;
            public bool Applied, Hooked, Busy, RefitQueued;
            public double? AuthoredMinWidth, AuthoredMinHeight, AuthoredMaxWidth, AuthoredMaxHeight;
            public double AppliedMinWidth = double.NaN, AppliedMinHeight = double.NaN;
            public double AppliedMaxWidth = double.NaN, AppliedMaxHeight = double.NaN;
            public bool OwnBounds => ManagesOwnBounds?.Invoke() == true;
        }

        private static readonly ConditionalWeakTable<Window, State> AttachedWindows = new();

        /// <param name="managesOwnBounds">While true, the window places itself and is left alone.</param>
        public static void Attach(Window window, double preferredWidth = 0, double preferredHeight = 0, bool autoGrowToContent = false,
            Func<bool>? managesOwnBounds = null, Action? onDisplayChanged = null)
        {
            if (window == null) return;
            // Prevent duplicate hook registration if Attach is called more than once on the same window
            if (AttachedWindows.TryGetValue(window, out _)) return;
            var state = new State
            {
                PreferredWidth = preferredWidth, PreferredHeight = preferredHeight,
                AutoGrow = autoGrowToContent, ManagesOwnBounds = managesOwnBounds, OnDisplayChanged = onDisplayChanged
            };
            AttachedWindows.Add(window, state);

            // Sizing before the handle exists lets WPF center the final size.
            Guard(() => { if (!state.OwnBounds) ApplyInitialSize(window, state, GetUsableArea(window)); });
            // From here on the window's own size wins, including any change made before it is shown.
            state.PreferredWidth = state.PreferredHeight = 0;

            window.SourceInitialized += (_, _) => InstallHook(window, state);
            if (new WindowInteropHelper(window).Handle != IntPtr.Zero) InstallHook(window, state);

            window.Loaded += (_, _) => ApplyOnce(window, state);
            window.ContentRendered += (_, _) => Refit(window, state);
            window.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true && state.Applied) QueueRefit(window, state);
            };
            window.StateChanged += (_, _) =>
            {
                if (window.WindowState != WindowState.Normal || state.OwnBounds) return;
                window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    if (!state.Applied && window.IsLoaded) ApplyOnce(window, state);
                    else Refit(window, state);
                });
            };
            window.SizeChanged += (_, _) =>
            {
                if (state.Applied && !state.Busy && window.SizeToContent != SizeToContent.Manual && Mouse.LeftButton != MouseButtonState.Pressed)
                    QueueRefit(window, state);
            };
            window.DpiChanged += (_, _) =>
            {
                if (Mouse.LeftButton != MouseButtonState.Pressed) QueueRefit(window, state);
            };
            if (window.IsLoaded) ApplyOnce(window, state);
        }

        /// <summary>Does the one-time window creation and layout early, without showing the window,
        /// so its first open is quicker. Only for windows positioned manually before each show.</summary>
        internal static void Prewarm(Window window) => Guard(() =>
        {
            if (window.IsLoaded || window.IsVisible) return;
            new WindowInteropHelper(window).EnsureHandle();
            if (window.Content is FrameworkElement content && window.Width > 0 && window.Height > 0)
            {
                content.Measure(new Size(window.Width, window.Height));
                content.Arrange(new Rect(0, 0, window.Width, window.Height));
            }
        });

        private static void Guard(Action action)
        {
            try { action(); }
            catch (Exception ex) { AppLog.Write($"Window fitting failed: {ex.GetType().Name}: {ex.Message}"); }
        }

        private static void InstallHook(Window window, State state)
        {
            Guard(() =>
            {
                if (state.Hooked) return;
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero || HwndSource.FromHwnd(hwnd) is not { } src) return;
                state.Hooked = true;
                src.AddHook((IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (msg == WM_GETMINMAXINFO && window.WindowStyle == WindowStyle.None) FitMaximizedBounds(h, lParam);
                    else if (msg == WM_DISPLAYCHANGE || (msg == WM_SETTINGCHANGE && wParam.ToInt64() == SPI_SETWORKAREA))
                    {
                        QueueRefit(window, state);
                        if (state.OnDisplayChanged is { } notify)
                            window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => Guard(notify));
                    }
                    return IntPtr.Zero;
                });
            });
        }

        private static void QueueRefit(Window window, State state)
        {
            if (state.RefitQueued) return;
            state.RefitQueued = true;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                state.RefitQueued = false;
                Refit(window, state);
            });
        }

        private static void Refit(Window window, State state)
        {
            if (state.Busy || !window.IsVisible || window.WindowState != WindowState.Normal || state.OwnBounds) return;
            state.Busy = true;
            Guard(() =>
            {
                var wa = GetUsableArea(window);
                ApplyLimits(window, state, wa);
                KeepInsideWorkArea(window, wa);
            });
            state.Busy = false;
        }

        private static bool AutoWidth(Window w) => w.SizeToContent is SizeToContent.Width or SizeToContent.WidthAndHeight;
        private static bool AutoHeight(Window w) => w.SizeToContent is SizeToContent.Height or SizeToContent.WidthAndHeight;
        private static double Positive(double value, double fallback) => double.IsFinite(value) && value > 0 ? value : fallback;

        internal static double FitLength(double available, double margin, double floor) =>
            Math.Max(Math.Min(floor, available), available - margin * 2);

        private static void ApplyLimits(Window window, State state, Rect wa)
        {
            double fitW = FitLength(wa.Width, FitMargin, 320), fitH = FitLength(wa.Height, FitMargin, 240);

            // Remember what the window asked for so limits recover on a larger monitor.
            if (state.AuthoredMinWidth == null || !window.MinWidth.Equals(state.AppliedMinWidth)) state.AuthoredMinWidth = window.MinWidth;
            if (state.AuthoredMinHeight == null || !window.MinHeight.Equals(state.AppliedMinHeight)) state.AuthoredMinHeight = window.MinHeight;
            if (state.AuthoredMaxWidth == null || !window.MaxWidth.Equals(state.AppliedMaxWidth)) state.AuthoredMaxWidth = window.MaxWidth;
            if (state.AuthoredMaxHeight == null || !window.MaxHeight.Equals(state.AppliedMaxHeight)) state.AuthoredMaxHeight = window.MaxHeight;

            state.AppliedMinWidth = Math.Min(state.AuthoredMinWidth.Value, fitW);
            state.AppliedMinHeight = Math.Min(state.AuthoredMinHeight.Value, fitH);
            state.AppliedMaxWidth = AutoWidth(window) ? Math.Min(state.AuthoredMaxWidth.Value, fitW) : state.AuthoredMaxWidth.Value;
            state.AppliedMaxHeight = AutoHeight(window) ? Math.Min(state.AuthoredMaxHeight.Value, fitH) : state.AuthoredMaxHeight.Value;

            if (window.MinWidth != state.AppliedMinWidth) window.MinWidth = state.AppliedMinWidth;
            if (window.MinHeight != state.AppliedMinHeight) window.MinHeight = state.AppliedMinHeight;
            if (!window.MaxWidth.Equals(state.AppliedMaxWidth)) window.MaxWidth = state.AppliedMaxWidth;
            if (!window.MaxHeight.Equals(state.AppliedMaxHeight)) window.MaxHeight = state.AppliedMaxHeight;
        }

        private static void ApplyInitialSize(Window window, State state, Rect wa)
        {
            ApplyLimits(window, state, wa);
            double fitW = FitLength(wa.Width, FitMargin, 320), fitH = FitLength(wa.Height, FitMargin, 240);
            double targetW = state.PreferredWidth > 0 ? state.PreferredWidth : window.Width;
            double targetH = state.PreferredHeight > 0 ? state.PreferredHeight : window.Height;

            if (state.AutoGrow && window.Content is FrameworkElement fe)
            {
                fe.Measure(new Size(fitW, double.PositiveInfinity));
                targetW = Math.Max(Positive(targetW, 0), fe.DesiredSize.Width + 12);
                fe.Measure(new Size(Math.Min(targetW, fitW), double.PositiveInfinity));
                targetH = Math.Max(Positive(targetH, 0), fe.DesiredSize.Height + 12);
            }

            if (!AutoWidth(window) && Positive(targetW, 0) > 0)
            {
                double w = Math.Max(window.MinWidth, Math.Min(targetW, Math.Min(fitW, window.MaxWidth)));
                if (!w.Equals(window.Width)) window.Width = w;
            }
            if (!AutoHeight(window) && Positive(targetH, 0) > 0)
            {
                double h = Math.Max(window.MinHeight, Math.Min(targetH, Math.Min(fitH, window.MaxHeight)));
                if (!h.Equals(window.Height)) window.Height = h;
            }
        }

        private static void ApplyOnce(Window window, State state)
        {
            if (state.Applied || window.WindowState != WindowState.Normal) return;
            state.Applied = true;
            if (state.OwnBounds) return;
            state.Busy = true;
            Guard(() =>
            {
                var wa = GetUsableArea(window);
                double oldW = window.ActualWidth, oldH = window.ActualHeight;
                ApplyInitialSize(window, state, wa);
                window.UpdateLayout();
                if (window.WindowStartupLocation != WindowStartupLocation.Manual && oldW > 0 && oldH > 0 &&
                    double.IsFinite(window.Left) && double.IsFinite(window.Top))
                {
                    if (Math.Abs(oldW - window.ActualWidth) > 0.5) window.Left += (oldW - window.ActualWidth) / 2;
                    if (Math.Abs(oldH - window.ActualHeight) > 0.5) window.Top += (oldH - window.ActualHeight) / 2;
                }
                KeepInsideWorkArea(window, wa);
            });
            state.Busy = false;
        }

        private static void FitMaximizedBounds(IntPtr hwnd, IntPtr lParam)
        {
            try
            {
                if (!TryGetMonitor(MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST), out var mi)) return;
                var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                mmi.ptMaxPosition.X = mi.rcWork.Left - mi.rcMonitor.Left;
                mmi.ptMaxPosition.Y = mi.rcWork.Top - mi.rcMonitor.Top;
                mmi.ptMaxSize.X = mi.rcWork.Right - mi.rcWork.Left;
                mmi.ptMaxSize.Y = mi.rcWork.Bottom - mi.rcWork.Top;
                Marshal.StructureToPtr(mmi, lParam, true);
            }
            catch { }
        }

        /// <summary>Shrinks and moves <paramref name="bounds"/> so it lies inside <paramref name="area"/>.</summary>
        internal static Rect FitInside(Rect bounds, Rect area)
        {
            double w = Math.Min(bounds.Width, FitLength(area.Width, EdgeMargin, 320));
            double h = Math.Min(bounds.Height, FitLength(area.Height, EdgeMargin, 240));
            double mx = Math.Min(EdgeMargin, Math.Max(0, (area.Width - w) / 2));
            double my = Math.Min(EdgeMargin, Math.Max(0, (area.Height - h) / 2));
            double left = Math.Clamp(bounds.Left, area.Left + mx, Math.Max(area.Left + mx, area.Right - w - mx));
            double top = Math.Clamp(bounds.Top, area.Top + my, Math.Max(area.Top + my, area.Bottom - h - my));
            return new Rect(left, top, w, h);
        }

        private static double Length(double requested, double actual, bool auto, double min, double max, double fallback)
        {
            double value = auto ? Positive(actual, Positive(requested, fallback)) : Positive(requested, Positive(actual, fallback));
            return Math.Max(min, Math.Min(value, max));
        }

        public static void KeepInsideWorkArea(Window window, Rect? knownWa = null)
        {
            try
            {
                if (window == null || window.WindowState != WindowState.Normal) return;
                if (AttachedWindows.TryGetValue(window, out var state) && state.OwnBounds) return;
                bool hasLeft = double.IsFinite(window.Left), hasTop = double.IsFinite(window.Top);
                if (!window.IsVisible && !(hasLeft && hasTop)) return;

                double w = Length(window.Width, window.ActualWidth, AutoWidth(window), window.MinWidth, window.MaxWidth, 400);
                double h = Length(window.Height, window.ActualHeight, AutoHeight(window), window.MinHeight, window.MaxHeight, 300);
                Rect wa;
                if (knownWa is { IsEmpty: false } known) wa = known;
                else if (!window.IsVisible)
                {
                    // A hidden window may have just been given a position on another monitor.
                    IntPtr monitor = FindMonitor(new Rect(window.Left, window.Top, w, h));
                    wa = TryGetMonitor(monitor, out var info)
                        ? BelowTopBar(ToDip(info.rcWork, GetScale(monitor, window)), (info.dwFlags & MONITORINFOF_PRIMARY) != 0)
                        : GetUsableArea(window);
                }
                else wa = GetUsableArea(window);

                var fit = FitInside(new Rect(hasLeft ? window.Left : wa.Left, hasTop ? window.Top : wa.Top, w, h), wa);
                if (!AutoWidth(window) && fit.Width < w) window.Width = fit.Width;
                if (!AutoHeight(window) && fit.Height < h) window.Height = fit.Height;
                if (hasLeft && Math.Abs(fit.Left - window.Left) > 0.01) window.Left = fit.Left;
                if (hasTop && Math.Abs(fit.Top - window.Top) > 0.01) window.Top = fit.Top;
            }
            catch { }
        }
    }
}
