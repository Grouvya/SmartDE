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

        [StructLayout(LayoutKind.Sequential)]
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

        private static readonly System.Collections.Generic.Dictionary<IntPtr, (FrameworkElement Slot, EventHandler Handler)> _activeHandlers = new();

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

                void UpdateRect()
                {
                    try
                    {
                        if (!targetSlot.IsVisible) return;
                        var pt = targetSlot.TranslatePoint(new Point(0, 0), destWindow);
                        var src = PresentationSource.FromVisual(destWindow);
                        double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                        double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

                        var nextRect = new RECT
                        {
                            Left = (int)(pt.X * sx),
                            Top = (int)(pt.Y * sy),
                            Right = (int)((pt.X + targetSlot.ActualWidth) * sx),
                            Bottom = (int)((pt.Y + targetSlot.ActualHeight) * sy)
                        };
                        if (hasLastRect &&
                            nextRect.Left == lastRect.Left &&
                            nextRect.Top == lastRect.Top &&
                            nextRect.Right == lastRect.Right &&
                            nextRect.Bottom == lastRect.Bottom)
                            return;

                        lastRect = nextRect;
                        hasLastRect = true;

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

                EventHandler handler = (_, _) => UpdateRect();
                targetSlot.LayoutUpdated += handler;
                _activeHandlers[thumbId] = (targetSlot, handler);
                destWindow.Closed += (_, _) => DetachThumbnail(thumbId);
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
                try { entry.Slot.LayoutUpdated -= entry.Handler; } catch { }
                _activeHandlers.Remove(thumbId);
            }
            try { DwmUnregisterThumbnail(thumbId); } catch { }
        }
    }
}
