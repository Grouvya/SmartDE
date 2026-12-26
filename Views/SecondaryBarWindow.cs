using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public class SecondaryBarWindow : Window
    {
        private readonly Border _root;
        private readonly TextBlock _clockTxt;
        private readonly TextBlock _screenTxt;

        public SecondaryBarWindow(System.Windows.Forms.Screen screen, int monitorNumber)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Height = 36;

            _screenTxt = new TextBlock
            {
                Text = $"Display {monitorNumber}",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };

            _clockTxt = new TextBlock
            {
                Text = DateTime.Now.ToString("HH:mm  ddd d"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var grid = new Grid();
            grid.Children.Add(_screenTxt);
            grid.Children.Add(_clockTxt);

            _root = new Border
            {
                CornerRadius = new CornerRadius(0, 0, 12, 12),
                BorderThickness = new Thickness(1, 0, 1, 1),
                Margin = new Thickness(8, 0, 8, 0),
                Padding = new Thickness(12, 0, 12, 0),
                Child = grid
            };
            Content = _root;

            Closing += (_, e) => { if (!App.IsShuttingDown) e.Cancel = true; };
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: true);
                PositionToScreen(screen);
            };
            Loaded += (_, _) => PositionToScreen(screen);

            ApplyTheme();
            ThemeEngine.ThemeChanged += () => Dispatcher.BeginInvoke(ApplyTheme);

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => _clockTxt.Text = DateTime.Now.ToString("HH:mm  ddd d");
            timer.Start();
        }

        private void PositionToScreen(System.Windows.Forms.Screen screen)
        {
            var src = PresentationSource.FromVisual(this);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            Left = screen.Bounds.Left / sx;
            Top = screen.Bounds.Top / sy;
            Width = screen.Bounds.Width / sx;
        }

        public void ApplyTheme()
        {
            _root.Background = ThemeEngine.BlendedBgBrush;
            _root.BorderBrush = ThemeEngine.BorderBrush;
            _screenTxt.Foreground = ThemeEngine.TextSecondaryBrush;
            _clockTxt.Foreground = ThemeEngine.TextBrush;
        }
    }
}
