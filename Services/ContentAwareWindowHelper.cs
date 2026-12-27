using System;
using System.Windows;
using System.Windows.Interop;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Ensures Smart DE windows adapt automatically to their content, DPI scale, and
    /// active monitor work area so buttons/text never clip off-screen or require manual resizing.
    /// </summary>
    public static class ContentAwareWindowHelper
    {
        public static Rect GetWorkAreaDip(Window? window = null)
        {
            try
            {
                System.Windows.Forms.Screen? scr = null;
                if (window != null)
                {
                    IntPtr hwnd = new WindowInteropHelper(window).Handle;
                    if (hwnd != IntPtr.Zero)
                        scr = System.Windows.Forms.Screen.FromHandle(hwnd);
                }
                scr ??= System.Windows.Forms.Screen.PrimaryScreen;
                if (scr != null)
                {
                    double sx = 1.0, sy = 1.0;
                    var vis = (System.Windows.Media.Visual?)window ?? Application.Current?.MainWindow;
                    if (vis != null)
                    {
                        var src = PresentationSource.FromVisual(vis);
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

        public static void Attach(Window window, double preferredWidth = 0, double preferredHeight = 0, bool autoGrowToContent = false)
        {
            if (window == null) return;

            void Apply()
            {
                try
                {
                    var wa = GetWorkAreaDip(window);
                    double maxW = Math.Max(320, wa.Width - 24);
                    double maxH = Math.Max(240, wa.Height - 24);
                    window.MaxWidth = maxW;
                    window.MaxHeight = maxH;

                    if (window.MinWidth > maxW) window.MinWidth = maxW;
                    if (window.MinHeight > maxH) window.MinHeight = maxH;

                    if (window.SizeToContent == SizeToContent.Manual)
                    {
                        double targetW = preferredWidth > 0 ? preferredWidth : window.Width;
                        double targetH = preferredHeight > 0 ? preferredHeight : window.Height;

                        if (autoGrowToContent && window.Content is FrameworkElement fe)
                        {
                            fe.Measure(new Size(maxW, maxH));
                            if (!double.IsNaN(fe.DesiredSize.Width) && !double.IsInfinity(fe.DesiredSize.Width))
                                targetW = Math.Max(targetW, fe.DesiredSize.Width + 12);
                            if (!double.IsNaN(fe.DesiredSize.Height) && !double.IsInfinity(fe.DesiredSize.Height))
                                targetH = Math.Max(targetH, fe.DesiredSize.Height + 12);
                        }

                        if (!double.IsNaN(targetW) && targetW > 0)
                            window.Width = Math.Clamp(targetW, window.MinWidth, maxW);
                        if (!double.IsNaN(targetH) && targetH > 0)
                            window.Height = Math.Clamp(targetH, window.MinHeight, maxH);
                    }

                    KeepInsideWorkArea(window, wa);
                }
                catch { }
            }

            window.Loaded += (_, _) => Apply();
            window.ContentRendered += (_, _) => KeepInsideWorkArea(window);
        }

        public static void KeepInsideWorkArea(Window window, Rect? knownWa = null)
        {
            try
            {
                if (window == null || !window.IsVisible || window.WindowState == WindowState.Maximized) return;
                var wa = knownWa ?? GetWorkAreaDip(window);
                double maxW = Math.Max(320, wa.Width - 16);
                double maxH = Math.Max(240, wa.Height - 16);
                window.MaxWidth = maxW;
                window.MaxHeight = maxH;

                double w = window.ActualWidth > 0 ? window.ActualWidth : (double.IsNaN(window.Width) ? 400 : window.Width);
                double h = window.ActualHeight > 0 ? window.ActualHeight : (double.IsNaN(window.Height) ? 300 : window.Height);

                if (window.SizeToContent == SizeToContent.Manual)
                {
                    if (w > maxW) { window.Width = maxW; w = maxW; }
                    if (h > maxH) { window.Height = maxH; h = maxH; }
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
