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
        public bool SuppressCloseOnDeactivate { get; set; }

        public QuickFlyoutWindow(UIElement content, double width = 320, double maxHeight = 520)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.Height;
            Width = width;
            MaxHeight = maxHeight;

            var wrap = new StackPanel();
            _topHairline = new Border { Height = 1, Margin = new Thickness(6, 0, 6, 8), IsHitTestVisible = false };
            wrap.Children.Add(_topHairline);
            wrap.Children.Add(content);

            _rootBorder = new Border
            {
                CornerRadius = new CornerRadius(16), // CardCornerRadius token
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 10, 16, 16), // SpacePad16 token
                Child = wrap,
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

            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); UiAnimationHelper.AnimateFlyoutIn(this); };
            Deactivated += (_, _) => { if (!SuppressCloseOnDeactivate) CloseSafe(); };
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            _rootBorder.Background = ThemeEngine.PanelBgBrush;
            _rootBorder.BorderBrush = ThemeEngine.BorderBrush;
            _rootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            _rootBorder.CornerRadius = new CornerRadius(classic ? 10 : 16);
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
                    new(Color.FromArgb(16, c.R, c.G, c.B), 0),
                    new(Color.FromArgb(95, c.R, c.G, c.B), 0.5),
                    new(Color.FromArgb(16, c.R, c.G, c.B), 1)
                },
                new Point(0, 0), new Point(1, 0));
        }

        public void ShowNearTopRight(double rightMargin = 12, double topOffset = 46)
        {
            var wa = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            var source = PresentationSource.FromVisual(Application.Current.MainWindow);
            double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            Left = (wa.Right / scaleX) - Width - rightMargin;
            Top = (wa.Top / scaleY) + topOffset;
            Show();
            Activate();
        }

        public void ShowAt(double left, double top)
        {
            var wa = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            var source = PresentationSource.FromVisual(Application.Current.MainWindow);
            double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double maxRight = (wa.Right / scaleX) - Width - 8;
            Left = Math.Clamp(left, 8, Math.Max(8, maxRight));
            Top = top;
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
