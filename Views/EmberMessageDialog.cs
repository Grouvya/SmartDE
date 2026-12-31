using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    /// <summary>
    /// Branded Ember modal dialog replacing raw Win32 MessageBox.Show calls
    /// across Smart DE (Ember Studio frames 289–313).
    /// Supports Light, Dark, Compact, Classic Retro, Transparency, and High Contrast.
    /// </summary>
    public sealed class EmberMessageDialog : Window
    {
        public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;

        private EmberMessageDialog(
            string message,
            string title,
            MessageBoxButton buttons,
            MessageBoxImage icon,
            string origin,
            bool isDanger)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.Height;
            Width = Math.Min(520, Math.Max(280, ContentAwareWindowHelper.GetWorkAreaDip().Width - 32));
            ShowInTaskbar = false;
            Topmost = true;
            Title = title;

            bool classic = ThemeEngine.IsClassicRetroMode;
            double radius = classic ? 0 : 14;
            bool danger = isDanger || icon == MessageBoxImage.Error || IsDestructiveCopy(title, message);

            var root = new Border
            {
                Background = ThemeEngine.PanelBgBrush,
                BorderBrush = classic ? ThemeEngine.TextBrush : ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(classic ? 2 : 1),
                CornerRadius = new CornerRadius(radius),
                Margin = new Thickness(16),
                ClipToBounds = true,
                Effect = classic
                    ? ThemeEngine.CreateClassicShadowEffect()
                    : new DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 28,
                        ShadowDepth = 10,
                        Opacity = 0.42
                    }
            };

            var stack = new StackPanel();
            var content = new StackPanel { Margin = new Thickness(24, 20, 24, 18) };

            var metaRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            metaRow.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(origin) ? "SMART DE" : origin.ToUpperInvariant(),
                FontFamily = new FontFamily("IBM Plex Mono, Cascadia Mono, Consolas"),
                FontSize = 13.75,
                Foreground = ThemeEngine.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var closeBtn = EmptyStateCard.MakeIcon("fm-close.png", 12);
            closeBtn.HorizontalAlignment = HorizontalAlignment.Right;
            closeBtn.VerticalAlignment = VerticalAlignment.Center;
            closeBtn.Cursor = Cursors.Hand;
            closeBtn.ToolTip = "Close";
            closeBtn.MouseLeftButtonUp += (_, _) =>
            {
                Result = GetDismissResult(buttons);
                DialogResult = false;
                Close();
            };
            metaRow.Children.Add(closeBtn);
            content.Children.Add(metaRow);

            string iconFile = danger ? "fm-warning.png"
                : icon == MessageBoxImage.Warning ? "fm-warning.png"
                : "fm-props.png";
            Brush iconWellBg = danger ? ThemeEngine.DangerTintBrush
                : icon == MessageBoxImage.Warning ? ThemeEngine.SelectionBrush
                : ThemeEngine.InfoTintBrush;
            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 10)
            };
            var iconWell = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(classic ? 0 : 8),
                Background = iconWellBg,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            var iconImg = EmptyStateCard.MakeIcon(iconFile, 16);
            iconImg.HorizontalAlignment = HorizontalAlignment.Center;
            iconImg.VerticalAlignment = VerticalAlignment.Center;
            iconWell.Child = iconImg;
            titleRow.Children.Add(iconWell);
            var titleTb = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(title) ? "Smart DE" : title,
                FontSize = 23.75,
                FontWeight = FontWeights.SemiBold,
                Foreground = danger ? ThemeEngine.DangerBrush : ThemeEngine.TextBrush,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = Math.Max(180, Width - 88),
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(titleTb);
            content.Children.Add(titleRow);

            var bodyScroll = new ScrollViewer
            {
                MaxHeight = 280,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            bodyScroll.Content = new TextBlock
            {
                Text = message ?? "",
                FontSize = 16.25,
                LineHeight = 25,
                Foreground = ThemeEngine.TextSecondaryBrush,
                TextWrapping = TextWrapping.Wrap
            };
            content.Children.Add(bodyScroll);
            stack.Children.Add(content);

            stack.Children.Add(new Border
            {
                Height = 1,
                Background = ThemeEngine.BorderBrush,
                Margin = new Thickness(24, 0, 24, 0)
            });

            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(24, 16, 24, 20)
            };

            var actionDefs = BuildButtons(buttons);
            for (int i = 0; i < actionDefs.Count; i++)
            {
                var (label, res, isPrimary) = actionDefs[i];
                string btnIcon = res is MessageBoxResult.Cancel or MessageBoxResult.No
                    ? "fm-exit.png"
                    : (danger && isPrimary ? "fm-warning.png" : "fm-check.png");
                var btn = new Button
                {
                    Content = EmptyStateCard.MakeIconText(label, btnIcon, 12, 6),
                    MinWidth = 108,
                    Padding = new Thickness(16, 8, 16, 8),
                    Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
                    FontSize = 16.25,
                    FontWeight = isPrimary ? FontWeights.SemiBold : FontWeights.Normal,
                    Cursor = Cursors.Hand,
                    Background = isPrimary
                        ? (danger ? ThemeEngine.DangerBrush : ThemeEngine.AccentBrush)
                        : ThemeEngine.SurfaceBrush,
                    Foreground = isPrimary
                        ? ThemeEngine.ContrastOnAccentBrush
                        : ThemeEngine.TextBrush,
                    BorderBrush = isPrimary
                        ? (danger ? ThemeEngine.DangerBrush : ThemeEngine.AccentBrush)
                        : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    IsDefault = danger ? res == GetDismissResult(buttons) : isPrimary,
                    IsCancel = buttons != MessageBoxButton.OK && res == GetDismissResult(buttons)
                };
                btn.Click += (_, _) =>
                {
                    Result = res;
                    try { DialogResult = res is MessageBoxResult.OK or MessageBoxResult.Yes; } catch { }
                    Close();
                };
                footer.Children.Add(btn);
            }

            stack.Children.Add(footer);
            root.Child = stack;
            Content = root;

            MouseLeftButtonDown += (_, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed)
                    try { DragMove(); } catch { }
            };
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    Result = GetDismissResult(buttons);
                    try { DialogResult = false; } catch { }
                    Close();
                }
            };
        }

        private static bool IsDestructiveCopy(string title, string message)
        {
            string s = $"{title} {message}";
            return s.Contains("Delete", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Unregister", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Empty the Windows Recycle Bin", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Empty Recycle Bin", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Shred", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Factory reset", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Reset all Smart DE settings", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Force quit", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Discard", StringComparison.OrdinalIgnoreCase)
                || s.Contains("failed", StringComparison.OrdinalIgnoreCase)
                || s.Contains("unavailable", StringComparison.OrdinalIgnoreCase);
        }

        private static MessageBoxResult GetDismissResult(MessageBoxButton buttons) => buttons switch
        {
            MessageBoxButton.OK => MessageBoxResult.OK,
            MessageBoxButton.OKCancel => MessageBoxResult.Cancel,
            MessageBoxButton.YesNo => MessageBoxResult.No,
            MessageBoxButton.YesNoCancel => MessageBoxResult.Cancel,
            _ => MessageBoxResult.Cancel
        };

        private static List<(string Label, MessageBoxResult Result, bool IsPrimary)> BuildButtons(MessageBoxButton buttons) => buttons switch
        {
            MessageBoxButton.OKCancel => new()
            {
                ("Cancel", MessageBoxResult.Cancel, false),
                ("OK", MessageBoxResult.OK, true)
            },
            MessageBoxButton.YesNo => new()
            {
                ("No", MessageBoxResult.No, false),
                ("Yes", MessageBoxResult.Yes, true)
            },
            MessageBoxButton.YesNoCancel => new()
            {
                ("Cancel", MessageBoxResult.Cancel, false),
                ("No", MessageBoxResult.No, false),
                ("Yes", MessageBoxResult.Yes, true)
            },
            _ => new()
            {
                ("OK", MessageBoxResult.OK, true)
            }
        };

        public static MessageBoxResult Show(
            Window? owner,
            string message,
            string title = "Smart DE",
            MessageBoxButton buttons = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            string origin = "Smart DE",
            bool isDanger = false)
        {
            if (Application.Current == null || Application.Current.Dispatcher == null)
                return MessageBox.Show(message, title, buttons, icon,
                    isDanger || icon == MessageBoxImage.Error || IsDestructiveCopy(title, message)
                        ? GetDismissResult(buttons) : MessageBoxResult.None);

            MessageBoxResult Run()
            {
                var dlg = new EmberMessageDialog(message, title, buttons, icon, origin, isDanger);
                if (owner != null && owner.IsLoaded && owner.IsVisible)
                {
                    dlg.Owner = owner;
                    dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                }
                else
                {
                    dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                }
                dlg.ShowDialog();
                return dlg.Result == MessageBoxResult.None ? GetDismissResult(buttons) : dlg.Result;
            }

            if (Application.Current.Dispatcher.CheckAccess())
                return Run();

            return Application.Current.Dispatcher.Invoke(Run);
        }

        public static MessageBoxResult Show(
            string message,
            string title = "Smart DE",
            MessageBoxButton buttons = MessageBoxButton.OK,
            MessageBoxImage icon = MessageBoxImage.None,
            string origin = "Smart DE",
            bool isDanger = false) =>
            Show(null, message, title, buttons, icon, origin, isDanger);
    }
}
