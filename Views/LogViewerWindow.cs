using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    /// <summary>
    /// Built-in live log viewer for %AppData%\GrouvyaDesktop\app.log with
    /// category filtering, auto-refresh, and one-click diagnostics copy.
    /// </summary>
    public sealed class LogViewerWindow : Window
    {
        private readonly Border _root;
        private readonly TextBlock _hdrTitle;
        private readonly TextBox _txtLog;
        private readonly TextBox _txtSearch;
        private readonly ComboBox _cmbFilter;
        private readonly TextBlock _footer;
        private readonly System.Collections.Generic.List<Button> _buttons = new();
        private readonly DispatcherTimer _timer;
        private readonly string _logPath;
        private readonly Action _themeChangedHandler;
        private bool _paused;
        private int _refreshGeneration;

        public LogViewerWindow()
        {
            _logPath = Path.Combine(UserDataPaths.RoamingAppData, "GrouvyaDesktop", "app.log");

            Title = "Smart DE Log Viewer";
            Width = 840;
            Height = 540;
            MinWidth = 540;
            MinHeight = 360;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ContentAwareWindowHelper.Attach(this, preferredWidth: 840, preferredHeight: 540);

            _root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 16),
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16),
                Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.48 }
            };

            var grid = new Grid();
            grid.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, -15, 14, 0), Background = ThemeEngine.BorderBrush, Opacity = 0.4, IsHitTestVisible = false });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var logIcon = new Image
            {
                Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-logs.png")),
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(logIcon, BitmapScalingMode.HighQuality);
            titleRow.Children.Add(logIcon);
            _hdrTitle = new TextBlock
            {
                Text = "App Diagnostics & Live Log",
                FontSize = 18.75,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(_hdrTitle);
            Grid.SetColumn(titleRow, 0);
            header.Children.Add(titleRow);

            var controls = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(controls, 1);
            _txtSearch = new TextBox
            {
                Width = 152,
                Padding = new Thickness(24, 4, 6, 4),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                CaretBrush = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                ToolTip = "Filter log lines by keyword..."
            };
            _txtSearch.TextChanged += (_, _) => RefreshLog();
            var searchHost = new Grid { Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            searchHost.Children.Add(_txtSearch);
            var searchIcon = EmptyStateCard.MakeIcon("fm-search.png", 12);
            searchIcon.HorizontalAlignment = HorizontalAlignment.Left;
            searchIcon.VerticalAlignment = VerticalAlignment.Center;
            searchIcon.Margin = new Thickness(7, 0, 0, 0);
            searchIcon.IsHitTestVisible = false;
            searchHost.Children.Add(searchIcon);
            controls.Children.Add(searchHost);

            var filterHost = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            var filterIcon = EmptyStateCard.MakeIcon("fm-log-filter.png", 13);
            filterIcon.Margin = new Thickness(0, 0, 4, 0);
            filterIcon.VerticalAlignment = VerticalAlignment.Center;
            filterHost.Children.Add(filterIcon);
            _cmbFilter = new ComboBox { Width = 120, Padding = new Thickness(6, 4, 6, 4) };
            foreach (var f in new[] { "All", "Errors", "WiFi", "Bluetooth", "WorkAreaGuard", "Config" })
                _cmbFilter.Items.Add(f);
            _cmbFilter.SelectedIndex = 0;
            _cmbFilter.SelectionChanged += (_, _) => RefreshLog();
            filterHost.Children.Add(_cmbFilter);
            controls.Children.Add(filterHost);

            Button MakeIconBtn(string label, string fmFile)
            {
                var b = MakeBtn("");
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                var img = EmptyStateCard.MakeIcon(fmFile, 12);
                img.Margin = new Thickness(0, 0, 5, 0);
                var tb = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(img);
                sp.Children.Add(tb);
                b.Content = sp;
                return b;
            }

            var btnPause = MakeIconBtn("Pause", "fm-pause.png");
            btnPause.Margin = new Thickness(0, 0, 6, 0);
            btnPause.Click += (_, _) =>
            {
                _paused = !_paused;
                System.Threading.Interlocked.Increment(ref _refreshGeneration);
                if (btnPause.Content is StackPanel sp && sp.Children.Count == 2)
                {
                    if (sp.Children[0] is Image pi) pi.Source = EmptyStateCard.GetIcon(_paused ? "fm-play.png" : "fm-pause.png");
                    if (sp.Children[1] is TextBlock pt) pt.Text = _paused ? "Resume" : "Pause";
                }
                if (!_paused) RefreshLog();
            };
            controls.Children.Add(btnPause);

            var btnCopy = MakeIconBtn("Copy", "fm-copy.png");
            btnCopy.Margin = new Thickness(0, 0, 6, 0);
            btnCopy.Click += (_, _) =>
            {
                if (string.IsNullOrEmpty(_txtLog?.Text)) return;
                try
                {
                    Clipboard.SetText(_txtLog.Text);
                    NotificationService.AddToast("Diagnostics", "Log Copied", "Filtered log lines copied to clipboard.");
                }
                catch (Exception ex) { NotificationService.AddToast("Diagnostics", "Copy failed", ex.Message); }
            };
            controls.Children.Add(btnCopy);

            var btnFolder = MakeIconBtn("Folder", "fm-folder.png");
            btnFolder.Margin = new Thickness(0, 0, 6, 0);
            btnFolder.Click += (_, _) =>
            {
                if (File.Exists(_logPath)) Win32ShellService.Launch("explorer.exe", $"/select,\"{_logPath}\"");
            };
            controls.Children.Add(btnFolder);

            var btnClearLog = MakeIconBtn("Clear", "fm-trash.png");
            btnClearLog.Margin = new Thickness(0, 0, 6, 0);
            btnClearLog.Click += (_, _) =>
            {
                if (EmberMessageDialog.Show(this, "Permanently clear the entire log, including filtered-out entries?",
                    "Clear app log", MessageBoxButton.YesNo, MessageBoxImage.Warning, isDanger: true) != MessageBoxResult.Yes) return;
                try { if (File.Exists(_logPath)) File.WriteAllText(_logPath, ""); RefreshLog(); }
                catch (Exception ex) { NotificationService.AddToast("Diagnostics", "Clear failed", ex.Message); }
            };
            controls.Children.Add(btnClearLog);

            var btnNotepad = MakeIconBtn("Notepad", "fm-notepad.png");
            btnNotepad.Margin = new Thickness(0, 0, 6, 0);
            btnNotepad.Click += (_, _) => { if (File.Exists(_logPath)) Win32ShellService.Launch("notepad.exe", $"\"{_logPath}\""); };
            controls.Children.Add(btnNotepad);

            var btnClose = MakeBtn("");
            btnClose.Content = EmptyStateCard.MakeIcon("fm-close.png", 12);
            btnClose.ToolTip = "Close";
            btnClose.Click += (_, _) => Close();
            controls.Children.Add(btnClose);

            header.Children.Add(controls);
            grid.Children.Add(header);

            _txtLog = new TextBox
            {
                IsReadOnly = true,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
                FontSize = 14.375,
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8)
            };
            Grid.SetRow(_txtLog, 1);
            grid.Children.Add(_txtLog);

            _footer = new TextBlock
            {
                Text = _logPath,
                FontSize = 13.125,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 8, 0, 0)
            };
            Grid.SetRow(_footer, 2);
            grid.Children.Add(_footer);

            _root.Child = grid;
            Content = _root;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += (_, _) => { if (!_paused) RefreshLog(); };
            _themeChangedHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += _themeChangedHandler;
            ApplyTheme();
            Loaded += (_, _) => { RefreshLog(); _timer.Start(); };
            Closed += (_, _) => { System.Threading.Interlocked.Increment(ref _refreshGeneration); _timer.Stop(); ThemeEngine.ThemeChanged -= _themeChangedHandler; };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
            KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: !ThemeEngine.IsClassicRetroMode); };
        }

        private void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            var fg = ThemeEngine.TextBrush;
            var surf = ThemeEngine.SurfaceBrush;
            var bdr = ThemeEngine.BorderBrush;
            _root.Background = ThemeEngine.BlendedBgBrush;
            _root.BorderBrush = bdr;
            _root.BorderThickness = new Thickness(classic ? 2 : 1);
            _root.CornerRadius = new CornerRadius(classic ? 0 : 16);
            _root.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.48 };
            _hdrTitle.Foreground = fg;
            _txtSearch.Background = surf;
            _txtSearch.Foreground = fg;
            _txtSearch.CaretBrush = fg;
            _txtSearch.BorderBrush = bdr;
            _txtLog.Background = surf;
            _txtLog.Foreground = fg;
            _txtLog.BorderBrush = bdr;
            _footer.Foreground = ThemeEngine.TextSecondaryBrush;
            foreach (var b in _buttons)
            {
                b.Background = surf;
                b.Foreground = fg;
                b.BorderBrush = bdr;
            }
            ThemeEngine.ApplyGlassBackdrop(this, rounded: !classic);
        }

        private Button MakeBtn(string text)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(9, 4, 9, 4),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            _buttons.Add(b);
            return b;
        }

        private void RefreshLog()
        {
            int gen = System.Threading.Interlocked.Increment(ref _refreshGeneration);
            string filter = _cmbFilter.SelectedItem?.ToString() ?? "All";
            string q = _txtSearch.Text.Trim();
            string logPath = _logPath;

            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    if (!File.Exists(logPath))
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (gen == System.Threading.Volatile.Read(ref _refreshGeneration) && IsLoaded)
                                _txtLog.Text = "No log file exists yet.";
                        });
                        return;
                    }
                    using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var sr = new StreamReader(fs);
                    System.Collections.Generic.IEnumerable<string> Lines()
                    {
                        while (gen == System.Threading.Volatile.Read(ref _refreshGeneration) && sr.ReadLine() is string line)
                            if (line.Length != 0) yield return line;
                    }

                    var filtered = Lines().Where(l => (filter switch
                    {
                        "Errors" => l.Contains("Exception", StringComparison.OrdinalIgnoreCase)
                                 || l.Contains("FAILED", StringComparison.OrdinalIgnoreCase)
                                 || l.Contains("error", StringComparison.OrdinalIgnoreCase),
                        "WiFi" => l.Contains("WiFi", StringComparison.OrdinalIgnoreCase),
                        "Bluetooth" => l.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase),
                        "WorkAreaGuard" => l.Contains("WorkAreaGuard", StringComparison.OrdinalIgnoreCase),
                        "Config" => l.Contains("Config:", StringComparison.OrdinalIgnoreCase),
                        _ => true
                    }) && (string.IsNullOrEmpty(q) || l.Contains(q, StringComparison.OrdinalIgnoreCase))).TakeLast(250).ToList();

                    int errCount = filtered.Count(l => l.Contains("Exception", StringComparison.OrdinalIgnoreCase) || l.Contains("FAILED", StringComparison.OrdinalIgnoreCase) || l.Contains("error", StringComparison.OrdinalIgnoreCase));
                    string joined = string.Join(Environment.NewLine, filtered);

                    Dispatcher.BeginInvoke(() =>
                    {
                        if (gen != System.Threading.Volatile.Read(ref _refreshGeneration) || !IsLoaded) return;
                        _footer.Text = $"{filtered.Count} lines  •  {errCount} error(s)  •  {logPath}";
                        if (!string.Equals(_txtLog.Text, joined, StringComparison.Ordinal))
                            _txtLog.Text = joined;
                        if (!_paused) _txtLog.ScrollToEnd();
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (IsLoaded && gen == _refreshGeneration) _footer.Text = $"Could not read log: {ex.Message}";
                    });
                }
            });
        }
    }
}
