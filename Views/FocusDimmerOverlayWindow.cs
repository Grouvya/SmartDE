using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace GrouvyaDesktop.Views
{
    public class FocusDimmerOverlayWindow : Window
    {
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private EventHandler? _displayChangedHandler;

        public FocusDimmerOverlayWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = new SolidColorBrush(Color.FromArgb(115, 4, 8, 18));
            Topmost = false;
            ShowInTaskbar = false;
            ShowActivated = false;
            IsHitTestVisible = false;
            ResizeMode = ResizeMode.NoResize;

            UpdateBounds();

            SourceInitialized += (_, _) =>
            {
                Services.Win32ShellService.PinToAllWorkspaces(this);
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    int style = GetWindowLong(hwnd, GWL_EXSTYLE);
                    SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
                }
                UpdateBounds();
            };
            _displayChangedHandler = (_, _) => Dispatcher.BeginInvoke(UpdateBounds);
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += _displayChangedHandler;
            Closed += (_, _) =>
            {
                if (_displayChangedHandler != null)
                {
                    Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= _displayChangedHandler;
                    _displayChangedHandler = null;
                }
            };
        }

        private void UpdateBounds()
        {
            var bounds = System.Windows.Forms.SystemInformation.VirtualScreen;
            var src = PresentationSource.FromVisual(this)
                ?? (Application.Current?.MainWindow != null ? PresentationSource.FromVisual(Application.Current.MainWindow) : null);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            Left = bounds.Left / sx;
            Top = bounds.Top / sy;
            Width = Math.Max(1, bounds.Width / sx);
            Height = Math.Max(1, bounds.Height / sy);
        }

        public void SetDimLevel(int percent)
        {
            byte alpha = (byte)(Math.Clamp(percent, 15, 85) * 255 / 100);
            Background = new SolidColorBrush(Color.FromArgb(alpha, 4, 8, 18));
        }
    }
}
