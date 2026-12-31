using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class DesktopWidgetsWindow : Window
    {
        private const double ReadabilityFontScale = 1.25;
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private readonly DispatcherTimer _swTimer;
        private readonly DispatcherTimer _widgetInfoTimer;
        private readonly DispatcherTimer _positionSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
        private readonly DispatcherTimer _stickySaveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
        private bool _stickySavePending;
        private string _lastPingResult = "-- ms";
        private bool _positionReady = false;
        private int _elapsedSeconds = 0;
        private bool _swRunning = false;
        private bool _loading = true;
        private bool _pomodoroActive;
        private bool _pomodoroWorkPhase = true;
        private int _pomodoroSessionsCompleted;
        private bool _compactMode = ConfigService.Current.WidgetsCompactMode;
        private int _workspaceIndex = 1;
        private bool _systemSampleInFlight;
        private DateTime _lastSystemSampleUtc = DateTime.MinValue;
        private DateTime _lastPingUtc = DateTime.MinValue;
        private DateTime _lastWeatherRefreshUtc = DateTime.MinValue;
        private DateTime _lastStorageRefreshUtc = DateTime.MinValue;
        private double _floatingHeight = 680;
        private double _floatingWidth = 365;
        private readonly Dictionary<string, string> _customWidgetOutputs = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _customWidgetLastRun = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FrameworkElement> _widgetCards = new(StringComparer.OrdinalIgnoreCase);

        public event Action? ReservedAreaChanged;

        public DesktopWidgetsWindow()
        {
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this, managesOwnBounds: () => ConfigService.Current.WidgetsPanelDockSide != "None",
                onDisplayChanged: ApplyDockPlacement);
            Closing += (_, e) =>
            {
                FlushStickyNoteSave();
                if (!App.IsShuttingDown) { e.Cancel = true; Hide(); }
            };
            Deactivated += (_, _) => FlushStickyNoteSave();
            _stickySaveTimer.Tick += (_, _) => FlushStickyNoteSave();
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: true);
                RestoreWidgetPosition();
                PlaceAboveDesktopIcons();
                _positionReady = true;
            };
            MouseLeftButtonDown += (_, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed &&
                    !ConfigService.Current.WidgetsPanelPinned &&
                    ConfigService.Current.WidgetsPanelDockSide == "None" &&
                    IsHeaderDragSource(e.OriginalSource as DependencyObject))
                    try { DragMove(); } catch { }
            };
            LocationChanged += (_, _) =>
            {
                if (!_positionReady || ConfigService.Current.WidgetsPanelDockSide != "None") return;
                _positionSaveTimer.Stop();
                _positionSaveTimer.Start();
            };
            SizeChanged += (_, _) =>
            {
                if (!_positionReady) return;
                if (ConfigService.Current.WidgetsPanelDockSide != "None")
                {
                    _positionSaveTimer.Stop();
                    _positionSaveTimer.Start();
                    return;
                }
                if (!_compactMode && !_applyingFloatingSize)
                {
                    _floatingWidth = Width;
                    _floatingHeight = Height;
                }
                _positionSaveTimer.Stop();
                _positionSaveTimer.Start();
            };

            if (ConfigService.Current.StickyNotes == null || ConfigService.Current.StickyNotes.Count < 3)
                ConfigService.Current.StickyNotes = new() { ConfigService.Current.StickyNoteText, "", "" };
            else if (string.IsNullOrEmpty(ConfigService.Current.StickyNotes[0]) && !string.IsNullOrEmpty(ConfigService.Current.StickyNoteText))
                ConfigService.Current.StickyNotes[0] = ConfigService.Current.StickyNoteText;

            int noteIdx = Math.Clamp(ConfigService.Current.ActiveStickyNoteIndex, 0, 2);
            TxtStickyNote.Text = ConfigService.Current.StickyNotes[noteIdx];
            TxtStickyNote.FontSize = Math.Clamp(ConfigService.Current.StickyNoteFontSize, 9, 24) * ReadabilityFontScale;
            _loading = false;

            _positionSaveTimer.Tick += (_, _) =>
            {
                _positionSaveTimer.Stop();
                if (ConfigService.Current.WidgetsPanelDockSide != "None")
                {
                    ConfigService.Current.WidgetsPanelWidth = Math.Clamp(Width, 280, 520);
                    ConfigService.Save();
                    ReservedAreaChanged?.Invoke();
                    return;
                }
                ConfigService.Current.WidgetsPanelLeft = Left;
                ConfigService.Current.WidgetsPanelTop = Top;
                if (ConfigService.Current.WidgetsPanelDockSide == "None")
                {
                    if (!_compactMode)
                    {
                        ConfigService.Current.WidgetsPanelWidth = Width;
                        ConfigService.Current.WidgetsPanelHeight = Height;
                        _floatingWidth = Width;
                        _floatingHeight = Height;
                    }
                }
                ConfigService.Save();
            };

            BuildNoteColorDots();
            RegisterWidgetCards();
            PopulateWidgetLayouts();
            ApplyTheme();
            UpdatePinUi();
            UpdateDockUi();
            ApplyWidgetLayout();
            Action themeHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) =>
            {
                ThemeEngine.ThemeChanged -= themeHandler;
                _swTimer?.Stop();
                _widgetInfoTimer?.Stop();
                _positionSaveTimer.Stop();
                _stickySaveTimer.Stop();
            };

            _swTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _swTimer.Tick += (_, _) =>
            {
                // Count real elapsed time; dispatcher ticks drift.
                int step = (int)Math.Min(int.MaxValue / 2, (Environment.TickCount64 - _swAnchorMs) / 1000);
                if (step <= 0) return;
                _swAnchorMs += step * 1000L;
                if (_countdownMode)
                {
                    _elapsedSeconds = Math.Max(0, _elapsedSeconds - step);
                    TxtTimer.Text = $"{_elapsedSeconds / 60:00}:{_elapsedSeconds % 60:00}";
                    if (_elapsedSeconds == 0)
                    {
                        try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
                        if (_pomodoroActive)
                        {
                            if (_pomodoroWorkPhase)
                            {
                                _pomodoroSessionsCompleted++;
                                _pomodoroWorkPhase = false;
                                int breakMinutes = _pomodoroSessionsCompleted % 4 == 0 ? 15 : 5;
                                _elapsedSeconds = breakMinutes * 60;
                                TxtFocusStatus.Text = $"Break · {breakMinutes} min";
                                NotificationService.AddPriorityToast("Focus Session", "Focus Complete", $"Take a {breakMinutes} minute break.");
                            }
                            else
                            {
                                _pomodoroWorkPhase = true;
                                _elapsedSeconds = 25 * 60;
                                TxtFocusStatus.Text = $"Focus {_pomodoroSessionsCompleted + 1} · 25 min";
                                NotificationService.AddPriorityToast("Focus Session", "Break Finished", "Your next 25 minute session is ready.");
                            }
                            _swAnchorMs = Environment.TickCount64;
                            TxtTimer.Text = $"{_elapsedSeconds / 60:00}:{_elapsedSeconds % 60:00}";
                        }
                        else
                        {
                            _swTimer.Stop();
                            _swRunning = false;
                            _swAutoStarted = false;
                            _countdownMode = false;
                            IconTimerToggle.Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-play.png"));
                            TxtFocusStatus.Text = "Timer complete";
                            NotificationService.AddPriorityToast("Desktop Timer", "Time's Up!", "Countdown reached 00:00.");
                        }
                    }
                }
                else
                {
                    _elapsedSeconds += step;
                    TxtTimer.Text = $"{_elapsedSeconds / 60:00}:{_elapsedSeconds % 60:00}";
                    TxtFocusStatus.Text = "Stopwatch running";
                }
            };

            _widgetInfoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _widgetInfoTimer.Tick += (_, _) =>
            {
                UpdateWidgetInfo();
                RefreshCustomWidgetsAsync();
                _ = RefreshWeatherWidgetAsync(force: false);
                RefreshStorageWidgetAsync(force: false);
            };
            Action weatherChanged = () => Dispatcher.BeginInvoke(() =>
            {
                _lastWeatherRefreshUtc = DateTime.UtcNow;
                if (IsVisible) ApplyWeatherSnapshot(WeatherService.Current);
            });
            WeatherService.Changed += weatherChanged;
            Closed += (_, _) => WeatherService.Changed -= weatherChanged;
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    PlaceAboveDesktopIcons();
                    UpdateWidgetInfo();
                    _ = RefreshWeatherWidgetAsync(force: false);
                    RefreshStorageWidgetAsync(force: false);
                    RefreshCustomWidgetsAsync(force: true);
                    _widgetInfoTimer.Start();
                }
                else _widgetInfoTimer.Stop();
            };
        }

        private bool IsHeaderDragSource(DependencyObject? source)
        {
            while (source != null && source != WidgetHeader)
            {
                if (source is ButtonBase or TextBox or ComboBox) return false;
                try { source = VisualTreeHelper.GetParent(source); }
                catch { return false; }
            }
            return source == WidgetHeader;
        }

        private bool _applyingFloatingSize;

        private void ApplyFloatingSize()
        {
            // SizeChanged fires on the first assignment and would otherwise overwrite the other dimension.
            _applyingFloatingSize = true;
            try
            {
                Width = _compactMode ? 330 : Math.Clamp(_floatingWidth, MinWidth, Math.Max(MinWidth, 520));
                Height = _compactMode ? 390 : Math.Clamp(_floatingHeight, MinHeight, Math.Max(MinHeight, 1400));
                if (_positionReady) ContentAwareWindowHelper.KeepInsideWorkArea(this);
            }
            finally { _applyingFloatingSize = false; }
        }

        private void BtnWidgetCompact_Click(object sender, RoutedEventArgs e)
        {
            if (ConfigService.Current.WidgetsPanelDockSide != "None") return;
            _compactMode = !_compactMode;
            ConfigService.Current.WidgetsCompactMode = _compactMode;
            ConfigService.Save();
            ApplyFloatingSize();
            WidgetCardsScroll.ScrollToTop();
            BtnWidgetCompact.Background = _compactMode ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
            BtnWidgetCompact.Foreground = _compactMode ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            BtnWidgetCompact.ToolTip = _compactMode ? "Return to regular widget size" : "Toggle compact size";
        }

        private static readonly string[] DefaultWidgetOrder =
        {
            "Weather", "Focus", "Today", "Notes", "Media", "Stats", "Hardware", "Storage", "Battery", "Workspace", "Custom"
        };

        private static readonly Dictionary<string, string> WidgetTitles = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Focus"] = "Focus session", ["Media"] = "Now playing", ["Stats"] = "Clock, system and calculator",
            ["Weather"] = "Weather", ["Hardware"] = "Hardware snapshot", ["Storage"] = "Storage",
            ["Battery"] = "Battery", ["Workspace"] = "Workspace", ["Today"] = "Today and tasks",
            ["Notes"] = "Sticky notes", ["Custom"] = "Custom command widgets"
        };

        private void RegisterWidgetCards()
        {
            _widgetCards.Clear();
            _widgetCards["Focus"] = FocusCard;
            _widgetCards["Media"] = MediaCard;
            _widgetCards["Stats"] = StatsStrip;
            _widgetCards["Weather"] = WeatherCard;
            _widgetCards["Hardware"] = HardwareCard;
            _widgetCards["Storage"] = StorageCard;
            _widgetCards["Battery"] = BatteryCard;
            _widgetCards["Workspace"] = WorkspaceCard;
            _widgetCards["Today"] = TodayCard;
            _widgetCards["Notes"] = NotesCard;
            _widgetCards["Custom"] = CustomWidgetsSection;
        }

        private void ApplyWidgetLayout()
        {
            var configured = ConfigService.Current.WidgetOrder;
            var orderedKeys = configured.Where(_widgetCards.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (string key in DefaultWidgetOrder)
                if (!orderedKeys.Contains(key, StringComparer.OrdinalIgnoreCase)) orderedKeys.Add(key);

            WidgetCardsHost.Children.Clear();
            foreach (string key in orderedKeys)
            {
                if (!_widgetCards.TryGetValue(key, out var card)) continue;
                card.Visibility = ConfigService.Current.WidgetVisibility.GetValueOrDefault(key, true) ? Visibility.Visible : Visibility.Collapsed;
                WidgetCardsHost.Children.Add(card);
            }
            ConfigService.Current.WidgetOrder = orderedKeys;
            UpdateBatteryCard();
        }

        private void BtnWidgetOptions_Click(object sender, RoutedEventArgs e)
        {
            WidgetOptionsPopup.PlacementTarget = BtnWidgetOptions;
            WidgetOptionsPopup.HorizontalOffset = (ConfigService.Current.WidgetsPanelDockSide == "Left" || Left < 340) ? 0 : -320;
            ChkWidgetIconPhobic.IsChecked = ConfigService.Current.WidgetsIconPhobic;
            TxtWidgetPingTarget.Text = ConfigService.Current.WidgetPingTarget;
            int pingSeconds = ConfigService.Current.WidgetPingIntervalSeconds;
            CmbWidgetPingInterval.SelectedItem = CmbWidgetPingInterval.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => int.TryParse(item.Tag?.ToString(), out int value) && value == pingSeconds)
                ?? CmbWidgetPingInterval.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag?.ToString() == "30");
            WidgetOptionsPopup.IsOpen = true;
            BuildWidgetOptions();
            PopulateWidgetLayouts();
            UpdateDockUi();
        }

        private void BtnSavePingSettings_Click(object sender, RoutedEventArgs e)
        {
            string target = (TxtWidgetPingTarget.Text ?? "").Trim();
            if (target.Length > 255 || target.Any(char.IsWhiteSpace) ||
                (!string.IsNullOrEmpty(target) && Uri.CheckHostName(target) == UriHostNameType.Unknown))
            {
                NotificationService.AddToast("Widgets", "Invalid Ping Target", "Enter a hostname or IP address, or leave it blank to disable ping.");
                return;
            }
            ConfigService.Current.WidgetPingTarget = target;
            ConfigService.Current.WidgetPingIntervalSeconds = int.TryParse((CmbWidgetPingInterval.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int seconds)
                ? Math.Clamp(seconds, 10, 300) : 30;
            _lastPingUtc = DateTime.MinValue;
            ConfigService.Save();
            NotificationService.AddToast("Widgets", "Network Probe Saved", string.IsNullOrWhiteSpace(target) ? "Ping disabled." : $"Ping {target} every {ConfigService.Current.WidgetPingIntervalSeconds} seconds.");
        }

        private void BuildWidgetOptions()
        {
            WidgetOptionsList.Children.Clear();
            for (int i = 0; i < ConfigService.Current.WidgetOrder.Count; i++)
            {
                string key = ConfigService.Current.WidgetOrder[i];
                if (!_widgetCards.ContainsKey(key)) continue;
                var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var check = new CheckBox
                {
                    Content = WidgetTitles.GetValueOrDefault(key, key),
                    IsChecked = ConfigService.Current.WidgetVisibility.GetValueOrDefault(key, true),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(3, 3, 3, 3),
                    ToolTip = $"Show or hide {WidgetTitles.GetValueOrDefault(key, key)}"
                };
                System.Windows.Automation.AutomationProperties.SetName(check, $"Show {WidgetTitles.GetValueOrDefault(key, key)} widget");
                check.Checked += (_, _) => SetWidgetVisible(key, true);
                check.Unchecked += (_, _) => SetWidgetVisible(key, false);
                row.Children.Add(check);

                var arrows = new StackPanel { Orientation = Orientation.Horizontal };
                var up = new Button { Content = EmptyStateCard.MakeIcon("fm-arrow-up.png", 11), Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(1), IsEnabled = i > 0, ToolTip = "Move widget up" };
                up.Click += (_, _) => MoveWidget(key, -1);
                var down = new Button { Content = EmptyStateCard.MakeIcon("fm-arrow-down.png", 11), Padding = new Thickness(5, 2, 5, 2), Margin = new Thickness(1), IsEnabled = i < ConfigService.Current.WidgetOrder.Count - 1, ToolTip = "Move widget down" };
                down.Click += (_, _) => MoveWidget(key, 1);
                System.Windows.Automation.AutomationProperties.SetName(up, $"Move {WidgetTitles.GetValueOrDefault(key, key)} up");
                System.Windows.Automation.AutomationProperties.SetName(down, $"Move {WidgetTitles.GetValueOrDefault(key, key)} down");
                arrows.Children.Add(up);
                arrows.Children.Add(down);
                Grid.SetColumn(arrows, 1);
                row.Children.Add(arrows);
                WidgetOptionsList.Children.Add(row);
            }
        }

        private void SetWidgetVisible(string key, bool visible)
        {
            ConfigService.Current.WidgetVisibility[key] = visible;
            if (_widgetCards.TryGetValue(key, out var card)) card.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            ConfigService.Save();
            if (visible)
            {
                _ = RefreshWeatherWidgetAsync(force: false);
                RefreshStorageWidgetAsync(force: false);
            }
        }

        private void MoveWidget(string key, int direction)
        {
            var order = ConfigService.Current.WidgetOrder;
            int index = order.FindIndex(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
            int target = index + direction;
            if (index < 0 || target < 0 || target >= order.Count) return;
            (order[index], order[target]) = (order[target], order[index]);
            ApplyWidgetLayout();
            ConfigService.Save();
            BuildWidgetOptions();
        }

        private void PopulateWidgetLayouts()
        {
            if (CmbWidgetLayouts == null) return;
            string? selected = CmbWidgetLayouts.SelectedItem as string;
            CmbWidgetLayouts.Items.Clear();
            foreach (string name in ConfigService.Current.WidgetLayoutPresets.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                CmbWidgetLayouts.Items.Add(name);
            if (selected != null && CmbWidgetLayouts.Items.Contains(selected)) CmbWidgetLayouts.SelectedItem = selected;
            else if (CmbWidgetLayouts.Items.Count > 0) CmbWidgetLayouts.SelectedIndex = 0;
        }

        private void BtnSaveWidgetLayout_Click(object sender, RoutedEventArgs e)
        {
            string name = (TxtWidgetLayoutName.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                TxtWidgetLayoutName.Focus();
                return;
            }
            ConfigService.Current.WidgetLayoutPresets[name] = new Models.WidgetLayoutPreset
            {
                Order = ConfigService.Current.WidgetOrder.ToList(),
                Visibility = new Dictionary<string, bool>(ConfigService.Current.WidgetVisibility, StringComparer.OrdinalIgnoreCase),
                Compact = ConfigService.Current.WidgetsCompactMode
            };
            ConfigService.Save();
            PopulateWidgetLayouts();
            CmbWidgetLayouts.SelectedItem = name;
            NotificationService.AddToast("Widgets", "Layout Saved", name);
        }

        private void BtnLoadWidgetLayout_Click(object sender, RoutedEventArgs e)
        {
            if (CmbWidgetLayouts.SelectedItem is not string name || !ConfigService.Current.WidgetLayoutPresets.TryGetValue(name, out var preset)) return;
            ConfigService.Current.WidgetOrder = preset.Order.ToList();
            foreach (var pair in preset.Visibility) ConfigService.Current.WidgetVisibility[pair.Key] = pair.Value;
            ConfigService.Current.WidgetsCompactMode = preset.Compact;
            _compactMode = preset.Compact;
            if (ConfigService.Current.WidgetsPanelDockSide == "None")
            {
                ApplyFloatingSize();
            }
            UpdatePinUi();
            ApplyWidgetLayout();
            ConfigService.Save();
            BuildWidgetOptions();
        }

        private void BtnDeleteWidgetLayout_Click(object sender, RoutedEventArgs e)
        {
            if (CmbWidgetLayouts.SelectedItem is not string name) return;
            ConfigService.Current.WidgetLayoutPresets.Remove(name);
            ConfigService.Save();
            PopulateWidgetLayouts();
        }

        private void BtnResetWidgetLayout_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.WidgetOrder = DefaultWidgetOrder.ToList();
            var defaults = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                ["Weather"] = true, ["Focus"] = true, ["Today"] = true, ["Notes"] = true,
                ["Media"] = true, ["Stats"] = true,
                ["Hardware"] = false, ["Storage"] = false, ["Battery"] = false, ["Workspace"] = false,
                ["Custom"] = true
            };
            _compactMode = false;
            ConfigService.Current.WidgetsCompactMode = false;
            if (ConfigService.Current.WidgetsPanelDockSide == "None")
            {
                ApplyFloatingSize();
            }
            foreach (var pair in defaults) ConfigService.Current.WidgetVisibility[pair.Key] = pair.Value;
            ApplyWidgetLayout();
            UpdatePinUi();
            ConfigService.Save();
            BuildWidgetOptions();
        }

        private void BtnDockLeft_Click(object sender, RoutedEventArgs e) => SetDockSide("Left");
        private void BtnDockRight_Click(object sender, RoutedEventArgs e) => SetDockSide("Right");
        private void BtnDockFloat_Click(object sender, RoutedEventArgs e) => SetDockSide("None");

        private void ChkWidgetIconPhobic_Changed(object sender, RoutedEventArgs e)
        {
            bool enabled = ChkWidgetIconPhobic.IsChecked == true;
            if (ConfigService.Current.WidgetsIconPhobic == enabled) return;
            ConfigService.Current.WidgetsIconPhobic = enabled;
            ConfigService.Save();
            ReservedAreaChanged?.Invoke();
        }

        private void SetDockSide(string side)
        {
            string normalized = side is "Left" or "Right" ? side : "None";
            if (ConfigService.Current.WidgetsPanelDockSide == "None" && normalized != "None" && !_compactMode)
            {
                _floatingWidth = Width;
                _floatingHeight = Height;
            }
            ConfigService.Current.WidgetsPanelDockSide = normalized;
            ConfigService.Current.WidgetsPanelPinned = normalized != "None";
            if (normalized == "None")
            {
                MaxHeight = double.PositiveInfinity;
                MinHeight = 360;
                ApplyFloatingSize();
                if (double.IsFinite(ConfigService.Current.WidgetsPanelLeft) && double.IsFinite(ConfigService.Current.WidgetsPanelTop))
                {
                    Left = ConfigService.Current.WidgetsPanelLeft;
                    Top = ConfigService.Current.WidgetsPanelTop;
                }
                else PositionDefault();
                ContentAwareWindowHelper.KeepInsideWorkArea(this);
            }
            else ApplyDockPlacement();
            ConfigService.Save();
            UpdatePinUi();
            UpdateDockUi();
            ReservedAreaChanged?.Invoke();
            PlaceAboveDesktopIcons();
        }

        private void ApplyDockPlacement()
        {
            if (ConfigService.Current.WidgetsPanelDockSide == "None") return;
            var workArea = ContentAwareWindowHelper.GetUsableArea(this);
            if (workArea.Width < 320 || workArea.Height < 320) return;
            double maxWidth = Math.Max(280, Math.Min(520, workArea.Width - 292));
            Width = Math.Clamp(ConfigService.Current.WidgetsPanelWidth, Math.Min(280, maxWidth), maxWidth);
            MinHeight = Math.Min(360, Math.Max(260, workArea.Height - 8));
            MaxHeight = Math.Max(MinHeight, workArea.Height - 8);
            Height = MaxHeight;
            Top = workArea.Top + 4;
            Left = ConfigService.Current.WidgetsPanelDockSide == "Left" ? workArea.Left + 4 : workArea.Right - Width - 4;
        }

        private void RestoreWidgetPosition()
        {
            _floatingWidth = double.IsFinite(ConfigService.Current.WidgetsPanelWidth) ? ConfigService.Current.WidgetsPanelWidth : 365;
            _floatingHeight = double.IsFinite(ConfigService.Current.WidgetsPanelHeight) ? ConfigService.Current.WidgetsPanelHeight : 680;
            if (ConfigService.Current.WidgetsPanelDockSide != "None")
            {
                ApplyDockPlacement();
                ConfigService.Current.WidgetsPanelPinned = true;
                return;
            }
            MinHeight = 360;
            ApplyFloatingSize();
            PositionDefault();
            if (double.IsFinite(ConfigService.Current.WidgetsPanelLeft) && double.IsFinite(ConfigService.Current.WidgetsPanelTop))
            {
                Left = ConfigService.Current.WidgetsPanelLeft;
                Top = ConfigService.Current.WidgetsPanelTop;
                ContentAwareWindowHelper.KeepInsideWorkArea(this);
            }
        }

        private void UpdateDockUi()
        {
            string side = ConfigService.Current.WidgetsPanelDockSide;
            BtnDockLeft.IsEnabled = side != "Left";
            BtnDockRight.IsEnabled = side != "Right";
            BtnDockFloat.IsEnabled = side != "None";
            BtnDockLeft.Background = side == "Left" ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
            BtnDockRight.Background = side == "Right" ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
            BtnDockFloat.Background = side == "None" ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
            BtnDockLeft.Foreground = side == "Left" ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            BtnDockRight.Foreground = side == "Right" ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            BtnDockFloat.Foreground = side == "None" ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            BtnWidgetCompact.IsEnabled = side == "None";
        }

        private void BtnWeatherRefresh_Click(object sender, RoutedEventArgs e) => _ = RefreshWeatherWidgetAsync(force: true);

        private void BtnWorkspacePrev_Click(object sender, RoutedEventArgs e) => Win32ShellService.SwitchWorkspaceLeft();
        private void BtnWorkspaceNext_Click(object sender, RoutedEventArgs e) => Win32ShellService.SwitchWorkspaceRight();

        private void BtnPomodoro_Click(object sender, RoutedEventArgs e)
        {
            _pomodoroSessionsCompleted = 0;
            _pomodoroActive = true;
            _pomodoroWorkPhase = true;
            _countdownMode = true;
            _elapsedSeconds = 25 * 60;
            _swRunning = true;
            _swAutoStarted = false;
            _swAnchorMs = Environment.TickCount64;
            TxtTimer.Text = "25:00";
            TxtFocusStatus.Text = $"Focus {_pomodoroSessionsCompleted + 1} · 25 min";
            IconTimerToggle.Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-pause.png"));
            BtnPomodoro.Background = ThemeEngine.AccentBrush;
            BtnPomodoro.Foreground = ThemeEngine.ContrastOnAccentBrush;
            _swTimer.Start();
        }

        private void UpdateWidgetInfo()
        {
            TxtWidgetDate.Text = DateTime.Now.ToString("ddd, MMM d");
            if (!_systemSampleInFlight && (DateTime.UtcNow - _lastSystemSampleUtc) >= TimeSpan.FromSeconds(15))
            {
                _ = RefreshSystemSnapshotAsync();
            }
            else
            {
                var (cpu, ram) = SystemMonitorService.CaptureLite();
                TxtWidgetStats.Text = $"CPU {cpu:F0}%  RAM {ram:F0}%";
            }
            TxtMediaTrack.Text = MediaService.GetNowPlayingLabel();
            RenderToday();
            UpdateBatteryCard();
            UpdateWorkspaceCard();
            try
            {
                var utc = DateTime.UtcNow;
                string zrh = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time")).ToString("HH:mm");
                string lon = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time")).ToString("HH:mm");
                string nyc = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time")).ToString("HH:mm");
                string tyo = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time")).ToString("HH:mm");
                TxtWorldClock.Text = $"ZRH {zrh}  •  LON {lon}  •  NYC {nyc}  •  TYO {tyo}";
            }
            catch { }
        }

        private async System.Threading.Tasks.Task RefreshSystemSnapshotAsync()
        {
            if (_systemSampleInFlight) return;
            _systemSampleInFlight = true;
            try
            {
                var snapshot = await System.Threading.Tasks.Task.Run(() => SystemMonitorService.Capture());
                _lastSystemSampleUtc = DateTime.UtcNow;
                if (!IsVisible || App.IsShuttingDown) return;
                TxtWidgetStats.Text = $"CPU {snapshot.CpuPercent:F0}%  RAM {snapshot.RamPercent:F0}%";
                TxtHardwareSummary.Text = $"GPU {snapshot.GpuPercent:F0}%  •  RAM {snapshot.RamUsedGb:F1} / {snapshot.RamTotalGb:F1} GB";
                TxtHardwareDetail.Text = string.IsNullOrWhiteSpace(snapshot.GpuName) ? "Hardware snapshot" : snapshot.GpuName;
                RenderStorage(snapshot.Disks.Select(d => (d.Name, d.Label, d.UsedGb, d.TotalGb, d.UsedPercent)).ToList());
                _lastStorageRefreshUtc = DateTime.UtcNow;

                bool pingDue = (DateTime.UtcNow - _lastPingUtc).TotalSeconds >= ConfigService.Current.WidgetPingIntervalSeconds;
                if (pingDue)
                {
                    if (!string.IsNullOrWhiteSpace(ConfigService.Current.WidgetPingTarget))
                    {
                        try
                        {
                            using var ping = new System.Net.NetworkInformation.Ping();
                            var reply = await ping.SendPingAsync(ConfigService.Current.WidgetPingTarget, 800);
                            _lastPingResult = reply.Status == System.Net.NetworkInformation.IPStatus.Success ? $"{reply.RoundtripTime} ms" : "-- ms";
                        }
                        catch { _lastPingResult = "-- ms"; }
                    }
                    else
                    {
                        _lastPingResult = "off";
                    }
                    _lastPingUtc = DateTime.UtcNow;
                }
                if (IsVisible && !App.IsShuttingDown)
                    TxtWidgetNetPing.Text = $"↓ {snapshot.NetworkDownMbps:F1} Mbps  ↑ {snapshot.NetworkUpMbps:F1} Mbps  •  Ping {_lastPingResult}";
            }
            catch (Exception ex)
            {
                AppLog.Write($"Widgets: system snapshot failed: {ex.GetType().Name}: {ex.Message}");
                if (IsVisible) TxtHardwareDetail.Text = "System snapshot unavailable";
            }
            finally { _systemSampleInFlight = false; }
        }

        private bool _weatherInFlight;
        private (WeatherSnapshot? Snapshot, bool Fahrenheit) _shownWeather;

        private async System.Threading.Tasks.Task RefreshWeatherWidgetAsync(bool force)
        {
            if (_weatherInFlight || !ConfigService.Current.WidgetVisibility.GetValueOrDefault("Weather", true)) return;
            var now = DateTime.UtcNow;
            var interval = TimeSpan.FromMinutes(WeatherService.Current.IsLoaded ? 15 : 2);
            if (!force && (now - _lastWeatherRefreshUtc) < interval)
            {
                if (_shownWeather != (WeatherService.Current, ConfigService.Current.WeatherUseFahrenheit))
                    ApplyWeatherSnapshot(WeatherService.Current);
                return;
            }
            _weatherInFlight = true;
            try
            {
                var snapshot = await WeatherService.RefreshAsync();
                _lastWeatherRefreshUtc = DateTime.UtcNow;
                if (IsVisible) ApplyWeatherSnapshot(snapshot);
            }
            catch (Exception ex)
            {
                _lastWeatherRefreshUtc = DateTime.UtcNow;
                AppLog.Write($"Widgets: weather refresh failed: {ex.GetType().Name}: {ex.Message}");
                if (IsVisible) { TxtWeatherSummary.Text = "Weather unavailable"; TxtWeatherDetail.Text = "Check network or weather settings"; }
            }
            finally { _weatherInFlight = false; }
        }

        private void ApplyWeatherSnapshot(WeatherSnapshot snapshot)
        {
            _shownWeather = (snapshot, ConfigService.Current.WeatherUseFahrenheit);
            ImgWeatherIcon.Source = EmptyStateCard.GetIcon(EmptyStateCard.GetWeatherIconFile(snapshot.Condition, snapshot.IconGlyph));
            TxtWeatherSummary.Text = snapshot.IsLoaded
                ? $"{snapshot.Location} · {WeatherService.ConvertTemp(snapshot.TempC):F0}{WeatherService.UnitSuffix} · {snapshot.Condition}"
                : "Weather unavailable";
            var next = snapshot.Forecast.FirstOrDefault();
            TxtWeatherDetail.Text = !snapshot.IsLoaded
                ? (string.IsNullOrWhiteSpace(ConfigService.Current.WeatherCity) ? "Check network or weather settings" : "Could not load the chosen city")
                : next == null ? "Set a city in Weather settings" : $"Next: {next.DateLabel} · {next.Condition} · {WeatherService.ConvertTemp(next.MinTempC):F0}–{WeatherService.ConvertTemp(next.MaxTempC):F0}{WeatherService.UnitSuffix}";
            WeatherForecastStrip.Children.Clear();
            var days = snapshot.Forecast.Take(5).ToList();
            if (days.Count > 0)
            {
                foreach (var d in days)
                {
                    var cell = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(1, 0, 1, 0) };
                    cell.Children.Add(new TextBlock { Text = d.DateLabel.Length > 3 ? d.DateLabel[..3] : d.DateLabel, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextSecondaryBrush, HorizontalAlignment = HorizontalAlignment.Center });
                    var fIcon = EmptyStateCard.MakeIcon(EmptyStateCard.GetWeatherIconFile(d.Condition), 18);
                    fIcon.HorizontalAlignment = HorizontalAlignment.Center;
                    fIcon.Margin = new Thickness(0, 3, 0, 3);
                    cell.Children.Add(fIcon);
                    cell.Children.Add(new TextBlock { Text = $"{WeatherService.ConvertTemp(d.MaxTempC):F0}°", FontSize = 14.375, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, HorizontalAlignment = HorizontalAlignment.Center });
                    cell.Children.Add(new TextBlock { Text = $"{WeatherService.ConvertTemp(d.MinTempC):F0}°", FontSize = 11.875, Foreground = ThemeEngine.TextSecondaryBrush, HorizontalAlignment = HorizontalAlignment.Center });
                    WeatherForecastStrip.Children.Add(cell);
                }
                WeatherForecastStrip.Visibility = Visibility.Visible;
            }
            else
            {
                WeatherForecastStrip.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateBatteryCard()
        {
            try
            {
                var status = System.Windows.Forms.SystemInformation.PowerStatus;
                if (status.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery))
                {
                    BatteryCard.Visibility = Visibility.Collapsed;
                    return;
                }
                BatteryCard.Visibility = ConfigService.Current.WidgetVisibility.GetValueOrDefault("Battery", true) ? Visibility.Visible : Visibility.Collapsed;
                bool known = float.IsFinite(status.BatteryLifePercent) && status.BatteryLifePercent >= 0f && status.BatteryLifePercent <= 1f;
                int pct = known ? (int)Math.Round(status.BatteryLifePercent * 100) : -1;
                bool charging = status.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.Charging);
                TxtBatterySummary.Text = pct < 0
                    ? $"Unknown · {(charging ? "Charging" : "On battery")}"
                    : $"{pct}% · {(charging ? "Charging" : "On battery")}";
                TxtBatteryDetail.Text = status.BatteryLifeRemaining > 0
                    ? $"About {status.BatteryLifeRemaining / 3600}h {(status.BatteryLifeRemaining % 3600) / 60}m remaining"
                    : "Time remaining unavailable";
            }
            catch
            {
                BatteryCard.Visibility = Visibility.Collapsed;
            }
        }

        private void RefreshStorageWidgetAsync(bool force)
        {
            if (!force && (DateTime.UtcNow - _lastStorageRefreshUtc) < TimeSpan.FromMinutes(1)) return;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                var drives = new List<(string Name, string Label, double Used, double Total, double Percent)>();
                try
                {
                    foreach (var drive in System.IO.DriveInfo.GetDrives())
                    {
                        try
                        {
                            if (!drive.IsReady || drive.DriveType is not (System.IO.DriveType.Fixed or System.IO.DriveType.Removable)) continue;
                            double total = drive.TotalSize / (1024.0 * 1024 * 1024);
                            double free = drive.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                            double used = Math.Max(0, total - free);
                            drives.Add((drive.Name.TrimEnd('\\'), string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local Disk" : drive.VolumeLabel, used, total, total <= 0 ? 0 : used / total * 100));
                        }
                        catch { }
                    }
                }
                catch { }
                Dispatcher.BeginInvoke(() =>
                {
                    if (!App.IsShuttingDown && IsVisible)
                    {
                        RenderStorage(drives);
                        _lastStorageRefreshUtc = DateTime.UtcNow;
                    }
                });
            });
        }

        private void RenderStorage(List<(string Name, string Label, double Used, double Total, double Percent)> drives)
        {
            if (drives.Count == 0)
            {
                TxtStorageSummary.Text = "No ready fixed or removable drives";
                return;
            }
            TxtStorageSummary.Text = string.Join("\n", drives.Take(4).Select(d =>
                $"{d.Name} ({d.Label}) · {d.Total - d.Used:F0} GB free of {d.Total:F0} GB · {d.Percent:F0}% used"));
        }

        private void UpdateWorkspaceCard()
        {
            if (!ConfigService.Current.WorkspaceNames.TryGetValue(_workspaceIndex, out string? name) || string.IsNullOrWhiteSpace(name))
                name = $"Workspace {_workspaceIndex}";
            TxtWorkspaceSummary.Text = $"{name} · {_workspaceIndex}";
        }

        public void SetWorkspace(int workspaceIndex)
        {
            _workspaceIndex = Math.Max(1, workspaceIndex);
            UpdateWorkspaceCard();
        }

        private void PositionDefault()
        {
            var workArea = ContentAwareWindowHelper.GetWorkAreaDip();
            Left = workArea.Right - Width - 120;
            Top = Math.Max(workArea.Top, Win32ShellService.EffectiveTopBarHeightDip) + 16;
            ContentAwareWindowHelper.KeepInsideWorkArea(this);
        }

        private void PlaceAboveDesktopIcons()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                // The widgets should sit above the full-screen desktop canvas
                // and its icons, while remaining non-topmost so normal apps
                // and Smart DE's topmost bars retain their normal z-order.
                if (hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
            }
            catch { }
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            RootBorder.Background = ThemeEngine.BlendedBgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            RootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            RootBorder.CornerRadius = new CornerRadius(classic ? 0 : 16);
            RootBorder.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 18, ShadowDepth = 4, Opacity = 0.4 };
            ApplyNoteColor();
            NoteBox.BorderBrush = ThemeEngine.BorderBrush;
            NoteBox.BorderThickness = new Thickness(classic ? 1.5 : 1);
            NoteBox.CornerRadius = new CornerRadius(classic ? 8 : 12);
            foreach (var card in new[] { FocusCard, MediaCard, StatsStrip, WeatherCard, HardwareCard, StorageCard, BatteryCard, WorkspaceCard, TodayCard, NotesCard })
            {
                card.Background = (card == MediaCard && classic) ? ThemeEngine.BrushFromHex("#74B9DA") : ThemeEngine.SurfaceBrush;
                card.BorderBrush = ThemeEngine.BorderBrush;
                card.BorderThickness = new Thickness(classic ? 1.5 : 1);
                card.CornerRadius = new CornerRadius(classic ? 8 : 12);
            }
            WeatherCard.Background = ThemeEngine.IsSystemHighContrast
                ? ThemeEngine.SurfaceBrush
                : ThemeEngine.IsLightTheme
                    ? ThemeEngine.BrushFromHex(ThemeEngine.GetPalette().Success, 0.22)
                    : ThemeEngine.InfoTintBrush;
            WeatherCard.BorderBrush = ThemeEngine.IsSystemHighContrast
                ? ThemeEngine.BorderBrush
                : ThemeEngine.BrushFromHex(ThemeEngine.GetPalette().Success, 0.58);
            if (WidgetOptionsBorder != null)
            {
                WidgetOptionsBorder.Background = ThemeEngine.BlendedBgBrush;
                WidgetOptionsBorder.BorderBrush = ThemeEngine.BorderBrush;
                WidgetOptionsBorder.BorderThickness = new Thickness(classic ? 2 : 1);
                WidgetOptionsBorder.CornerRadius = new CornerRadius(classic ? 8 : 12);
                System.Windows.Documents.TextElement.SetForeground(WidgetOptionsBorder, ThemeEngine.TextBrush);
            }

            var fg = ThemeEngine.TextBrush;
            TxtTitle.Foreground = fg;
            LblMediaHeader.Foreground = ThemeEngine.TextSecondaryBrush;
            IconWidgetCustomize.Source = EmptyStateCard.GetIcon("fm-sliders.png");
            IconWidgetFocus.Source = EmptyStateCard.GetIcon("fm-timer.png");
            IconWidgetTasks.Source = EmptyStateCard.GetIcon("fm-checklist.png");
            IconWidgetNotes.Source = EmptyStateCard.GetIcon("fm-snippet.png");
            IconWidgetMedia.Source = EmptyStateCard.GetIcon("fm-music.png");
            IconWidgetHardware.Source = EmptyStateCard.GetIcon("fm-cpu.png");
            IconWidgetStorage.Source = EmptyStateCard.GetIcon("fm-storage-bar.png");
            IconWidgetBattery.Source = EmptyStateCard.GetIcon("fm-battery.png");
            IconWidgetWorkspace.Source = EmptyStateCard.GetIcon("fm-windows.png");
            TxtMediaTrack.Foreground = fg;
            TxtWidgetDate.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtWidgetStats.Foreground = ThemeEngine.AccentBrush;
            TxtWorldClock.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtWidgetNetPing.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtWeatherSummary.Foreground = fg;
            TxtWeatherDetail.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtHardwareSummary.Foreground = fg;
            TxtHardwareDetail.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtStorageSummary.Foreground = fg;
            TxtBatterySummary.Foreground = fg;
            TxtBatteryDetail.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtWorkspaceSummary.Foreground = fg;
            TxtFocusStatus.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtMiniCalc.Background = ThemeEngine.BgBrush;
            TxtMiniCalc.Foreground = fg;
            TxtMiniCalc.BorderBrush = ThemeEngine.BorderBrush;
            BtnMiniCalcResult.Background = ThemeEngine.AccentBrush;
            BtnMiniCalcResult.Foreground = ThemeEngine.ContrastOnAccentBrush;
            BtnMiniCalcResult.BorderBrush = ThemeEngine.AccentBrush;
            LblNote.Foreground = ThemeEngine.TextSecondaryBrush;
            LblCustomWidgets.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtTimer.Foreground = ThemeEngine.AccentBrush;
            TxtWidgetTodo.Background = ThemeEngine.BgBrush;
            TxtWidgetTodo.Foreground = fg;
            TxtWidgetTodo.BorderBrush = ThemeEngine.BorderBrush;
            TxtWidgetLayoutName.Background = ThemeEngine.BgBrush;
            TxtWidgetLayoutName.Foreground = fg;
            TxtWidgetLayoutName.BorderBrush = ThemeEngine.BorderBrush;
            TxtWidgetPingTarget.Background = ThemeEngine.BgBrush;
            TxtWidgetPingTarget.Foreground = fg;
            TxtWidgetPingTarget.BorderBrush = ThemeEngine.BorderBrush;
            CmbWidgetShell.Background = ThemeEngine.SurfaceBrush;
            CmbWidgetShell.Foreground = fg;
            CmbWidgetInterval.Background = ThemeEngine.SurfaceBrush;
            CmbWidgetInterval.Foreground = fg;
            CmbWidgetPingInterval.Background = ThemeEngine.SurfaceBrush;
            CmbWidgetPingInterval.Foreground = fg;
            CmbWidgetLayouts.Background = ThemeEngine.SurfaceBrush;
            CmbWidgetLayouts.Foreground = fg;

            foreach (var tb in new[] { TxtWidgetCmdTitle, TxtWidgetCmd })
            {
                tb.Background = ThemeEngine.SurfaceBrush;
                tb.Foreground = fg;
                tb.BorderBrush = ThemeEngine.BorderBrush;
            }

            foreach (var b in new[] { BtnWidgetPin, BtnWidgetCompact, BtnWidgetOptions, BtnTimerToggle, BtnTimerReset, BtnTimerAdd5, BtnPomodoro,
                         BtnWeatherRefresh, BtnWorkspacePrev, BtnWorkspaceNext, BtnAddCustomWidget, BtnRefreshCustomWidgets,
                         BtnNoteFontDec, BtnNoteFontInc, BtnNoteCopy, BtnNoteSaveMd, BtnNoteClear })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = fg;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
            BtnPomodoro.Background = _pomodoroActive ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
            BtnPomodoro.Foreground = _pomodoroActive ? ThemeEngine.ContrastOnAccentBrush : fg;
            foreach (var b in new[] { BtnDockLeft, BtnDockRight, BtnDockFloat })
            {
                b.BorderBrush = ThemeEngine.BorderBrush;
                b.BorderThickness = new Thickness(1);
            }
            TxtNoteStats.Foreground = ThemeEngine.TextSecondaryBrush;
            UpdateNoteStats();
            foreach (var b in new[] { BtnWPrev, BtnWPlay, BtnWNext })
            {
                b.Background = Brushes.Transparent;
                b.Foreground = fg;
            }
            UpdatePinUi();
        }

        private void TxtStickyNote_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            UpdateNoteStats();
            if (_loading) return;
            ConfigService.Current.StickyNoteText = TxtStickyNote.Text;
            int noteIdx = Math.Clamp(ConfigService.Current.ActiveStickyNoteIndex, 0, 2);
            if (ConfigService.Current.StickyNotes.Count > noteIdx)
                ConfigService.Current.StickyNotes[noteIdx] = TxtStickyNote.Text;
            _stickySavePending = true;
            _stickySaveTimer.Stop();
            _stickySaveTimer.Start();
        }

        private void FlushStickyNoteSave()
        {
            _stickySaveTimer.Stop();
            if (!_stickySavePending) return;
            _stickySavePending = false;
            ConfigService.Save();
        }

        private void UpdateNoteStats()
        {
            string txt = TxtStickyNote.Text ?? "";
            int chars = txt.Length;
            int words = string.IsNullOrWhiteSpace(txt)
                ? 0
                : txt.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
            TxtNoteStats.Text = $"{words} {(words == 1 ? "word" : "words")} · {chars} chars";
        }

        private void BtnNoteClear_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(TxtStickyNote.Text)) return;
            TxtStickyNote.Clear();
            UpdateNoteStats();
            NotificationService.AddToast("Sticky Note", "Note Cleared", "Sticky note cleared.");
        }

        private void BtnNoteFontDec_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.StickyNoteFontSize = Math.Clamp(ConfigService.Current.StickyNoteFontSize - 1, 9, 24);
            TxtStickyNote.FontSize = ConfigService.Current.StickyNoteFontSize * ReadabilityFontScale;
            ConfigService.Save();
        }

        private void BtnNoteFontInc_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.StickyNoteFontSize = Math.Clamp(ConfigService.Current.StickyNoteFontSize + 1, 9, 24);
            TxtStickyNote.FontSize = ConfigService.Current.StickyNoteFontSize * ReadabilityFontScale;
            ConfigService.Save();
        }

        private void BtnNoteCopy_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TxtStickyNote.Text)) return;
            if (ClipboardService.CopyToClipboard(TxtStickyNote.Text))
                NotificationService.AddToast("Sticky Note", "Note Copied", "Copied to clipboard.");
            else
                NotificationService.AddToast("Sticky Note", "Copy Failed", "The clipboard is in use by another app. Try again.");
        }

        private void BtnNoteSaveMd_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TxtStickyNote.Text)) return;
            try
            {
                string dest = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    $"StickyNote-{DateTime.Now:yyyyMMdd-HHmmss}.md");
                System.IO.File.WriteAllText(dest, TxtStickyNote.Text);
                NotificationService.AddToast("Sticky Note", "Exported to Desktop", System.IO.Path.GetFileName(dest));
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Sticky Note", "Export Failed", ex.Message);
            }
        }

        private void BtnNoteTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int idx))
            {
                _loading = true;
                ConfigService.Current.ActiveStickyNoteIndex = Math.Clamp(idx, 0, 2);
                TxtStickyNote.Text = ConfigService.Current.StickyNotes[ConfigService.Current.ActiveStickyNoteIndex];
                _loading = false;
                ConfigService.Save();
                UpdateNoteTabStyles();
                UpdateNoteStats();
            }
        }

        private void BuildNoteColorDots()
        {
            NoteColorDots.Children.Clear();
            foreach (var hex in new[] { "#F1DDAF", "", "#78350F", "#064E3B", "#0C4A6E", "#881337" })
            {
                string captured = hex;
                var dot = new Button
                {
                    Width = 12,
                    Height = 12,
                    Margin = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(0),
                    Background = string.IsNullOrEmpty(captured) ? ThemeEngine.SurfaceBrush : ThemeEngine.BrushFromHex(captured),
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = string.IsNullOrEmpty(captured) ? "Default Theme Color" : "Note Accent"
                };
                dot.Click += (_, _) =>
                {
                    ConfigService.Current.StickyNoteColorHex = captured;
                    ConfigService.Save();
                    ApplyNoteColor();
                };
                NoteColorDots.Children.Add(dot);
            }
        }

        private void ApplyNoteColor()
        {
            string hex = ConfigService.Current.StickyNoteColorHex;
            bool useThemeColors = string.IsNullOrWhiteSpace(hex) || ThemeEngine.IsSystemHighContrast;
            NoteBox.Background = useThemeColors ? ThemeEngine.SurfaceBrush : ThemeEngine.BrushFromHex(hex, 0.92);
            if (useThemeColors)
            {
                TxtStickyNote.Foreground = ThemeEngine.TextBrush;
                TxtStickyNote.CaretBrush = ThemeEngine.TextBrush;
            }
            else
            {
                var color = ThemeEngine.ParseColor(hex);
                bool lightNote = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) >= 145;
                var noteText = ThemeEngine.BrushFromHex(lightNote ? "#25221A" : "#FAF7EF");
                TxtStickyNote.Foreground = noteText;
                TxtStickyNote.CaretBrush = noteText;
            }
            UpdateNoteTabStyles();
        }

        private void UpdateNoteTabStyles()
        {
            int cur = Math.Clamp(ConfigService.Current.ActiveStickyNoteIndex, 0, 2);
            var btns = new[] { BtnNote1, BtnNote2, BtnNote3 };
            for (int i = 0; i < btns.Length; i++)
            {
                bool active = i == cur;
                btns[i].Background = active ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
                btns[i].Foreground = active ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
                btns[i].BorderBrush = active ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
            }
        }

        private long _swAnchorMs;
        private bool _swAutoStarted;

        private void SetWidgetTimerRunning(bool running)
        {
            _swRunning = running;
            _swAutoStarted = false;
            if (running) { _swAnchorMs = Environment.TickCount64; _swTimer.Start(); }
            else _swTimer.Stop();
            IconTimerToggle.Source = EmptyStateCard.GetIcon(running ? "fm-pause.png" : "fm-play.png");
        }

        public void StartFocusTimerIfStopped()
        {
            if (_swRunning) return;
            SetWidgetTimerRunning(true);
            _swAutoStarted = true;
        }

        public void StopAutoStartedFocusTimer()
        {
            if (!_swAutoStarted || !_swRunning) return;
            SetWidgetTimerRunning(false);
            if (!_countdownMode) TxtFocusStatus.Text = "Stopwatch paused";
        }

        private void BtnTimerToggle_Click(object sender, RoutedEventArgs e)
        {
            SetWidgetTimerRunning(!_swRunning);
            if (!_swRunning && !_countdownMode) TxtFocusStatus.Text = "Stopwatch paused";
        }

        private bool _countdownMode;

        private void BtnTimerAdd5_Click(object sender, RoutedEventArgs e)
        {
            _pomodoroActive = false;
            _swAutoStarted = false;
            BtnPomodoro.Background = ThemeEngine.SurfaceBrush;
            BtnPomodoro.Foreground = ThemeEngine.TextBrush;
            if (!_countdownMode)
            {
                _countdownMode = true;
                _elapsedSeconds = 0;
                _swAnchorMs = Environment.TickCount64;
            }
            _elapsedSeconds += 300;
            TxtTimer.Text = $"{_elapsedSeconds / 60:00}:{_elapsedSeconds % 60:00}";
            TxtFocusStatus.Text = "Countdown · 5 minute blocks";
            if (!_swRunning) SetWidgetTimerRunning(true);
        }

        private void BtnTimerReset_Click(object sender, RoutedEventArgs e)
        {
            _swTimer.Stop();
            _swRunning = false;
            _swAutoStarted = false;
            _countdownMode = false;
            _pomodoroActive = false;
            _pomodoroWorkPhase = true;
            _pomodoroSessionsCompleted = 0;
            _elapsedSeconds = 0;
            TxtTimer.Text = "00:00";
            TxtFocusStatus.Text = "Stopwatch ready";
            IconTimerToggle.Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-play.png"));
            BtnPomodoro.Background = ThemeEngine.SurfaceBrush;
            BtnPomodoro.Foreground = ThemeEngine.TextBrush;
        }

        // ── 19.9.0: widget pinning (replaces collapsing) ────────────────
        // The collapse feature is removed entirely: the panel always
        // shows its full content and the collapse control is gone, so a
        // panel saved in any earlier state simply loads expanded (the
        // collapsed state was never persisted). In its place, Pin locks
        // the panel in place: while pinned, dragging is fully disabled
        // (see the MouseLeftButtonDown handler) and the panel's position
        // — saved on every move — is restored on restart.

        private void BtnWidgetPin_Click(object sender, RoutedEventArgs e)
        {
            if (ConfigService.Current.WidgetsPanelDockSide != "None")
            {
                SetDockSide("None");
                NotificationService.AddToast("Desktop Widgets", "Widgets Undocked", "The panel can now be moved freely.");
                return;
            }
            ConfigService.Current.WidgetsPanelPinned = !ConfigService.Current.WidgetsPanelPinned;
            ConfigService.Save();
            UpdatePinUi();
            NotificationService.AddToast("Desktop Widgets",
                ConfigService.Current.WidgetsPanelPinned ? "Widgets Pinned" : "Widgets Unpinned",
                ConfigService.Current.WidgetsPanelPinned
                    ? "The widgets panel is locked in place."
                    : "The widgets panel can be dragged again.");
        }

        private void UpdatePinUi()
        {
            bool docked = ConfigService.Current.WidgetsPanelDockSide != "None";
            bool pinned = ConfigService.Current.WidgetsPanelPinned || docked;
            BtnWidgetPin.Background = pinned ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
            BtnWidgetPin.Foreground = pinned ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            BtnWidgetPin.BorderBrush = pinned ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
            BtnWidgetCompact.Background = _compactMode && !docked ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
            BtnWidgetCompact.Foreground = _compactMode && !docked ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            BtnWidgetCompact.ToolTip = _compactMode ? "Return to regular widget size" : "Toggle compact size";
            BtnWidgetPin.ToolTip = docked
                ? $"Docked {ConfigService.Current.WidgetsPanelDockSide} — click to undock"
                : pinned ? "Position locked — click to unlock" : "Lock widget position";
        }

        private string _miniCalcCopyVal = "";

        private void TxtMiniCalc_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = TxtMiniCalc.Text.Trim();
            if (string.IsNullOrEmpty(q))
            {
                _miniCalcCopyVal = "";
                BtnMiniCalcResult.Content = "=";
                return;
            }
            var res = SearchActionService.EvaluateQuickAction(q.StartsWith("=") || q.Contains(" to ", StringComparison.OrdinalIgnoreCase) ? q : "=" + q);
            if (res != null && res.IsCopyAction)
            {
                _miniCalcCopyVal = res.CopyValue;
                BtnMiniCalcResult.Content = res.Title;
            }
            else
            {
                _miniCalcCopyVal = "";
                BtnMiniCalcResult.Content = "?";
            }
        }

        private void BtnMiniCalcResult_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_miniCalcCopyVal)) return;
            if (ClipboardService.CopyToClipboard(_miniCalcCopyVal))
                NotificationService.AddToast("Calculator", "Result Copied", _miniCalcCopyVal);
            else
                NotificationService.AddToast("Calculator", "Copy Failed", "The clipboard is in use by another app. Try again.");
        }

        private void RenderToday()
        {
            TodayPanel.Children.Clear();
            var todos = ConfigService.Current.ScratchpadTodos.Take(5).ToList();
            foreach (var todo in todos)
            {
                var check = new CheckBox
                {
                    Content = todo.Text,
                    IsChecked = todo.Done,
                    FontSize = 13.75,
                    Foreground = ThemeEngine.TextBrush,
                    Margin = new Thickness(2, 1, 2, 1),
                    ToolTip = "Mark task complete"
                };
                check.Click += (_, _) =>
                {
                    todo.Done = check.IsChecked == true;
                    ConfigService.Save();
                    RenderToday();
                };
                TodayPanel.Children.Add(check);
            }

            var reminders = ConfigService.Current.Reminders.Where(r => !r.Done)
                .OrderBy(r => DateTime.TryParseExact(r.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var due) ? due : DateTime.MaxValue).Take(3).ToList();
            foreach (var reminder in reminders)
            {
                var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var remRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var remIcon = EmptyStateCard.MakeIcon("fm-bell.png", 11);
                remIcon.Margin = new Thickness(0, 0, 5, 0);
                remRow.Children.Add(remIcon);
                remRow.Children.Add(new TextBlock
                {
                    Text = $"{reminder.Title} · {reminder.Date}", FontSize = 13.125, Foreground = ThemeEngine.TextSecondaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
                });
                row.Children.Add(remRow);
                var done = new Button { Content = EmptyStateCard.MakeIcon("fm-check.png", 10), Padding = new Thickness(5, 2, 5, 2), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.AccentBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ToolTip = "Complete reminder" };
                done.Click += (_, _) => { reminder.Done = true; ConfigService.Save(); RenderToday(); };
                Grid.SetColumn(done, 1);
                row.Children.Add(done);
                TodayPanel.Children.Add(row);
            }

            if (todos.Count == 0 && reminders.Count == 0)
            {
                TodayPanel.Children.Add(new TextBlock { Text = "Nothing queued. Add a task above.", FontSize = 13.125, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(2, 3, 2, 2) });
            }
        }

        private void BtnWidgetTodoAdd_Click(object sender, RoutedEventArgs e) => AddWidgetTodo();

        private void TxtWidgetTodo_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            AddWidgetTodo();
            e.Handled = true;
        }

        private void AddWidgetTodo()
        {
            string text = (TxtWidgetTodo.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(text)) return;
            if (ConfigService.Current.ScratchpadTodos.Count >= 100)
            {
                NotificationService.AddToast("Today", "Task Limit Reached", "Remove old tasks before adding more.");
                return;
            }
            ConfigService.Current.ScratchpadTodos.Insert(0, new Models.ScratchpadTodoItem { Text = text });
            TxtWidgetTodo.Clear();
            ConfigService.Save();
            RenderToday();
        }

        private void BtnWPrev_Click(object sender, RoutedEventArgs e) => MediaService.PrevTrack();
        private void BtnWPlay_Click(object sender, RoutedEventArgs e) => MediaService.PlayPause();
        private void BtnWNext_Click(object sender, RoutedEventArgs e) => MediaService.NextTrack();

        private void BtnAddCustomWidget_Click(object sender, RoutedEventArgs e)
        {
            string title = TxtWidgetCmdTitle.Text.Trim();
            string cmd = TxtWidgetCmd.Text.Trim();
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(cmd)) return;
            if (ConfigService.Current.CustomWidgets.Count >= 8)
            {
                NotificationService.AddToast("Custom Widgets", "Widget Limit Reached", "Remove a widget before adding another.");
                return;
            }

            string shell = (CmbWidgetShell.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "PowerShell";
            int interval = int.TryParse((CmbWidgetInterval.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int parsedInterval)
                ? Math.Clamp(parsedInterval, 5, 3600) : 10;

            ConfigService.Current.CustomWidgets.Add(new Models.CustomWidgetConfig
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = title,
                Shell = shell,
                Command = cmd,
                RefreshSeconds = interval
            });
            ConfigService.Save();
            if (ConfigService.LastSaveError != null)
            {
                NotificationService.AddToast("Custom Widgets", "Could Not Save", ConfigService.LastSaveError);
                return;
            }
            TxtWidgetCmdTitle.Text = "";
            TxtWidgetCmd.Text = "";
            RefreshCustomWidgetsAsync(force: true);
        }

        private bool _customWidgetsInFlight = false;

        private void BtnRefreshCustomWidgets_Click(object sender, RoutedEventArgs e) => RefreshCustomWidgetsAsync(force: true);

        private async void RefreshCustomWidgetsAsync(bool force = false)
        {
            var widgets = ConfigService.Current.CustomWidgets.ToList();
            if (widgets.Count == 0)
            {
                CustomWidgetsPanel.Children.Clear();
                return;
            }

            var now = DateTime.UtcNow;
            var due = widgets.Where(w => !w.RequiresApproval && (force || !_customWidgetLastRun.TryGetValue(w.Id, out var last) ||
                (now - last).TotalSeconds >= Math.Clamp(w.RefreshSeconds, 5, 3600))).ToList();
            if (_customWidgetsInFlight || due.Count == 0)
            {
                RenderCustomWidgets(widgets);
                return;
            }

            _customWidgetsInFlight = true;
            foreach (var widget in due) _customWidgetLastRun[widget.Id] = now;
            try
            {
                var results = await System.Threading.Tasks.Task.WhenAll(due.Select(async widget =>
                    (widget.Id, Output: await ExecuteCustomWidgetAsync(widget))));
                foreach (var result in results) _customWidgetOutputs[result.Id] = result.Output;
                RenderCustomWidgets(ConfigService.Current.CustomWidgets.ToList());
            }
            catch (Exception ex) { AppLog.Write($"Widgets: custom command refresh failed: {ex.GetType().Name}: {ex.Message}"); }
            finally
            {
                _customWidgetsInFlight = false;
                if (IsVisible && !App.IsShuttingDown) RenderCustomWidgets(ConfigService.Current.CustomWidgets.ToList());
            }
        }

        private static async System.Threading.Tasks.Task<string> ExecuteCustomWidgetAsync(Models.CustomWidgetConfig widget)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = string.Equals(widget.Shell, "Command Prompt", StringComparison.OrdinalIgnoreCase)
                        ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe")
                        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                if (string.Equals(widget.Shell, "Command Prompt", StringComparison.OrdinalIgnoreCase))
                {
                    // cmd.exe doesn't understand the backslash escaping ArgumentList applies.
                    psi.Arguments = $"/d /s /c \"{widget.Command}\"";
                }
                else
                {
                    string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(widget.Command));
                    psi.ArgumentList.Add("-NoProfile");
                    psi.ArgumentList.Add("-NonInteractive");
                    psi.ArgumentList.Add("-EncodedCommand");
                    psi.ArgumentList.Add(encoded);
                }

                using var process = System.Diagnostics.Process.Start(psi);
                if (process == null) return "Could not start the selected command shell.";
                var stdoutTask = process.StandardOutput.ReadToEndAsync();
                var stderrTask = process.StandardError.ReadToEndAsync();
                using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(2500));
                try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
                catch (OperationCanceledException)
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
                    return "Timed out after 2.5 seconds.";
                }
                string output = (await stdoutTask.ConfigureAwait(false)).Trim();
                string error = (await stderrTask.ConfigureAwait(false)).Trim();
                if (string.IsNullOrWhiteSpace(output)) output = string.IsNullOrWhiteSpace(error) ? "(no output)" : error;
                if (output.Length > 4000) output = output[..4000] + "… (output truncated)";
                return output;
            }
            catch (Exception ex) { return $"{ex.GetType().Name}: {ex.Message}"; }
        }

        private void RenderCustomWidgets(List<Models.CustomWidgetConfig> widgets)
        {
            CustomWidgetsPanel.Children.Clear();
            foreach (var config in widgets)
            {
                string output = config.RequiresApproval
                    ? "Imported command is paused. Review and allow it before it can run."
                    : _customWidgetOutputs.TryGetValue(config.Id, out var cached) ? cached : "Waiting for first refresh…";
                var card = new Border
                {
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 0, 0, 4)
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var content = new StackPanel();
                content.Children.Add(new TextBlock { Text = config.Title, FontSize = 13.125, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.AccentBrush });
                content.Children.Add(new TextBlock { Text = $"{config.Shell} · every {config.RefreshSeconds}s", FontSize = 11.25, Foreground = ThemeEngine.TextSecondaryBrush });
                content.Children.Add(new TextBlock { Text = output, FontSize = 13.75, Foreground = ThemeEngine.TextBrush, TextWrapping = TextWrapping.Wrap, MaxHeight = 64, TextTrimming = TextTrimming.CharacterEllipsis });
                grid.Children.Add(content);

                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
                string capturedOutput = output;
                if (config.RequiresApproval)
                {
                    var approve = new Button { Content = EmptyStateCard.MakeIcon("fm-check.png", 11), Background = Brushes.Transparent, Foreground = ThemeEngine.AccentBrush, BorderThickness = new Thickness(0), Padding = new Thickness(4, 2, 4, 2), Cursor = Cursors.Hand, ToolTip = "Review and allow this imported command" };
                    approve.Click += (_, _) =>
                    {
                        string commandPreview = config.Command.Length > 1800 ? config.Command[..1800] + "…" : config.Command;
                        var answer = EmberMessageDialog.Show(this,
                            $"This imported {config.Shell} command will run as your Windows user and may run repeatedly every {Math.Clamp(config.RefreshSeconds, 5, 3600)} seconds. Only allow commands you trust.\n\n{commandPreview}\n\nAllow this command to run?",
                            "Review Imported Widget Command", MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "Widgets");
                        if (answer != MessageBoxResult.Yes) return;
                        config.RequiresApproval = false;
                        ConfigService.Save();
                        _customWidgetLastRun.Remove(config.Id);
                        RefreshCustomWidgetsAsync(force: true);
                    };
                    actions.Children.Add(approve);
                }
                var copyImg = new Image
                {
                    Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-copy.png")),
                    Width = 12,
                    Height = 12
                };
                RenderOptions.SetBitmapScalingMode(copyImg, BitmapScalingMode.HighQuality);
                var copy = new Button { Content = copyImg, Background = Brushes.Transparent, Foreground = ThemeEngine.TextSecondaryBrush, BorderThickness = new Thickness(0), Padding = new Thickness(4, 2, 4, 2), Cursor = Cursors.Hand, ToolTip = "Copy widget output" };
                copy.Click += (_, _) =>
                {
                    if (ClipboardService.CopyToClipboard(capturedOutput))
                        NotificationService.AddToast("Widget", "Copied", "Widget output copied.");
                    else
                        NotificationService.AddToast("Widget", "Copy Failed", "The clipboard is in use by another app. Try again.");
                };
                actions.Children.Add(copy);
                var delete = new Button { Content = EmptyStateCard.MakeIcon("fm-trash.png", 11), Background = Brushes.Transparent, Foreground = ThemeEngine.DangerBrush, BorderThickness = new Thickness(0), Padding = new Thickness(4, 2, 4, 2), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top, ToolTip = "Remove widget" };
                delete.Click += (_, _) =>
                {
                    ConfigService.Current.CustomWidgets.Remove(config);
                    _customWidgetOutputs.Remove(config.Id);
                    _customWidgetLastRun.Remove(config.Id);
                    ConfigService.Save();
                    RefreshCustomWidgetsAsync(force: true);
                };
                actions.Children.Add(delete);
                Grid.SetColumn(actions, 1);
                grid.Children.Add(actions);
                card.Child = grid;
                CustomWidgetsPanel.Children.Add(card);
            }
        }
    }
}
