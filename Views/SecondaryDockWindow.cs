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
        public bool AllowHostClose { get; set; }
        private readonly Border _pill;
        private readonly StackPanel _icons;
        private readonly Action _reposition;
        private double _dockHeight = 80;

        public SecondaryDockWindow(System.Windows.Forms.Screen screen)
        {
            ShowActivated = false;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Height = 80;

            _icons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var pillWrap = new Grid();
            var topHairline = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, -5, 12, 0), Opacity = 0.4, IsHitTestVisible = false };
            topHairline.SetResourceReference(Border.BackgroundProperty, "ThemeBorderBrush");
            pillWrap.Children.Add(topHairline);
            pillWrap.Children.Add(_icons);
            _pill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 16),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(10, 6, 10, 6),
                Child = pillWrap
            };
            // Shrinks the row when more apps are pinned than fit across the monitor.
            var fit = new Viewbox
            {
                Child = _pill, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom
            };
            Content = new Grid { Children = { fit } };

            Closing += (_, e) => { if (!AllowHostClose && !App.IsShuttingDown) e.Cancel = true; };
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: false);
            };
            var bounds = screen.Bounds;
            _reposition = MonitorPlacement.Pin(this, () =>
                MonitorPlacement.EdgeStrip(bounds, _dockHeight, MonitorPlacement.GetScale(bounds), bottom: true));

            ApplyTheme();
            RenderPinned();
            Action themeHandler = () => Dispatcher.BeginInvoke(() => { ApplyTheme(); RenderPinned(); });
            Action pinsChangedHandler = () => Dispatcher.BeginInvoke(RenderPinned);
            ThemeEngine.ThemeChanged += themeHandler;
            DockWindow.PinnedAppsChanged += pinsChangedHandler;
            Closed += (_, _) =>
            {
                ThemeEngine.ThemeChanged -= themeHandler;
                DockWindow.PinnedAppsChanged -= pinsChangedHandler;
            };
        }

        public void CloseForDisplayChange()
        {
            AllowHostClose = true;
            Close();
        }

        public void ApplyTheme()
        {
            _pill.Background = ThemeEngine.BlendedBgBrush;
            _pill.BorderBrush = ThemeEngine.BorderBrush;
            _pill.BorderThickness = new Thickness(ThemeEngine.IsClassicRetroMode ? 2 : 1);
            _pill.CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 12 : 18);
            _pill.Effect = ThemeEngine.IsClassicRetroMode ? ThemeEngine.CreateClassicShadowEffect() : null;
        }

        public void ApplyDockPreferences()
        {
            ApplyTheme();
            RenderPinned();
        }

        private void RenderPinned()
        {
            _icons.Children.Clear();
            int sz = Math.Clamp(ConfigService.Current.DockIconSize, 38, 64);
            int imgSz = Math.Max(22, sz - 18);
            double needed = Math.Max(80, sz + 24); // padding, border and margin around the tiles
            if (needed != _dockHeight)
            {
                _dockHeight = needed;
                if (IsLoaded) _reposition();
            }
            foreach (var pin in ConfigService.Current.PinnedApps)
            {
                if (pin == null || string.IsNullOrWhiteSpace(pin.ExecutablePath)) continue;
                ImageSource? icon = null;
                if (!string.IsNullOrWhiteSpace(pin.IconPath))
                    icon = DockAppMatcher.LoadPinIcon(pin.IconPath);
                icon ??= DockAppMatcher.LoadPinIcon(pin.ExecutablePath);
                icon ??= ColorfulIconHelper.GetAppLogo();

                var tile = new Border
                {
                    Width = sz,
                    Height = sz,
                    Margin = new Thickness(3, 0, 3, 0),
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    ToolTip = pin.Name
                };
                var img = new Image
                {
                    Source = icon,
                    Width = imgSz,
                    Height = imgSz,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                tile.Child = img;
                tile.MouseEnter += (_, _) => tile.Background = ThemeEngine.SurfaceHoverBrush;
                tile.MouseLeave += (_, _) => tile.Background = Brushes.Transparent;
                bool pressed = false;
                tile.MouseLeftButtonDown += (_, _) => pressed = true;
                tile.MouseLeave += (_, _) => pressed = false;
                tile.MouseLeftButtonUp += (_, _) =>
                {
                    if (!pressed) return;
                    pressed = false;
                    Win32ShellService.Launch(pin.ExecutablePath, pin.Arguments, displayName: pin.Name);
                };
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
            _pill.Visibility = _icons.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
