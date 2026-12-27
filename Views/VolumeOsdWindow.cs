using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public class VolumeOsdWindow : Window
    {
        private readonly Border _root;
        private readonly TextBlock _lbl;
        private readonly Border _barFill;
        private readonly DispatcherTimer _hideTimer;

        public VolumeOsdWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            IsHitTestVisible = true;
            Cursor = System.Windows.Input.Cursors.Hand;
            ResizeMode = ResizeMode.NoResize;
            Width = 224;
            Height = 48;

            _lbl = new TextBlock { FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            _barFill = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
            var barBg = new Border { Height = 6, Width = 110, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(60, 148, 163, 184)), VerticalAlignment = VerticalAlignment.Center, Child = _barFill };

            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(_lbl);
            sp.Children.Add(barBg);

            _root = new Border
            {
                CornerRadius = new CornerRadius(22),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 6, 14, 6),
                Margin = new Thickness(6),
                Child = sp,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 16,
                    ShadowDepth = 3,
                    Opacity = 0.42
                }
            };
            Content = _root;

            _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
            _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); Hide(); };
            MouseLeftButtonUp += (_, _) =>
            {
                var (v, m) = AudioService.GetMasterVolume();
                AudioService.SetMute(!m);
                ShowVolume(v, !m);
            };
            MouseWheel += (_, e) =>
            {
                var (v, m) = AudioService.GetMasterVolume();
                int next = Math.Clamp(v + (e.Delta > 0 ? 4 : -4), 0, 100);
                AudioService.SetMasterVolume(next);
                ShowVolume(next, m);
            };
            SourceInitialized += (_, _) => Win32ShellService.PinToAllWorkspaces(this);
        }

        public void ShowVolume(int percent, bool muted)
        {
            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            var src = PresentationSource.FromVisual(Application.Current.MainWindow);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            Left = ((bounds.Width / sx) - Width) / 2.0;
            Top = 52;

            _root.Background = ThemeEngine.BlendedBgBrush;
            _root.BorderBrush = ThemeEngine.AccentBrush;
            _lbl.Foreground = ThemeEngine.TextBrush;
            _lbl.Text = muted ? "🔇 Mute" : $"🔊 {percent}%";
            _barFill.Background = muted ? ThemeEngine.DangerBrush : ThemeEngine.AccentBrush;
            _barFill.Width = muted ? 0 : Math.Clamp(percent, 0, 100) * 1.1;

            if (!IsVisible) Show();
            _hideTimer.Stop();
            _hideTimer.Start();
        }
    }
}
