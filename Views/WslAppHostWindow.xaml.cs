using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class WslAppHostWindow : Window
    {
        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private const int GWL_STYLE = -16;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_THICKFRAME = 0x00040000;
        private const int WS_BORDER = 0x00800000;
        private const int SW_HIDE = 0;
        private const int SW_RESTORE = 9;
        private const int SW_MINIMIZE = 6;
        private const uint WM_CLOSE = 0x0010;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_SHOWWINDOW = 0x0040;

        public IntPtr TargetHwnd { get; }
        private readonly int _originalStyle;
        private readonly DispatcherTimer _syncTimer;
        private IntPtr _hostHwnd;
        private bool _detached;
        private bool _closingFromTarget;
        private bool _cropLinuxTitlebar = true;

        public WslAppHostWindow(IntPtr targetHwnd)
        {
            TargetHwnd = targetHwnd;
            _originalStyle = GetWindowLong(targetHwnd, GWL_STYLE);

            InitializeComponent();
            ContentAwareWindowHelper.Attach(this);
            ApplyTheme();
            ThemeEngine.ThemeChanged += OnThemeChanged;

            // Strip Linux/Win32 titlebar & border from the RAIL_WINDOW so Smart DE renders the frame
            int stripped = _originalStyle & ~(WS_CAPTION | WS_BORDER | WS_THICKFRAME);
            SetWindowLong(targetHwnd, GWL_STYLE, stripped);
            SetWindowPos(targetHwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);

            UpdateTitleFromTarget();

            SourceInitialized += (_, _) =>
            {
                _hostHwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                // Size & position host AFTER SourceInitialized so monitor DPI is accurate and secondary monitors work.
                if (GetWindowRect(targetHwnd, out RECT r))
                {
                    var dpi = GetDpiScale();
                    Width = Math.Max(420, (r.Right - r.Left) / dpi.X + 4);
                    Height = Math.Max(300, (r.Bottom - r.Top) / dpi.Y + 42);
                    Left = r.Left / dpi.X - 2;
                    Top = r.Top / dpi.Y - 38;
                }
                SyncTargetBounds();
            };
            LocationChanged += (_, _) => SyncTargetBounds();
            SizeChanged += (_, _) => SyncTargetBounds();
            StateChanged += OnHostStateChanged;
            Activated += (_, _) => SyncZOrder();
            Closing += OnHostClosing;

            _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _syncTimer.Tick += (_, _) => TickSync();
            _syncTimer.Start();
        }

        private (double X, double Y) GetDpiScale()
        {
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null)
            {
                var m = src.CompositionTarget.TransformToDevice;
                return (m.M11, m.M22);
            }
            return (1.0, 1.0);
        }

        private void OnThemeChanged()
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(ApplyTheme); return; }
            ApplyTheme();
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            OuterBorder.CornerRadius = new CornerRadius(classic ? 2 : 12);
            OuterBorder.BorderThickness = new Thickness(classic ? 2 : 1.5);
            OuterBorder.BorderBrush = ThemeEngine.BorderBrush;
            OuterBorder.Background = ThemeEngine.BgBrush;

            TitleBarBorder.CornerRadius = new CornerRadius(classic ? 0 : 11, classic ? 0 : 11, 0, 0);
            TitleBarBorder.Background = ThemeEngine.BlendedBgBrush;

            BadgeBorder.Background = ThemeEngine.AccentBrush;
            TxtBadge.Foreground = ThemeEngine.ContrastOnAccentBrush;

            var fg = ThemeEngine.TextBrush;
            TxtTitle.Foreground = fg;
            BtnCropLinuxBar.Foreground = _cropLinuxTitlebar ? ThemeEngine.AccentBrush : fg;
            BtnMin.Foreground = fg;
            BtnMax.Foreground = fg;
            BtnClose.Foreground = fg;
        }

        private void UpdateTitleFromTarget()
        {
            if (!IsWindow(TargetHwnd)) return;
            var sb = new StringBuilder(256);
            GetWindowText(TargetHwnd, sb, sb.Capacity);
            string t = sb.ToString().Trim();
            if (!string.IsNullOrEmpty(t))
            {
                TxtTitle.Text = t;
                Title = t;
            }
        }

        private void SyncTargetBounds()
        {
            if (_detached || !IsWindow(TargetHwnd) || _hostHwnd == IntPtr.Zero) return;
            if (WindowState == WindowState.Minimized) return;

            var dpi = GetDpiScale();
            double border = ThemeEngine.IsClassicRetroMode ? 2 : 1.5;
            int cropPx = _cropLinuxTitlebar ? (int)Math.Round(32 * dpi.Y) : 0;
            int x = (int)Math.Round((Left + border) * dpi.X);
            int y = (int)Math.Round((Top + 38) * dpi.Y) - cropPx;
            int w = Math.Max(120, (int)Math.Round((ActualWidth - border * 2) * dpi.X));
            int h = Math.Max(80, (int)Math.Round((ActualHeight - 38 - border) * dpi.Y)) + cropPx;

            SetWindowPos(TargetHwnd, IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            if (cropPx > 0)
            {
                IntPtr rgn = CreateRectRgn(0, cropPx, w, h);
                SetWindowRgn(TargetHwnd, rgn, true);
            }
            else
            {
                SetWindowRgn(TargetHwnd, IntPtr.Zero, true);
            }
            SyncZOrder();
        }

        private void SyncZOrder()
        {
            if (_detached || !IsWindow(TargetHwnd) || _hostHwnd == IntPtr.Zero) return;
            // Place host window directly behind TargetHwnd so TargetHwnd stays clickable on top
            SetWindowPos(_hostHwnd, TargetHwnd, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        private void TickSync()
        {
            if (_detached) return;
            if (!IsWindow(TargetHwnd))
            {
                _closingFromTarget = true;
                _syncTimer.Stop();
                Close();
                return;
            }

            UpdateTitleFromTarget();

            if (IsIconic(TargetHwnd) && WindowState != WindowState.Minimized)
                WindowState = WindowState.Minimized;
            else if (!IsIconic(TargetHwnd) && WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;

            if (GetForegroundWindow() == TargetHwnd && WindowState != WindowState.Minimized)
                SyncZOrder();
        }

        private void OnHostStateChanged(object? sender, EventArgs e)
        {
            if (_detached || !IsWindow(TargetHwnd)) return;
            if (WindowState == WindowState.Minimized)
            {
                ShowWindow(TargetHwnd, SW_MINIMIZE);
            }
            else
            {
                if (IsIconic(TargetHwnd)) ShowWindow(TargetHwnd, SW_RESTORE);
                SyncTargetBounds();
            }
        }

        public void RestoreAndDetach(bool closeWindow = true)
        {
            if (_detached) return;
            _detached = true;
            _syncTimer.Stop();
            ThemeEngine.ThemeChanged -= OnThemeChanged;
            if (IsWindow(TargetHwnd))
            {
                SetWindowRgn(TargetHwnd, IntPtr.Zero, true);
                SetWindowLong(TargetHwnd, GWL_STYLE, _originalStyle);
                SetWindowPos(TargetHwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            }
            if (closeWindow)
            {
                try { Close(); } catch { }
            }
        }

        private void OnHostClosing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            _syncTimer.Stop();
            ThemeEngine.ThemeChanged -= OnThemeChanged;
            if (_detached || _closingFromTarget) return;

            if (App.IsShuttingDown)
            {
                RestoreAndDetach(closeWindow: false);
                return;
            }

            // Closing the Smart DE host must restore the RAIL window before
            // asking the Linux app to close. Otherwise a target that ignores
            // WM_CLOSE (or takes time to process it) is left borderless and
            // clipped after its host has already disappeared.
            RestoreAndDetach(closeWindow: false);
            if (IsWindow(TargetHwnd))
                PostMessage(TargetHwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }

        private void BtnCropLinuxBar_Click(object sender, RoutedEventArgs e)
        {
            _cropLinuxTitlebar = !_cropLinuxTitlebar;
            BtnCropLinuxBar.Foreground = _cropLinuxTitlebar ? ThemeEngine.AccentBrush : ThemeEngine.TextBrush;
            SyncTargetBounds();
        }

        private void BtnMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void BtnMax_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            BtnMax.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
    }
}
