using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public class CommandPaletteWindow : Window
    {
        private readonly List<(string Title, string Category, Action Run)> _commands = new();
        private List<(string Title, string Category, Action Run)> _filtered = new();
        private List<Models.RunningWindowInfo> _cachedWindows = new();
        private readonly TextBox _txtSearch;
        private readonly ListBox _list;
        private readonly Border _emptyCard;
        private readonly Border _root;

        public CommandPaletteWindow()
        {
            Title = "Smart DE Command Palette";
            Width = 734;
            Height = 552;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;
            FontFamily = new FontFamily("Inter, Segoe UI Variable Text, Segoe UI");

            _root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 16),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14),
                Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.48 }
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var searchRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var paletteIcon = new Image
            {
                Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-palette.png")),
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(paletteIcon, BitmapScalingMode.HighQuality);
            searchRow.Children.Add(paletteIcon);

            _txtSearch = new TextBox
            {
                FontSize = 17.5,
                Padding = new Thickness(10, 7, 10, 7),
                BorderThickness = new Thickness(1),
                ToolTip = "Type a Smart DE command • Enter to run • Esc to close"
            };
            _txtSearch.TextChanged += (_, _) => Filter(_txtSearch.Text);
            _txtSearch.PreviewKeyDown += OnKeyDown;
            Grid.SetColumn(_txtSearch, 1);
            searchRow.Children.Add(_txtSearch);
            grid.Children.Add(searchRow);

            _list = new ListBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            _list.MouseDoubleClick += (_, e) =>
            {
                if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
                    ItemsControl.ContainerFromElement(_list, source) is ListBoxItem { IsSelected: true })
                    RunSelected();
            };
            _list.PreviewKeyDown += OnKeyDown;
            Grid.SetRow(_list, 1);
            grid.Children.Add(_list);

            _emptyCard = EmptyStateCard.Create(
                "No matching commands",
                "Try a different search, or type \">\" for quick system actions.",
                "⌕",
                new Thickness(4, 18, 4, 0));
            _emptyCard.VerticalAlignment = VerticalAlignment.Top;
            _emptyCard.Visibility = Visibility.Collapsed;
            Grid.SetRow(_emptyCard, 1);
            grid.Children.Add(_emptyCard);

            var footerHint = new TextBlock
            {
                Text = "↑ ↓  Select      Enter  Run      Esc  Close",
                FontSize = 14.375,
                Margin = new Thickness(4, 10, 0, 0)
            };
            footerHint.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextSecondaryBrush");
            Grid.SetRow(footerHint, 2);
            grid.Children.Add(footerHint);

            _root.Child = grid;
            Content = _root;

            ContentAwareWindowHelper.Attach(this, preferredWidth: 734, preferredHeight: 552);
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: !ThemeEngine.IsClassicRetroMode); };
            Deactivated += (_, _) => { if (IsVisible) Hide(); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            Action themeHandler = () => Dispatcher.BeginInvoke(() => { ApplyTheme(); if (IsVisible) Filter(_txtSearch.Text); });
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) => ThemeEngine.ThemeChanged -= themeHandler;
            ApplyTheme();
        }

        public void RegisterCommand(string title, string category, Action run)
            => _commands.Add((title, category, run));

        public void OpenPalette()
        {
            ApplyTheme();
            try { _cachedWindows = Win32ShellService.GetOpenWindows(includeIcons: false); } catch { _cachedWindows = new(); }
            _txtSearch.Text = "";
            Filter("");
            ContentAwareWindowHelper.KeepInsideWorkArea(this);
            Show();
            UiAnimationHelper.AnimatePopIn(this, 140);
            Activate();
            _txtSearch.Focus();
        }

        private void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            _root.Background = ThemeEngine.BlendedBgBrush;
            _root.BorderBrush = ThemeEngine.BorderBrush;
            _root.BorderThickness = new Thickness(classic ? 2 : 1);
            _root.CornerRadius = new CornerRadius(classic ? 0 : 16);
            _root.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.48 };
            _txtSearch.Background = ThemeEngine.SurfaceBrush;
            _txtSearch.Foreground = ThemeEngine.TextBrush;
            _txtSearch.CaretBrush = ThemeEngine.TextBrush;
            _txtSearch.BorderBrush = ThemeEngine.AccentBrush;
        }

        private void Filter(string q)
        {
            string s = q.Trim();
            var all = new List<(string Title, string Category, Action Run)>(_commands);
            foreach (var w in _cachedWindows)
            {
                if (w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase)) continue;
                var hwnd = w.Hwnd;
                all.Add(($"Switch to: {w.Title}", w.ProcessName, () => Win32ShellService.FocusWindow(hwnd)));
            }
            foreach (var qs in ConfigService.Current.QuickScripts)
            {
                var sc = qs;
                all.Add(($"Run Script: {sc.Name}", $"Script ({sc.Shell})", () => SearchActionService.RunQuickScript(sc.Shell, sc.Command)));
            }
            foreach (var snap in ConfigService.Current.WorkspaceSnapshots)
            {
                var sp = snap;
                all.Add(($"Snapshot: {sp.Name}", "Layout", () =>
                {
                    _ = WorkspaceLayoutService.RestoreAsync(sp);
                }));
            }

            _filtered = string.IsNullOrEmpty(s)
                ? all
                : all.Where(c => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(t =>
                                     c.Title.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                                     c.Category.Contains(t, StringComparison.OrdinalIgnoreCase)))
                     .OrderBy(c => c.Title.Equals(s, StringComparison.OrdinalIgnoreCase) ? 0
                                 : c.Title.StartsWith(s, StringComparison.OrdinalIgnoreCase) ? 1
                                 : c.Title.Contains(s, StringComparison.OrdinalIgnoreCase) ? 2 : 3)
                     .ToList();

            if (!string.IsNullOrEmpty(s))
            {
                // Hex color evaluator (#RRGGBB)
                // Without '#', require a digit so words like "facade" still find commands.
                if (System.Text.RegularExpressions.Regex.IsMatch(s, "^(#[0-9a-fA-F]{6}|(?=[a-fA-F]*[0-9])[0-9a-fA-F]{6})$"))
                {
                    string hex = s.StartsWith('#') ? s.ToUpperInvariant() : "#" + s.ToUpperInvariant();
                    try
                    {
                        var col = (Color)ColorConverter.ConvertFromString(hex);
                        string rgb = $"rgb({col.R}, {col.G}, {col.B})";
                        _filtered.Insert(0, ($"{hex}  →  {rgb}", "Copy RGB Color", () =>
                        {
                            if (ClipboardService.CopyToClipboard(rgb))
                                NotificationService.AddToast("Command Palette", "Color Copied", rgb);
                            else
                                NotificationService.AddToast("Command Palette", "Copy Failed", "The clipboard is in use by another app. Try again.");
                        }));
                    }
                    catch { }
                }
                // Quick math evaluator
                else if (s.Any(char.IsDigit) && !s.StartsWith('>') && SearchActionService.EvaluateQuickAction(s) is { IsCopyAction: true } calc &&
                         calc.Title.StartsWith('='))
                {
                    string ans = calc.CopyValue;
                    _filtered.Insert(0, (calc.Title, "Calculator (Copy)", () =>
                    {
                        if (ClipboardService.CopyToClipboard(ans))
                            NotificationService.AddToast("Calculator", "Result Copied", $"{s} {calc.Title}");
                        else
                            NotificationService.AddToast("Calculator", "Copy Failed", "The clipboard is in use by another app. Try again.");
                    }));
                }

                // Quick '>' system commands
                if (s.StartsWith(">"))
                {
                    string cmd = s.TrimStart('>').Trim().ToLowerInvariant();
                    var quickCmds = new List<(string Key, string Title, string Cat, Action Run)>
                    {
                        ("lock", ">lock — Lock Windows Screen", "System", () => Win32ShellService.LockScreen()),
                        ("restart", ">restart — Restart PC", "Power", () =>
                        {
                            if (ConfirmAction("Restart Windows?", "Save your work before continuing. Windows will restart immediately."))
                                Win32ShellService.Restart();
                        }),
                        ("sleep", ">sleep — Put PC to Sleep", "Power", () => Win32ShellService.Sleep()),
                        ("theme dark", ">theme dark — Switch to Dark Theme", "Theme", () => { ConfigService.Current.UseCustomColors = false; ConfigService.Current.ThemeName = "Dark"; ConfigService.Save(); ThemeEngine.SetCustomColors(false); ThemeEngine.SetTheme("Dark"); }),
                        ("theme light", ">theme light — Switch to Light Theme", "Theme", () => { ConfigService.Current.UseCustomColors = false; ConfigService.Current.ThemeName = "Light"; ConfigService.Save(); ThemeEngine.SetCustomColors(false); ThemeEngine.SetTheme("Light"); }),
                        ("files", ">files — Open Built-in File Manager (Smart DE Files)", "Shell", () => (System.Windows.Application.Current as App)?.OpenFileManager()),
                        ("this pc", ">this pc — Open This PC & Drives in Smart DE Files", "Shell", () => (System.Windows.Application.Current as App)?.OpenFileManager(FileManagerWindow.ThisPcPath)),
                        ("bin", ">bin — Open Recycle Bin", "Shell", () => Win32ShellService.Launch("explorer.exe", "shell:RecycleBinFolder")),
                        ("settings", ">settings — Open Windows Settings", "System", () => Win32ShellService.OpenWindowsSettings()),
                        ("cascade", ">cascade — Cascade Open Windows", "Windows", () => Win32ShellService.CascadeStackWindows(Win32ShellService.GetOpenWindows())),
                        ("tile", ">tile — Grid Tile Open Windows", "Windows", () => Win32ShellService.TileWindowsGrid(Win32ShellService.GetOpenWindows())),
                        ("clean temp", ">clean temp — Clean Temporary Files", "Storage", () =>
                        {
                            if (!ConfirmAction("Clean temporary files?", "Permanently delete temporary files older than 24 hours from your user and Windows temp folders?")) return;
                            NotificationService.AddToast("Cleanup", "Cleaning Temp...", "Removing temporary files in background...");
                            _ = System.Threading.Tasks.Task.Run(() =>
                            {
                                var (n, b) = StorageCleanupService.CleanTempFiles();
                                NotificationService.AddToast("Cleanup", "Temp Cleaned", $"Deleted {n} item(s), freed {StorageCleanupService.FormatBytes(b)}.");
                            });
                        }),
                        ("timer 5m", ">timer 5m — 5 Minute Countdown", "Timer", () => StartQuickTimer(5)),
                        ("timer 15m", ">timer 15m — 15 Minute Countdown", "Timer", () => StartQuickTimer(15)),
                        ("timer 25m", ">timer 25m — 25 Minute Countdown", "Timer", () => StartQuickTimer(25))
                    };
                    var matches = quickCmds.Where(x => x.Key.Contains(cmd))
                        .OrderByDescending(x => x.Key == cmd)
                        .ThenByDescending(x => x.Key.StartsWith(cmd, StringComparison.Ordinal))
                        .Select(x => (x.Title, x.Cat, x.Run));
                    _filtered.InsertRange(0, matches);

                    if (cmd.StartsWith("clip"))
                    {
                        foreach (var clip in ClipboardService.GetHistory().Where(c => !c.IsImage && !string.IsNullOrWhiteSpace(c.Text)).Take(5).Reverse())
                        {
                            string txt = clip.Text;
                            string prev = ClipboardService.Preview(txt, 52);
                            _filtered.Insert(0, (prev, "Clipboard", () =>
                            {
                                if (ClipboardService.CopyToClipboard(txt))
                                    NotificationService.AddToast("Command Palette", "Copied", prev);
                                else
                                    NotificationService.AddToast("Command Palette", "Copy Failed", "The clipboard is in use by another app. Try again.");
                            }));
                        }
                    }
                }
            }

            _list.Items.Clear();
            foreach (var c in _filtered)
            {
                string rowIcon = c.Category switch
                {
                    "System" => "fm-props.png",
                    "Power" => "fm-power.png",
                    "Theme" => "fm-palette.png",
                    "Shell" => "fm-folder.png",
                    "Windows" => "fm-windows.png",
                    "Storage" => "fm-drive.png",
                    "Timer" => "fm-timer.png",
                    "Clipboard" => "fm-copy.png",
                    "Copy RGB Color" => "fm-palette.png",
                    "Calculator (Copy)" => "fm-calc.png",
                    _ => "fm-run.png"
                };
                var row = new Grid { Margin = new Thickness(4, 5, 4, 5) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var iconImg = EmptyStateCard.MakeIcon(rowIcon, 15);
                iconImg.Margin = new Thickness(0, 0, 9, 0);
                row.Children.Add(iconImg);
                var titleTb = new TextBlock { Text = c.Title, FontSize = 15.625, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(titleTb, 1);
                row.Children.Add(titleTb);
                var catPill = new Border
                {
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 6),
                    Background = c.Category is "Power" ? ThemeEngine.DangerTintBrush
                               : c.Category is "Timer" or "Calculator (Copy)" ? ThemeEngine.SuccessTintBrush
                               : ThemeEngine.InfoTintBrush,
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(12, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = c.Category,
                        FontSize = 12.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = c.Category is "Power" ? ThemeEngine.DangerBrush
                                   : c.Category is "Timer" or "Calculator (Copy)" ? ThemeEngine.SuccessBrush
                                   : ThemeEngine.InfoBrush
                    }
                };
                Grid.SetColumn(catPill, 2);
                row.Children.Add(catPill);
                _list.Items.Add(row);
            }
            if (_list.Items.Count > 0)
            {
                _list.SelectedIndex = 0;
                _list.Visibility = Visibility.Visible;
                _emptyCard.Visibility = Visibility.Collapsed;
            }
            else
            {
                _list.Visibility = Visibility.Collapsed;
                _emptyCard.Visibility = Visibility.Visible;
            }
        }

        private static bool ConfirmAction(string title, string message) =>
            EmberMessageDialog.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning,
                origin: "Command Palette", isDanger: true) == MessageBoxResult.Yes;

        private static void StartQuickTimer(int minutes)
        {
            NotificationService.AddToast("Timer Started", $"{minutes}m Countdown", $"Will alert in {minutes} minute(s).");
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                await System.Threading.Tasks.Task.Delay(TimeSpan.FromMinutes(minutes));
                try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
                NotificationService.AddPriorityToast("Timer Finished", $"{minutes}m Countdown Done!", "Time's up.");
            });
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
            else if (e.Key == Key.Enter) { e.Handled = true; if (!e.IsRepeat) RunSelected(); }
            else if (e.Key == Key.Down && _list.Items.Count > 0)
            {
                _list.SelectedIndex = (_list.SelectedIndex + 1) % _list.Items.Count;
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
            }
            else if (e.Key == Key.Up && _list.Items.Count > 0)
            {
                _list.SelectedIndex = (_list.SelectedIndex - 1 + _list.Items.Count) % _list.Items.Count;
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
            }
        }

        private void RunSelected()
        {
            int idx = _list.SelectedIndex;
            if (idx < 0 || idx >= _filtered.Count) return;
            var action = _filtered[idx].Run;
            Hide();
            try { action(); }
            catch (Exception ex)
            {
                AppLog.Write($"Command Palette action failed: {ex}");
                NotificationService.AddToast("Command Palette", "Command failed", ex.Message);
            }
        }
    }
}
