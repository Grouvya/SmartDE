using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GrouvyaDesktop.Services
{
    /// <summary>Pixel-exact placement for overlays that span every monitor.</summary>
    internal static class ScreenCaptureHelper
    {
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

        [DllImport("user32.dll")]
        private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        /// <summary>Covers the given physical-pixel rectangle, whatever the DPI of each monitor.</summary>
        public static void CoverPixels(Window window, Rectangle r)
        {
            IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
            // Moving across monitors with different DPI can rescale the window on the first call.
            for (int i = 0; i < 2; i++)
                SetWindowPos(hwnd, new IntPtr(-1), r.Left, r.Top, r.Width, r.Height, 0x0010 /* NOACTIVATE */);
        }

        public static (double X, double Y) Scale(System.Windows.Media.Visual v)
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(v);
            return (dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1, dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1);
        }

        /// <summary>Maps a selection in overlay DIPs to physical pixels inside <paramref name="bounds"/>.</summary>
        public static Rectangle ToPixels(Rect dip, Rectangle bounds, double sx, double sy)
        {
            int l = bounds.Left + (int)Math.Round(dip.Left * sx);
            int t = bounds.Top + (int)Math.Round(dip.Top * sy);
            int r = bounds.Left + (int)Math.Round(dip.Right * sx);
            int b = bounds.Top + (int)Math.Round(dip.Bottom * sy);
            return Rectangle.Intersect(Rectangle.FromLTRB(l, t, r, b), bounds);
        }

        public static Rect ToDip(Rectangle px, Rectangle bounds, double sx, double sy) =>
            new((px.Left - bounds.Left) / sx, (px.Top - bounds.Top) / sy, px.Width / sx, px.Height / sy);

        /// <summary>Builds a capture rectangle from two screen points, clamped to the desktop.</summary>
        public static Rectangle FromScreenPoints(System.Windows.Point a, System.Windows.Point b, Rectangle bounds)
        {
            int l = (int)Math.Round(Math.Min(a.X, b.X));
            int t = (int)Math.Round(Math.Min(a.Y, b.Y));
            int r = (int)Math.Round(Math.Max(a.X, b.X));
            int btm = (int)Math.Round(Math.Max(a.Y, b.Y));
            return Rectangle.Intersect(Rectangle.FromLTRB(l, t, r, btm), bounds);
        }

        /// <summary>Keeps a window out of screenshots and recordings.</summary>
        public static void ExcludeFromCapture(Window window)
        {
            try { SetWindowDisplayAffinity(new WindowInteropHelper(window).EnsureHandle(), 0x11); } catch { }
        }

        public static bool IsExcludedFromCapture(Window window)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                return hwnd != IntPtr.Zero && GetWindowDisplayAffinity(hwnd, out uint affinity) && affinity == 0x11;
            }
            catch { return false; }
        }

        /// <summary>Night light, the focus shade and the volume popup should not tint or cover a capture.</summary>
        public static void ExcludeShellTintsFromCapture()
        {
            try
            {
                var app = System.Windows.Application.Current;
                if (app == null) return;
                foreach (Window window in app.Windows)
                {
                    string name = window.GetType().Name;
                    if (name is "NightLightOverlayWindow" or "FocusDimmerOverlayWindow" or "VolumeOsdWindow")
                        ExcludeFromCapture(window);
                }
            }
            catch { }
        }

        /// <summary>Waits until a just-hidden overlay is gone from the composed screen.</summary>
        public static async System.Threading.Tasks.Task WaitForOverlayHiddenAsync()
        {
            await System.Threading.Tasks.Task.Delay(150);
            Flush();
        }

        public static void Flush()
        {
            try { DwmFlush(); } catch { }
        }

        /// <summary>Top-left for a toolbar near a selection, kept inside the monitor area.</summary>
        public static System.Windows.Point PlaceToolbar(Rect sel, System.Windows.Size bar, Rect area)
        {
            double x = Math.Clamp(sel.Left, area.Left + 12, Math.Max(area.Left + 12, area.Right - bar.Width - 12));
            double y = sel.Bottom + 8;
            if (y + bar.Height > area.Bottom - 8)
            {
                y = sel.Top - bar.Height - 8;
                if (y < area.Top + 8) y = Math.Max(area.Top + 8, Math.Min(sel.Bottom, area.Bottom) - bar.Height - 12);
            }
            return new System.Windows.Point(x, y);
        }
    }
}
