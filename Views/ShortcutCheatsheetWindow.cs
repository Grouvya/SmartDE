using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    /// <summary>
    /// Quick-reference cheatsheet modal for Smart DE global hotkeys, mouse
    /// gestures, and Start Menu search prefixes.
    /// </summary>
    public sealed class ShortcutCheatsheetWindow : Window
    {
        public ShortcutCheatsheetWindow()
        {
            Title = "Smart DE Shortcuts & Gestures";
            Width = 620;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ContentAwareWindowHelper.Attach(this);

            var root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 16),
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18),
                Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.48 }
            };

            var stack = new StackPanel();
            stack.Children.Add(new Border { Height = 1, Margin = new Thickness(14, -17, 14, 16), Background = ThemeEngine.BorderBrush, Opacity = 0.4, IsHitTestVisible = false });
            var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var kbIcon = new Image
            {
                Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-keyboard.png")),
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(kbIcon, BitmapScalingMode.HighQuality);
            titleRow.Children.Add(kbIcon);
            var hdrTitle = new TextBlock
            {
                Text = "Keyboard Shortcuts & Gestures",
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(hdrTitle);
            header.Children.Add(titleRow);
            var closeBtn = new Button
            {
                Content = EmptyStateCard.MakeIcon("fm-close.png", 12),
                Padding = new Thickness(8, 5, 8, 5),
                HorizontalAlignment = HorizontalAlignment.Right,
                ToolTip = "Close",
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            closeBtn.Click += (_, _) => Close();
            header.Children.Add(closeBtn);
            stack.Children.Add(header);

            var searchBox = new TextBox
            {
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 10),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                CaretBrush = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                ToolTip = "Filter shortcuts (e.g. ocr, terminal, workspace)..."
            };
            stack.Children.Add(searchBox);

            var cols = new Grid();
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var hk = ConfigService.Current.Hotkeys;
            var leftItems = new[]
            {
                (hk.StartSearch, "Open Menu & Search"),
                (hk.Terminal, "Toggle Dropdown Terminal"),
                (hk.QuickSettings, "Open Quick Settings"),
                (hk.WindowSwitcher, "Window Switcher"),
                (hk.Clipboard, "Clipboard History"),
                (hk.ColorPicker, "Color Picker & Pixel Ruler"),
                (hk.AlwaysOnTop, "Pin Active Window Top"),
                (hk.AutoTile, "Toggle Auto-Tiling"),
                (hk.RunDialog, "Run Dialog")
            };
            var rightItems = new[]
            {
                ("=2+2*10", "Quick Math / Unit Calc"),
                ("g <query>", "Web Search"),
                ("> <cmd>", "Run Quick Script / Shell"),
                (";alias", "Expand Text Snippet"),
                ("Scroll Vol", "Adjust Master Volume ±4%"),
                ("Mid-Click Vol", "Mute / Unmute Audio"),
                ("Scroll WS Pill", "Switch Workspace"),
                ("Ctrl+Click Pick", "Set Smart DE Accent Color")
            };

            var left = new StackPanel();
            var right = new StackPanel();
            Grid.SetColumn(right, 2);
            cols.Children.Add(left);
            cols.Children.Add(right);
            stack.Children.Add(cols);

            void RenderSections(string q)
            {
                left.Children.Clear();
                right.Children.Clear();
                var fLeft = string.IsNullOrWhiteSpace(q) ? leftItems
                    : Array.FindAll(leftItems, i => i.Item1.Contains(q, StringComparison.OrdinalIgnoreCase) || i.Item2.Contains(q, StringComparison.OrdinalIgnoreCase));
                var fRight = string.IsNullOrWhiteSpace(q) ? rightItems
                    : Array.FindAll(rightItems, i => i.Item1.Contains(q, StringComparison.OrdinalIgnoreCase) || i.Item2.Contains(q, StringComparison.OrdinalIgnoreCase));
                if (fLeft.Length > 0) AddSection(left, "Global Hotkeys", "fm-keyboard.png", fLeft);
                if (fRight.Length > 0) AddSection(right, "Search Prefixes & Gestures", "fm-sparkles.png", fRight);
                if (fLeft.Length == 0 && fRight.Length == 0)
                    left.Children.Add(EmptyStateCard.Create("No matching shortcuts", "Try a shorter search term.", "⌨", new Thickness(0, 8, 0, 8)));
            }

            RenderSections("");
            searchBox.TextChanged += (_, _) => RenderSections(searchBox.Text.Trim());
            Action themeHandler = () => Dispatcher.BeginInvoke(() =>
            {
                root.Background = ThemeEngine.BlendedBgBrush;
                root.BorderBrush = ThemeEngine.BorderBrush;
                hdrTitle.Foreground = ThemeEngine.TextBrush;
                closeBtn.Background = ThemeEngine.SurfaceBrush;
                closeBtn.Foreground = ThemeEngine.TextBrush;
                closeBtn.BorderBrush = ThemeEngine.BorderBrush;
                searchBox.Background = ThemeEngine.SurfaceBrush;
                searchBox.Foreground = ThemeEngine.TextBrush;
                searchBox.CaretBrush = ThemeEngine.TextBrush;
                searchBox.BorderBrush = ThemeEngine.BorderBrush;
                RenderSections(searchBox.Text.Trim());
            });
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) => ThemeEngine.ThemeChanged -= themeHandler;
            Loaded += (_, _) => searchBox.Focus();
            root.Child = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Content = root;

            KeyDown += (_, e) => { if (e.Key == Key.Escape || e.Key == Key.F1) Close(); };
            Deactivated += (_, _) => { try { Close(); } catch { } };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
        }

        private static void AddSection(StackPanel parent, string title, string iconFile, (string Key, string Desc)[] items)
        {
            var hdrRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var hdrIcon = EmptyStateCard.MakeIcon(iconFile, 13);
            hdrIcon.Margin = new Thickness(0, 0, 6, 0);
            hdrRow.Children.Add(hdrIcon);
            hdrRow.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.AccentBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            parent.Children.Add(hdrRow);
            foreach (var (k, d) in items)
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = k, FontFamily = (FontFamily)Application.Current.Resources["MonoFont"], FontSize = 13.75, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush });
                var desc = new TextBlock { Text = d, FontSize = 14.375, Foreground = ThemeEngine.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(desc, 1);
                row.Children.Add(desc);
                parent.Children.Add(row);
            }
        }
    }
}
