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
                CornerRadius = new CornerRadius(16),
                Background = ThemeEngine.PanelBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18),
                Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.48 }
            };

            var stack = new StackPanel();
            stack.Children.Add(new Border { Height = 1, Margin = new Thickness(14, -17, 14, 16), Background = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)), IsHitTestVisible = false });
            var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            header.Children.Add(new TextBlock
            {
                Text = "Keyboard Shortcuts & Gestures",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var closeBtn = new Button
            {
                Content = "✕",
                Padding = new Thickness(8, 4, 8, 4),
                HorizontalAlignment = HorizontalAlignment.Right,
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
                if (fLeft.Length > 0) AddSection(left, "Global Hotkeys", fLeft);
                if (fRight.Length > 0) AddSection(right, "Search Prefixes & Gestures", fRight);
            }

            RenderSections("");
            searchBox.TextChanged += (_, _) => RenderSections(searchBox.Text.Trim());
            Loaded += (_, _) => searchBox.Focus();
            root.Child = stack;
            Content = root;

            KeyDown += (_, e) => { if (e.Key == Key.Escape || e.Key == Key.F1) Close(); };
            Deactivated += (_, _) => { try { Close(); } catch { } };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
        }

        private static void AddSection(StackPanel parent, string title, (string Key, string Desc)[] items)
        {
            parent.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.AccentBrush,
                Margin = new Thickness(0, 0, 0, 6)
            });
            foreach (var (k, d) in items)
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = k, FontFamily = (FontFamily)Application.Current.Resources["MonoFont"], FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush });
                var desc = new TextBlock { Text = d, FontSize = 11.5, Foreground = ThemeEngine.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(desc, 1);
                row.Children.Add(desc);
                parent.Children.Add(row);
            }
        }
    }
}
