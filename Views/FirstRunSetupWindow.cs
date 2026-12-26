using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public class FirstRunSetupWindow : Window
    {
        public FirstRunSetupWindow()
        {
            Title = "Welcome to Smart DE";
            Width = 470;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;

            var root = new Border
            {
                CornerRadius = new CornerRadius(16),
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(20),
                Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 24,
                    ShadowDepth = 5,
                    Opacity = 0.45
                }
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "Welcome to Smart DE",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            stack.Children.Add(new TextBlock
            {
                Text = "Choose how Smart DE should integrate with Windows:",
                FontSize = 12,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 0, 0, 14)
            });

            var chkStartup = new CheckBox
            {
                Content = "Start Smart DE automatically with Windows",
                IsChecked = true,
                FontSize = 13,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(0, 0, 0, 10)
            };
            stack.Children.Add(chkStartup);

            var chkShell = new CheckBox
            {
                Content = "Run Smart DE as Windows Shell Replacement",
                IsChecked = ConfigService.Current.RunAsWindowsShellService,
                FontSize = 13,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(0, 0, 0, 6)
            };
            stack.Children.Add(chkShell);

            stack.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.WarningBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 16),
                Child = new TextBlock
                {
                    Text = "Shell mode replaces the standard Windows taskbar and disables taskbar restore buttons. You can roll back anytime in Smart DE Settings → Tray & Shell.",
                    FontSize = 11,
                    Foreground = ThemeEngine.WarningBrush,
                    TextWrapping = TextWrapping.Wrap
                }
            });

            var btnRow = new Grid();
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var btnSkip = new Button
            {
                Content = "Skip for Now",
                Padding = new Thickness(14, 7, 14, 7),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            btnSkip.Click += (_, _) =>
            {
                ConfigService.Current.HasCompletedFirstRunPrompt = true;
                ConfigService.Save();
                Close();
            };

            var btnApply = new Button
            {
                Content = "Apply & Continue",
                Padding = new Thickness(16, 7, 16, 7),
                FontWeight = FontWeights.SemiBold,
                Background = ThemeEngine.AccentBrush,
                Foreground = ThemeEngine.ContrastOnAccentBrush,
                BorderBrush = ThemeEngine.AccentBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            btnApply.Click += (_, _) =>
            {
                bool runStartup = chkStartup.IsChecked == true;
                bool runShell = chkShell.IsChecked == true;

                ConfigService.Current.HasCompletedFirstRunPrompt = true;
                ConfigService.Current.StartWithWindows = runStartup;
                Win32ShellService.SetStartWithWindows(runStartup);

                if (runShell)
                {
                    ConfigService.Current.RunAsWindowsShellService = true;
                    ConfigService.Current.ReplaceWindowsTaskbar = true;
                    Win32ShellService.SetWindowsTaskbarVisible(false);
                    Win32ShellService.SetWindowsShellServiceMode(true);
                }
                ConfigService.Save();
                Close();
            };
            Grid.SetColumn(btnApply, 1);

            btnRow.Children.Add(btnSkip);
            btnRow.Children.Add(btnApply);
            stack.Children.Add(btnRow);

            root.Child = stack;
            Content = root;

            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Loaded += (_, _) => UiAnimationHelper.AnimatePopIn(this, 160);
        }
    }
}
