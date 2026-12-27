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
        private readonly TextBox _txtLog;
        private readonly TextBox _txtSearch;
        private readonly ComboBox _cmbFilter;
        private readonly TextBlock _footer;
        private readonly DispatcherTimer _timer;
        private readonly string _logPath;
        private bool _paused;

        public LogViewerWindow()
        {
            _logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop", "app.log");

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
                CornerRadius = new CornerRadius(16),
                Background = ThemeEngine.PanelBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16),
                Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.48 }
            };

            var grid = new Grid();
            grid.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, -15, 14, 0), Background = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)), IsHitTestVisible = false });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var hdrTitle = new TextBlock
            {
                Text = "App Diagnostics & Live Log",
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            Grid.SetColumn(hdrTitle, 0);
            header.Children.Add(hdrTitle);

            var controls = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Grid.SetColumn(controls, 1);
            _txtSearch = new TextBox
            {
                Width = 140,
                Margin = new Thickness(0, 0, 6, 0),
                Padding = new Thickness(6, 4, 6, 4),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                CaretBrush = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                ToolTip = "Filter log lines by keyword..."
            };
            _txtSearch.TextChanged += (_, _) => RefreshLog();
            controls.Children.Add(_txtSearch);

            _cmbFilter = new ComboBox { Width = 120, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(6, 4, 6, 4) };
            foreach (var f in new[] { "All", "Errors", "WiFi", "Bluetooth", "WorkAreaGuard", "Config" })
                _cmbFilter.Items.Add(f);
            _cmbFilter.SelectedIndex = 0;
            _cmbFilter.SelectionChanged += (_, _) => RefreshLog();
            controls.Children.Add(_cmbFilter);

            var btnPause = MakeBtn("Pause");
            btnPause.Margin = new Thickness(0, 0, 6, 0);
            btnPause.Click += (_, _) =>
            {
                _paused = !_paused;
                btnPause.Content = _paused ? "Resume" : "Pause";
            };
            controls.Children.Add(btnPause);

            var btnCopy = MakeBtn("Copy");
            btnCopy.Margin = new Thickness(0, 0, 6, 0);
            btnCopy.Click += (_, _) =>
            {
                ClipboardService.CopyToClipboard(_txtLog?.Text ?? "");
                NotificationService.AddToast("Diagnostics", "Log Copied", "Filtered log lines copied to clipboard.");
            };
            controls.Children.Add(btnCopy);

            var btnFolder = MakeBtn("Folder");
            btnFolder.Margin = new Thickness(0, 0, 6, 0);
            btnFolder.Click += (_, _) =>
            {
                if (File.Exists(_logPath)) Win32ShellService.Launch("explorer.exe", $"/select,\"{_logPath}\"");
            };
            controls.Children.Add(btnFolder);

            var btnClearLog = MakeBtn("Clear");
            btnClearLog.Margin = new Thickness(0, 0, 6, 0);
            btnClearLog.Click += (_, _) =>
            {
                try { if (File.Exists(_logPath)) File.WriteAllText(_logPath, ""); RefreshLog(); } catch { }
            };
            controls.Children.Add(btnClearLog);

            var btnNotepad = MakeBtn("Notepad");
            btnNotepad.Margin = new Thickness(0, 0, 6, 0);
            btnNotepad.Click += (_, _) => { if (File.Exists(_logPath)) Win32ShellService.Launch("notepad.exe", $"\"{_logPath}\""); };
            controls.Children.Add(btnNotepad);

            var btnClose = MakeBtn("✕");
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
                FontSize = 11.5,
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
                FontSize = 10.5,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 8, 0, 0)
            };
            Grid.SetRow(_footer, 2);
            grid.Children.Add(_footer);

            _root.Child = grid;
            Content = _root;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _timer.Tick += (_, _) => RefreshLog();
            Loaded += (_, _) => { RefreshLog(); _timer.Start(); };
            Closed += (_, _) => _timer.Stop();
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
            KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
        }

        private Button MakeBtn(string text) => new()
        {
            Content = text,
            Padding = new Thickness(9, 4, 9, 4),
            Background = ThemeEngine.SurfaceBrush,
            Foreground = ThemeEngine.TextBrush,
            BorderBrush = ThemeEngine.BorderBrush,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand
        };

        private void RefreshLog()
        {
            try
            {
                if (!File.Exists(_logPath))
                {
                    _txtLog.Text = "No log file exists yet.";
                    return;
                }
                string[] lines;
                using (var fs = new FileStream(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs))
                    lines = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);

                string filter = _cmbFilter.SelectedItem?.ToString() ?? "All";
                string q = _txtSearch.Text.Trim();
                var filtered = lines.Where(l => (filter switch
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
                _footer.Text = $"{filtered.Count} lines  •  {errCount} error(s)  •  {_logPath}";
                _txtLog.Text = string.Join(Environment.NewLine, filtered);
                if (!_paused) _txtLog.ScrollToEnd();
            }
            catch { }
        }
    }
}
