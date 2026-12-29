using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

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
        private const uint MONITOR_DEFAULTTONEAREST = 2;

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

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("Shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        public static Rect GetWorkAreaDip(Window? window = null)
        {
            try
            {
                System.Windows.Forms.Screen? scr = null;
                IntPtr hwnd = IntPtr.Zero;
                if (window != null)
                {
                    hwnd = new WindowInteropHelper(window).Handle;
                    if (hwnd != IntPtr.Zero)
                        scr = System.Windows.Forms.Screen.FromHandle(hwnd);
                }
                scr ??= System.Windows.Forms.Screen.PrimaryScreen;
                if (scr != null)
                {
                    double sx = 1.0, sy = 1.0;
                    bool gotScale = false;

                    // 1. Prefer PresentationSource of target window (only valid once shown)
                    if (window != null)
                    {
                        var src = PresentationSource.FromVisual(window);
                        if (src?.CompositionTarget != null)
                        {
                            sx = src.CompositionTarget.TransformToDevice.M11;
                            sy = src.CompositionTarget.TransformToDevice.M22;
                            gotScale = true;
                        }
                    }

                    // 2. Query per-monitor DPI via Shcore before first Show()
                    if (!gotScale)
                    {
                        IntPtr mon = hwnd != IntPtr.Zero
                            ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST)
                            : MonitorFromPoint(new POINT { X = scr.Bounds.Left + 1, Y = scr.Bounds.Top + 1 }, MONITOR_DEFAULTTONEAREST);
                        if (mon != IntPtr.Zero && GetDpiForMonitor(mon, 0, out uint dpiX, out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
                        {
                            sx = dpiX / 96.0;
                            sy = dpiY / 96.0;
                            gotScale = true;
                        }
                    }

                    // 3. Fallback to MainWindow PresentationSource
                    if (!gotScale && Application.Current?.MainWindow != null)
                    {
                        var src = PresentationSource.FromVisual(Application.Current.MainWindow);
                        if (src?.CompositionTarget != null)
                        {
                            sx = src.CompositionTarget.TransformToDevice.M11;
                            sy = src.CompositionTarget.TransformToDevice.M22;
                        }
                    }

                    var wa = scr.WorkingArea;
                    if (wa.Width > 200 && wa.Height > 200)
                        return new Rect(wa.Left / sx, wa.Top / sy, wa.Width / sx, wa.Height / sy);
                }
            }
            catch { }
            return SystemParameters.WorkArea;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, object> AttachedWindows = new();

        public static void Attach(Window window, double preferredWidth = 0, double preferredHeight = 0, bool autoGrowToContent = false)
        {
            if (window == null) return;
            // Prevent duplicate hook registration if Attach is called more than once on the same window
            if (AttachedWindows.TryGetValue(window, out _)) return;
            AttachedWindows.Add(window, new object());

            void InstallMaximizeHook()
            {
                try
                {
                    if (window.WindowStyle != WindowStyle.None) return;
                    IntPtr hwnd = new WindowInteropHelper(window).Handle;
                    if (hwnd == IntPtr.Zero) return;
                    var src = HwndSource.FromHwnd(hwnd);
                    src?.AddHook(FramelessMaximizeHook);
                }
                catch { }
            }

            void Apply()
            {
                try
                {
                    if (window.WindowState == WindowState.Maximized) return;
                    var wa = GetWorkAreaDip(window);
                    double fitW = Math.Max(320, wa.Width - 24);
                    double fitH = Math.Max(240, wa.Height - 24);

                    if (window.MinWidth > fitW) window.MinWidth = fitW;
                    if (window.MinHeight > fitH) window.MinHeight = fitH;

                    if (window.SizeToContent == SizeToContent.Manual)
                    {
                        double targetW = preferredWidth > 0 ? preferredWidth : window.Width;
                        double targetH = preferredHeight > 0 ? preferredHeight : window.Height;

                        if (autoGrowToContent && window.Content is FrameworkElement fe)
                        {
                            fe.Measure(new Size(fitW, fitH));
                            if (!double.IsNaN(fe.DesiredSize.Width) && !double.IsInfinity(fe.DesiredSize.Width))
                                targetW = Math.Max(targetW, fe.DesiredSize.Width + 12);
                            if (!double.IsNaN(fe.DesiredSize.Height) && !double.IsInfinity(fe.DesiredSize.Height))
                                targetH = Math.Max(targetH, fe.DesiredSize.Height + 12);
                        }

                        if (!double.IsNaN(targetW) && targetW > 0)
                            window.Width = Math.Clamp(targetW, window.MinWidth, fitW);
                        if (!double.IsNaN(targetH) && targetH > 0)
                            window.Height = Math.Clamp(targetH, window.MinHeight, fitH);
                    }

                    KeepInsideWorkArea(window, wa);
                }
                catch { }
            }

            window.SourceInitialized += (_, _) => InstallMaximizeHook();
            if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
                InstallMaximizeHook();

            window.Loaded += (_, _) => Apply();
            window.ContentRendered += (_, _) => KeepInsideWorkArea(window);
        }

        private static IntPtr FramelessMaximizeHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_GETMINMAXINFO)
            {
                try
                {
                    IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                    if (monitor != IntPtr.Zero)
                    {
                        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                        if (GetMonitorInfo(monitor, ref mi))
                        {
                            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                            mmi.ptMaxPosition.X = mi.rcWork.Left - mi.rcMonitor.Left;
                            mmi.ptMaxPosition.Y = mi.rcWork.Top - mi.rcMonitor.Top;
                            mmi.ptMaxSize.X = mi.rcWork.Right - mi.rcWork.Left;
                            mmi.ptMaxSize.Y = mi.rcWork.Bottom - mi.rcWork.Top;
                            Marshal.StructureToPtr(mmi, lParam, true);
                        }
                    }
                }
                catch { }
            }
            return IntPtr.Zero;
        }

        public static void KeepInsideWorkArea(Window window, Rect? knownWa = null)
        {
            try
            {
                if (window == null || !window.IsVisible || window.WindowState == WindowState.Maximized) return;
                var wa = knownWa ?? GetWorkAreaDip(window);
                double fitW = Math.Max(320, wa.Width - 16);
                double fitH = Math.Max(240, wa.Height - 16);

                double w = window.ActualWidth > 0 ? window.ActualWidth : (double.IsNaN(window.Width) ? 400 : window.Width);
                double h = window.ActualHeight > 0 ? window.ActualHeight : (double.IsNaN(window.Height) ? 300 : window.Height);

                if (window.SizeToContent == SizeToContent.Manual)
                {
                    if (w > fitW) { window.Width = fitW; w = fitW; }
                    if (h > fitH) { window.Height = fitH; h = fitH; }
                }

                if (!double.IsNaN(window.Left))
                {
                    double minL = wa.Left + 8;
                    double maxL = Math.Max(minL, wa.Right - w - 8);
                    window.Left = Math.Clamp(window.Left, minL, maxL);
                }
                if (!double.IsNaN(window.Top))
                {
                    double minT = wa.Top + 8;
                    double maxT = Math.Max(minT, wa.Bottom - h - 8);
                    window.Top = Math.Clamp(window.Top, minT, maxT);
                }
            }
            catch { }
        }
    }
}
