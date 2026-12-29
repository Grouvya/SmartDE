using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Application = System.Windows.Application;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Cursors = System.Windows.Input.Cursors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;
using Orientation = System.Windows.Controls.Orientation;

namespace EmojiFolderIcon.UI
{
    internal sealed class ThemedMessageDialog : Window
    {
        public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;

        private ThemedMessageDialog(
            Window? owner,
            string message,
            string title,
            MessageBoxButton buttons,
            MessageBoxImage icon)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.Height;
            Width = 500;
            ShowInTaskbar = false;
            Topmost = true;
            Title = title;

            Brush bg = Resolve(owner, "WindowBackgroundBrush", "#191B1E");
            Brush surf = Resolve(owner, "SurfaceBrush", "#25282B");
            Brush border = Resolve(owner, "OutlineBrush", "#373B3F");
            Brush fg = Resolve(owner, "TextBrush", "#FAF7EF");
            Brush sec = Resolve(owner, "SecondaryTextBrush", "#B6B8B8");
            Brush accent = Resolve(owner, "AccentBrush", "#FFAD75");
            Brush onAccent = Resolve(owner, "AccentTextBrush", "#101214");
            Brush danger = new SolidColorBrush(Color.FromRgb(0xFF, 0x93, 0x8F));

            string combined = $"{title} {message}";
            bool isDanger = icon == MessageBoxImage.Error
                || combined.Contains("Delete", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("Remove", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("Replace", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("Failed", StringComparison.OrdinalIgnoreCase)
                || combined.Contains("unavailable", StringComparison.OrdinalIgnoreCase);

            var root = new Border
            {
                Background = bg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Margin = new Thickness(14),
                ClipToBounds = true,
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 26, ShadowDepth = 8, Opacity = 0.42 }
            };

            var stack = new StackPanel();
            var content = new StackPanel { Margin = new Thickness(24, 20, 24, 18) };

            var metaRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            metaRow.Children.Add(new TextBlock
            {
                Text = "EMOJI FOLDER ICON",
                FontFamily = new FontFamily("IBM Plex Mono, Cascadia Mono, Consolas"),
                FontSize = 13.75,
                Foreground = sec,
                VerticalAlignment = VerticalAlignment.Center
            });
            var closeGlyph = new TextBlock
            {
                Text = "×",
                FontSize = 22.5,
                Foreground = sec,
                HorizontalAlignment = HorizontalAlignment.Right,
                Cursor = Cursors.Hand
            };
            closeGlyph.MouseLeftButtonUp += (_, _) =>
            {
                Result = DismissResult(buttons);
                try { DialogResult = false; } catch { }
                Close();
            };
            metaRow.Children.Add(closeGlyph);
            content.Children.Add(metaRow);

            var titleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 10)
            };
            string statusData = isDanger
                ? "M 12,4 A 8,8 0 1 0 12,20 A 8,8 0 1 0 12,4 M 12,8.5 V 12.8 M 12,16.1 V 16.3"
                : icon == MessageBoxImage.Warning
                    ? "M 12,4.2 L 20.5,19 H 3.5 Z M 12,9.8 V 13.4 M 12,16.4 V 16.6"
                    : icon == MessageBoxImage.Question
                        ? "M 12,4 A 8,8 0 1 0 12,20 A 8,8 0 1 0 12,4 M 9.8,9.8 C 9.8,8.4 10.8,7.6 12,7.6 C 13.3,7.6 14.3,8.5 14.3,9.7 C 14.3,11 12.2,11.3 12.2,13 M 12.2,16.1 V 16.3"
                        : "M 12,4 A 8,8 0 1 0 12,20 A 8,8 0 1 0 12,4 M 12,11.2 V 16 M 12,8.1 V 8.3";
            Brush statusStroke = isDanger
                ? danger
                : icon == MessageBoxImage.Warning
                    ? new SolidColorBrush(Color.FromRgb(0xE3, 0xC9, 0x80))
                    : icon == MessageBoxImage.Question
                        ? new SolidColorBrush(Color.FromRgb(0x9E, 0xC8, 0xE1))
                        : new SolidColorBrush(Color.FromRgb(0x88, 0xDD, 0xC1));
            var statusCanvas = new Canvas { Width = 24, Height = 24 };
            statusCanvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(statusData),
                Stroke = statusStroke,
                StrokeThickness = 2.0,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            });
            titleRow.Children.Add(new Viewbox
            {
                Width = 18,
                Height = 18,
                Margin = new Thickness(0, 1, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = statusCanvas
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(title) ? "Emoji Folder Icon" : title,
                FontSize = 22.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = isDanger ? danger : fg,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            });
            content.Children.Add(titleRow);

            content.Children.Add(new ScrollViewer
            {
                MaxHeight = 280,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new TextBlock
                {
                    Text = message ?? "",
                    FontSize = 16.25,
                    LineHeight = 23.75,
                    Foreground = sec,
                    TextWrapping = TextWrapping.Wrap
                }
            });
            stack.Children.Add(content);

            stack.Children.Add(new Border { Height = 1, Background = border, Margin = new Thickness(24, 0, 24, 0) });

            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(24, 14, 24, 18)
            };

            var defs = buttons switch
            {
                MessageBoxButton.OKCancel => new List<(string, MessageBoxResult, bool)> { ("Cancel", MessageBoxResult.Cancel, false), ("OK", MessageBoxResult.OK, true) },
                MessageBoxButton.YesNo => new List<(string, MessageBoxResult, bool)> { ("No", MessageBoxResult.No, false), ("Yes", MessageBoxResult.Yes, true) },
                MessageBoxButton.YesNoCancel => new List<(string, MessageBoxResult, bool)> { ("Cancel", MessageBoxResult.Cancel, false), ("No", MessageBoxResult.No, false), ("Yes", MessageBoxResult.Yes, true) },
                _ => new List<(string, MessageBoxResult, bool)> { ("OK", MessageBoxResult.OK, true) }
            };

            for (int i = 0; i < defs.Count; i++)
            {
                var (label, res, primary) = defs[i];
                var btn = new Button
                {
                    Content = label,
                    MinWidth = 100,
                    Padding = new Thickness(16, 7, 16, 7),
                    Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
                    FontSize = 16.25,
                    FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
                    Cursor = Cursors.Hand,
                    Background = primary ? (isDanger ? danger : accent) : surf,
                    Foreground = primary ? onAccent : fg,
                    BorderBrush = primary ? (isDanger ? danger : accent) : border,
                    BorderThickness = new Thickness(1),
                    IsDefault = primary,
                    IsCancel = !primary && buttons != MessageBoxButton.OK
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

            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    Result = DismissResult(buttons);
                    try { DialogResult = false; } catch { }
                    Close();
                }
            };
        }

        private static Brush Resolve(Window? owner, string key, string fallbackHex)
        {
            if (owner?.TryFindResource(key) is Brush b1) return b1;
            if (Application.Current?.TryFindResource(key) is Brush b2) return b2;
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallbackHex));
        }

        private static MessageBoxResult DismissResult(MessageBoxButton buttons) => buttons switch
        {
            MessageBoxButton.OK => MessageBoxResult.OK,
            MessageBoxButton.OKCancel => MessageBoxResult.Cancel,
            MessageBoxButton.YesNo => MessageBoxResult.No,
            MessageBoxButton.YesNoCancel => MessageBoxResult.Cancel,
            _ => MessageBoxResult.Cancel
        };

        public static MessageBoxResult Show(Window? owner, string message, string title = "Emoji Folder Icon", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None)
        {
            if (Application.Current?.Dispatcher == null)
                return MessageBox.Show(message, title, buttons, icon);

            MessageBoxResult Run()
            {
                var dlg = new ThemedMessageDialog(owner, message, title, buttons, icon);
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
                return dlg.Result == MessageBoxResult.None ? DismissResult(buttons) : dlg.Result;
            }

            return Application.Current.Dispatcher.CheckAccess() ? Run() : Application.Current.Dispatcher.Invoke(Run);
        }

        public static MessageBoxResult Show(string message, string title = "Emoji Folder Icon", MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None) =>
            Show(null, message, title, buttons, icon);
    }
}
