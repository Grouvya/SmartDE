using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public class QuickFlyoutWindow : Window
    {
        private readonly Border _rootBorder;
        private readonly Border _topHairline;
        private readonly Action _themeChangedHandler;
        private readonly double _maxHeightLimit;
        public bool SuppressCloseOnDeactivate { get; set; }

        public QuickFlyoutWindow(UIElement content, double width = 320, double maxHeight = 520)
        {
            _maxHeightLimit = Math.Max(220, maxHeight);
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            FontFamily = new FontFamily("Inter, Segoe UI Variable Text, Segoe UI");
            SizeToContent = SizeToContent.Height;
            var wa = ContentAwareWindowHelper.GetWorkAreaDip();
            Width = Math.Min(width, Math.Max(260, wa.Width - 24));
            MaxHeight = Math.Min(_maxHeightLimit, Math.Max(220, wa.Height - 64));

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _topHairline = new Border { Height = 1, Margin = new Thickness(6, 0, 6, 8), IsHitTestVisible = false };
            Grid.SetRow(_topHairline, 0);
            grid.Children.Add(_topHairline);

            UIElement body = content is ScrollViewer
                ? content
                : new ScrollViewer
                {
                    Content = content,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                };
            Grid.SetRow(body, 1);
            grid.Children.Add(body);

            _rootBorder = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 16), // CardCornerRadius token
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 10, 16, 16), // SpacePad16 token
                Child = grid,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 20,
                    ShadowDepth = 4,
                    Opacity = 0.42
                }
            };

            Content = _rootBorder;
            ApplyTheme();
            _themeChangedHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += _themeChangedHandler;
            Closed += (_, _) => ThemeEngine.ThemeChanged -= _themeChangedHandler;

            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: !ThemeEngine.IsClassicRetroMode); UiAnimationHelper.AnimateFlyoutIn(this); };
            Deactivated += (_, _) => { if (!SuppressCloseOnDeactivate) CloseSafe(); };
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            _rootBorder.Background = ThemeEngine.PanelBgBrush;
            _rootBorder.BorderBrush = ThemeEngine.BorderBrush;
            _rootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            _rootBorder.CornerRadius = new CornerRadius(classic ? 0 : 16);
            _rootBorder.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 20,
                    ShadowDepth = 4,
                    Opacity = 0.42
                };
            _topHairline.Visibility = classic ? Visibility.Collapsed : Visibility.Visible;
            var c = ThemeEngine.AccentBrush.Color;
            _topHairline.Background = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromArgb(28, c.R, c.G, c.B), 0),
                    new(Color.FromArgb(145, c.R, c.G, c.B), 0.5),
                    new(Color.FromArgb(28, c.R, c.G, c.B), 1)
                },
                new Point(0, 0), new Point(1, 0));
        }

        public void ShowNearTopRight(double rightMargin = 12, double topOffset = 46)
        {
            var wa = ContentAwareWindowHelper.GetWorkAreaDip();
            double safeTop = Math.Max(wa.Top + 4, topOffset);
            MaxHeight = Math.Max(220, Math.Min(_maxHeightLimit, wa.Bottom - safeTop - 12));
            Left = Math.Max(wa.Left + 8, wa.Right - Width - rightMargin);
            Top = safeTop;
            Show();
            Activate();
        }

        public void ShowAt(double left, double top)
        {
            var wa = ContentAwareWindowHelper.GetWorkAreaDip();
            double safeTop = Math.Max(wa.Top + 4, top);
            MaxHeight = Math.Max(220, Math.Min(_maxHeightLimit, wa.Bottom - safeTop - 12));
            double maxRight = wa.Right - Width - 8;
            Left = Math.Clamp(left, wa.Left + 8, Math.Max(wa.Left + 8, maxRight));
            Top = safeTop;
            Show();
            Activate();
        }

        public void CloseSafe()
        {
            try
            {
                if (IsVisible) Close();
            }
            catch { }
        }
    }
}
