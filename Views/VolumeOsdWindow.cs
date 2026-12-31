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
        private readonly TextBlock _deviceLbl;
        private readonly TextBlock _pctLbl;
        private readonly Border _barBg;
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
            Width = 428;
            Height = 97;

            _deviceLbl = new TextBlock { Text = "Speakers", FontSize = 17.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            _pctLbl = new TextBlock { FontSize = 18.75, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var topRow = new Grid { Margin = new Thickness(0, 0, 0, 14) };
            topRow.Children.Add(_deviceLbl);
            topRow.Children.Add(_pctLbl);

            _barFill = new Border { Height = 6, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
            _barBg = new Border { Height = 6, CornerRadius = new CornerRadius(3), Child = _barFill };

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(topRow);
            sp.Children.Add(_barBg);

            _root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 14),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(22, 16, 22, 18),
                Margin = new Thickness(8),
                Child = sp,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 22,
                    ShadowDepth = 6,
                    Opacity = 0.40
                }
            };
            Content = _root;

            _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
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
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; _hideTimer.Stop(); Hide(); } };
        }

        public void ShowVolume(int percent, bool muted)
        {
            var wa = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            double sx = MonitorPlacement.GetScale(wa), sy = sx;
            Width = Math.Min(428, Math.Max(240, wa.Width / sx - 24));
            Left = (wa.Left / sx) + ((wa.Width / sx) - Width) / 2.0;
            double minTop = wa.Top / sy + 8;
            double maxTop = Math.Max(minTop, (wa.Bottom / sy) - Height - 8);
            Top = Math.Clamp(Math.Max(minTop, (wa.Bottom / sy) - Height - 108), minTop, maxTop);

            bool classic = ThemeEngine.IsClassicRetroMode;
            _root.Background = ThemeEngine.PanelBgBrush;
            _root.BorderBrush = classic ? ThemeEngine.TextBrush : ThemeEngine.BorderBrush;
            _root.BorderThickness = new Thickness(classic ? 2 : 1);
            _root.CornerRadius = new CornerRadius(classic ? 0 : 14);
            _root.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 6, Opacity = 0.40 };
            _barBg.Background = ThemeEngine.BorderBrush;
            _deviceLbl.Foreground = ThemeEngine.TextBrush;
            _deviceLbl.Text = muted ? "Audio muted" : "Speakers";
            _pctLbl.Foreground = muted ? ThemeEngine.DangerBrush : ThemeEngine.SuccessBrush;
            _pctLbl.Text = muted ? "Muted" : $"{percent}%";
            _barFill.Background = muted ? ThemeEngine.DangerBrush : ThemeEngine.AccentBrush;
            double track = Math.Max(40, Width - 60);
            _barBg.Width = track;
            _barFill.Width = muted ? 0 : Math.Clamp(percent, 0, 100) * track / 100.0;

            if (!IsVisible) Show();
            _hideTimer.Stop();
            _hideTimer.Start();
        }
    }
}
