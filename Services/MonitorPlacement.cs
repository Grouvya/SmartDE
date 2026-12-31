using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Rectangle = System.Drawing.Rectangle;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Places shell surfaces in physical pixels. Converting through WPF's Left/Top uses the scale of the
    /// monitor the window is leaving, which misplaces it on monitors with a different scale.
    /// </summary>
    internal static class MonitorPlacement
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

        private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;

        public static double GetScale(Rectangle bounds)
        {
            try
            {
                var r = new RECT { Left = bounds.Left, Top = bounds.Top, Right = bounds.Right, Bottom = bounds.Bottom };
                IntPtr monitor = MonitorFromRect(ref r, 2);
                if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0) return dpi / 96.0;
            }
            catch { }
            return 1.0;
        }

        public static Rectangle VirtualScreen => new(GetSystemMetrics(76), GetSystemMetrics(77),
            Math.Max(1, GetSystemMetrics(78)), Math.Max(1, GetSystemMetrics(79)));

        public static Rectangle EdgeStrip(Rectangle monitor, double heightDip, double scale, bool bottom)
        {
            int height = Math.Clamp((int)Math.Round(heightDip * scale), 1, Math.Max(1, monitor.Height));
            return new Rectangle(monitor.Left, bottom ? monitor.Bottom - height : monitor.Top, monitor.Width, height);
        }

        public static Rectangle? GetBounds(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            return hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var r) ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) : null;
        }

        public static void Place(Window window, Rectangle bounds)
        {
            IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
            int w = Math.Max(1, bounds.Width), h = Math.Max(1, bounds.Height);
            // Crossing onto a monitor with another scale makes WPF resize the window, so apply it again.
            for (int i = 0; i < 2 && GetBounds(window) != new Rectangle(bounds.Left, bounds.Top, w, h); i++)
                SetWindowPos(hwnd, IntPtr.Zero, bounds.Left, bounds.Top, w, h, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }

        /// <summary>Keeps a window on the given bounds across creation, first show and scale changes.</summary>
        public static Action Pin(Window window, Func<Rectangle> bounds)
        {
            bool closed = false, queued = false, applying = false;
            void Apply()
            {
                if (closed || applying) return;
                applying = true;
                try { Place(window, bounds()); }
                catch (Exception ex) { AppLog.Write($"Monitor placement failed: {ex.Message}"); }
                finally { applying = false; }
            }
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.SourceInitialized += (_, _) => Apply();
            window.Loaded += (_, _) => Apply();
            window.IsVisibleChanged += (_, e) => { if (e.NewValue is true) Apply(); };
            window.SizeChanged += (_, _) => Apply();
            window.DpiChanged += (_, _) =>
            {
                if (queued) return;
                queued = true;
                window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { queued = false; Apply(); });
            };
            window.Closed += (_, _) => closed = true;
            return Apply;
        }
    }
}
