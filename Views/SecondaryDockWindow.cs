using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public class SecondaryDockWindow : Window
    {
        private readonly Border _pill;
        private readonly StackPanel _icons;
        private readonly System.Windows.Forms.Screen _screen;

        public SecondaryDockWindow(System.Windows.Forms.Screen screen)
        {
            _screen = screen;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Height = 68;

            _icons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var pillWrap = new Grid();
            pillWrap.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, -5, 12, 0), Background = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)), IsHitTestVisible = false });
            pillWrap.Children.Add(_icons);
            _pill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(18),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(10, 6, 10, 6),
                Child = pillWrap
            };
            Content = new Grid { Children = { _pill } };

            Closing += (_, e) => { if (!App.IsShuttingDown) e.Cancel = true; };
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: false);
                PositionToScreen();
            };
            Loaded += (_, _) => PositionToScreen();

            ApplyTheme();
            RenderPinned();
            Action themeHandler = () => Dispatcher.BeginInvoke(() => { ApplyTheme(); RenderPinned(); });
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) => ThemeEngine.ThemeChanged -= themeHandler;
        }

        private void PositionToScreen()
        {
            var src = PresentationSource.FromVisual(this);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            Left = _screen.Bounds.Left / sx;
            Width = _screen.Bounds.Width / sx;
            Top = (_screen.Bounds.Bottom / sy) - Height;
        }

        public void ApplyTheme()
        {
            _pill.Background = ThemeEngine.BlendedBgBrush;
            _pill.BorderBrush = ThemeEngine.BorderBrush;
            _pill.BorderThickness = new Thickness(ThemeEngine.IsClassicRetroMode ? 2 : 1);
            _pill.CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 12 : 18);
            _pill.Effect = ThemeEngine.IsClassicRetroMode ? ThemeEngine.CreateClassicShadowEffect() : null;
        }

        private void RenderPinned()
        {
            _icons.Children.Clear();
            foreach (var pin in ConfigService.Current.PinnedApps)
            {
                var tile = new Border
                {
                    Width = 44,
                    Height = 44,
                    Margin = new Thickness(3, 0, 3, 0),
                    CornerRadius = new CornerRadius(10),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    ToolTip = pin.Name
                };
                var img = new Image
                {
                    Source = IconHelper.GetIconForPath(pin.ExecutablePath, Directory.Exists(pin.ExecutablePath)),
                    Width = 28,
                    Height = 28,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                tile.Child = img;
                tile.MouseEnter += (_, _) => tile.Background = ThemeEngine.SurfaceHoverBrush;
                tile.MouseLeave += (_, _) => tile.Background = Brushes.Transparent;
                tile.MouseLeftButtonUp += (_, _) => Win32ShellService.Launch(pin.ExecutablePath, pin.Arguments, displayName: pin.Name);
                tile.MouseDown += (_, me) =>
                {
                    if (me.ChangedButton == MouseButton.Middle)
                    {
                        Win32ShellService.Launch(pin.ExecutablePath, pin.Arguments, displayName: pin.Name);
                        me.Handled = true;
                    }
                };
                _icons.Children.Add(tile);
            }
        }
    }
}
