using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GrouvyaDesktop.Services
{
    public static class DwmThumbnailHelper
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct DWM_THUMBNAIL_PROPERTIES
        {
            public uint dwFlags;
            public RECT rcDestination;
            public RECT rcSource;
            public byte opacity;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fVisible;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fSourceClientAreaOnly;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmRegisterThumbnail(IntPtr hwndDestination, IntPtr hwndSource, out IntPtr phThumbnailId);

        [DllImport("dwmapi.dll")]
        private static extern int DwmUnregisterThumbnail(IntPtr hThumbnailId);

        [DllImport("dwmapi.dll")]
        private static extern int DwmUpdateThumbnailProperties(IntPtr hThumbnailId, ref DWM_THUMBNAIL_PROPERTIES ptnProperties);

        private const uint DWM_TNP_RECTDESTINATION = 0x00000001;
        private const uint DWM_TNP_VISIBLE = 0x00000008;
        private const uint DWM_TNP_OPACITY = 0x00000004;
        private const uint DWM_TNP_SOURCECLIENTAREAONLY = 0x00000010;

        private static readonly System.Collections.Generic.Dictionary<IntPtr, (FrameworkElement Slot, EventHandler LayoutHandler, Window DestWindow, EventHandler ClosedHandler, Action UpdateAction)> _activeHandlers = new();

        public static void UpdateThumbnailBounds(Window destWindow, IntPtr thumbId, FrameworkElement targetSlot)
        {
            if (thumbId == IntPtr.Zero) return;
            if (_activeHandlers.TryGetValue(thumbId, out var entry))
                entry.UpdateAction();
        }

        private static System.Windows.Controls.ScrollViewer? FindAncestorScrollViewer(DependencyObject? current)
        {
            while (current != null)
            {
                if (current is System.Windows.Controls.ScrollViewer sv) return sv;
                current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                    ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                    : System.Windows.LogicalTreeHelper.GetParent(current);
            }
            return null;
        }

        public static IntPtr AttachThumbnail(Window destWindow, IntPtr srcHwnd, FrameworkElement targetSlot)
        {
            try
            {
                IntPtr destHwnd = new WindowInteropHelper(destWindow).Handle;
                if (destHwnd == IntPtr.Zero || srcHwnd == IntPtr.Zero) return IntPtr.Zero;

                if (DwmRegisterThumbnail(destHwnd, srcHwnd, out IntPtr thumbId) != 0 || thumbId == IntPtr.Zero)
                    return IntPtr.Zero;

                RECT lastRect = default;
                bool hasLastRect = false;
                bool lastVisible = false;

                void HideThumb()
                {
                    if (!lastVisible) return;
                    lastVisible = false;
                    var hideProps = new DWM_THUMBNAIL_PROPERTIES
                    {
                        dwFlags = DWM_TNP_VISIBLE,
                        fVisible = false
                    };
                    DwmUpdateThumbnailProperties(thumbId, ref hideProps);
                }

                void UpdateRect()
                {
                    try
                    {
                        if (!targetSlot.IsVisible || targetSlot.ActualWidth <= 0 || targetSlot.ActualHeight <= 0 ||
                            !destWindow.IsVisible)
                        {
                            HideThumb();
                            return;
                        }
                        var pt = targetSlot.TranslatePoint(new Point(0, 0), destWindow);
                        var slotRect = new Rect(pt.X, pt.Y, targetSlot.ActualWidth, targetSlot.ActualHeight);

                        // Clip/hide thumbnails scrolled outside an ancestor ScrollViewer viewport.
                        var sv = FindAncestorScrollViewer(targetSlot);
                        if (sv != null && sv.IsVisible && sv.ActualWidth > 0 && sv.ActualHeight > 0)
                        {
                            var svPt = sv.TranslatePoint(new Point(0, 0), destWindow);
                            var svRect = new Rect(svPt.X, svPt.Y, sv.ViewportWidth > 0 ? sv.ViewportWidth : sv.ActualWidth,
                                sv.ViewportHeight > 0 ? sv.ViewportHeight : sv.ActualHeight);
                            var visible = Rect.Intersect(slotRect, svRect);
                            if (visible.IsEmpty || visible.Width < 12 || visible.Height < 12 ||
                                visible.Width < slotRect.Width * 0.45 || visible.Height < slotRect.Height * 0.45)
                            {
                                HideThumb();
                                return;
                            }
                            slotRect = visible;
                        }

                        var src = PresentationSource.FromVisual(destWindow);
                        double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                        double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

                        var nextRect = new RECT
                        {
                            Left = (int)(slotRect.Left * sx),
                            Top = (int)(slotRect.Top * sy),
                            Right = (int)(slotRect.Right * sx),
                            Bottom = (int)(slotRect.Bottom * sy)
                        };
                        if (hasLastRect && lastVisible &&
                            nextRect.Left == lastRect.Left &&
                            nextRect.Top == lastRect.Top &&
                            nextRect.Right == lastRect.Right &&
                            nextRect.Bottom == lastRect.Bottom)
                            return;

                        lastRect = nextRect;
                        hasLastRect = true;
                        lastVisible = true;

                        var props = new DWM_THUMBNAIL_PROPERTIES
                        {
                            dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY | DWM_TNP_SOURCECLIENTAREAONLY,
                            rcDestination = nextRect,
                            opacity = 255,
                            fVisible = true,
                            fSourceClientAreaOnly = true
                        };
                        DwmUpdateThumbnailProperties(thumbId, ref props);
                    }
                    catch { }
                }

                EventHandler layoutHandler = (_, _) => UpdateRect();
                EventHandler closedHandler = (_, _) => DetachThumbnail(thumbId);
                if (_activeHandlers.ContainsKey(thumbId)) DetachThumbnail(thumbId);
                targetSlot.LayoutUpdated += layoutHandler;
                destWindow.Closed += closedHandler;
                _activeHandlers[thumbId] = (targetSlot, layoutHandler, destWindow, closedHandler, UpdateRect);
                UpdateRect();
                return thumbId;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        public static void DetachThumbnail(IntPtr thumbId)
        {
            if (thumbId == IntPtr.Zero) return;
            if (_activeHandlers.TryGetValue(thumbId, out var entry))
            {
                _activeHandlers.Remove(thumbId);
                try { entry.Slot.LayoutUpdated -= entry.LayoutHandler; } catch { }
                try { entry.DestWindow.Closed -= entry.ClosedHandler; } catch { }
            }
            try { DwmUnregisterThumbnail(thumbId); } catch { }
        }
    }
}
