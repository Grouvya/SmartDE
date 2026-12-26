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

            _rootBorder = new Border
            {
                CornerRadius = new CornerRadius(16), // CardCornerRadius token
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16), // SpacePad16 token
                Child = content,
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
            Deactivated += (_, _) => CloseSafe();
        }

        public void ApplyTheme()
        {
            _rootBorder.Background = ThemeEngine.PanelBgBrush;
            _rootBorder.BorderBrush = ThemeEngine.BorderBrush;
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
