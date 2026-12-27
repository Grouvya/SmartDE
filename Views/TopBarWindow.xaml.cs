using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GrouvyaDesktop.Models;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class TopBarWindow : Window
    {
        public event Action? StartMenuRequested;
        public event Action? SearchRequested;
        public event Action? ResourceMonitorRequested;
        public event Action? SettingsRequested;
        public event Action? TerminalRequested;
        public event Action? DevicesChanged;
        public event Action? PowerOverlayRequested;
        public event Action<bool>? FocusModeToggled;
        public event Action? ScreenshotRequested;
        public event Action? ColorPickerRequested;
        public event Action<int>? WorkspaceChanged;
        public event Action? FlipperLoginRequested;

        private NightLightOverlayWindow? _nightLight;
        private FocusDimmerOverlayWindow? _focusDimmer;
        private VolumeOsdWindow? _volumeOsd;
        private static readonly System.Net.Http.HttpClient _sharedDiagHttp = new() { Timeout = TimeSpan.FromSeconds(4) };
        private readonly DispatcherTimer _hotCornerTimer;
        private DateTime _lastHotCornerUtc = DateTime.MinValue;

        private readonly DispatcherTimer _clockTimer;
        private readonly DispatcherTimer _statusTimer;
        private int _workspaceIndex = 1;
        private Border? _wsIndicator;
        private int _wsDotCount = 0;
        private QuickFlyoutWindow? _activeFlyout;
        private List<TrayAppItem> _trayItems = new();
        private string _lastTraySignature = "";
        private RunningWindowInfo? _activeWindow;
        private bool _trayRefreshInFlight = false;
        private bool _statusUpdateInFlight = false;
        private int _statusTickCount = 0;
        private Point _trayDragStart;

        public TopBarWindow()
        {
            InitializeComponent();
            Closing += (_, e) => { if (!App.IsShuttingDown) e.Cancel = true; };
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                Win32ShellService.CurrentTopBarHeightDip = CurrentBarHeightDip();
                Win32ShellService.RegisterAppBar(this, Win32ShellService.ABE_TOP, CurrentBarHeightDip());
                ThemeEngine.ApplyGlassBackdrop(this, rounded: true);
                ClipboardService.Attach(this);
                var hwndSrc = System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle);
                hwndSrc?.AddHook(WndProc);
            };
            Loaded += (_, _) =>
            {
                var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                    ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
                var source = PresentationSource.FromVisual(this);
                double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
                Left = bounds.Left / scaleX;
                Top = bounds.Top / scaleY;
                Width = bounds.Width / scaleX;
            };

            LoadUserInfo();
            ApplyTheme();
            // 19.9.0: workspace dots + sliding indicator, and the weather
            // glyph's gentle pulse (both no-ops visually beyond this).
            RefreshWorkspaceIndicator(animate: false);
            UiAnimationHelper.StartGentlePulse(TxtWeather);
            ThemeEngine.ThemeChanged += () => Dispatcher.BeginInvoke(() =>
            {
                ApplyTheme();
                ThemeEngine.ApplyGlassBackdrop(this, rounded: false);
            });

            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clockTimer.Tick += (_, _) => UpdateClock();
            _clockTimer.Start();
            UpdateClock();

            _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _statusTimer.Tick += (_, _) => { UpdateLiveStatus(); };
            _statusTimer.Start();
            UpdateLiveStatus();

            NotificationService.NotificationsChanged += () => Dispatcher.BeginInvoke(UpdateNotificationBadge);
            FocusTimerService.Updated += () => Dispatcher.BeginInvoke(UpdateClock);
            AutoTilingService.TilingStateChanged += on => Dispatcher.BeginInvoke(() =>
            {
                BtnWsTile.Background = on ? ThemeEngine.AccentBrush : Brushes.Transparent;
                BtnWsTile.Foreground = on ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            });
            FocusTimerService.FocusDndSyncRequested += dnd => Dispatcher.BeginInvoke(() =>
            {
                NotificationService.IsFocusMode = dnd;
                BtnFocusMode.Background = dnd ? ThemeEngine.AccentBrush : Brushes.Transparent;
                BtnFocusMode.Foreground = dnd ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            });
            _ = System.Threading.Tasks.Task.Run(() => NotificationService.Start());
            UpdateNotificationBadge();
            _ = RefreshWeatherAsync();

            if (ConfigService.Current.NightLightPercent > 0)
            {
                _nightLight = new NightLightOverlayWindow();
                _nightLight.SetLevel(ConfigService.Current.NightLightPercent);
            }

            _hotCornerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
            _hotCornerTimer.Tick += (_, _) => CheckHotCorners();
            _hotCornerTimer.Start();
            RenderTopBarQuickApps();

            foreach (var hb in new[] { BtnTray, BtnUsb, BtnLang, BtnBluetooth, BtnNetwork, BtnBattery, BtnVolume, BtnScreenshot, BtnColorPicker, BtnClipboard, BtnMoreTools, BtnQuickSettings, BtnFocusMode, BtnNotifications })
            {
                var capturedBtn = hb;
                capturedBtn.MouseEnter += (_, _) => capturedBtn.Background = ThemeEngine.SurfaceHoverBrush;
                capturedBtn.MouseLeave += (_, _) => capturedBtn.Background = Brushes.Transparent;
            }
            InitializeBuiltInTrayContextMenus();
        }

        private void InitializeBuiltInTrayContextMenus()
        {
            static MenuItem Mk(string header, Action action)
            {
                var mi = new MenuItem { Header = header };
                mi.Click += (_, _) => action();
                return mi;
            }

            void AttachRightClickMenu(FrameworkElement btn, Func<ContextMenu> buildMenu)
            {
                btn.PreviewMouseRightButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    var cm = buildMenu();
                    cm.PlacementTarget = btn;
                    cm.IsOpen = true;
                };
            }

            AttachRightClickMenu(BtnTray, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open Tray Overflow", () => BtnTray_Click(BtnTray, new RoutedEventArgs())));
                cm.Items.Add(Mk("Refresh Tray Icons", () => { _lastTraySignature = ""; RefreshTrayIconsAsync(); }));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Show All Tray Icons on Top Bar", () =>
                {
                    ConfigService.Current.HiddenTrayIcons.Clear();
                    foreach (var t in _trayItems)
                        if (!ConfigService.Current.TrayIconOrder.Any(p => p.Equals(t.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                            ConfigService.Current.TrayIconOrder.Add(t.ExecutablePath);
                    ConfigService.Save();
                    ReloadTrayIconsFromSettings();
                }));
                cm.Items.Add(Mk("Hide All Tray Icons", () =>
                {
                    ConfigService.Current.HiddenTrayIcons = _trayItems.Select(t => t.ExecutablePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    ConfigService.Save();
                    ReloadTrayIconsFromSettings();
                }));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Taskbar Tray Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:taskbar")));
                cm.Items.Add(Mk("Smart DE Settings...", () => SettingsRequested?.Invoke()));
                return cm;
            });

            AttachRightClickMenu(BtnScreenshot, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Capture Region", () => ScreenshotRequested?.Invoke()));
                cm.Items.Add(Mk("Open Screenshots Folder", () =>
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
                    Directory.CreateDirectory(dir);
                    Win32ShellService.OpenFolder(dir);
                }));
                return cm;
            });

            AttachRightClickMenu(BtnColorPicker, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Pick Screen Color & Ruler", () => ColorPickerRequested?.Invoke()));
                cm.Items.Add(Mk("Themes & Colors Settings...", () => SettingsRequested?.Invoke()));
                return cm;
            });

            AttachRightClickMenu(BtnClipboard, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open Clipboard History", () => BtnClipboard_Click(BtnClipboard, new RoutedEventArgs())));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Clear Clipboard History", () =>
                {
                    ClipboardService.ClearHistory();
                    NotificationService.AddToast("Clipboard", "History Cleared", "Smart DE clipboard history cleared.");
                }));
                cm.Items.Add(Mk("Clear System Clipboard", () =>
                {
                    try { Clipboard.Clear(); } catch { }
                    NotificationService.AddToast("Clipboard", "System Clipboard Cleared", "Current Windows clipboard emptied.");
                }));
                return cm;
            });

            AttachRightClickMenu(BtnMoreTools, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open More Tools", () => BtnMoreTools_Click(BtnMoreTools, new RoutedEventArgs())));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Flipper Login", () => FlipperLoginRequested?.Invoke()));
                cm.Items.Add(Mk("Smart DE Files", () => (Application.Current as App)?.OpenFileManager()));
                cm.Items.Add(Mk("Dropdown Terminal", () => TerminalRequested?.Invoke()));
                cm.Items.Add(Mk("Smart DE Settings...", () => SettingsRequested?.Invoke()));
                return cm;
            });

            AttachRightClickMenu(BtnQuickSettings, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open Quick Settings", () => BtnQuickSettings_Click(BtnQuickSettings, new RoutedEventArgs())));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Settings", () => Win32ShellService.OpenWindowsSettings()));
                cm.Items.Add(Mk("Smart DE Settings...", () => SettingsRequested?.Invoke()));
                return cm;
            });

            AttachRightClickMenu(BtnFocusMode, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk(NotificationService.IsFocusMode ? "Turn Off Focus Mode" : "Turn On Focus Mode", () => BtnFocusMode_Click(BtnFocusMode, new RoutedEventArgs())));
                cm.Items.Add(new Separator());
                foreach (var (lbl, pct) in new[] { ("Dim: Off", 0), ("Dim: Light (25%)", 25), ("Dim: Medium (45%)", 45), ("Dim: Deep (65%)", 65) })
                {
                    int capPct = pct;
                    cm.Items.Add(Mk(lbl, () =>
                    {
                        _focusDimPercent = capPct;
                        if (capPct == 0) _focusDimmer?.Hide();
                        else
                        {
                            _focusDimmer ??= new FocusDimmerOverlayWindow();
                            _focusDimmer.SetDimLevel(capPct);
                            if (NotificationService.IsFocusMode) _focusDimmer.Show();
                        }
                    }));
                }
                return cm;
            });

            AttachRightClickMenu(BtnNotifications, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open Notification Center", () => BtnNotifications_Click(BtnNotifications, new RoutedEventArgs())));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Mark All Read", () => { NotificationService.MarkAllRead(); UpdateNotificationBadge(); }));
                cm.Items.Add(Mk("Clear All Notifications", () => { NotificationService.ClearAll(); UpdateNotificationBadge(); }));
                cm.Items.Add(Mk(NotificationService.IsFocusMode ? "Disable Do Not Disturb" : "Enable Do Not Disturb", () => BtnFocusMode_Click(BtnFocusMode, new RoutedEventArgs())));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Notification Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:notifications")));
                return cm;
            });

            AttachRightClickMenu(BtnUsb, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Show Connected Devices", () => BtnUsb_Click(BtnUsb, new RoutedEventArgs())));
                cm.Items.Add(Mk("Refresh Devices", () => UpdateDeviceCountBadgeAsync()));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Open Device Manager", () => Win32ShellService.Launch("devmgmt.msc")));
                cm.Items.Add(Mk("Windows USB Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:usb")));
                return cm;
            });

            AttachRightClickMenu(BtnLang, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Switch to Next Layout", () =>
                {
                    var langs = Win32ShellService.GetInputLanguages();
                    if (langs.Count > 1)
                    {
                        int cur = langs.FindIndex(l => l.IsCurrent);
                        var next = langs[(cur + 1) % langs.Count];
                        Win32ShellService.SwitchInputLanguage(next.Hkl);
                        TxtLang.Text = next.ShortCode;
                    }
                }));
                cm.Items.Add(Mk("Open Keyboard Language Switcher", () => BtnLang_Click(BtnLang, new RoutedEventArgs())));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Language Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:regionlanguage")));
                return cm;
            });

            AttachRightClickMenu(BtnBluetooth, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open Bluetooth Panel", () => BtnBluetooth_Click(BtnBluetooth, new RoutedEventArgs())));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Bluetooth Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:bluetooth")));
                cm.Items.Add(Mk("Open Device Manager", () => Win32ShellService.Launch("devmgmt.msc")));
                return cm;
            });

            AttachRightClickMenu(BtnNetwork, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open Wi-Fi & Network Panel", () => BtnNetwork_Click(BtnNetwork, new RoutedEventArgs())));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Wi-Fi Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:network-wifi")));
                cm.Items.Add(Mk("Windows Network & Internet Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:network")));
                cm.Items.Add(Mk("Network Connections (ncpa.cpl)", () => Win32ShellService.Launch("ncpa.cpl")));
                return cm;
            });

            AttachRightClickMenu(BtnBattery, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open Battery & Power Panel", () => BtnBattery_Click(BtnBattery, new RoutedEventArgs())));
                cm.Items.Add(Mk(PowerPlanService.IsGameModeActive ? "Disable Game Mode" : "Enable Game Mode", () =>
                {
                    _ = System.Threading.Tasks.Task.Run(() => PowerPlanService.ToggleGameMode());
                }));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Power & Battery Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:batterysaver")));
                return cm;
            });

            AttachRightClickMenu(BtnVolume, () =>
            {
                var (vol, muted) = AudioService.GetMasterVolume();
                var cm = new ContextMenu();
                cm.Items.Add(Mk(muted ? "Unmute Audio" : "Mute Audio", () =>
                {
                    bool nextMute = !muted;
                    AudioService.SetMute(nextMute);
                    TxtVolPct.Text = nextMute ? "Mute" : $"{vol}%";
                    _volumeOsd ??= new VolumeOsdWindow();
                    _volumeOsd.ShowVolume(vol, nextMute);
                }));
                cm.Items.Add(Mk("Open Volume & App Mixer", () => BtnVolume_Click(BtnVolume, new RoutedEventArgs())));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Sound Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:sound")));
                cm.Items.Add(Mk("Classic Sound Panel (mmsys.cpl)", () => Win32ShellService.Launch("mmsys.cpl")));
                return cm;
            });

            AttachRightClickMenu(BtnWeather, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open Weather & Forecast", () => BtnWeather_Click(BtnWeather, new RoutedEventArgs())));
                cm.Items.Add(Mk("Refresh Live Weather", () => _ = WeatherService.RefreshAsync()));
                return cm;
            });

            AttachRightClickMenu(BtnStats, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open Resource Statistics", () => ResourceMonitorRequested?.Invoke()));
                cm.Items.Add(Mk("Open Windows Task Manager", () => Win32ShellService.OpenTaskManager()));
                return cm;
            });

            AttachRightClickMenu(BtnUser, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open User Menu", () => BtnUser_Click(BtnUser, new RoutedEventArgs())));
                cm.Items.Add(Mk("Smart DE Settings...", () => SettingsRequested?.Invoke()));
                cm.Items.Add(Mk("Power Menu", () => PowerOverlayRequested?.Invoke()));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Account Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:yourinfo")));
                return cm;
            });

            AttachRightClickMenu(BtnTaskManager, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open Windows Task Manager", () => Win32ShellService.OpenTaskManager()));
                cm.Items.Add(Mk("Open Smart DE Resource Monitor", () => ResourceMonitorRequested?.Invoke()));
                return cm;
            });

            foreach (var mBtn in new FrameworkElement[] { BtnMediaInfo, BtnMediaPrev, BtnMediaPlay, BtnMediaNext })
            {
                AttachRightClickMenu(mBtn, () =>
                {
                    var cm = new ContextMenu();
                    cm.Items.Add(Mk("Play / Pause", () => MediaService.PlayPause()));
                    cm.Items.Add(Mk("Previous Track", () => MediaService.PrevTrack()));
                    cm.Items.Add(Mk("Next Track", () => MediaService.NextTrack()));
                    cm.Items.Add(new Separator());
                    cm.Items.Add(Mk("Open Volume & App Mixer", () => BtnVolume_Click(BtnVolume, new RoutedEventArgs())));
                    cm.Items.Add(Mk("Windows Sound Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:sound")));
                    return cm;
                });
            }
        }

        private void WorkspacePill_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            if (e.Delta > 0) BtnWsNext_Click(sender, new RoutedEventArgs());
            else if (e.Delta < 0) BtnWsPrev_Click(sender, new RoutedEventArgs());
            e.Handled = true;
        }

        private void BtnClock_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            ClipboardService.CopyToClipboard(stamp);
            NotificationService.AddToast("Clock", "Timestamp Copied", stamp);
            e.Handled = true;
        }

        private void BtnVolume_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            var (vol, muted) = AudioService.GetMasterVolume();
            int next = Math.Clamp(vol + (e.Delta > 0 ? 4 : -4), 0, 100);
            if (muted && e.Delta > 0) { AudioService.SetMute(false); muted = false; }
            AudioService.SetMasterVolume(next);
            TxtVolPct.Text = muted ? "Mute" : $"{next}%";
            _volumeOsd ??= new VolumeOsdWindow();
            _volumeOsd.ShowVolume(next, muted);
            e.Handled = true;
        }

        private void BtnVolume_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ChangedButton == System.Windows.Input.MouseButton.Middle)
            {
                var (vol, muted) = AudioService.GetMasterVolume();
                bool nextMute = !muted;
                AudioService.SetMute(nextMute);
                TxtVolPct.Text = nextMute ? "Mute" : $"{vol}%";
                _volumeOsd ??= new VolumeOsdWindow();
                _volumeOsd.ShowVolume(vol, nextMute);
                e.Handled = true;
            }
        }

        public void RenderTopBarQuickApps()
        {
            TopBarQuickPanel.Children.Clear();
            foreach (var app in ConfigService.Current.TopBarQuickApps.Take(4).ToList())
            {
                var captured = app;
                var btn = new Button
                {
                    Padding = new Thickness(4, 3, 4, 3),
                    Margin = new Thickness(0, 0, 1, 0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    AllowDrop = true,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = $"{captured.Name} (Right-click to unpin • Drop file to open)"
                };
                btn.DragOver += (_, de) =>
                {
                    if (de.Data.GetDataPresent(DataFormats.FileDrop)) { de.Effects = DragDropEffects.Copy; de.Handled = true; }
                };
                btn.Drop += (_, de) =>
                {
                    if (de.Data.GetDataPresent(DataFormats.FileDrop) && de.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                    {
                        Win32ShellService.Launch(captured.ExecutablePath, $"\"{files[0]}\"", displayName: captured.Name);
                        de.Handled = true;
                    }
                };
                var icon = IconHelper.GetIconForPath(captured.ExecutablePath);
                if (icon != null)
                {
                    var img = new Image { Source = icon, Width = 15, Height = 15, VerticalAlignment = VerticalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    btn.Content = img;
                }
                else
                {
                    btn.Content = new TextBlock { Text = captured.Name.Length > 0 ? captured.Name[..1].ToUpperInvariant() : "•", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = ThemeEngine.TextBrush };
                }
                btn.Click += (_, _) => Win32ShellService.Launch(captured.ExecutablePath, captured.Arguments, displayName: captured.Name);
                btn.MouseRightButtonUp += (_, _) =>
                {
                    var m = new ContextMenu();
                    int idx = ConfigService.Current.TopBarQuickApps.FindIndex(a => a.ExecutablePath.Equals(captured.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                    if (idx > 0)
                    {
                        var miLeft = new MenuItem { Header = "Move Left" };
                        miLeft.Click += (_, _) =>
                        {
                            var list = ConfigService.Current.TopBarQuickApps;
                            (list[idx - 1], list[idx]) = (list[idx], list[idx - 1]);
                            ConfigService.Save();
                            RenderTopBarQuickApps();
                        };
                        m.Items.Add(miLeft);
                    }
                    if (idx >= 0 && idx < ConfigService.Current.TopBarQuickApps.Count - 1)
                    {
                        var miRight = new MenuItem { Header = "Move Right" };
                        miRight.Click += (_, _) =>
                        {
                            var list = ConfigService.Current.TopBarQuickApps;
                            (list[idx + 1], list[idx]) = (list[idx], list[idx + 1]);
                            ConfigService.Save();
                            RenderTopBarQuickApps();
                        };
                        m.Items.Add(miRight);
                    }
                    if (File.Exists(captured.ExecutablePath))
                    {
                        var miLoc = new MenuItem { Header = "Open File Location" };
                        miLoc.Click += (_, _) => Win32ShellService.Launch("explorer.exe", $"/select,\"{captured.ExecutablePath}\"");
                        m.Items.Add(miLoc);
                    }
                    var miUnpin = new MenuItem { Header = "Unpin from TopBar" };
                    miUnpin.Click += (_, _) =>
                    {
                        ConfigService.Current.TopBarQuickApps.RemoveAll(a => a.ExecutablePath.Equals(captured.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                        ConfigService.Save();
                        RenderTopBarQuickApps();
                    };
                    m.Items.Add(miUnpin);
                    btn.ContextMenu = m;
                    m.IsOpen = true;
                };
                TopBarQuickPanel.Children.Add(btn);
            }
        }

        public void ApplyCompactMode()
        {
            TxtMediaNowPlaying.MaxWidth = IsCompactBar() ? 70 : 105;
            // Keep the AppBar reservation in sync with the bar's real height
            // (base height × row count), otherwise maximized windows leave a
            // gap (or slide under the bar).
            SyncBarHeight();
        }

        // ---------------------------------------------------------------
        // Permanent two-row layout (19.8.3)
        //
        // History: in 19.8.2 the left/right capsule groups were horizontal
        // StackPanels inside Auto-width Grid columns. A StackPanel never
        // shrinks, so when the combined desired width exceeded the bar,
        // WPF painted the groups OVER each other — and the dynamic
        // one-row/two-row evaluation that was added to work around it
        // kept changing the bar height (and with it the work area),
        // which fed the maximize flicker loop.
        //
        // Now, per Nia's instruction, the bar is ALWAYS two rows at a
        // fixed height (base height x 2) that never changes after start,
        // and the layout makes overlap impossible BY CONSTRUCTION:
        //   * Each row is a real Grid (RowOneGrid / RowTwoGrid in the
        //     XAML) with ONE capsule per cell. Grid cells tile — they
        //     cannot overlap each other, ever.
        //   * Every capsule carries ClipToBounds (CapsuleBorderStyle
        //     setter + the row grids themselves), so a capsule's content
        //     can shrink or scroll but can never paint into a
        //     neighbouring cell.
        //   * The flexible cell (Tray, row 2) is star-sized; its internal
        //     ScrollViewer absorbs any excess icons by scrolling.
        //   * Fixed cells are Auto-sized with hard content caps (text
        //     MaxWidth + CharacterEllipsis on stats/user/weather text),
        //     so every capsule has a bounded width.
        // Distribution (balanced across both rows): row 1 = menu /
        // workspaces (left) + Media + Monitors + Clock & Weather + User
        // (right); row 2 = Tray (star) + Tools (incl. quick apps) +
        // Status. There is no overflow evaluation, no moving capsules,
        // no hysteresis and no height toggling anymore.
        // ---------------------------------------------------------------

        private bool IsCompactBar() =>
            ConfigService.Current.CompactTopBar || (ActualWidth > 0 && ActualWidth < 1440);

        private int BaseBarHeightDip() => IsCompactBar() ? 34 : 40;

        /// <summary>The bar's height: ALWAYS two rows (19.8.3). Constant
        /// for the whole session (modulo the compact-mode base height).</summary>
        private int CurrentBarHeightDip() => BaseBarHeightDip() * 2;

        /// <summary>Applies the (constant) two-row bar height everywhere
        /// it matters: the window itself, the two grid rows, the shared
        /// height the window guard and the desktop layout read, and the
        /// AppBar work-area reservation.</summary>
        private void SyncBarHeight(bool fullRegister = false)
        {
            int heightDip = CurrentBarHeightDip();
            Height = heightDip;
            MainRow.Height = new GridLength(BaseBarHeightDip());
            SecondRow.Height = new GridLength(BaseBarHeightDip());
            Win32ShellService.CurrentTopBarHeightDip = heightDip;
            if (fullRegister)
                Win32ShellService.RegisterAppBar(this, Win32ShellService.ABE_TOP, heightDip);
            else
                Win32ShellService.UpdateAppBarPosition(this, Win32ShellService.ABE_TOP, heightDip);
        }

        /// <summary>Re-asserts the Top Bar's AppBar reservation at the
        /// current (constant) height. Called by App.xaml.cs when the
        /// window guard reports a maximized window outside the work area
        /// (19.8.3) — the window itself is never moved; the reservation
        /// is what future maximizes read.
        /// 19.9.0: LIGHTWEIGHT — ABM_QUERYPOS/SETPOS only, no geometry
        /// adoption (sizeWindow: false). The pre-19.9.0 path went through
        /// SyncBarHeight → UpdateAppBarPosition with sizing, rewriting
        /// the bar's Left/Top/Width/Height from the shell-returned rect
        /// on every guard-triggered re-assert; combined with the Dock's
        /// full re-registration that churn is a prime "windows shake"
        /// suspect. SyncBarHeight (with sizing) is still used where the
        /// height genuinely changes (compact mode).</summary>
        public void ReassertAppBar()
        {
            int heightDip = CurrentBarHeightDip();
            Win32ShellService.CurrentTopBarHeightDip = heightDip;
            Win32ShellService.UpdateAppBarPosition(this, Win32ShellService.ABE_TOP, heightDip, sizeWindow: false);
        }

        private void CheckHotCorners()
        {
            if (!ConfigService.Current.EnableHotCorners) return;
            if ((DateTime.UtcNow - _lastHotCornerUtc).TotalSeconds < 1.8) return;

            var pt = System.Windows.Forms.Cursor.Position;
            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);

            string action = "None";
            if (pt.X <= bounds.Left + 2 && pt.Y <= bounds.Top + 2) action = ConfigService.Current.HotCornerTopLeft;
            else if (pt.X >= bounds.Right - 3 && pt.Y <= bounds.Top + 2) action = ConfigService.Current.HotCornerTopRight;
            else if (pt.X <= bounds.Left + 2 && pt.Y >= bounds.Bottom - 3) action = ConfigService.Current.HotCornerBottomLeft;
            else if (pt.X >= bounds.Right - 3 && pt.Y >= bounds.Bottom - 3) action = ConfigService.Current.HotCornerBottomRight;

            if (string.IsNullOrEmpty(action) || action == "None") return;
            _lastHotCornerUtc = DateTime.UtcNow;

            switch (action)
            {
                case "StartMenu": StartMenuRequested?.Invoke(); break;
                case "Notifications": BtnNotifications_Click(this, new RoutedEventArgs()); break;
                case "QuickSettings": BtnQuickSettings_Click(this, new RoutedEventArgs()); break;
                case "Terminal": TerminalRequested?.Invoke(); break;
                case "PrivacyMode": TogglePrivacyMode(); break;
            }
        }

        private async System.Threading.Tasks.Task RefreshWeatherAsync()
        {
            var snap = await WeatherService.RefreshAsync();
            if (snap.IsLoaded)
            {
                TxtWeather.Text = $"{snap.IconGlyph} {WeatherService.ConvertTemp(snap.TempC):F0}{WeatherService.UnitSuffix}";
                BtnWeather.ToolTip = $"{snap.Location}: {snap.Condition} ({WeatherService.ConvertTemp(snap.TempC):F1}{WeatherService.UnitSuffix})";
            }
        }

        private DateTime _lastAppBarAssertUtc = DateTime.MinValue;

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_DEVICECHANGE = 0x0219;
            if (msg == WM_DEVICECHANGE)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    UpdateDeviceCountBadgeAsync();
                    DevicesChanged?.Invoke();
                });
            }
            else if (msg == Win32ShellService.AppBarCallbackMessage &&
                     wParam.ToInt32() == Win32ShellService.ABN_POSCHANGED)
            {
                // Another AppBar appeared/moved or the system adjusted the bar
                // layout: re-assert our reserved strip (debounced — our own
                // ABM_SETPOS can echo back as another POSCHANGED).
                // 19.9.0: the lightweight re-assert (no geometry adoption) —
                // the bar's height cannot change here, so there is nothing
                // for SyncBarHeight's sizing path to do.
                if ((DateTime.UtcNow - _lastAppBarAssertUtc).TotalMilliseconds > 600)
                {
                    _lastAppBarAssertUtc = DateTime.UtcNow;
                    // Re-assert with the CURRENT height (base × row count).
                    Dispatcher.BeginInvoke(ReassertAppBar);
                }
            }
            else if (msg == Win32ShellService.TaskbarCreatedMessageId)
            {
                // Explorer (re)started: every AppBar registration is gone.
                // Register from scratch (full ABM_NEW + SETPOS).
                _lastAppBarAssertUtc = DateTime.UtcNow;
                Dispatcher.BeginInvoke(() => SyncBarHeight(fullRegister: true));
            }
            return IntPtr.Zero;
        }

        private bool _deviceBadgeInFlight = false;

        private async void UpdateDeviceCountBadgeAsync()
        {
            if (_deviceBadgeInFlight) return;
            _deviceBadgeInFlight = true;
            try
            {
                int total = await System.Threading.Tasks.Task.Run(() =>
                {
                    var drives = DeviceService.GetRemovableDrives();
                    var usbDevs = DeviceService.GetPluggedUsbDevices();
                    return drives.Count + usbDevs.Count(d => d.IsRemovable);
                });
                TxtUsbCount.Text = total > 0 ? total.ToString() : "";
            }
            catch { }
            finally
            {
                _deviceBadgeInFlight = false;
            }
        }

        private void LoadUserInfo()
        {
            var (user, avatarPath) = Win32ShellService.GetWindowsUserInfo();
            TxtUserName.Text = user;
            TxtAvatarInitial.Text = string.IsNullOrEmpty(user) ? "U" : user.Substring(0, 1).ToUpperInvariant();
            if (!string.IsNullOrEmpty(avatarPath) && File.Exists(avatarPath))
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(avatarPath, UriKind.Absolute);
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 64;
                    bmp.EndInit();
                    bmp.Freeze();
                    ImgAvatar.Source = bmp;
                    ImgAvatar.Visibility = Visibility.Visible;
                    TxtAvatarInitial.Visibility = Visibility.Collapsed;
                }
                catch { }
            }
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            BarRoot.Background = ThemeEngine.BlendedBgBrush;
            BarRoot.BorderBrush = ThemeEngine.BorderBrush;
            BarRoot.BorderThickness = classic ? new Thickness(2, 0, 2, 2) : new Thickness(1, 0, 1, 1);
            BarRoot.CornerRadius = new CornerRadius(0, 0, classic ? 10 : 18, classic ? 10 : 18);
            BarRoot.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 14, ShadowDepth = 2, Opacity = 0.35 };
            RowZeroStrip.Background = classic ? ThemeEngine.BrushFromHex("#74B9DA") : Brushes.Transparent;
            RowDivider.Height = classic ? 2 : 1;
            RowDivider.Margin = classic ? new Thickness(-10, 0, -10, 0) : new Thickness(12, 0, 12, 0);
            RowDivider.Opacity = classic ? 1.0 : 0.16;
            RowDivider.Background = ThemeEngine.BorderBrush;

            // 19.9.0: the top hairline follows the theme accent.
            try
            {
                var accent = ThemeEngine.ParseColor(ThemeEngine.AccentHex);
                var hairline = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
                hairline.GradientStops.Add(new GradientStop(Color.FromArgb(0x10, accent.R, accent.G, accent.B), 0));
                hairline.GradientStops.Add(new GradientStop(Color.FromArgb(0x59, accent.R, accent.G, accent.B), 0.5));
                hairline.GradientStops.Add(new GradientStop(Color.FromArgb(0x10, accent.R, accent.G, accent.B), 1));
                hairline.Freeze();
                TopHairline.Background = hairline;
            }
            catch { }

            var fg = ThemeEngine.TextBrush;
            var fgSec = ThemeEngine.TextSecondaryBrush;
            var surf = ThemeEngine.SurfaceBrush;
            var border = ThemeEngine.BorderBrush;

            foreach (var btn in new[] { BtnStart, BtnSearch, BtnWsPrev, BtnWsLabel, BtnWsNext, BtnWsNew, BtnWsTile,
                BtnWindowStacker, BtnCloseActiveApp, BtnTerminal, BtnFiles, BtnWslPill, BtnClock, BtnWeather, BtnMediaInfo, BtnMediaPrev, BtnMediaPlay, BtnMediaNext,
                BtnTray, BtnUsb, BtnLang, BtnBluetooth, BtnNetwork, BtnVolume, BtnScreenshot, BtnColorPicker, BtnClipboard, BtnMoreTools, BtnQuickSettings, BtnFocusMode, BtnNotifications })
            {
                btn.Background = Brushes.Transparent;
                btn.Foreground = fg;
            }
            BtnCloseActiveApp.Foreground = ThemeEngine.DangerBrush;

            MediaPill.Background = surf;
            MediaPill.BorderBrush = border;
            MediaPill.BorderThickness = new Thickness(classic ? 1.5 : 1);
            MediaPill.CornerRadius = new CornerRadius(classic ? 6 : 12);
            ApplyCompactMode();
            ActiveAppPill.Background = surf;
            ActiveAppPill.BorderBrush = border;
            ActiveAppPill.BorderThickness = new Thickness(classic ? 1.5 : 1);
            ActiveAppPill.CornerRadius = new CornerRadius(classic ? 6 : 12);
            WorkspacePill.Background = surf;
            WorkspacePill.BorderBrush = classic ? border : ThemeEngine.BrushFromHex(ThemeEngine.AccentHex, 0.42);
            WorkspacePill.BorderThickness = new Thickness(classic ? 1.5 : 1);
            WorkspacePill.CornerRadius = new CornerRadius(classic ? 6 : 12);
            SystemCapsule.Background = surf;
            SystemCapsule.BorderBrush = border;
            SystemCapsule.BorderThickness = new Thickness(classic ? 1.5 : 1);
            SystemCapsule.CornerRadius = new CornerRadius(classic ? 6 : 12);
            ToolsCapsule.Background = surf;
            ToolsCapsule.BorderBrush = border;
            ToolsCapsule.BorderThickness = new Thickness(classic ? 1.5 : 1);
            ToolsCapsule.CornerRadius = new CornerRadius(classic ? 6 : 12);
            BtnStats.Background = surf;
            BtnStats.BorderBrush = border;
            BtnStats.Foreground = fg;
            BtnTaskManager.Background = surf;
            BtnTaskManager.BorderBrush = border;
            BtnTaskManager.Foreground = fg;
            BtnUser.Background = surf;
            BtnUser.BorderBrush = border;
            BtnUser.Foreground = fg;
            AvatarCircle.Background = ThemeEngine.AccentOrThemeGradientBrush;
            TxtAvatarInitial.Foreground = ThemeEngine.ContrastOnAccentBrush;
            TxtActiveWindow.Foreground = fgSec;

            ImgTopMenu.Source = ColorfulIconHelper.GetAppLogo();
            ImgTopSearch.Source = ColorfulIconHelper.GetIcon("search");
            ImgTopTerminal.Source = ColorfulIconHelper.GetIcon("terminal");
            ImgTopTaskMgr.Source = ColorfulIconHelper.GetIcon("taskmgr");
            ImgTopUsb.Source = ColorfulIconHelper.GetIcon("usb");
            ImgTopBluetooth.Source = ColorfulIconHelper.GetIcon("bluetooth");
            ImgTopNet.Source = ColorfulIconHelper.GetIcon("network");
            ImgTopVol.Source = ColorfulIconHelper.GetIcon("volume");
            ImgTopScreenshot.Source = ColorfulIconHelper.GetIcon("screenshot");
            ImgTopColorPicker.Source = ColorfulIconHelper.GetIcon("colorpicker");
            ImgTopClipboard.Source = ColorfulIconHelper.GetIcon("clipboard");
            ImgTopQuickSet.Source = ColorfulIconHelper.GetIcon("quicksettings");
            ImgTopFocus.Source = ColorfulIconHelper.GetIcon("focus");
            ImgTopNotif.Source = ColorfulIconHelper.GetIcon("notifications");

            foreach (var vb in new[] { VizBar1, VizBar2, VizBar3, VizBar4 })
                vb.Background = ThemeEngine.AccentBrush;

            BtnWsTile.Background = AutoTilingService.IsEnabled ? ThemeEngine.AccentBrush : Brushes.Transparent;
            BtnWsTile.Foreground = AutoTilingService.IsEnabled ? ThemeEngine.ContrastOnAccentBrush : fg;

            // 19.9.0: workspace dots take the new theme's brushes too.
            _wsDotCount = 0;
            _wsIndicator = null;
            RefreshWorkspaceIndicator(animate: false);
        }

        private long _prevNetRx;
        private long _prevNetTx;
        private DateTime _prevNetUtc = DateTime.MinValue;

        private string BuildTopBarStatsText(double cpu, double ram)
        {
            var parts = new List<string>();
            if (ConfigService.Current.ShowTopBarCpu) parts.Add($"CPU {cpu:F0}%");
            if (ConfigService.Current.ShowTopBarRam) parts.Add($"RAM {ram:F0}%");
            if (ConfigService.Current.ShowTopBarNetSpeed)
            {
                try
                {
                    long rx = 0, tx = 0;
                    foreach (var nic in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up ||
                            nic.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                        var st = nic.GetIPv4Statistics();
                        rx += st.BytesReceived;
                        tx += st.BytesSent;
                    }
                    var now = DateTime.UtcNow;
                    if (_prevNetUtc != DateTime.MinValue)
                    {
                        double sec = Math.Max(0.5, (now - _prevNetUtc).TotalSeconds);
                        double downKbps = Math.Max(0, (rx - _prevNetRx) / sec / 1024.0);
                        double upKbps = Math.Max(0, (tx - _prevNetTx) / sec / 1024.0);
                        string fmtDown = downKbps >= 1024 ? $"{downKbps / 1024:F1}M" : $"{downKbps:F0}K";
                        string fmtUp = upKbps >= 1024 ? $"{upKbps / 1024:F1}M" : $"{upKbps:F0}K";
                        parts.Add($"↓{fmtDown} ↑{fmtUp}");
                    }
                    _prevNetRx = rx;
                    _prevNetTx = tx;
                    _prevNetUtc = now;
                }
                catch { }
            }
            return parts.Count > 0 ? string.Join("  ", parts) : "Stats";
        }

        private void BtnBattery_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader("Battery & Power"));

            try
            {
                var ps = System.Windows.Forms.SystemInformation.PowerStatus;
                int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
                bool charging = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                string rem = ps.BatteryLifeRemaining > 0
                    ? $"{ps.BatteryLifeRemaining / 3600}h {(ps.BatteryLifeRemaining % 3600) / 60}m remaining"
                    : (charging ? "Plugged in" : "Estimating…");

                stack.Children.Add(new TextBlock
                {
                    Text = $"{pct}%  •  {(charging ? "Charging" : "On Battery")}",
                    FontSize = 18,
                    FontWeight = FontWeights.Bold,
                    Foreground = ThemeEngine.AccentBrush
                });
                stack.Children.Add(new TextBlock
                {
                    Text = rem,
                    FontSize = 11.5,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    Margin = new Thickness(0, 2, 0, 6)
                });
                stack.Children.Add(new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = Math.Clamp(pct, 0, 100),
                    Height = 6,
                    Margin = new Thickness(0, 0, 0, 10),
                    Foreground = pct <= 20 && !charging ? ThemeEngine.DangerBrush : ThemeEngine.AccentBrush,
                    Background = ThemeEngine.SurfaceBrush,
                    BorderThickness = new Thickness(0)
                });
            }
            catch { }

            stack.Children.Add(new TextBlock
            {
                Text = "Power Plan",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var plansGrid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var plan in PowerPlanService.GetPowerPlans().Take(3))
            {
                string shortName = plan.Name.Contains("High", StringComparison.OrdinalIgnoreCase) ? "Perf"
                    : plan.Name.Contains("Saver", StringComparison.OrdinalIgnoreCase) ? "Saver"
                    : "Balanced";
                string guid = plan.Guid;
                var pBtn = MakeActionButton(plan.IsActive ? $"✓ {shortName}" : shortName, () =>
                {
                    PowerPlanService.SetActivePlan(guid);
                    _activeFlyout?.CloseSafe();
                });
                plansGrid.Children.Add(pBtn);
            }
            stack.Children.Add(plansGrid);

            bool awake = PowerPlanService.IsKeepAwakeActive;
            stack.Children.Add(MakeActionButton(awake ? "☕ Keep Awake: ON (Click to disable)" : "☕ Keep Awake (Prevent Sleep)", () =>
            {
                bool on = PowerPlanService.ToggleKeepAwake();
                NotificationService.AddToast("Power", on ? "Keep Awake Enabled" : "Keep Awake Disabled", on ? "PC will stay awake." : "Normal sleep restored.");
                _activeFlyout?.CloseSafe();
            }));

            stack.Children.Add(MakeActionButton("📊 Battery Health Report", () =>
            {
                _activeFlyout?.CloseSafe();
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        string rep = Path.Combine(Path.GetTempPath(), "smartde-battery-report.html");
                        var psi = new System.Diagnostics.ProcessStartInfo("powercfg.exe", $"/batteryreport /output \"{rep}\"")
                        {
                            CreateNoWindow = true,
                            UseShellExecute = false
                        };
                        using (var p = System.Diagnostics.Process.Start(psi))
                        {
                            p?.WaitForExit(5000);
                        }
                        if (File.Exists(rep))
                        {
                            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(rep) { UseShellExecute = true });
                        }
                    }
                    catch { }
                });
            }));

            stack.Children.Add(MakeActionButton("Windows Battery Settings", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:batterysaver");
                _activeFlyout?.CloseSafe();
            }));

            ShowFlyout(stack, 310, 40);
        }

        /// <summary>Status-capsule battery indicator (UI polish pass): hidden on
        /// desktops without a battery, otherwise percent + level glyph.</summary>
        private void UpdateBatteryIndicator()
        {
            try
            {
                var ps = System.Windows.Forms.SystemInformation.PowerStatus;
                if (ps.BatteryChargeStatus == System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)
                {
                    BtnBattery.Visibility = Visibility.Collapsed;
                    return;
                }
                BtnBattery.Visibility = Visibility.Visible;
                int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
                bool charging = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                TxtBattery.Text = $"{pct}%";
                TxtBatteryGlyph.Text = charging
                    ? "\uE85B"
                    : ((char)(0xE850 + Math.Clamp(pct / 10, 0, 9))).ToString();
                BtnBattery.ToolTip = charging ? $"Battery {pct}% (Charging)" : $"Battery {pct}%";
            }
            catch { }
        }

        private DateTime _lastLowBatteryAlertUtc = DateTime.MinValue;
        private DateTime _lastHighRamAlertUtc = DateTime.MinValue;

        private void CheckSystemHealthAlerts(double ramPercent)
        {
            var now = DateTime.UtcNow;
            if (ramPercent >= 92 && (now - _lastHighRamAlertUtc).TotalMinutes >= 5)
            {
                _lastHighRamAlertUtc = now;
                NotificationService.AddToast("System Health", $"High RAM Usage ({ramPercent:F0}%)", "Consider closing unused apps or cleaning temp files.");
            }

            try
            {
                var ps = System.Windows.Forms.SystemInformation.PowerStatus;
                if (ps.BatteryChargeStatus != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery &&
                    ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline &&
                    ps.BatteryLifePercent <= 0.20f &&
                    (now - _lastLowBatteryAlertUtc).TotalMinutes >= 5)
                {
                    _lastLowBatteryAlertUtc = now;
                    int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
                    NotificationService.AddToast("Battery Low", $"Battery at {pct}%", "Plug in your charger or switch to Power Saver.");
                }
            }
            catch { }
        }

        private DateTime? _countdownEndUtc;

        private void StartCountdown(int minutes)
        {
            _countdownEndUtc = minutes > 0 ? DateTime.UtcNow.AddMinutes(minutes) : null;
            UpdateClock();
        }

        private void UpdateClock()
        {
            string baseClock = DateTime.Now.ToString("HH:mm  ddd d");
            if (_countdownEndUtc.HasValue)
            {
                var rem = _countdownEndUtc.Value - DateTime.UtcNow;
                if (rem <= TimeSpan.Zero)
                {
                    _countdownEndUtc = null;
                    NotificationService.AddToast("Timer Finished", "Countdown Complete", "Your quick countdown timer has ended.");
                }
                else
                {
                    baseClock = $"{baseClock}  ⏳ {(int)rem.TotalMinutes:D2}:{rem.Seconds:D2}";
                }
            }
            if (FocusTimerService.IsRunning)
                TxtClock.Text = $"{baseClock}  ⏱ {FocusTimerService.FormatRemaining()}";
            else
                TxtClock.Text = baseClock;

            if (ConfigService.Current.ScheduledTasks.Count > 0)
            {
                string hhmm = DateTime.Now.ToString("HH:mm");
                string today = DateTime.Now.ToString("yyyy-MM-dd");
                bool changed = false;
                foreach (var task in ConfigService.Current.ScheduledTasks)
                {
                    if (!string.IsNullOrWhiteSpace(task.Command) &&
                        task.TimeHHmm == hhmm &&
                        task.LastRunDate != today)
                    {
                        task.LastRunDate = today;
                        changed = true;
                        SearchActionService.RunQuickScript("PowerShell", task.Command);
                        NotificationService.AddToast("Scheduled Task", $"Ran {hhmm} Task", task.Command);
                    }
                }
                if (changed) ConfigService.Save();
            }
        }

        private async void UpdateLiveStatus()
        {
            if (_statusUpdateInFlight) return;
            _statusUpdateInFlight = true;
            try
            {
                var snap = await System.Threading.Tasks.Task.Run(() =>
                {
                    var stats = SystemMonitorService.CaptureLite();
                    var volInfo = AudioService.GetMasterVolume();
                    var langs = Win32ShellService.GetInputLanguages();
                    var net = SystemMonitorService.GetNetworkSummary();
                    var openWins = Win32ShellService.GetOpenWindows();
                    var fgWin = openWins.FirstOrDefault(w => w.IsActive);
                    var media = MediaService.GetNowPlayingInfo();
                    if (ConfigService.Current.FlipperLockOnUnplug)
                        FlipperLoginService.TickLockOnUnplug(true);
                    if (ConfigService.Current.EnableAutoAudioDucking && _statusTickCount % 3 == 0)
                        AudioService.TickAutoDucking();
                    return (stats, volInfo, langs, net, fgWin, media);
                });

                TxtMiniStats.Text = BuildTopBarStatsText(snap.stats.CpuPercent, snap.stats.RamPercent);
                TxtMiniStats.Foreground = (snap.stats.CpuPercent >= 85 || snap.stats.RamPercent >= 90)
                    ? ThemeEngine.DangerBrush
                    : ThemeEngine.TextBrush;
                var upTs = TimeSpan.FromMilliseconds(Environment.TickCount64);
                BtnStats.ToolTip = $"CPU {snap.stats.CpuPercent:F0}%  •  RAM {snap.stats.RamPercent:F0}%  •  Uptime {(int)upTs.TotalHours}h {upTs.Minutes}m\nClick to open Resource Statistics";
                CheckSystemHealthAlerts(snap.stats.RamPercent);
                if (ConfigService.Current.EnableAutoThemeSchedule && _statusTickCount % 20 == 1)
                {
                    int hr = DateTime.Now.Hour;
                    bool isDay = hr >= ConfigService.Current.DayStartHour && hr < ConfigService.Current.NightStartHour;
                    string desiredTheme = isDay ? ConfigService.Current.DayThemeName : ConfigService.Current.NightThemeName;
                    if (!string.IsNullOrEmpty(desiredTheme) &&
                        !ConfigService.Current.ThemeName.Equals(desiredTheme, StringComparison.OrdinalIgnoreCase) &&
                        ThemeEngine.Palettes.ContainsKey(desiredTheme))
                    {
                        ThemeEngine.SetTheme(desiredTheme);
                    }
                }
                TxtVolPct.Text = snap.volInfo.IsMuted ? "Mute" : $"{snap.volInfo.Percent}%";
                UpdateBatteryIndicator();

                var cur = snap.langs.FirstOrDefault(l => l.IsCurrent) ?? snap.langs.FirstOrDefault();
                if (cur != null) TxtLang.Text = cur.ShortCode;

                _statusTickCount++;
                if (_statusTickCount == 1 || _statusTickCount % 4 == 0)
                    UpdateDeviceCountBadgeAsync();

                BtnNetwork.ToolTip = snap.net.IsWifiConnected ? "Wi-Fi Connected" : (snap.net.HasEthernet ? "Ethernet Connected" : "Disconnected");

                _activeWindow = snap.fgWin;
                if (snap.fgWin != null)
                {
                    TxtActiveWindow.Text = $"{snap.fgWin.ProcessName}: {snap.fgWin.Title}";
                    BtnCloseActiveApp.Visibility = Visibility.Visible;
                    if (snap.fgWin.Icon != null)
                    {
                        ImgActiveApp.Source = snap.fgWin.Icon;
                        ImgActiveApp.Visibility = Visibility.Visible;
                        TxtActiveIconFallback.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        ImgActiveApp.Visibility = Visibility.Collapsed;
                        TxtActiveIconFallback.Visibility = Visibility.Visible;
                    }
                }
                else
                {
                    TxtActiveWindow.Text = "Desktop";
                    BtnCloseActiveApp.Visibility = Visibility.Collapsed;
                    ImgActiveApp.Visibility = Visibility.Collapsed;
                    TxtActiveIconFallback.Visibility = Visibility.Visible;
                }

                if (snap.media.HasMedia)
                {
                    TxtMediaNowPlaying.Text = snap.media.Label;
                    var rng = Random.Shared;
                    VizBar1.Height = rng.Next(4, 13);
                    VizBar2.Height = rng.Next(5, 14);
                    VizBar3.Height = rng.Next(4, 13);
                    VizBar4.Height = rng.Next(5, 14);
                    if (snap.media.Icon != null)
                    {
                        ImgMediaApp.Source = snap.media.Icon;
                        ImgMediaApp.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        ImgMediaApp.Visibility = Visibility.Collapsed;
                    }
                    BtnMediaInfo.Visibility = Visibility.Visible;
                    var accentColor = ThemeEngine.AccentBrush.Color;
                    if (MediaPill.Effect is not System.Windows.Media.Effects.DropShadowEffect existingGlow || existingGlow.Color != accentColor)
                    {
                        MediaPill.Effect = new System.Windows.Media.Effects.DropShadowEffect
                        {
                            Color = accentColor,
                            BlurRadius = 10,
                            ShadowDepth = 0,
                            Opacity = 0.45
                        };
                    }
                }
                else
                {
                    BtnMediaInfo.Visibility = Visibility.Collapsed;
                    MediaPill.Effect = null;
                }

                if (_statusTickCount == 1 || _statusTickCount % 3 == 0)
                    RefreshTrayIconsAsync();
            }
            catch { }
            finally
            {
                _statusUpdateInFlight = false;
            }
        }

        private void UpdateNotificationBadge()
        {
            int c = NotificationService.UnreadCount;
            TxtNotifCount.Text = c > 0 ? c.ToString() : "";
            TxtNotifCount.Foreground = ThemeEngine.AccentBrush;
        }

        private async void RefreshTrayIconsAsync()
        {
            if (_trayRefreshInFlight) return;
            _trayRefreshInFlight = true;
            try
            {
                var items = await System.Threading.Tasks.Task.Run(() => TrayIconService.GetActiveTrayIcons());
                _trayItems = SortTrayItemsByConfig(items);
                var hidden = new HashSet<string>(ConfigService.Current.HiddenTrayIcons, StringComparer.OrdinalIgnoreCase);

                var visible = _trayItems
                    .Where(t => !hidden.Contains(t.ExecutablePath) &&
                                (t.IsPromoted || ConfigService.Current.TrayIconOrder.Contains(t.ExecutablePath, StringComparer.OrdinalIgnoreCase)))
                    .ToList();
                if (visible.Count == 0 && hidden.Count < _trayItems.Count)
                    visible = _trayItems.Where(t => !hidden.Contains(t.ExecutablePath)).Take(4).ToList();

                string sig = string.Join("|", visible.Select(v => v.ExecutablePath));
                if (sig == _lastTraySignature) return;
                _lastTraySignature = sig;

                TrayIconsPanel.Children.Clear();
                foreach (var item in visible)
                {
                    var tile = new Border
                    {
                        Width = 26,
                        Height = 26,
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(3),
                        Margin = new Thickness(1, 0, 1, 0),
                        // UI polish: every tray tile rests on the same subtle chip
                        // so colour and line icons read as one family.
                        Background = ThemeEngine.ChipBrush,
                        Cursor = System.Windows.Input.Cursors.Hand,
                        ToolTip = $"{item.Tooltip}\n(Left-click: Open • Right-click: Native App Menu • Shift+Right-click / Middle-click: Smart DE Options • Drag to reorder/hide)",
                        AllowDrop = true,
                        Tag = item
                    };
                    if (item.Icon != null)
                    {
                        var img = new Image { Source = item.Icon, Width = 16, Height = 16, IsHitTestVisible = false };
                        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                        tile.Child = img;
                    }
                    else
                    {
                        tile.Child = new TextBlock
                        {
                            Text = string.IsNullOrEmpty(item.Name) ? "?" : item.Name.Substring(0, 1),
                            Foreground = ThemeEngine.TextBrush,
                            FontSize = 11,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            IsHitTestVisible = false
                        };
                    }

                    bool didDrag = false;
                    tile.MouseEnter += (_, _) => tile.Background = ThemeEngine.SurfaceHoverBrush;
                    tile.MouseLeave += (_, _) => tile.Background = ThemeEngine.ChipBrush;
                    tile.MouseLeftButtonDown += (_, e) =>
                    {
                        didDrag = false;
                        _trayDragStart = e.GetPosition(this);
                    };
                    tile.MouseMove += (_, e) =>
                    {
                        if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed && !didDrag)
                        {
                            var pos = e.GetPosition(this);
                            if (Math.Abs(pos.X - _trayDragStart.X) > 5 || Math.Abs(pos.Y - _trayDragStart.Y) > 5)
                            {
                                didDrag = true;
                                var data = new DataObject();
                                data.SetData("GrouvyaTrayIcon", item);
                                var effect = DragDrop.DoDragDrop(tile, data, DragDropEffects.Move);
                                if (effect == DragDropEffects.None && GetCursorPos(out var cur))
                                {
                                    var src = PresentationSource.FromVisual(this);
                                    double scaleY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
                                    if ((cur.Y / scaleY) > (Top + ActualHeight + 10))
                                    {
                                        ToggleTrayIconHidden(item.ExecutablePath, hide: true);
                                    }
                                }
                            }
                        }
                    };
                    tile.DragOver += (_, e) =>
                    {
                        if (e.Data.GetDataPresent("GrouvyaTrayIcon"))
                        {
                            e.Effects = DragDropEffects.Move;
                            tile.Background = ThemeEngine.AccentBrush;
                            e.Handled = true;
                        }
                    };
                    tile.DragLeave += (_, _) => tile.Background = ThemeEngine.ChipBrush;
                    tile.Drop += (_, e) =>
                    {
                        tile.Background = ThemeEngine.ChipBrush;
                        if (e.Data.GetDataPresent("GrouvyaTrayIcon") &&
                            e.Data.GetData("GrouvyaTrayIcon") is TrayAppItem dragged &&
                            !dragged.ExecutablePath.Equals(item.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                        {
                            ReorderTrayIcon(dragged.ExecutablePath, item.ExecutablePath);
                        }
                    };

                    tile.MouseLeftButtonUp += (_, e) =>
                    {
                        e.Handled = true;
                        if (!didDrag) ActivateTrayItem(item);
                        didDrag = false;
                    };
                    tile.MouseDown += (_, e) =>
                    {
                        if (e.ChangedButton == System.Windows.Input.MouseButton.Middle)
                        {
                            e.Handled = true;
                            ShowTrayItemContextMenu(item, tile, fromOverflow: false);
                        }
                    };
                    tile.MouseRightButtonUp += async (_, e) =>
                    {
                        e.Handled = true;
                        if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) == System.Windows.Input.ModifierKeys.Shift)
                        {
                            ShowTrayItemContextMenu(item, tile, fromOverflow: false);
                            return;
                        }
                        try
                        {
                            int barBottomPx = (int)Math.Ceiling((Top + ActualHeight) * (PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M22 ?? 1.0));
                            bool shown = await NativeTrayForwarderService.TryShowNativeContextMenuAsync(item, clickPt: null, minTopPx: barBottomPx);
                            if (!shown)
                                ShowTrayItemContextMenu(item, tile, fromOverflow: false);
                        }
                        catch
                        {
                            ShowTrayItemContextMenu(item, tile, fromOverflow: false);
                        }
                    };
                    TrayIconsPanel.Children.Add(tile);
                }
            }
            catch { }
            finally
            {
                _trayRefreshInFlight = false;
            }
        }

        private static List<TrayAppItem> SortTrayItemsByConfig(List<TrayAppItem> items)
        {
            var order = ConfigService.Current.TrayIconOrder;
            if (order.Count == 0) return items;
            return items.OrderBy(i =>
            {
                int idx = order.FindIndex(p => p.Equals(i.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                return idx >= 0 ? idx : int.MaxValue;
            }).ThenByDescending(i => i.IsPromoted).ToList();
        }

        private void EnsureTrayOrderInitialized()
        {
            foreach (var t in _trayItems)
            {
                if (!ConfigService.Current.TrayIconOrder.Any(p => p.Equals(t.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                    ConfigService.Current.TrayIconOrder.Add(t.ExecutablePath);
            }
        }

        private void ReorderTrayIcon(string sourceExe, string targetExe)
        {
            EnsureTrayOrderInitialized();
            var order = ConfigService.Current.TrayIconOrder;
            int srcIdx = order.FindIndex(p => p.Equals(sourceExe, StringComparison.OrdinalIgnoreCase));
            int dstIdx = order.FindIndex(p => p.Equals(targetExe, StringComparison.OrdinalIgnoreCase));
            if (srcIdx < 0 || dstIdx < 0 || srcIdx == dstIdx) return;

            string item = order[srcIdx];
            order.RemoveAt(srcIdx);
            order.Insert(dstIdx, item);
            ConfigService.Save();
            _lastTraySignature = "";
            RefreshTrayIconsAsync();
        }

        private void MoveTrayIconByOffset(string exe, int delta)
        {
            EnsureTrayOrderInitialized();
            var order = ConfigService.Current.TrayIconOrder;
            int idx = order.FindIndex(p => p.Equals(exe, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return;
            int newIdx = Math.Clamp(idx + delta, 0, order.Count - 1);
            if (newIdx == idx) return;

            string item = order[idx];
            order.RemoveAt(idx);
            order.Insert(newIdx, item);
            ConfigService.Save();
            _lastTraySignature = "";
            RefreshTrayIconsAsync();
        }

        public void ReloadTrayIconsFromSettings()
        {
            _lastTraySignature = "";
            RefreshTrayIconsAsync();
        }

        private void ToggleTrayIconHidden(string exe, bool hide)
        {
            ConfigService.Current.HiddenTrayIcons.RemoveAll(p => p.Equals(exe, StringComparison.OrdinalIgnoreCase));
            if (hide)
            {
                ConfigService.Current.HiddenTrayIcons.Add(exe);
            }
            else if (!ConfigService.Current.TrayIconOrder.Any(p => p.Equals(exe, StringComparison.OrdinalIgnoreCase)))
            {
                ConfigService.Current.TrayIconOrder.Add(exe);
            }
            ConfigService.Save();
            _lastTraySignature = "";
            RefreshTrayIconsAsync();
        }

        private void TrayScroll_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            TrayScroll.ScrollToHorizontalOffset(TrayScroll.HorizontalOffset - e.Delta * 0.4);
            e.Handled = true;
        }

        private void TrayIconsPanel_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("GrouvyaTrayIcon"))
            {
                TrayIconsPanel.Background = ThemeEngine.SurfaceHoverBrush;
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
        }

        private void TrayIconsPanel_Drop(object sender, DragEventArgs e)
        {
            TrayIconsPanel.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            if (e.Data.GetDataPresent("GrouvyaTrayIcon") &&
                e.Data.GetData("GrouvyaTrayIcon") is TrayAppItem dragged)
            {
                ToggleTrayIconHidden(dragged.ExecutablePath, hide: false);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetCursorPos(out System.Drawing.Point lpPoint);

        private void BtnTray_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("GrouvyaTrayIcon"))
            {
                e.Effects = DragDropEffects.Move;
                BtnTray.Background = ThemeEngine.AccentBrush;
                e.Handled = true;
            }
        }

        private void BtnTray_DragLeave(object sender, DragEventArgs e)
        {
            BtnTray.Background = Brushes.Transparent;
        }

        private void BtnTray_Drop(object sender, DragEventArgs e)
        {
            BtnTray.Background = Brushes.Transparent;
            if (e.Data.GetDataPresent("GrouvyaTrayIcon") &&
                e.Data.GetData("GrouvyaTrayIcon") is TrayAppItem dragged)
            {
                ToggleTrayIconHidden(dragged.ExecutablePath, hide: true);
            }
        }
        private static void ActivateTrayItem(TrayAppItem item)
        {
            if (Win32ShellService.IsValidWindow(item.Hwnd))
            {
                Win32ShellService.FocusWindow(item.Hwnd);
                return;
            }

            IntPtr found = Win32ShellService.FindBestWindowForProcess(item.ProcessName, item.ProcessId);
            if (found != IntPtr.Zero)
            {
                item.Hwnd = found;
                Win32ShellService.FocusWindow(found);
                return;
            }

            // Try invoking the genuine Windows tray icon click handler first (opens minimized-to-tray apps)
            if (NativeTrayForwarderService.TryInvokeNativeLeftClick(item))
                return;

            if (item.ProcessName.Equals("SecurityHealthSystray", StringComparison.OrdinalIgnoreCase))
            {
                Win32ShellService.Launch("windowsdefender:");
                return;
            }

            if (!string.IsNullOrEmpty(item.ExecutablePath))
                Win32ShellService.Launch(item.ExecutablePath);
        }

        private void ShowTrayItemContextMenu(TrayAppItem item, FrameworkElement anchor, bool fromOverflow)
        {
            var menu = new ContextMenu { PlacementTarget = anchor };

            var miNative = new MenuItem { Header = $"Open Native {item.Name} Tray Menu" };
            miNative.Click += async (_, _) =>
            {
                try
                {
                    if (fromOverflow) _activeFlyout?.CloseSafe();
                    int barBottomPx = (int)Math.Ceiling((Top + ActualHeight) * (PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M22 ?? 1.0));
                    await NativeTrayForwarderService.TryShowNativeContextMenuAsync(item, clickPt: null, minTopPx: barBottomPx);
                }
                catch { }
            };
            menu.Items.Add(miNative);

            var miOpen = new MenuItem { Header = $"Open / Focus {item.Name}" };
            miOpen.Click += (_, _) =>
            {
                ActivateTrayItem(item);
                if (fromOverflow) _activeFlyout?.CloseSafe();
            };
            menu.Items.Add(miOpen);

            IntPtr liveHwnd = Win32ShellService.IsValidWindow(item.Hwnd)
                ? item.Hwnd
                : Win32ShellService.FindBestWindowForProcess(item.ProcessName, item.ProcessId);
            if (liveHwnd != IntPtr.Zero)
            {
                item.Hwnd = liveHwnd;
                var miMin = new MenuItem { Header = $"Minimize {item.Name}" };
                miMin.Click += (_, _) => Win32ShellService.MinimizeWindow(liveHwnd);
                menu.Items.Add(miMin);
            }

            menu.Items.Add(new Separator());

            if (!fromOverflow)
            {
                var miLeft = new MenuItem { Header = "Move Left" };
                miLeft.Click += (_, _) => MoveTrayIconByOffset(item.ExecutablePath, -1);
                menu.Items.Add(miLeft);

                var miRight = new MenuItem { Header = "Move Right" };
                miRight.Click += (_, _) => MoveTrayIconByOffset(item.ExecutablePath, +1);
                menu.Items.Add(miRight);
            }

            bool isHidden = ConfigService.Current.HiddenTrayIcons.Contains(item.ExecutablePath, StringComparer.OrdinalIgnoreCase);
            var miVis = new MenuItem { Header = isHidden ? "Show on Top Bar" : "Hide from Top Bar" };
            miVis.Click += (_, _) =>
            {
                ToggleTrayIconHidden(item.ExecutablePath, hide: !isHidden);
                if (fromOverflow) _activeFlyout?.CloseSafe();
            };
            menu.Items.Add(miVis);

            menu.Items.Add(new Separator());
            if (!string.IsNullOrWhiteSpace(item.ExecutablePath))
            {
                var miLoc = new MenuItem { Header = "Open File Location" };
                miLoc.Click += (_, _) =>
                {
                    Win32ShellService.Launch("explorer.exe", $"/select,\"{item.ExecutablePath}\"");
                    if (fromOverflow) _activeFlyout?.CloseSafe();
                };
                menu.Items.Add(miLoc);
            }

            menu.Items.Add(new Separator());
            if (TrayAppControlService.IsProtected(item))
            {
                menu.Items.Add(new MenuItem
                {
                    Header = "Protected system process",
                    IsEnabled = false
                });
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(item.ExecutablePath) && File.Exists(item.ExecutablePath))
                {
                    var miRestart = new MenuItem { Header = $"Restart {item.Name}" };
                    miRestart.Click += async (_, _) =>
                    {
                        try
                        {
                            if (fromOverflow) _activeFlyout?.CloseSafe();
                            var outcome = await TrayAppControlService.QuitGracefullyAsync(item);
                            if (outcome == TrayAppControlService.QuitOutcome.StillRunning)
                                TrayAppControlService.ForceKill(item);
                            await System.Threading.Tasks.Task.Delay(350);
                            Win32ShellService.Launch(item.ExecutablePath);
                            _lastTraySignature = "";
                            RefreshTrayIconsAsync();
                        }
                        catch (Exception ex)
                        {
                            NotificationService.AddToast("Tray", "Restart Failed", ex.Message);
                        }
                    };
                    menu.Items.Add(miRestart);
                }

                var miQuit = new MenuItem { Header = $"Quit {item.Name}" };
                miQuit.Click += async (_, _) =>
                {
                    try
                    {
                        if (fromOverflow) _activeFlyout?.CloseSafe();
                        await QuitTrayAppAsync(item);
                    }
                    catch (Exception ex)
                    {
                        NotificationService.AddToast("Tray", "Quit Failed", ex.Message);
                    }
                };
                menu.Items.Add(miQuit);

                bool responding = TrayAppControlService.IsResponding(item);
                var miKill = new MenuItem
                {
                    Header = responding ? $"Force Kill {item.Name}" : $"Force Kill {item.Name} (not responding)"
                };
                miKill.Click += (_, _) =>
                {
                    if (fromOverflow) _activeFlyout?.CloseSafe();
                    ForceKillTrayApp(item);
                };
                menu.Items.Add(miKill);
            }

            menu.Items.Add(new Separator());
            var miSmartSettings = new MenuItem { Header = "Smart DE Tray Settings..." };
            miSmartSettings.Click += (_, _) =>
            {
                if (fromOverflow) _activeFlyout?.CloseSafe();
                SettingsRequested?.Invoke();
            };
            menu.Items.Add(miSmartSettings);

            if (fromOverflow && _activeFlyout != null)
            {
                var flyout = _activeFlyout;
                flyout.SuppressCloseOnDeactivate = true;
                menu.Closed += (_, _) => flyout.SuppressCloseOnDeactivate = false;
            }

            anchor.ContextMenu = menu;
            menu.IsOpen = true;
        }

        // ── 19.9.0: tray app quit / force-kill (TrayAppControlService) ──

        private async System.Threading.Tasks.Task QuitTrayAppAsync(TrayAppItem item)
        {
            var outcome = await TrayAppControlService.QuitGracefullyAsync(item);
            switch (outcome)
            {
                case TrayAppControlService.QuitOutcome.Exited:
                case TrayAppControlService.QuitOutcome.NotRunning:
                    // The process is gone, so the next enumeration drops
                    // the icon — that IS the stale-icon cleanup path.
                    _lastTraySignature = "";
                    RefreshTrayIconsAsync();
                    break;
                case TrayAppControlService.QuitOutcome.StillRunning:
                    var ask = MessageBox.Show(
                        $"{item.Name} didn't quit. Force kill it now?\n\nUnsaved work in {item.Name} will be lost.",
                        "Smart DE — Tray App Still Running",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (ask == MessageBoxResult.Yes)
                        ForceKillTrayApp(item, alreadyConfirmed: true);
                    break;
                case TrayAppControlService.QuitOutcome.Protected:
                    MessageBox.Show($"{item.Name} is a protected system process and can't be quit from here.",
                        "Smart DE", MessageBoxButton.OK, MessageBoxImage.Information);
                    break;
                default:
                    NotificationService.AddToast("Tray", "Quit Failed", $"Smart DE couldn't quit {item.Name}. See app.log for details.");
                    break;
            }
        }

        private void ForceKillTrayApp(TrayAppItem item, bool alreadyConfirmed = false)
        {
            if (!alreadyConfirmed)
            {
                var ask = MessageBox.Show(
                    $"Force kill {item.Name}?\n\nUnsaved work in {item.Name} will be lost.",
                    "Smart DE — Force Kill",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (ask != MessageBoxResult.Yes) return;
            }
            if (TrayAppControlService.ForceKill(item))
            {
                _lastTraySignature = "";
                RefreshTrayIconsAsync();
            }
            else
            {
                NotificationService.AddToast("Tray", "Force Kill Failed", $"Smart DE couldn't kill {item.Name}. See app.log for details.");
            }
        }

        private void ShowFlyout(UIElement content, double width, double rightMargin = 12)
        {
            _activeFlyout?.CloseSafe();
            _activeFlyout = new QuickFlyoutWindow(content, width);
            _activeFlyout.ShowNearTopRight(rightMargin, 46);
        }

        private void ShowFlyoutLeft(UIElement content, double width, double left)
        {
            _activeFlyout?.CloseSafe();
            _activeFlyout = new QuickFlyoutWindow(content, width);
            _activeFlyout.ShowAt(left, 46);
        }

        private void BtnStart_Click(object sender, RoutedEventArgs e) => StartMenuRequested?.Invoke();
        private void BtnSearch_Click(object sender, RoutedEventArgs e) => SearchRequested?.Invoke();
        private void BtnStats_Click(object sender, RoutedEventArgs e) => ResourceMonitorRequested?.Invoke();
        private void BtnTaskManager_Click(object sender, RoutedEventArgs e) => Win32ShellService.OpenTaskManager();
        private void BtnTerminal_Click(object sender, RoutedEventArgs e) => TerminalRequested?.Invoke();
        private WslControlWindow? _wslControlWindow;
        private void BtnFiles_Click(object sender, RoutedEventArgs e) => (System.Windows.Application.Current as App)?.OpenFileManager();
        private void BtnWslPill_Click(object sender, RoutedEventArgs e)
        {
            _wslControlWindow ??= new WslControlWindow();
            var pt = BtnWslPill.PointToScreen(new System.Windows.Point(0, 0));
            double scaleX = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            _wslControlWindow.OpenAtTopBar(pt.X / scaleX);
        }

        private string GetWorkspaceLabel(int index)
        {
            return ConfigService.Current.WorkspaceNames.TryGetValue(index, out var name) && !string.IsNullOrWhiteSpace(name)
                ? name
                : $"WS {index}";
        }

        private void ApplyWorkspaceThemeProfile(int index)
        {
            if (ConfigService.Current.WorkspaceThemes.TryGetValue(index, out var themeName) &&
                ThemeEngine.Palettes.ContainsKey(themeName))
            {
                ConfigService.Current.UseCustomColors = false;
                ConfigService.Current.ThemeName = themeName;
                ConfigService.Save();
                ThemeEngine.SetCustomColors(false);
                ThemeEngine.SetTheme(themeName);
            }
            if (ConfigService.Current.WorkspaceWallpapers.TryGetValue(index, out var wp) &&
                !string.IsNullOrWhiteSpace(wp) && File.Exists(wp))
            {
                ThemeEngine.SetWindowsWallpaper(wp);
            }
        }

        /// <summary>
        /// 19.9.0: workspace dots + sliding active indicator inside the
        /// Workspace pill. Dots show workspaces 1..N (at least 3, at most
        /// 9 — beyond that the indicator rests on the last dot; the pill
        /// label always shows the true workspace). The accent pill slides
        /// to the newly active dot with the shared motion; with animations
        /// off it simply appears in place.
        /// </summary>
        private void RefreshWorkspaceIndicator(bool animate)
        {
            try
            {
                const double pitch = 11;
                int count = Math.Clamp(Math.Max(3, _workspaceIndex), 3, 9);
                int active = Math.Min(_workspaceIndex, count) - 1;
                double target = Math.Max(0, active * pitch - 1);

                if (count != _wsDotCount || _wsIndicator == null)
                {
                    _wsDotCount = count;
                    WsDotsCanvas.Children.Clear();
                    for (int i = 0; i < count; i++)
                    {
                        var dot = new System.Windows.Shapes.Ellipse
                        {
                            Width = 5,
                            Height = 5,
                            Fill = ThemeEngine.TextSecondaryBrush,
                            Opacity = 0.55,
                            IsHitTestVisible = false
                        };
                        Canvas.SetLeft(dot, i * pitch + 3);
                        Canvas.SetTop(dot, 0.5);
                        WsDotsCanvas.Children.Add(dot);
                    }
                    _wsIndicator = new Border
                    {
                        Width = 13,
                        Height = 5,
                        CornerRadius = new CornerRadius(2.5),
                        Background = ThemeEngine.AccentBrush,
                        IsHitTestVisible = false
                    };
                    Canvas.SetTop(_wsIndicator, 0.5);
                    Canvas.SetLeft(_wsIndicator, target);
                    WsDotsCanvas.Children.Add(_wsIndicator);
                    WsDotsCanvas.Width = count * pitch + 2;
                    return;
                }

                _wsIndicator.Background = ThemeEngine.AccentBrush;
                double current = Canvas.GetLeft(_wsIndicator);
                if (double.IsNaN(current)) current = target;
                if (animate && MotionSettings.AnimationsEnabled && Math.Abs(current - target) > 0.5)
                {
                    var anim = new DoubleAnimation(current, target,
                        TimeSpan.FromMilliseconds(UiAnimationHelper.StandardMs))
                    { EasingFunction = UiAnimationHelper.SharedEase };
                    _wsIndicator.BeginAnimation(Canvas.LeftProperty, anim);
                }
                else
                {
                    _wsIndicator.BeginAnimation(Canvas.LeftProperty, null);
                    Canvas.SetLeft(_wsIndicator, target);
                }
            }
            catch { }
        }

        private void BtnWsPrev_Click(object sender, RoutedEventArgs e)
        {
            if (_workspaceIndex > 1) _workspaceIndex--;
            TxtWorkspace.Text = GetWorkspaceLabel(_workspaceIndex);
            RefreshWorkspaceIndicator(animate: true);
            UiAnimationHelper.AnimateWorkspaceSwitch(TxtWorkspace, -1);
            ApplyWorkspaceThemeProfile(_workspaceIndex);
            WorkspaceChanged?.Invoke(_workspaceIndex);
            Win32ShellService.SwitchWorkspaceLeft();
        }

        private void BtnWsNext_Click(object sender, RoutedEventArgs e)
        {
            _workspaceIndex++;
            TxtWorkspace.Text = GetWorkspaceLabel(_workspaceIndex);
            RefreshWorkspaceIndicator(animate: true);
            UiAnimationHelper.AnimateWorkspaceSwitch(TxtWorkspace, 1);
            ApplyWorkspaceThemeProfile(_workspaceIndex);
            WorkspaceChanged?.Invoke(_workspaceIndex);
            Win32ShellService.SwitchWorkspaceRight();
        }

        private void BtnWsTile_Click(object sender, RoutedEventArgs e) => AutoTilingService.Toggle();

        private void BtnWsNew_Click(object sender, RoutedEventArgs e)
        {
            _workspaceIndex++;
            TxtWorkspace.Text = GetWorkspaceLabel(_workspaceIndex);
            RefreshWorkspaceIndicator(animate: true);
            UiAnimationHelper.AnimateWorkspaceSwitch(TxtWorkspace, 1);
            ApplyWorkspaceThemeProfile(_workspaceIndex);
            WorkspaceChanged?.Invoke(_workspaceIndex);
            Win32ShellService.CreateWorkspace();
        }

        private void BtnTaskView_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader($"Workspace {_workspaceIndex}: {GetWorkspaceLabel(_workspaceIndex)}"));

            var nameBox = new TextBox
            {
                Text = GetWorkspaceLabel(_workspaceIndex),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 8)
            };
            stack.Children.Add(nameBox);

            stack.Children.Add(new TextBlock
            {
                Text = "Workspace Theme Profile:",
                FontSize = 11.5,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var themeCmb = new ComboBox { Margin = new Thickness(0, 0, 0, 8) };
            themeCmb.Items.Add("(Keep Current)");
            foreach (var k in ThemeEngine.Palettes.Keys) themeCmb.Items.Add(k);
            themeCmb.SelectedItem = ConfigService.Current.WorkspaceThemes.TryGetValue(_workspaceIndex, out var wt) ? wt : "(Keep Current)";
            stack.Children.Add(themeCmb);

            var row = new UniformGrid { Columns = 2 };
            row.Children.Add(MakeActionButton("Save Profile", () =>
            {
                if (!string.IsNullOrWhiteSpace(nameBox.Text))
                {
                    ConfigService.Current.WorkspaceNames[_workspaceIndex] = nameBox.Text.Trim();
                    TxtWorkspace.Text = GetWorkspaceLabel(_workspaceIndex);
                }
                if (themeCmb.SelectedItem is string sel && sel != "(Keep Current)")
                {
                    ConfigService.Current.WorkspaceThemes[_workspaceIndex] = sel;
                    ApplyWorkspaceThemeProfile(_workspaceIndex);
                }
                else
                {
                    ConfigService.Current.WorkspaceThemes.Remove(_workspaceIndex);
                }
                ConfigService.Save();
                _activeFlyout?.CloseSafe();
            }));
            row.Children.Add(MakeActionButton("Workspace Overview (Thumbnails)", () =>
            {
                _activeFlyout?.CloseSafe();
                var ov = new WorkspaceOverviewWindow(_workspaceIndex);
                ov.WorkspaceSelected += ws =>
                {
                    _workspaceIndex = ws;
                    TxtWorkspace.Text = GetWorkspaceLabel(_workspaceIndex);
                    RefreshWorkspaceIndicator(animate: true);
                    WorkspaceChanged?.Invoke(_workspaceIndex);
                };
                UiAnimationHelper.AnimatePopIn(ov, 130);
                ov.Show();
                ov.Activate();
            }));
            row.Children.Add(MakeActionButton("Windows Task View", () =>
            {
                _activeFlyout?.CloseSafe();
                Win32ShellService.OpenTaskView();
            }));
            row.Children.Add(MakeActionButton("Set WS Wallpaper...", () =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = $"Select Wallpaper for {GetWorkspaceLabel(_workspaceIndex)}",
                    Filter = "Image Files|*.jpg;*.jpeg;*.png;*.bmp;*.webp|All Files|*.*"
                };
                if (dlg.ShowDialog() == true && File.Exists(dlg.FileName))
                {
                    ConfigService.Current.WorkspaceWallpapers[_workspaceIndex] = dlg.FileName;
                    ConfigService.Save();
                    ThemeEngine.SetWindowsWallpaper(dlg.FileName);
                    NotificationService.AddToast("Workspace", $"Wallpaper set for {GetWorkspaceLabel(_workspaceIndex)}", Path.GetFileName(dlg.FileName));
                }
                _activeFlyout?.CloseSafe();
            }));
            stack.Children.Add(row);

            // Workspace Snapshots (Save & Restore open window layouts)
            stack.Children.Add(new TextBlock
            {
                Text = "Workspace Snapshots:",
                FontSize = 11.5,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 10, 0, 4)
            });
            stack.Children.Add(MakeActionButton("📸 Save Current Layout", () =>
            {
                string snapName = string.IsNullOrWhiteSpace(nameBox.Text) ? $"Layout {ConfigService.Current.WorkspaceSnapshots.Count + 1}" : nameBox.Text.Trim();
                var entries = new List<SnapshotWindowEntry>();
                foreach (var w in Win32ShellService.GetOpenWindows())
                {
                    if (w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase)) continue;
                    var bounds = Win32ShellService.GetWindowBounds(w.Hwnd);
                    if (bounds == null) continue;
                    string exe = "";
                    try { using var pr = System.Diagnostics.Process.GetProcessById((int)w.ProcessId); exe = pr.MainModule?.FileName ?? ""; } catch { }
                    if (string.IsNullOrEmpty(exe)) continue;
                    entries.Add(new SnapshotWindowEntry
                    {
                        ProcessName = w.ProcessName,
                        ExecutablePath = exe,
                        X = bounds.Value.X,
                        Y = bounds.Value.Y,
                        Width = bounds.Value.Width,
                        Height = bounds.Value.Height
                    });
                }
                ConfigService.Current.WorkspaceSnapshots.RemoveAll(s => s.Name.Equals(snapName, StringComparison.OrdinalIgnoreCase));
                ConfigService.Current.WorkspaceSnapshots.Add(new WorkspaceSnapshot { Name = snapName, Windows = entries });
                ConfigService.Save();
                _activeFlyout?.CloseSafe();
            }));

            foreach (var snap in ConfigService.Current.WorkspaceSnapshots.Take(5).ToList())
            {
                var snapRow = new Grid { Margin = new Thickness(0, 3, 0, 0) };
                snapRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                snapRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var restoreBtn = MakeActionButton($"▶ {snap.Name} ({snap.Windows.Count})", () =>
                {
                    _activeFlyout?.CloseSafe();
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        var open = Win32ShellService.GetOpenWindows();
                        foreach (var entry in snap.Windows)
                        {
                            var match = open.FirstOrDefault(o => o.ProcessName.Equals(entry.ProcessName, StringComparison.OrdinalIgnoreCase));
                            if (match != null)
                            {
                                Win32ShellService.MoveResizeWindow(match.Hwnd, entry.X, entry.Y, entry.Width, entry.Height);
                            }
                            else if (!string.IsNullOrEmpty(entry.ExecutablePath) && File.Exists(entry.ExecutablePath))
                            {
                                Win32ShellService.Launch(entry.ExecutablePath);
                                await System.Threading.Tasks.Task.Delay(900);
                                var refreshed = Win32ShellService.GetOpenWindows()
                                    .FirstOrDefault(o => o.ProcessName.Equals(entry.ProcessName, StringComparison.OrdinalIgnoreCase));
                                if (refreshed != null)
                                    Win32ShellService.MoveResizeWindow(refreshed.Hwnd, entry.X, entry.Y, entry.Width, entry.Height);
                            }
                        }
                    });
                });
                Grid.SetColumn(restoreBtn, 0);

                var delBtn = MakeMiniIconButton("\uE74D", "Delete Snapshot", () =>
                {
                    ConfigService.Current.WorkspaceSnapshots.RemoveAll(s => s.Name == snap.Name);
                    ConfigService.Save();
                    _activeFlyout?.CloseSafe();
                });
                Grid.SetColumn(delBtn, 1);

                snapRow.Children.Add(restoreBtn);
                snapRow.Children.Add(delBtn);
                stack.Children.Add(snapRow);
            }

            ShowFlyoutLeft(stack, 290, 120);
        }

        private void BtnMediaPrev_Click(object sender, RoutedEventArgs e) => MediaService.PrevTrack();
        private void BtnMediaPlay_Click(object sender, RoutedEventArgs e)
        {
            MediaService.PlayPause();
            BtnMediaPlay.ToolTip = MediaService.GetNowPlayingLabel();
        }
        private void BtnMediaNext_Click(object sender, RoutedEventArgs e) => MediaService.NextTrack();

        private void BtnMediaInfo_Click(object sender, RoutedEventArgs e)
        {
            var smtc = MediaService.GetCachedSmtc();
            var info = MediaService.GetNowPlayingInfo();
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader(smtc.HasSession && smtc.IsPlaying ? "Now Playing • Playing" : "Now Playing"));

            var card = new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var art = smtc.Thumbnail ?? info.Icon;
            if (art != null)
            {
                var img = new Image { Source = art, Width = 48, Height = 48, Margin = new Thickness(0, 0, 10, 0), Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                row.Children.Add(new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = img, Margin = new Thickness(0, 0, 10, 0) });
                Grid.SetColumn(row.Children[0], 0);
            }
            var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            meta.Children.Add(new TextBlock
            {
                Text = smtc.HasSession && !string.IsNullOrWhiteSpace(smtc.Title) ? smtc.Title : info.Label,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                TextWrapping = TextWrapping.Wrap
            });
            if (smtc.HasSession && (!string.IsNullOrWhiteSpace(smtc.Artist) || !string.IsNullOrWhiteSpace(smtc.AlbumTitle)))
            {
                meta.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(smtc.AlbumTitle) ? smtc.Artist : $"{smtc.Artist} • {smtc.AlbumTitle}",
                    FontSize = 11,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
            Grid.SetColumn(meta, 1);
            row.Children.Add(meta);
            card.Child = row;
            stack.Children.Add(card);

            var controls = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 8) };
            controls.Children.Add(MakeActionButton("⏮ Prev", () => MediaService.PrevTrack()));
            controls.Children.Add(MakeActionButton("⏯ Play/Pause", () => MediaService.PlayPause()));
            controls.Children.Add(MakeActionButton("⏭ Next", () => MediaService.NextTrack()));
            stack.Children.Add(controls);

            stack.Children.Add(MakeActionButton("Pop Out Mini Player", () =>
            {
                _activeFlyout?.CloseSafe();
                new MiniMediaPlayerWindow().Show();
            }));

            if (info.Hwnd != IntPtr.Zero)
            {
                stack.Children.Add(MakeActionButton("Focus Media App", () =>
                {
                    _activeFlyout?.CloseSafe();
                    Win32ShellService.FocusWindow(info.Hwnd);
                }));
            }

            var pt = MediaPill.TransformToAncestor(this).Transform(new Point(0, 0));
            ShowFlyoutLeft(stack, 310, pt.X);
        }

        private void BtnCloseActiveApp_Click(object sender, RoutedEventArgs e)
        {
            if (_activeWindow != null)
            {
                Win32ShellService.CloseWindow(_activeWindow.Hwnd);
            }
        }

        private void BtnWindowStacker_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            if (_activeWindow != null)
            {
                stack.Children.Add(MakeFlyoutHeader($"Active App: {_activeWindow.ProcessName}"));
                var infoCard = new Border
                {
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10),
                    Margin = new Thickness(0, 0, 0, 10)
                };
                var infoStack = new StackPanel();
                infoStack.Children.Add(new TextBlock { Text = _activeWindow.Title, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, TextWrapping = TextWrapping.Wrap });

                string memText = "";
                try
                {
                    using var proc = System.Diagnostics.Process.GetProcessById((int)_activeWindow.ProcessId);
                    memText = $"PID: {_activeWindow.ProcessId}   RAM: {proc.WorkingSet64 / (1024.0 * 1024):F1} MB   Threads: {proc.Threads.Count}";
                }
                catch { memText = $"PID: {_activeWindow.ProcessId}"; }

                infoStack.Children.Add(new TextBlock { Text = memText, FontSize = 11, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(0, 4, 0, 2) });
                if (!string.IsNullOrEmpty(_activeWindow.ExecutablePath))
                {
                    infoStack.Children.Add(new TextBlock { Text = _activeWindow.ExecutablePath, FontSize = 10.5, Foreground = ThemeEngine.TextSecondaryBrush, TextTrimming = TextTrimming.CharacterEllipsis });
                }

                var appOps = new UniformGrid { Columns = 3, Margin = new Thickness(0, 8, 0, 0) };
                var targetWin = _activeWindow;
                appOps.Children.Add(MakeActionButton("Minimize", () => { Win32ShellService.MinimizeWindow(targetWin.Hwnd); _activeFlyout?.CloseSafe(); }));
                appOps.Children.Add(MakeActionButton("Maximize", () => { Win32ShellService.MaximizeOrRestoreWindow(targetWin.Hwnd); _activeFlyout?.CloseSafe(); }));
                appOps.Children.Add(MakeActionButton("Close App", () => { Win32ShellService.CloseWindow(targetWin.Hwnd); _activeFlyout?.CloseSafe(); }));
                infoStack.Children.Add(appOps);

                bool isTop = Win32ShellService.IsWindowTopMost(targetWin.Hwnd);
                var winExtras = new UniformGrid { Columns = 4, Margin = new Thickness(0, 4, 0, 0) };
                winExtras.Children.Add(MakeActionButton(isTop ? "Unpin Top" : "Pin Top", () => { Win32ShellService.ToggleAlwaysOnTop(targetWin.Hwnd); _activeFlyout?.CloseSafe(); }));
                winExtras.Children.Add(MakeActionButton("100% Op.", () => { Win32ShellService.SetWindowOpacity(targetWin.Hwnd, 100); _activeFlyout?.CloseSafe(); }));
                winExtras.Children.Add(MakeActionButton("80% Op.", () => { Win32ShellService.SetWindowOpacity(targetWin.Hwnd, 80); _activeFlyout?.CloseSafe(); }));
                winExtras.Children.Add(MakeActionButton("60% Op.", () => { Win32ShellService.SetWindowOpacity(targetWin.Hwnd, 60); _activeFlyout?.CloseSafe(); }));
                infoStack.Children.Add(winExtras);

                var opSliderRow = new Grid { Margin = new Thickness(0, 6, 0, 2) };
                opSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                opSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                opSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                opSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                opSliderRow.Children.Add(new TextBlock { Text = "Opacity:", FontSize = 10.5, Foreground = ThemeEngine.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                var opSlider = new Slider { Minimum = 30, Maximum = 100, Value = 100, VerticalAlignment = VerticalAlignment.Center };
                var opPct = new TextBlock { Text = "100%", FontSize = 10.5, Foreground = ThemeEngine.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, Width = 34, TextAlignment = TextAlignment.Right, Margin = new Thickness(4, 0, 0, 0) };
                opSlider.ValueChanged += (_, args) =>
                {
                    int pct = (int)Math.Round(args.NewValue);
                    opPct.Text = $"{pct}%";
                    Win32ShellService.SetWindowOpacity(targetWin.Hwnd, pct);
                };
                Grid.SetColumn(opSlider, 1);
                Grid.SetColumn(opPct, 2);
                var ghostBtn = MakeActionButton("👻 Ghost", () =>
                {
                    Win32ShellService.SetWindowClickThrough(targetWin.Hwnd, true);
                    NotificationService.AddToast("Ghost Mode", targetWin.ProcessName, "Window is now translucent & click-through.");
                    _activeFlyout?.CloseSafe();
                });
                ghostBtn.Padding = new Thickness(8, 3, 8, 3);
                ghostBtn.Margin = new Thickness(6, 0, 0, 0);
                Grid.SetColumn(ghostBtn, 3);
                opSliderRow.Children.Add(opSlider);
                opSliderRow.Children.Add(opPct);
                opSliderRow.Children.Add(ghostBtn);
                infoStack.Children.Add(opSliderRow);

                var snapOps = new UniformGrid { Columns = 3, Margin = new Thickness(0, 4, 0, 0) };
                snapOps.Children.Add(MakeActionButton("Snap 1/2 L", () => { Win32ShellService.SnapWindowLeft(targetWin.Hwnd); _activeFlyout?.CloseSafe(); }));
                snapOps.Children.Add(MakeActionButton("Snap 1/2 R", () => { Win32ShellService.SnapWindowRight(targetWin.Hwnd); _activeFlyout?.CloseSafe(); }));
                snapOps.Children.Add(MakeActionButton("Snap 1/3 L", () => { Win32ShellService.SnapWindowZone(targetWin.Hwnd, 0, 0, 0.34, 1.0); _activeFlyout?.CloseSafe(); }));
                snapOps.Children.Add(MakeActionButton("Snap 2/3 R", () => { Win32ShellService.SnapWindowZone(targetWin.Hwnd, 0.34, 0, 0.66, 1.0); _activeFlyout?.CloseSafe(); }));
                snapOps.Children.Add(MakeActionButton("Top-Left", () => { Win32ShellService.SnapWindowZone(targetWin.Hwnd, 0, 0, 0.5, 0.5); _activeFlyout?.CloseSafe(); }));
                snapOps.Children.Add(MakeActionButton("Top-Right", () => { Win32ShellService.SnapWindowZone(targetWin.Hwnd, 0.5, 0, 0.5, 0.5); _activeFlyout?.CloseSafe(); }));
                infoStack.Children.Add(snapOps);
                infoStack.Children.Add(MakeActionButton("⬜ Center Active Window (75%)", () =>
                {
                    Win32ShellService.SaveWindowBoundsSnapshot(Win32ShellService.GetOpenWindows());
                    Win32ShellService.SnapWindowZone(targetWin.Hwnd, 0.125, 0.10, 0.75, 0.80);
                    _activeFlyout?.CloseSafe();
                }));

                if (!string.IsNullOrEmpty(targetWin.ExecutablePath))
                {
                    infoStack.Children.Add(MakeActionButton("Open App Location", () =>
                    {
                        Win32ShellService.Launch("explorer.exe", $"/select,\"{targetWin.ExecutablePath}\"");
                        _activeFlyout?.CloseSafe();
                    }));
                }
                infoStack.Children.Add(MakeActionButton("📌 Save Rule for App (WS / Top)", () =>
                {
                    ConfigService.Current.WindowRules.RemoveAll(r => r.ProcessName.Equals(targetWin.ProcessName, StringComparison.OrdinalIgnoreCase));
                    ConfigService.Current.WindowRules.Add(new WindowRule
                    {
                        ProcessName = targetWin.ProcessName,
                        TargetWorkspace = _workspaceIndex,
                        AlwaysOnTop = Win32ShellService.IsWindowTopMost(targetWin.Hwnd),
                        OpacityPercent = 100
                    });
                    ConfigService.Save();
                    NotificationService.AddToast("Window Rules", "Rule Saved", $"{targetWin.ProcessName} → WS {_workspaceIndex}");
                    _activeFlyout?.CloseSafe();
                }));
                infoStack.Children.Add(MakeActionButton("📋 Copy Window Info", () =>
                {
                    string info = $"{targetWin.ProcessName} | PID {targetWin.ProcessId} | {targetWin.Title} | {targetWin.ExecutablePath}";
                    ClipboardService.CopyToClipboard(info);
                    NotificationService.AddToast("Window Info", "Copied", targetWin.ProcessName);
                    _activeFlyout?.CloseSafe();
                }));
                infoStack.Children.Add(MakeActionButton("🎯 Focus Only This (Minimize Others)", () =>
                {
                    var all = Win32ShellService.GetOpenWindows();
                    Win32ShellService.SaveWindowBoundsSnapshot(all);
                    foreach (var other in all)
                    {
                        if (other.Hwnd == targetWin.Hwnd || other.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase)) continue;
                        Win32ShellService.MinimizeWindow(other.Hwnd);
                    }
                    Win32ShellService.FocusWindow(targetWin.Hwnd);
                    _activeFlyout?.CloseSafe();
                }));

                infoCard.Child = infoStack;
                stack.Children.Add(infoCard);
            }

            stack.Children.Add(MakeFlyoutHeader("Window Stacker & Manager"));

            var btnRow = new UniformGrid { Columns = 2, Margin = new Thickness(0, 6, 0, 6) };
            btnRow.Children.Add(MakeActionButton("Cascade Stack", () =>
            {
                var wins = Win32ShellService.GetOpenWindows();
                Win32ShellService.SaveWindowBoundsSnapshot(wins);
                Win32ShellService.CascadeStackWindows(wins);
                _activeFlyout?.CloseSafe();
            }));
            btnRow.Children.Add(MakeActionButton("Tile Vertical", () =>
            {
                var wins = Win32ShellService.GetOpenWindows();
                Win32ShellService.SaveWindowBoundsSnapshot(wins);
                Win32ShellService.TileWindowsVertical(wins);
                _activeFlyout?.CloseSafe();
            }));
            btnRow.Children.Add(MakeActionButton("50/50 Split Pair", () =>
            {
                var allWins = Win32ShellService.GetOpenWindows();
                Win32ShellService.SaveWindowBoundsSnapshot(allWins);
                var wins = allWins.Where(w => !w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                if (wins.Count >= 1) Win32ShellService.SnapWindowLeft(wins[0].Hwnd);
                if (wins.Count >= 2) Win32ShellService.SnapWindowRight(wins[1].Hwnd);
                _activeFlyout?.CloseSafe();
            }));
            btnRow.Children.Add(MakeActionButton("70/30 Focus Pair", () =>
            {
                var allWins = Win32ShellService.GetOpenWindows();
                Win32ShellService.SaveWindowBoundsSnapshot(allWins);
                var wins = allWins.Where(w => !w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                if (wins.Count >= 1) Win32ShellService.SnapWindowZone(wins[0].Hwnd, 0, 0, 0.70, 1.0);
                if (wins.Count >= 2) Win32ShellService.SnapWindowZone(wins[1].Hwnd, 0.70, 0, 0.30, 1.0);
                _activeFlyout?.CloseSafe();
            }));

            var privacyBtn = MakeActionButton(_privacyModeActive ? "🔓 Exit Privacy Mode" : "🛡 Privacy / Boss Mode", () =>
            {
                TogglePrivacyMode();
                _activeFlyout?.CloseSafe();
            });
            privacyBtn.Margin = new Thickness(0, 0, 0, 6);
            stack.Children.Add(privacyBtn);

            if (Win32ShellService.HasGhostWindows)
            {
                var unghostBtn = MakeActionButton("👁 Restore All Ghost Windows", () =>
                {
                    Win32ShellService.RestoreAllGhostWindows();
                    _activeFlyout?.CloseSafe();
                });
                unghostBtn.Margin = new Thickness(0, 0, 0, 6);
                stack.Children.Add(unghostBtn);
            }

            if (ConfigService.Current.LastSessionApps.Count > 0)
            {
                var reopenBtn = MakeActionButton($"🔄 Reopen Last Session ({ConfigService.Current.LastSessionApps.Count} apps)", () =>
                {
                    foreach (var exe in ConfigService.Current.LastSessionApps.ToList())
                        if (File.Exists(exe)) Win32ShellService.Launch(exe);
                    _activeFlyout?.CloseSafe();
                });
                reopenBtn.Margin = new Thickness(0, 0, 0, 6);
                stack.Children.Add(reopenBtn);
            }
            btnRow.Children.Add(MakeActionButton("Grid Stack", () =>
            {
                var wins = Win32ShellService.GetOpenWindows();
                Win32ShellService.SaveWindowBoundsSnapshot(wins);
                Win32ShellService.TileWindowsGrid(wins);
                _activeFlyout?.CloseSafe();
            }));
            btnRow.Children.Add(MakeActionButton("Show Desktop", () =>
            {
                Win32ShellService.MinimizeAllWindows();
                _activeFlyout?.CloseSafe();
            }));
            stack.Children.Add(btnRow);

            if (Win32ShellService.HasSavedArrangement)
            {
                var undoLayoutBtn = MakeActionButton("↩ Undo Last Arrangement", () =>
                {
                    int n = Win32ShellService.UndoLastArrangement();
                    NotificationService.AddToast("Window Manager", "Arrangement Restored", $"Restored {n} window(s).");
                    _activeFlyout?.CloseSafe();
                });
                undoLayoutBtn.Margin = new Thickness(0, 0, 0, 6);
                stack.Children.Add(undoLayoutBtn);
            }

            var windows = Win32ShellService.GetOpenWindows();
            var scroll = new ScrollViewer { MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var winList = new StackPanel();
            foreach (var w in windows)
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var focusBtn = MakeActionButton(w.Title, () =>
                {
                    Win32ShellService.FocusWindow(w.Hwnd);
                    _activeFlyout?.CloseSafe();
                });
                Grid.SetColumn(focusBtn, 0);

                var ops = new StackPanel { Orientation = Orientation.Horizontal };
                ops.Children.Add(MakeMiniIconButton("\uE949", "Snap Left", () => Win32ShellService.SnapWindowLeft(w.Hwnd)));
                ops.Children.Add(MakeMiniIconButton("\uE948", "Snap Right", () => Win32ShellService.SnapWindowRight(w.Hwnd)));
                ops.Children.Add(MakeMiniIconButton("\uE8BB", "Close", () =>
                {
                    Win32ShellService.CloseWindow(w.Hwnd);
                    _activeFlyout?.CloseSafe();
                }));
                Grid.SetColumn(ops, 1);

                row.Children.Add(focusBtn);
                row.Children.Add(ops);
                winList.Children.Add(row);
            }
            if (windows.Count == 0)
            {
                winList.Children.Add(new TextBlock
                {
                    Text = "No open windows",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    Margin = new Thickness(4)
                });
            }
            scroll.Content = winList;
            stack.Children.Add(scroll);

            ShowFlyoutLeft(stack, 370, 240);
        }

        private async void BtnWeather_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await OpenWeatherFlyoutCoreAsync();
            }
            catch { }
        }

        private async System.Threading.Tasks.Task OpenWeatherFlyoutCoreAsync()
        {
            var snap = WeatherService.Current;
            if (!snap.IsLoaded)
            {
                try { snap = await WeatherService.RefreshAsync(); }
                catch { }
            }

            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader($"Weather — {snap.Location}"));
            if (!snap.IsLoaded)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "Unable to fetch live weather (offline or blocked).",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    Margin = new Thickness(0, 4, 0, 8)
                });
            }
            else
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"{snap.IconGlyph}  {WeatherService.ConvertTemp(snap.TempC):F1}{WeatherService.UnitSuffix}  •  {snap.Condition}",
                    FontSize = 18,
                    FontWeight = FontWeights.Bold,
                    Foreground = ThemeEngine.AccentBrush,
                    Margin = new Thickness(0, 0, 0, 10)
                });

                var forecastStrip = new UniformGrid { Columns = Math.Max(1, Math.Min(5, snap.Forecast.Count)), Margin = new Thickness(0, 0, 0, 10) };
                foreach (var day in snap.Forecast.Take(5))
                {
                    var card = new Border
                    {
                        Background = ThemeEngine.SurfaceBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(6, 8, 6, 8),
                        Margin = new Thickness(2)
                    };
                    var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                    sp.Children.Add(new TextBlock { Text = day.DateLabel, Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center });
                    sp.Children.Add(new TextBlock { Text = $"{WeatherService.ConvertTemp(day.MaxTempC):F0}°", Foreground = ThemeEngine.AccentBrush, FontWeight = FontWeights.Bold, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 2) });
                    sp.Children.Add(new TextBlock { Text = $"{WeatherService.ConvertTemp(day.MinTempC):F0}°", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center });
                    sp.Children.Add(new TextBlock { Text = day.Condition, Foreground = ThemeEngine.TextBrush, FontSize = 9.5, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
                    card.Child = sp;
                    forecastStrip.Children.Add(card);
                }
                stack.Children.Add(forecastStrip);
            }

            var cityRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            cityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var cityTb = new TextBox { Text = ConfigService.Current.WeatherCity, Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 4, 0), ToolTip = "Custom City (leave blank for Auto)" };
            var unitBtn = MakeActionButton(ConfigService.Current.WeatherUseFahrenheit ? "°F" : "°C", async () =>
            {
                ConfigService.Current.WeatherUseFahrenheit = !ConfigService.Current.WeatherUseFahrenheit;
                ConfigService.Save();
                await RefreshWeatherAsync();
                _activeFlyout?.CloseSafe();
            });
            unitBtn.Padding = new Thickness(8, 4, 8, 4);
            unitBtn.Margin = new Thickness(0, 0, 4, 0);
            var setCityBtn = MakeActionButton("Set", async () =>
            {
                ConfigService.Current.WeatherCity = cityTb.Text.Trim();
                ConfigService.Save();
                await RefreshWeatherAsync();
                _activeFlyout?.CloseSafe();
            });
            setCityBtn.Padding = new Thickness(8, 4, 8, 4);
            Grid.SetColumn(unitBtn, 1);
            Grid.SetColumn(setCityBtn, 2);
            cityRow.Children.Add(cityTb);
            cityRow.Children.Add(unitBtn);
            cityRow.Children.Add(setCityBtn);
            stack.Children.Add(cityRow);

            stack.Children.Add(MakeActionButton("Refresh Forecast", async () =>
            {
                await RefreshWeatherAsync();
                _activeFlyout?.CloseSafe();
            }));

            var pt = BtnWeather.TransformToAncestor(this).Transform(new Point(0, 0));
            ShowFlyoutLeft(stack, 330, pt.X - 110);
        }

        private void BtnClipboard_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            header.Children.Add(new TextBlock
            {
                Text = "Clipboard History & Pins",
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var rightHdr = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var plainBtn = MakeActionButton("Plain Text", () =>
            {
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        string plain = Clipboard.GetText().Trim();
                        Clipboard.SetText(plain);
                        NotificationService.AddToast("Clipboard", "Formatting Stripped", "Plain text ready to paste.");
                    }
                }
                catch { }
                _activeFlyout?.CloseSafe();
            });
            plainBtn.Padding = new Thickness(8, 3, 8, 3);
            plainBtn.Margin = new Thickness(0, 0, 4, 0);
            var exportBtn = MakeActionButton("Export", () =>
            {
                try
                {
                    string outPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"Clipboard-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
                    var lines = new List<string> { $"Smart DE Clipboard Export ({DateTime.Now:yyyy-MM-dd HH:mm:ss})", "" };
                    var pins = ClipboardService.GetPinnedItems();
                    if (pins.Count > 0)
                    {
                        lines.Add("=== PINNED ===");
                        foreach (var p in pins) lines.Add(p);
                        lines.Add("");
                    }
                    var hist = ClipboardService.GetHistory();
                    lines.Add("=== HISTORY ===");
                    foreach (var h in hist) lines.Add(h.IsImage ? $"[Image @ {h.CopiedAt:HH:mm:ss}]" : h.Text);
                    File.WriteAllLines(outPath, lines);
                    NotificationService.AddToast("Clipboard", "Exported History", Path.GetFileName(outPath));
                }
                catch { }
                _activeFlyout?.CloseSafe();
            });
            exportBtn.Padding = new Thickness(8, 3, 8, 3);
            exportBtn.Margin = new Thickness(0, 0, 4, 0);
            var clearBtn = MakeActionButton("Clear", () => { ClipboardService.ClearHistory(); _activeFlyout?.CloseSafe(); });
            clearBtn.Padding = new Thickness(8, 3, 8, 3);
            rightHdr.Children.Add(plainBtn);
            rightHdr.Children.Add(exportBtn);
            rightHdr.Children.Add(clearBtn);
            header.Children.Add(rightHdr);
            stack.Children.Add(header);

            var qrContainer = new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            var qrImg = new Image { Width = 156, Height = 156 };
            qrContainer.Child = qrImg;
            stack.Children.Add(qrContainer);

            var scroll = new ScrollViewer { MaxHeight = 330, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var list = new StackPanel();

            var searchBox = new TextBox
            {
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 8),
                ToolTip = "Filter clipboard history & pins"
            };
            stack.Children.Add(searchBox);

            void PopulateClipboard(string filter)
            {
                list.Children.Clear();
                string q = filter.Trim();
                var pinned = ClipboardService.GetPinnedItems()
                    .Where(t => string.IsNullOrEmpty(q) || t.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (pinned.Count > 0)
                {
                    list.Children.Add(new TextBlock
                    {
                        Text = "Pinned Snippets",
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemeEngine.AccentBrush,
                        Margin = new Thickness(2, 0, 0, 4)
                    });
                    foreach (var pText in pinned)
                    {
                        list.Children.Add(BuildClipboardRow(pText, null, "Pinned", true, qrContainer, qrImg));
                    }
                    list.Children.Add(new Separator { Margin = new Thickness(0, 4, 0, 6) });
                }

                var history = ClipboardService.GetHistory()
                    .Where(entry => string.IsNullOrEmpty(q) || (!entry.IsImage && entry.Text.Contains(q, StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                foreach (var entry in history)
                {
                    list.Children.Add(BuildClipboardRow(entry.Text, entry.Image, entry.CopiedAt.ToString("HH:mm:ss"), ClipboardService.IsPinned(entry.Text), qrContainer, qrImg));
                }
                if (history.Count == 0 && pinned.Count == 0)
                {
                    list.Children.Add(new TextBlock { Text = "Clipboard history is empty.", Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(4) });
                }
            }

            searchBox.TextChanged += (_, _) => PopulateClipboard(searchBox.Text);
            PopulateClipboard("");
            scroll.Content = list;
            stack.Children.Add(scroll);
            ShowFlyout(stack, 360, 80);
        }

        private UIElement BuildClipboardRow(string text, BitmapSource? img, string sub, bool isPinned, Border qrContainer, Image qrImg)
        {
            var card = new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 5)
            };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var mainBtn = new Button
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Cursor = System.Windows.Input.Cursors.Hand,
                Padding = new Thickness(0)
            };
            if (img != null)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new Image { Source = img, Width = 44, Height = 32, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 8, 0) });
                sp.Children.Add(new TextBlock { Text = $"{text}\n({sub})", Foreground = ThemeEngine.TextBrush, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
                mainBtn.Content = sp;
                mainBtn.Click += (_, _) => { ClipboardService.CopyImageToClipboard(img); _activeFlyout?.CloseSafe(); };

                var ocrBtn = MakeActionButton("OCR", async () =>
                {
                    string extracted = await OcrService.ExtractTextFromImageAsync(img);
                    if (!string.IsNullOrWhiteSpace(extracted))
                    {
                        ClipboardService.CopyToClipboard(extracted);
                        NotificationService.AddToast("OCR Text Extracted", "Copied to Clipboard", extracted.Length > 80 ? extracted[..80] + "…" : extracted);
                    }
                    else
                    {
                        NotificationService.AddToast("OCR", "No text detected", "Try a clearer screenshot.");
                    }
                    _activeFlyout?.CloseSafe();
                });
                ocrBtn.Padding = new Thickness(8, 3, 8, 3);
                ocrBtn.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(ocrBtn, 1);
                row.Children.Add(ocrBtn);
            }
            else
            {
                string preview = text.Replace("\r", " ").Replace("\n", " ").Trim();
                if (preview.Length > 70) preview = preview.Substring(0, 70) + "...";
                var contentPanel = new StackPanel { Orientation = Orientation.Horizontal };
                string trimmed = text.Trim();
                if (System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8}|[0-9A-Fa-f]{3})$"))
                {
                    try
                    {
                        contentPanel.Children.Add(new Border
                        {
                            Width = 18,
                            Height = 18,
                            CornerRadius = new CornerRadius(4),
                            Background = ThemeEngine.BrushFromHex(trimmed),
                            BorderBrush = ThemeEngine.BorderBrush,
                            BorderThickness = new Thickness(1),
                            Margin = new Thickness(0, 0, 8, 0),
                            VerticalAlignment = VerticalAlignment.Center
                        });
                    }
                    catch { }
                }
                else if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    contentPanel.Children.Add(new TextBlock { Text = "🌐", FontSize = 13, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
                }
                contentPanel.Children.Add(new TextBlock { Text = $"{preview}\n({sub}  •  {text.Length} chars)", Foreground = ThemeEngine.TextBrush, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
                mainBtn.Content = contentPanel;
                mainBtn.Click += (_, _) => { ClipboardService.CopyToClipboard(ClipboardService.ExpandSnippetVariables(text)); _activeFlyout?.CloseSafe(); };
            }
            Grid.SetColumn(mainBtn, 0);
            row.Children.Add(mainBtn);

            if (img == null)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                var pasteBtn = MakeActionButton("⚡", () =>
                {
                    ClipboardService.CopyToClipboard(ClipboardService.ExpandSnippetVariables(text));
                    _activeFlyout?.CloseSafe();
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        await System.Threading.Tasks.Task.Delay(90);
                        _ = Dispatcher.BeginInvoke(() => Win32ShellService.SendPasteShortcut());
                    });
                });
                pasteBtn.Padding = new Thickness(6, 3, 6, 3);
                pasteBtn.Margin = new Thickness(0, 0, 3, 0);
                pasteBtn.ToolTip = "Paste directly into previous window";
                actions.Children.Add(pasteBtn);
                var txBtn = MakeActionButton("Aa", () => { });
                txBtn.Padding = new Thickness(6, 3, 6, 3);
                txBtn.Margin = new Thickness(0, 0, 3, 0);
                txBtn.ToolTip = "Transform & Copy Text";
                txBtn.Click += (_, _) =>
                {
                    var m = new ContextMenu();
                    void AddTx(string title, Func<string, string> fn)
                    {
                        var mi = new MenuItem { Header = title };
                        mi.Click += (_, _) =>
                        {
                            ClipboardService.CopyToClipboard(fn(text));
                            _activeFlyout?.CloseSafe();
                        };
                        m.Items.Add(mi);
                    }
                    AddTx("UPPERCASE", s => s.ToUpperInvariant());
                    AddTx("lowercase", s => s.ToLowerInvariant());
                    AddTx("Title Case", s => System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(s.ToLower()));
                    AddTx("Trim Whitespace", s => s.Trim());
                    AddTx("URL Encode", Uri.EscapeDataString);
                    AddTx("URL Decode", Uri.UnescapeDataString);
                    AddTx("Pretty JSON", s =>
                    {
                        try
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(s);
                            return System.Text.Json.JsonSerializer.Serialize(doc, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                        }
                        catch { return s; }
                    });
                    AddTx("Base64 Decode", s =>
                    {
                        try { return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(s.Trim())); }
                        catch { return s; }
                    });
                    txBtn.ContextMenu = m;
                    m.IsOpen = true;
                };
                actions.Children.Add(txBtn);
                string trimmedUrl = text.Trim();
                if (trimmedUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || trimmedUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    var openUrlBtn = MakeActionButton("↗", () =>
                    {
                        try { using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(trimmedUrl) { UseShellExecute = true }); } catch { }
                        _activeFlyout?.CloseSafe();
                    });
                    openUrlBtn.Padding = new Thickness(6, 3, 6, 3);
                    openUrlBtn.Margin = new Thickness(0, 0, 3, 0);
                    openUrlBtn.ToolTip = "Open URL in Browser";
                    actions.Children.Add(openUrlBtn);
                }

                var pinBtn = MakeActionButton(isPinned ? "Unpin" : "Pin", () =>
                {
                    ClipboardService.TogglePin(text);
                    _activeFlyout?.CloseSafe();
                    BtnClipboard_Click(this, new RoutedEventArgs());
                });
                pinBtn.Padding = new Thickness(6, 3, 6, 3);
                pinBtn.Margin = new Thickness(0, 0, 4, 0);
                actions.Children.Add(pinBtn);

                var qrBtn = MakeActionButton("QR", () =>
                {
                    var qr = QrCodeHelper.GenerateQr(text, 160);
                    if (qr != null)
                    {
                        qrImg.Source = qr;
                        qrContainer.Visibility = Visibility.Visible;
                    }
                });
                qrBtn.Padding = new Thickness(6, 3, 6, 3);
                actions.Children.Add(qrBtn);

                Grid.SetColumn(actions, 1);
                row.Children.Add(actions);
            }

            card.Child = row;
            return card;
        }

        private void BtnClock_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader(DateTime.Now.ToString("dddd, MMMM dd, yyyy")));

            var liveClock = new TextBlock
            {
                Text = DateTime.Now.ToString("HH:mm:ss"),
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.AccentBrush,
                Margin = new Thickness(0, 0, 0, 8)
            };
            stack.Children.Add(liveClock);

            var utcNow = DateTime.UtcNow;
            var worldGrid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 8) };
            (string Label, int OffsetHrs)[] zones = { ("UTC", 0), ("LON", 0), ("NYC", -5), ("TYO", 9) };
            foreach (var z in zones)
            {
                var zTime = utcNow.AddHours(z.OffsetHrs);
                var zBtn = MakeActionButton($"{z.Label} {zTime:HH:mm}", () =>
                {
                    ClipboardService.CopyToClipboard($"{z.Label}: {zTime:yyyy-MM-dd HH:mm}");
                    NotificationService.AddToast("World Clock", "Time Copied", $"{z.Label} {zTime:HH:mm}");
                });
                zBtn.Padding = new Thickness(4, 3, 4, 3);
                zBtn.FontSize = 10;
                zBtn.HorizontalContentAlignment = HorizontalAlignment.Center;
                worldGrid.Children.Add(zBtn);
            }
            stack.Children.Add(worldGrid);

            var cal = new Calendar
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = Brushes.Transparent,
                SelectedDate = DateTime.Today
            };
            stack.Children.Add(cal);

            // Pomodoro Focus Timer Card
            var focusCard = new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 8, 0, 8)
            };
            var focusStack = new StackPanel();
            var focusHeader = new Grid();
            var focusStatus = new TextBlock
            {
                Text = $"Focus Timer ({FocusTimerService.StatusLabel})",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            var focusClock = new TextBlock
            {
                Text = FocusTimerService.FormatRemaining(),
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.AccentBrush,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            focusHeader.Children.Add(focusStatus);
            focusHeader.Children.Add(focusClock);
            focusStack.Children.Add(focusHeader);

            var presetRow = new UniformGrid { Columns = 3, Margin = new Thickness(0, 6, 0, 4) };
            presetRow.Children.Add(MakeActionButton("25 / 5m", () => FocusTimerService.Configure(25, 5)));
            presetRow.Children.Add(MakeActionButton("50 / 10m", () => FocusTimerService.Configure(50, 10)));
            presetRow.Children.Add(MakeActionButton("15m Quick", () => FocusTimerService.Configure(15, 3)));
            focusStack.Children.Add(presetRow);

            var cdRow = new UniformGrid { Columns = 4, Margin = new Thickness(0, 2, 0, 4) };
            cdRow.Children.Add(MakeActionButton("⏳ 5m", () => { StartCountdown(5); _activeFlyout?.CloseSafe(); }));
            cdRow.Children.Add(MakeActionButton("⏳ 10m", () => { StartCountdown(10); _activeFlyout?.CloseSafe(); }));
            cdRow.Children.Add(MakeActionButton("⏳ 30m", () => { StartCountdown(30); _activeFlyout?.CloseSafe(); }));
            cdRow.Children.Add(MakeActionButton("Stop ⏳", () => { StartCountdown(0); _activeFlyout?.CloseSafe(); }));
            focusStack.Children.Add(cdRow);

            var ambRow = new UniformGrid { Columns = 4, Margin = new Thickness(0, 2, 0, 4) };
            ambRow.Children.Add(MakeActionButton("🌊 Brown", () => AmbientSoundService.Play("Brown")));
            ambRow.Children.Add(MakeActionButton("🌸 Pink", () => AmbientSoundService.Play("Pink")));
            ambRow.Children.Add(MakeActionButton("🌧 Rain", () => AmbientSoundService.Play("Rain")));
            ambRow.Children.Add(MakeActionButton("⏹ Noise", () => AmbientSoundService.Stop()));
            focusStack.Children.Add(ambRow);

            var ctrlRow = new UniformGrid { Columns = 2, Margin = new Thickness(0, 2, 0, 4) };
            var btnToggle = MakeActionButton(FocusTimerService.IsRunning ? "Pause" : "Start Focus", () =>
            {
                if (FocusTimerService.IsRunning) FocusTimerService.Pause();
                else FocusTimerService.StartOrResume();
            });
            ctrlRow.Children.Add(btnToggle);
            ctrlRow.Children.Add(MakeActionButton("Reset", FocusTimerService.Reset));
            focusStack.Children.Add(ctrlRow);

            var chkDnd = new CheckBox
            {
                Content = "Silence notifications (DND) while focusing",
                IsChecked = ConfigService.Current.SyncDndWithPomodoro,
                Foreground = ThemeEngine.TextSecondaryBrush,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 0)
            };
            chkDnd.Checked += (_, _) => { ConfigService.Current.SyncDndWithPomodoro = true; ConfigService.Save(); };
            chkDnd.Unchecked += (_, _) => { ConfigService.Current.SyncDndWithPomodoro = false; ConfigService.Save(); };
            focusStack.Children.Add(chkDnd);

            focusCard.Child = focusStack;
            stack.Children.Add(focusCard);

            // Inline Reminders Card
            var remCard = new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 4)
            };
            var remStack = new StackPanel();
            remStack.Children.Add(new TextBlock
            {
                Text = "Reminders",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var remList = new StackPanel();
            void RenderClockReminders()
            {
                remList.Children.Clear();
                foreach (var r in ConfigService.Current.Reminders.Take(5).ToList())
                {
                    var itemCopy = r;
                    var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var cb = new CheckBox
                    {
                        Content = $"{itemCopy.Title} ({itemCopy.Date})",
                        IsChecked = itemCopy.Done,
                        Foreground = itemCopy.Done ? ThemeEngine.TextSecondaryBrush : ThemeEngine.TextBrush,
                        FontSize = 11
                    };
                    cb.Checked += (_, _) => { itemCopy.Done = true; ConfigService.Save(); RenderClockReminders(); };
                    cb.Unchecked += (_, _) => { itemCopy.Done = false; ConfigService.Save(); RenderClockReminders(); };
                    row.Children.Add(cb);
                    var del = MakeActionButton("✕", () =>
                    {
                        ConfigService.Current.Reminders.Remove(itemCopy);
                        ConfigService.Save();
                        RenderClockReminders();
                    });
                    del.Padding = new Thickness(5, 1, 5, 1);
                    del.FontSize = 10;
                    Grid.SetColumn(del, 1);
                    row.Children.Add(del);
                    remList.Children.Add(row);
                }
            }
            RenderClockReminders();
            remStack.Children.Add(remList);

            var addRemRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            addRemRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            addRemRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var clockRemBox = new TextBox
            {
                Background = ThemeEngine.BgBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                Padding = new Thickness(6, 4, 6, 4),
                FontSize = 11,
                ToolTip = "New reminder title"
            };
            void AddRem()
            {
                string t = clockRemBox.Text.Trim();
                if (string.IsNullOrEmpty(t)) return;
                string dt = (cal.SelectedDate ?? DateTime.Today).ToString("yyyy-MM-dd");
                ConfigService.Current.Reminders.Add(new Models.ReminderItem { Title = t, Date = dt, Done = false });
                ConfigService.Save();
                clockRemBox.Text = "";
                RenderClockReminders();
            }
            clockRemBox.KeyDown += (_, ke) => { if (ke.Key == System.Windows.Input.Key.Enter) AddRem(); };
            var addRemBtn = MakeActionButton("+", AddRem);
            addRemBtn.Padding = new Thickness(8, 3, 8, 3);
            addRemBtn.Margin = new Thickness(4, 0, 0, 0);
            Grid.SetColumn(addRemBtn, 1);
            addRemRow.Children.Add(clockRemBox);
            addRemRow.Children.Add(addRemBtn);
            remStack.Children.Add(addRemRow);
            remCard.Child = remStack;
            stack.Children.Add(remCard);

            // Quick Reminders for selected date
            stack.Children.Add(new TextBlock
            {
                Text = "Reminders",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(0, 2, 0, 4)
            });

            var remListPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            void RebuildReminders()
            {
                remListPanel.Children.Clear();
                string dateKey = (cal.SelectedDate ?? DateTime.Today).ToString("yyyy-MM-dd");
                var items = ConfigService.Current.Reminders.Where(r => r.Date == dateKey).ToList();
                if (items.Count == 0)
                {
                    remListPanel.Children.Add(new TextBlock
                    {
                        Text = $"No reminders for {dateKey}",
                        FontSize = 11,
                        Foreground = ThemeEngine.TextSecondaryBrush
                    });
                    return;
                }
                foreach (var item in items)
                {
                    var rGrid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                    rGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var chk = new CheckBox
                    {
                        Content = item.Title,
                        IsChecked = item.Done,
                        Foreground = item.Done ? ThemeEngine.TextSecondaryBrush : ThemeEngine.TextBrush,
                        FontSize = 11.5
                    };
                    chk.Checked += (_, _) => { item.Done = true; ConfigService.Save(); RebuildReminders(); };
                    chk.Unchecked += (_, _) => { item.Done = false; ConfigService.Save(); RebuildReminders(); };
                    Grid.SetColumn(chk, 0);
                    rGrid.Children.Add(chk);

                    var delBtn = new Button
                    {
                        Content = "✕",
                        Background = Brushes.Transparent,
                        Foreground = ThemeEngine.DangerBrush,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(6, 1, 6, 1),
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    delBtn.Click += (_, _) => { ConfigService.Current.Reminders.Remove(item); ConfigService.Save(); RebuildReminders(); };
                    Grid.SetColumn(delBtn, 1);
                    rGrid.Children.Add(delBtn);
                    remListPanel.Children.Add(rGrid);
                }
            }
            cal.SelectedDatesChanged += (_, _) => RebuildReminders();
            RebuildReminders();
            stack.Children.Add(remListPanel);

            var addRow = new Grid();
            addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var remBox = new TextBox
            {
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 6, 0)
            };
            Grid.SetColumn(remBox, 0);
            addRow.Children.Add(remBox);
            var addBtn = MakeActionButton("Add", () =>
            {
                if (string.IsNullOrWhiteSpace(remBox.Text)) return;
                ConfigService.Current.Reminders.Add(new ReminderItem
                {
                    Title = remBox.Text.Trim(),
                    Date = (cal.SelectedDate ?? DateTime.Today).ToString("yyyy-MM-dd")
                });
                ConfigService.Save();
                remBox.Clear();
                RebuildReminders();
            });
            Grid.SetColumn(addBtn, 1);
            addRow.Children.Add(addBtn);
            stack.Children.Add(addRow);

            var flyoutClockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            flyoutClockTimer.Tick += (_, _) =>
            {
                liveClock.Text = DateTime.Now.ToString("HH:mm:ss");
                focusStatus.Text = $"Focus Timer ({FocusTimerService.StatusLabel})";
                focusClock.Text = FocusTimerService.FormatRemaining();
                btnToggle.Content = FocusTimerService.IsRunning ? "Pause" : "Start Focus";
            };
            flyoutClockTimer.Start();

            var pt = BtnClock.TransformToAncestor(this).Transform(new Point(0, 0));
            ShowFlyoutLeft(stack, 330, pt.X - 80);
            if (_activeFlyout != null)
                _activeFlyout.Closed += (_, _) => flyoutClockTimer.Stop();
        }

        private void BtnTray_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader($"Windows System Tray ({_trayItems.Count}) — Drag to Top Bar"));

            var bulkRow = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 6) };
            bulkRow.Children.Add(MakeActionButton("Show All on Top Bar", () =>
            {
                ConfigService.Current.HiddenTrayIcons.Clear();
                foreach (var t in _trayItems)
                {
                    if (!ConfigService.Current.TrayIconOrder.Any(p => p.Equals(t.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                        ConfigService.Current.TrayIconOrder.Add(t.ExecutablePath);
                }
                ConfigService.Save();
                ReloadTrayIconsFromSettings();
                _activeFlyout?.CloseSafe();
            }));
            bulkRow.Children.Add(MakeActionButton("Hide All from Top Bar", () =>
            {
                ConfigService.Current.HiddenTrayIcons = _trayItems
                    .Select(t => t.ExecutablePath)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                ConfigService.Save();
                ReloadTrayIconsFromSettings();
                _activeFlyout?.CloseSafe();
            }));
            stack.Children.Add(bulkRow);

            var scroll = new ScrollViewer
            {
                MaxHeight = 300,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                AllowDrop = true,
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0))
            };
            scroll.DragOver += (_, args) =>
            {
                if (args.Data.GetDataPresent("GrouvyaTrayIcon"))
                {
                    args.Effects = DragDropEffects.Move;
                    args.Handled = true;
                }
            };
            scroll.Drop += (_, args) =>
            {
                if (args.Data.GetDataPresent("GrouvyaTrayIcon") &&
                    args.Data.GetData("GrouvyaTrayIcon") is TrayAppItem dragged)
                {
                    ToggleTrayIconHidden(dragged.ExecutablePath, hide: true);
                    _activeFlyout?.CloseSafe();
                }
            };

            var list = new StackPanel();
            var hidden = new HashSet<string>(ConfigService.Current.HiddenTrayIcons, StringComparer.OrdinalIgnoreCase);
            foreach (var item in _trayItems)
            {
                bool isHidden = hidden.Contains(item.ExecutablePath);
                var rowGrid = new Grid { Margin = new Thickness(2) };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var tile = new Border
                {
                    Padding = new Thickness(8, 6, 8, 6),
                    CornerRadius = new CornerRadius(8),
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = $"{item.Tooltip}\nLeft-click: Open • Right-click: Menu • Drag to Top Bar"
                };
                var row = new StackPanel { Orientation = Orientation.Horizontal, IsHitTestVisible = false };
                if (item.Icon != null)
                {
                    var img = new Image { Source = item.Icon, Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    row.Children.Add(img);
                }
                row.Children.Add(new TextBlock
                {
                    Text = item.Tooltip.Replace("\r", " ").Replace("\n", " — "),
                    Foreground = ThemeEngine.TextBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 195
                });
                tile.Child = row;

                Point dragStart = default;
                bool didDrag = false;
                tile.MouseEnter += (_, _) => tile.Background = ThemeEngine.SurfaceHoverBrush;
                tile.MouseLeave += (_, _) => tile.Background = ThemeEngine.SurfaceBrush;
                tile.MouseLeftButtonDown += (_, args) =>
                {
                    didDrag = false;
                    dragStart = args.GetPosition(tile);
                };
                tile.MouseMove += (_, args) =>
                {
                    if (args.LeftButton == System.Windows.Input.MouseButtonState.Pressed && !didDrag)
                    {
                        var pos = args.GetPosition(tile);
                        if (Math.Abs(pos.X - dragStart.X) > 6 || Math.Abs(pos.Y - dragStart.Y) > 6)
                        {
                            didDrag = true;
                            var data = new DataObject();
                            data.SetData("GrouvyaTrayIcon", item);
                            DragDrop.DoDragDrop(tile, data, DragDropEffects.Move);
                        }
                    }
                };
                tile.MouseLeftButtonUp += (_, args) =>
                {
                    args.Handled = true;
                    if (!didDrag)
                    {
                        ActivateTrayItem(item);
                        _activeFlyout?.CloseSafe();
                    }
                    didDrag = false;
                };
                tile.MouseDown += (_, args) =>
                {
                    if (args.ChangedButton == System.Windows.Input.MouseButton.Middle)
                    {
                        args.Handled = true;
                        ShowTrayItemContextMenu(item, tile, fromOverflow: true);
                    }
                };
                tile.MouseRightButtonUp += async (_, args) =>
                {
                    args.Handled = true;
                    if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) == System.Windows.Input.ModifierKeys.Shift)
                    {
                        ShowTrayItemContextMenu(item, tile, fromOverflow: true);
                        return;
                    }
                    try
                    {
                        var clickPt = NativeTrayForwarderService.GetCurrentCursorPos();
                        int barBottomPx = (int)Math.Ceiling((Top + ActualHeight) * (PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M22 ?? 1.0));
                        _activeFlyout?.CloseSafe();
                        bool shown = await NativeTrayForwarderService.TryShowNativeContextMenuAsync(item, clickPt: clickPt, minTopPx: barBottomPx);
                        if (!shown)
                            ShowTrayItemContextMenu(item, BtnTray, fromOverflow: false);
                    }
                    catch
                    {
                        ShowTrayItemContextMenu(item, BtnTray, fromOverflow: false);
                    }
                };
                Grid.SetColumn(tile, 0);

                var visBtn = MakeActionButton(isHidden ? "Show" : "Hide", () =>
                {
                    ToggleTrayIconHidden(item.ExecutablePath, !isHidden);
                    _activeFlyout?.CloseSafe();
                });
                visBtn.Margin = new Thickness(4, 0, 0, 0);
                visBtn.Padding = new Thickness(8, 6, 8, 6);
                Grid.SetColumn(visBtn, 1);

                rowGrid.Children.Add(tile);
                rowGrid.Children.Add(visBtn);
                list.Children.Add(rowGrid);
            }
            if (_trayItems.Count == 0)
            {
                list.Children.Add(new TextBlock { Text = "No active tray apps detected.", Foreground = ThemeEngine.TextSecondaryBrush });
            }
            scroll.Content = list;
            stack.Children.Add(scroll);

            stack.Children.Add(new Separator { Margin = new Thickness(0, 6, 0, 6) });
            stack.Children.Add(MakeActionButton("Taskbar Tray Settings", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:taskbar");
                _activeFlyout?.CloseSafe();
            }));
            ShowFlyout(stack, 310, 180);
        }

        private void BtnUsb_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader("Removable Drives & Plugged Devices"));

            var scroll = new ScrollViewer { MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var content = new StackPanel();

            var drives = DeviceService.GetRemovableDrives();
            content.Children.Add(new TextBlock
            {
                Text = $"Drives ({drives.Count})",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.AccentBrush,
                Margin = new Thickness(0, 2, 0, 4)
            });

            if (drives.Count == 0)
            {
                content.Children.Add(new TextBlock
                {
                    Text = "No removable drives connected.",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    FontSize = 11.5,
                    Margin = new Thickness(2, 2, 0, 8)
                });
            }
            else
            {
                foreach (var d in drives)
                {
                    var card = new Border
                    {
                        Background = ThemeEngine.SurfaceBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(10),
                        Margin = new Thickness(0, 3, 0, 4)
                    };
                    var sp = new StackPanel();
                    sp.Children.Add(new TextBlock
                    {
                        Text = $"{d.Label} ({d.DriveLetter})  •  {d.DriveTypeLabel}",
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemeEngine.TextBrush
                    });
                    sp.Children.Add(new TextBlock
                    {
                        Text = d.SizeText,
                        FontSize = 11,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        Margin = new Thickness(0, 2, 0, 4)
                    });
                    sp.Children.Add(new ProgressBar
                    {
                        Minimum = 0,
                        Maximum = 100,
                        Value = d.UsedPercent,
                        Height = 5,
                        Background = ThemeEngine.BgBrush,
                        Foreground = d.UsedPercent > 88 ? ThemeEngine.DangerBrush : ThemeEngine.AccentBrush,
                        Margin = new Thickness(0, 0, 0, 6)
                    });

                    var btns = new UniformGrid { Columns = 3 };
                    string dl = d.DriveLetter;
                    btns.Children.Add(MakeActionButton("Open", () =>
                    {
                        DeviceService.OpenDriveContent(dl);
                        _activeFlyout?.CloseSafe();
                    }));
                    btns.Children.Add(MakeActionButton("Copy Path", () =>
                    {
                        ClipboardService.CopyToClipboard(dl);
                        NotificationService.AddToast("Drives", "Drive Path Copied", dl);
                    }));
                    btns.Children.Add(MakeActionButton("Eject", () =>
                    {
                        var (ok, msg) = DeviceService.SafelyRemoveDrive(dl);
                        _statusTickCount++;
                        if (_statusTickCount == 1 || _statusTickCount % 4 == 0)
            {
                UpdateDeviceCountBadgeAsync();
            }
                        MessageBox.Show(msg, ok ? "Safe to Remove" : "Cannot Remove",
                            MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
                        _activeFlyout?.CloseSafe();
                    }));
                    sp.Children.Add(btns);
                    card.Child = sp;
                    content.Children.Add(card);
                }
            }

            var usbDevices = DeviceService.GetPluggedUsbDevices();
            content.Children.Add(new TextBlock
            {
                Text = $"Plugged-in USB Hardware ({usbDevices.Count})",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.AccentBrush,
                Margin = new Thickness(0, 8, 0, 4)
            });

            if (usbDevices.Count == 0)
            {
                content.Children.Add(new TextBlock
                {
                    Text = "No external USB devices detected.",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    FontSize = 11.5,
                    Margin = new Thickness(2, 2, 0, 6)
                });
            }
            else
            {
                foreach (var dev in usbDevices)
                {
                    var card = new Border
                    {
                        Background = ThemeEngine.SurfaceBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(9),
                        Margin = new Thickness(0, 3, 0, 3)
                    };
                    var g = new Grid();
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var info = new StackPanel();
                    info.Children.Add(new TextBlock
                    {
                        Text = dev.Name,
                        FontWeight = FontWeights.SemiBold,
                        FontSize = 12,
                        Foreground = ThemeEngine.TextBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    info.Children.Add(new TextBlock
                    {
                        Text = dev.Category + (dev.IsRemovable ? " • Ejectable" : ""),
                        FontSize = 10.5,
                        Foreground = ThemeEngine.TextSecondaryBrush
                    });
                    Grid.SetColumn(info, 0);
                    g.Children.Add(info);

                    if (dev.IsRemovable)
                    {
                        uint devInst = dev.DevInst;
                        var ejectBtn = MakeActionButton("Safely Remove", () =>
                        {
                            var (ok, msg) = DeviceService.SafelyEjectHardware(devInst);
                            _statusTickCount++;
                            if (_statusTickCount == 1 || _statusTickCount % 4 == 0)
                            {
                                UpdateDeviceCountBadgeAsync();
                            }
                            MessageBox.Show(msg, ok ? "Hardware Removed" : "Cannot Remove",
                                MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
                            _activeFlyout?.CloseSafe();
                        });
                        ejectBtn.Padding = new Thickness(8, 4, 8, 4);
                        Grid.SetColumn(ejectBtn, 1);
                        g.Children.Add(ejectBtn);
                    }

                    card.Child = g;
                    content.Children.Add(card);
                }
            }

            scroll.Content = content;
            stack.Children.Add(scroll);

            stack.Children.Add(new Separator { Margin = new Thickness(0, 6, 0, 6) });
            var footer = new UniformGrid { Columns = 2 };
            footer.Children.Add(MakeActionButton("Device Manager", () =>
            {
                Win32ShellService.Launch("devmgmt.msc");
                _activeFlyout?.CloseSafe();
            }));
            footer.Children.Add(MakeActionButton("USB & Devices Settings", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:usb");
                _activeFlyout?.CloseSafe();
            }));
            stack.Children.Add(footer);

            ShowFlyout(stack, 380, 140);
        }

        private void BtnLang_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader("Keyboard Layout"));
            foreach (var lang in Win32ShellService.GetInputLanguages())
            {
                string prefix = lang.IsCurrent ? "● " : "   ";
                var lb = MakeActionButton($"{prefix}{lang.ShortCode} — {lang.DisplayName}", () =>
                {
                    Win32ShellService.SwitchInputLanguage(lang.Hkl);
                    TxtLang.Text = lang.ShortCode;
                    _activeFlyout?.CloseSafe();
                });
                lb.ToolTip = $"HKL: 0x{lang.Hkl:X}";
                stack.Children.Add(lb);
            }
            stack.Children.Add(MakeActionButton("Language Settings", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:regionlanguage");
                _activeFlyout?.CloseSafe();
            }));
            ShowFlyout(stack, 280, 120);
        }

        private void BtnBluetooth_Click(object sender, RoutedEventArgs e)
        {
            // 19.8.4: the panel is WinRT-backed now (BluetoothWinRtService).
            // The classic bluetoothapis.dll could not toggle the radio,
            // pair, or connect — the WinRT Radio / DeviceInformation APIs
            // can. The classic service file remains as a documented
            // fallback for enumeration/removal only.
            var root = new StackPanel();
            root.Children.Add(MakeFlyoutHeader("Bluetooth"));

            var statusText = new TextBlock
            {
                Foreground = ThemeEngine.TextBrush,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 2)
            };
            var subText = new TextBlock
            {
                Foreground = ThemeEngine.TextSecondaryBrush,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            root.Children.Add(statusText);
            root.Children.Add(subText);

            string localIp = "Unavailable";
            try
            {
                localIp = System.Net.Dns.GetHostEntry(System.Net.Dns.GetHostName()).AddressList
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a))
                    ?.ToString() ?? "Unavailable";
            }
            catch { }
            var netToolsRow = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 8) };
            netToolsRow.Children.Add(MakeActionButton($"Copy IP ({localIp})", () =>
            {
                ClipboardService.CopyToClipboard(localIp);
                NotificationService.AddToast("Network", "Local IP Copied", localIp);
            }));
            netToolsRow.Children.Add(MakeActionButton("Flush DNS", () =>
            {
                try
                {
                    using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ipconfig.exe", "/flushdns")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                    NotificationService.AddToast("Network", "DNS Cache Flushed", "Resolver cache cleared.");
                }
                catch { }
            }));
            root.Children.Add(netToolsRow);

            var listPanel = new StackPanel();
            root.Children.Add(new ScrollViewer
            {
                Content = listPanel,
                MaxHeight = 290,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            });

            bool panelAlive = true;
            Windows.Devices.Radios.Radio? btRadio = null;
            bool radioLoaded = false;
            bool busy = false;
            string? hint = null;
            int enumerationsDone = 0;
            var devices = new Dictionary<string, BtDevice>();
            BluetoothWinRtService.WatcherSession? session = null;
            string? accessIssue = null;
            bool inquiryRunning = false;
            var resolveAttempted = new HashSet<ulong>();
            var addrEntries = new Dictionary<ulong, string>();

            // 19.8.6: discovery merging. Watcher sightings arrive with a
            // DeviceInformation and key the dictionary by its Id;
            // advertisement / classic-inquiry sightings know only an
            // address and start as address-only entries, upgraded in
            // place once the address resolves to a DeviceInformation.
            void UpsertDevice(BtDevice dev)
            {
                if (devices.TryGetValue(dev.Id, out var existing))
                {
                    existing.Name = string.IsNullOrWhiteSpace(dev.Name) ? existing.Name : dev.Name;
                    existing.IsPaired = existing.IsPaired || dev.IsPaired;
                    if (dev.IsConnected) existing.IsConnected = true;
                    if (dev.Info != null) existing.Info = dev.Info;
                    if (existing.Address == 0 && dev.Address != 0) existing.Address = dev.Address;
                    // Source stays the FIRST source that found the device.
                }
                else
                {
                    devices[dev.Id] = dev;
                    BluetoothWinRtService.LogDiscovery($"Discovery: '{dev.Name}' ({dev.Kind}) found via {dev.Source}; paired={dev.IsPaired}.");
                    if (dev.IsPaired && dev.Info != null)
                    {
                        _ = System.Threading.Tasks.Task.Run(async () =>
                        {
                            await BluetoothWinRtService.RefreshConnectionStateAsync(dev);
                            _ = Dispatcher.BeginInvoke(() => { if (panelAlive) Render(); });
                        });
                    }
                }
            }

            void AddAddressEntry(ulong address, string name, string kind, string source, bool isPaired = false)
            {
                string key = (kind == "LE" ? "adv:" : "inq:") + address.ToString("X12");
                if (devices.TryGetValue(key, out var existing))
                {
                    if (!string.IsNullOrWhiteSpace(name)) existing.Name = name;
                    existing.IsPaired = isPaired;
                    return;
                }
                devices[key] = new BtDevice
                {
                    Id = key,
                    Name = string.IsNullOrWhiteSpace(name) ? "(unnamed device)" : name,
                    IsPaired = isPaired,
                    Kind = kind,
                    Source = source,
                    Address = address,
                    Info = null!
                };
                addrEntries[address] = key;
                BluetoothWinRtService.LogDiscovery($"Discovery: '{name}' ({kind}) found via {source} (address-only entry; resolving its DeviceInformation in the background).");
            }

            async System.Threading.Tasks.Task<BtDevice?> EnsureResolvedAsync(BtDevice dev)
            {
                if (dev.Info != null) return dev;
                var resolved = dev.Kind == "LE"
                    ? await BluetoothWinRtService.ResolveLeAsync(dev.Address, dev.Name, dev.Source)
                    : await BluetoothWinRtService.ResolveClassicAsync(dev.Address, dev.Name, dev.Source);
                if (resolved == null) return null;
                if (panelAlive)
                {
                    devices.Remove(dev.Id);
                    addrEntries.Remove(dev.Address);
                    UpsertDevice(resolved);
                }
                return resolved;
            }

            async System.Threading.Tasks.Task ResolveInBackgroundAsync(ulong address, string name, string kind, string source)
            {
                if (!resolveAttempted.Add(address)) return;
                var resolved = kind == "LE"
                    ? await BluetoothWinRtService.ResolveLeAsync(address, name, source)
                    : await BluetoothWinRtService.ResolveClassicAsync(address, name, source);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!panelAlive || resolved == null) return;
                    if (addrEntries.TryGetValue(address, out var oldKey)) { devices.Remove(oldKey); addrEntries.Remove(address); }
                    UpsertDevice(resolved);
                    Render();
                });
            }

            async System.Threading.Tasks.Task RunInquiryAsync()
            {
                if (inquiryRunning) return;
                inquiryRunning = true;
                try
                {
                    // Classic Win32 inquiry (bluetoothapis): no WinRT
                    // permission surface, finds discoverable classic
                    // devices (phones etc.). BLOCKS for ~7 s, so it
                    // runs off the UI thread.
                    var found = await System.Threading.Tasks.Task.Run(() => BluetoothService.ScanNearby(6));
                    if (!panelAlive) return;
                    BluetoothWinRtService.LogDiscovery($"Classic inquiry finished: {found.Count} device(s) returned.");
                    foreach (var d in found)
                    {
                        if (string.IsNullOrWhiteSpace(d.Name)) continue;
                        AddAddressEntry(d.Address, d.Name, "Classic", "Classic inquiry", d.Authenticated);
                        _ = ResolveInBackgroundAsync(d.Address, d.Name, "Classic", "Classic inquiry");
                    }
                    Render();
                }
                catch (Exception ex)
                {
                    BluetoothWinRtService.LogDiscovery($"Classic inquiry failed: {ex.Message}");
                }
                finally { inquiryRunning = false; }
            }

            void StartSession()
            {
                try
                {
                    session = new BluetoothWinRtService.WatcherSession();
                    session.DeviceSeen += dev => Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive) return;
                        UpsertDevice(dev);
                        Render();
                    });
                    session.DeviceGone += id => Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive) return;
                        if (devices.Remove(id)) Render();
                    });
                    session.EnumerationDone += () => Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive) return;
                        enumerationsDone++;
                        Render();
                    });
                    session.AdvertisementSeen += (addr, name) => Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive) return;
                        AddAddressEntry(addr, name, "LE", "LE advertisement");
                        _ = ResolveInBackgroundAsync(addr, name, "LE", "LE advertisement");
                        Render();
                    });
                    session.AccessIssue += detail => Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive) return;
                        accessIssue = detail;
                        Render();
                    });
                    session.Start();
                }
                catch (Exception)
                {
                    hint = "Bluetooth discovery could not be started on this PC.";
                    session = null;
                }
            }

            void Rescan()
            {
                devices.Clear();
                addrEntries.Clear();
                resolveAttempted.Clear();
                enumerationsDone = 0;
                accessIssue = null;
                try { session?.Restart(); } catch { }
                _ = RunInquiryAsync();
                Render();
            }


            Button MakeSmallButton(string text, Action onClick)
            {
                var b = new Button
                {
                    Content = text,
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(2),
                    Background = ThemeEngine.SurfaceBrush,
                    Foreground = ThemeEngine.TextBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    FontSize = 11
                };
                b.Click += (_, _) => onClick();
                return b;
            }

            string? ShowPinPrompt(string deviceName)
            {
                var prompt = new Window
                {
                    Title = "Bluetooth pairing PIN",
                    Width = 320,
                    SizeToContent = SizeToContent.Height,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    ResizeMode = ResizeMode.NoResize,
                    Background = ThemeEngine.BgBrush,
                    Owner = this
                };
                var stack = new StackPanel { Margin = new Thickness(14) };
                stack.Children.Add(new TextBlock
                {
                    Text = $"\"{deviceName}\" asks for a pairing PIN. Enter the PIN shown on the device (common defaults: 0000 or 1234).",
                    Foreground = ThemeEngine.TextBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 8)
                });
                var pinBox = new TextBox { Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(6, 4, 6, 4) };
                stack.Children.Add(pinBox);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                string? result = null;
                var okBtn = new Button { Content = "Pair with this PIN", Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 6, 0) };
                okBtn.Click += (_, _) => { result = pinBox.Text; prompt.DialogResult = true; };
                var cancelBtn = new Button { Content = "Cancel", Padding = new Thickness(10, 5, 10, 5) };
                cancelBtn.Click += (_, _) => { prompt.DialogResult = false; };
                buttons.Children.Add(okBtn);
                buttons.Children.Add(cancelBtn);
                stack.Children.Add(buttons);
                prompt.Content = stack;
                prompt.Loaded += (_, _) => pinBox.Focus();
                if (_activeFlyout != null) _activeFlyout.SuppressCloseOnDeactivate = true;
                try
                {
                    return prompt.ShowDialog() == true ? result : null;
                }
                finally
                {
                    if (_activeFlyout != null && panelAlive)
                    {
                        _activeFlyout.SuppressCloseOnDeactivate = false;
                        _activeFlyout.Activate();
                    }
                }
            }

            void Render()
            {
                if (!panelAlive) return;
                listPanel.Children.Clear();

                if (!radioLoaded)
                {
                    statusText.Text = "Checking Bluetooth radio…";
                    subText.Text = "";
                }
                else if (btRadio == null)
                {
                    statusText.Text = "No Bluetooth radio detected";
                    subText.Text = "This PC has no Bluetooth radio Windows can see.";
                }
                else
                {
                    bool on = btRadio.State == Windows.Devices.Radios.RadioState.On;
                    statusText.Text = $"Radio: {btRadio.Name} — {(on ? "On" : btRadio.State.ToString())}";
                    subText.Text = "Pairing and the radio switch work here now. One Windows limit remains: after pairing, Windows connects audio devices (headphones, speakers) itself — apps cannot force that connection.";

                    var radioRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                    radioRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    radioRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    radioRow.Children.Add(new TextBlock
                    {
                        Text = "Bluetooth radio",
                        Foreground = ThemeEngine.TextBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    var radioBtn = MakeActionButton(on ? "On — tap to turn off" : "Off — tap to turn on", async () =>
                    {
                        if (busy) return;
                        busy = true;
                        string res = await BluetoothWinRtService.SetBluetoothRadioAsync(!on);
                        busy = false;
                        hint = res == "ok" ? null : res;
                        btRadio = await BluetoothWinRtService.GetBluetoothRadioAsync();
                        Render();
                    });
                    radioBtn.IsEnabled = !busy;
                    Grid.SetColumn(radioBtn, 1);
                    radioRow.Children.Add(radioBtn);
                    listPanel.Children.Add(radioRow);
                }

                if (hint != null)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = hint,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(2, 0, 0, 4)
                    });
                    // 19.9.1 dedup: this branch used to add its own
                    // "Open Windows Bluetooth Settings" button, but the
                    // panel footer below ALWAYS shows "Open Bluetooth
                    // Settings" (same ms-settings:bluetooth target) —
                    // when a hint was visible the panel had both. The
                    // footer button is the one path; the hint text
                    // (which explains the failure) stays.
                }

                int watcherTotal = session?.WatcherCount ?? 4;

                if (accessIssue != null)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = "Windows may be blocking app access to Bluetooth. " + accessIssue,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(2, 0, 0, 4)
                    });
                    listPanel.Children.Add(MakeActionButton("Open Bluetooth app permissions", () =>
                    {
                        // Microsoft's ms-settings reference has no
                        // privacy-bluetooth page (verified 19.8.6);
                        // privacy-radios is the app-permission page for
                        // apps that control radios (Bluetooth included).
                        Win32ShellService.LaunchSettingsPage("ms-settings:privacy-radios");
                        _activeFlyout?.CloseSafe();
                    }));
                }

                bool radioOn = btRadio?.State == Windows.Devices.Radios.RadioState.On;
                if (radioOn)
                {
                   var devicesHeader = new Grid { Margin = new Thickness(0, 0, 0, 2) };
                   devicesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                   devicesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                   devicesHeader.Children.Add(new TextBlock
                   {
                       Text = enumerationsDone >= watcherTotal ? "Devices" : "Scanning for devices…",
                       FontSize = 11,
                       FontWeight = FontWeights.SemiBold,
                       Foreground = ThemeEngine.TextSecondaryBrush,
                       VerticalAlignment = VerticalAlignment.Center
                   });
                   var rescanBtn = MakeSmallButton("Rescan", () => Rescan());
                   Grid.SetColumn(rescanBtn, 1);
                   devicesHeader.Children.Add(rescanBtn);
                   listPanel.Children.Add(devicesHeader);

                    var sorted = devices.Values
                        .OrderByDescending(d => d.IsPaired)
                        .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                        .ToList();
                    if (sorted.Count == 0)
                    {
                        listPanel.Children.Add(new TextBlock
                        {
                            Text = enumerationsDone >= watcherTotal
                                ? "No devices found yet. Put the device in pairing mode — the list updates live."
                                : "Looking for nearby and paired devices…",
                            Foreground = ThemeEngine.TextSecondaryBrush,
                            FontSize = 11.5,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(2, 0, 0, 4)
                        });
                    }
                    foreach (var dev in sorted)
                    {
                        var captured = dev;
                        var rowGrid = new Grid { Margin = new Thickness(2, 3, 2, 3) };
                        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        var nameStack = new StackPanel();
                        nameStack.Children.Add(new TextBlock
                        {
                            Text = captured.Name,
                            FontWeight = FontWeights.SemiBold,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Foreground = ThemeEngine.TextBrush
                        });
                        nameStack.Children.Add(new TextBlock
                        {
                            Text = (captured.IsConnected ? "Connected" : (captured.IsPaired ? "Paired" : "Not paired")) + "  •  " + (captured.Kind == "LE" ? "Bluetooth LE" : "Bluetooth Classic") + (string.IsNullOrEmpty(captured.Source) ? "" : "  •  via " + captured.Source),
                            FontSize = 10.5,
                            Foreground = captured.IsConnected ? ThemeEngine.AccentBrush : ThemeEngine.TextSecondaryBrush
                        });
                        rowGrid.Children.Add(nameStack);

                        var btnStack = new StackPanel { Orientation = Orientation.Horizontal };
                        if (!captured.IsPaired)
                        {
                            var pairBtn = MakeSmallButton("Pair", async () =>
                            {
                                if (busy) return;
                                busy = true; Render();
                                var target = await EnsureResolvedAsync(captured);
                                if (target == null)
                                {
                                    busy = false;
                                    hint = $"\"{captured.Name}\" did not answer, so it cannot be paired yet. Keep it in pairing mode and tap Rescan.";
                                    Render();
                                    return;
                                }
                                Func<Task<string?>> pinProvider = () =>
                                {
                                    var tcs = new TaskCompletionSource<string?>();
                                    Dispatcher.BeginInvoke(() =>
                                    {
                                        try { tcs.TrySetResult(panelAlive ? ShowPinPrompt(captured.Name) : null); }
                                        catch { tcs.TrySetResult(null); }
                                    });
                                    return tcs.Task;
                                };
                                string res = await BluetoothWinRtService.PairAsync(target, pinProvider);
                                busy = false;
                                hint = res == "ok" ? null : res;
                                if (res == "ok")
                                {
                                    target.IsPaired = true;
                                    NotificationService.AddToast("Bluetooth", "Paired", target.Name);
                                }
                                Render();
                            });
                            pairBtn.IsEnabled = !busy;
                            btnStack.Children.Add(pairBtn);
                        }
                        else
                        {
                            if (captured.IsConnected)
                            {
                                var disconnectBtn = MakeSmallButton("Disconnect", async () =>
                                {
                                    if (busy) return;
                                    busy = true; Render();
                                    var target = await EnsureResolvedAsync(captured);
                                    if (target == null)
                                    {
                                        busy = false;
                                        hint = $"\"{captured.Name}\" did not answer. Tap Rescan and try again.";
                                        Render();
                                        return;
                                    }
                                    string res = await BluetoothWinRtService.DisconnectAsync(target);
                                    busy = false;
                                    hint = res == "ok" ? null : res;
                                    if (res == "ok")
                                    {
                                        target.IsConnected = false;
                                        NotificationService.AddToast("Bluetooth", "Disconnected", captured.Name);
                                    }
                                    Render();
                                });
                                disconnectBtn.IsEnabled = !busy;
                                btnStack.Children.Add(disconnectBtn);
                            }
                            else
                            {
                                var connectBtn = MakeSmallButton("Connect", async () =>
                                {
                                    if (busy) return;
                                    busy = true; Render();
                                    var target = await EnsureResolvedAsync(captured);
                                    if (target == null)
                                    {
                                        busy = false;
                                        hint = $"\"{captured.Name}\" did not answer, so it cannot be connected yet. Keep it nearby and tap Rescan.";
                                        Render();
                                        return;
                                    }
                                    string res = await BluetoothWinRtService.ConnectAsync(target);
                                    busy = false;
                                    hint = res == "ok" ? null : res;
                                    if (res == "ok")
                                    {
                                        target.IsConnected = true;
                                        NotificationService.AddToast("Bluetooth", "Connected", captured.Name);
                                    }
                                    Render();
                                });
                                connectBtn.IsEnabled = !busy;
                                btnStack.Children.Add(connectBtn);
                            }
                            var unpairBtn = MakeSmallButton("Unpair", async () =>
                            {
                                if (busy) return;
                                busy = true; Render();
                                var target = await EnsureResolvedAsync(captured);
                                if (target == null)
                                {
                                    busy = false;
                                    hint = $"\"{captured.Name}\" did not answer, so it cannot be unpaired yet. Keep it nearby and tap Rescan.";
                                    Render();
                                    return;
                                }
                                string res = await BluetoothWinRtService.UnpairAsync(target);
                                busy = false;
                                hint = res == "ok" ? null : res;
                                if (res == "ok")
                                {
                                    target.IsPaired = false;
                                    NotificationService.AddToast("Bluetooth", "Unpaired", captured.Name);
                                }
                                Render();
                            });
                            unpairBtn.IsEnabled = !busy;
                            btnStack.Children.Add(unpairBtn);
                        }
                        Grid.SetColumn(btnStack, 1);
                        rowGrid.Children.Add(btnStack);
                        listPanel.Children.Add(rowGrid);
                    }
                }
            }

            Render();

            root.Children.Add(MakeActionButton("Open Bluetooth Settings", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:bluetooth");
                _activeFlyout?.CloseSafe();
            }));

            ShowFlyout(root, 330, 90);
            if (_activeFlyout != null)
                _activeFlyout.Closed += (_, _) =>
                {
                    panelAlive = false;
                    try { session?.Dispose(); } catch { }
                    session = null;
                };

            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                var radio = await BluetoothWinRtService.GetBluetoothRadioAsync();
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!panelAlive) return;
                    btRadio = radio;
                    radioLoaded = true;
                    if (radio != null)
                    {
                        StartSession();
                        _ = RunInquiryAsync();
                    }
                    Render();
                });
            });
        }

        private void BtnNetwork_Click(object sender, RoutedEventArgs e)
        {
            var root = new StackPanel();
            root.Children.Add(MakeFlyoutHeader("Wi-Fi"));

            var statusText = new TextBlock
            {
                Foreground = ThemeEngine.TextBrush,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 2)
            };
            var subText = new TextBlock
            {
                Foreground = ThemeEngine.TextSecondaryBrush,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            root.Children.Add(statusText);
            root.Children.Add(subText);

            string localIp = "Unavailable";
            try
            {
                localIp = System.Net.Dns.GetHostEntry(System.Net.Dns.GetHostName()).AddressList
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a))
                    ?.ToString() ?? "Unavailable";
            }
            catch { }
            var netToolsRow = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 8) };
            netToolsRow.Children.Add(MakeActionButton($"Copy IP ({localIp})", () =>
            {
                ClipboardService.CopyToClipboard(localIp);
                NotificationService.AddToast("Network", "Local IP Copied", localIp);
            }));
            netToolsRow.Children.Add(MakeActionButton("Flush DNS", () =>
            {
                try
                {
                    using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ipconfig.exe", "/flushdns")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                    NotificationService.AddToast("Network", "DNS Cache Flushed", "Resolver cache cleared.");
                }
                catch { }
            }));
            root.Children.Add(netToolsRow);

            var listPanel = new StackPanel();
            root.Children.Add(new ScrollViewer
            {
                Content = listPanel,
                MaxHeight = 290,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            });

            bool panelAlive = true;
            string? expandedSsid = null;
            string? radioHint = null;
            // 19.8.6: the panel picks its engine when it opens —
            // WinRT first (the radio stack that provably works for
            // Bluetooth on Nia's machine), the native wlanapi engine
            // only as a fallback when WinRT access is refused. The
            // native handle therefore opens lazily, inside
            // StartNativeEngine, not here.
            Action? engineCleanup = null;
            string? winRtAccessNote = null;
            IntPtr wlan = IntPtr.Zero;
            Guid iface = Guid.Empty;
            bool hasWlan = false;
            uint wlanOpenError = 0;

            // 19.8.3: the REAL connect outcome (association success /
            // failure + the WLAN reason text) arrives asynchronously via
            // the notification subscription — show it instead of the old
            // silent "Connecting…" + hopeful re-render.
            Action<string, bool, uint, string> onConnectionResult = (label, ok, reason, reasonText) =>
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!panelAlive) return;
                    if (ok) NotificationService.AddToast("Wi-Fi", $"Connected to {label}", "The connection is up.");
                    else NotificationService.AddToast("Wi-Fi", $"Couldn't connect to {label}", reasonText);
                    RefreshWifiSoon();
                });
            };

            string NicDetailsText()
            {
                try
                {
                    var nic = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                        .FirstOrDefault(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                                             n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback);
                    if (nic == null) return "";
                    var ipProps = nic.GetIPProperties();
                    string ipv4 = ipProps.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.Address.ToString() ?? "—";
                    string gw = ipProps.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.Address.ToString() ?? "—";
                    string dns = ipProps.DnsAddresses.FirstOrDefault(d => d.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)?.ToString() ?? "—";
                    var stats = nic.GetIPv4Statistics();
                    return $"IP: {ipv4}  •  GW: {gw}\nDNS: {dns}  •  Rx: {stats.BytesReceived / (1024 * 1024):N0} MB  Tx: {stats.BytesSent / (1024 * 1024):N0} MB";
                }
                catch { return ""; }
            }

            void AddNicDetails()
            {
                string details = NicDetailsText();
                if (details.Length == 0) return;
                listPanel.Children.Add(new TextBlock
                {
                    Text = details,
                    FontSize = 11,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    Margin = new Thickness(2, 8, 0, 4)
                });
                var ipDiagText = new TextBlock
                {
                    FontSize = 10.5,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 4, 0, 0),
                    Visibility = Visibility.Collapsed
                };
                var ipCheckBtn = MakeActionButton("Check Public IP & Latency", async () =>
                {
                    ipDiagText.Visibility = Visibility.Visible;
                    ipDiagText.Text = "Checking IP & ping…";
                    var (pubIp, pingMs) = await System.Threading.Tasks.Task.Run(async () =>
                    {
                        string ip = "unavailable";
                        long ms = -1;
                        try
                        {
                            ip = (await _sharedDiagHttp.GetStringAsync("https://api.ipify.org")).Trim();
                        }
                        catch { }
                        try
                        {
                            using var p = new System.Net.NetworkInformation.Ping();
                            var r = p.Send("1.1.1.1", 1000);
                            if (r.Status == System.Net.NetworkInformation.IPStatus.Success) ms = r.RoundtripTime;
                        }
                        catch { }
                        return (ip, ms);
                    });
                    if (panelAlive)
                        ipDiagText.Text = $"Public IP: {pubIp}  •  1.1.1.1 Ping: {(pingMs >= 0 ? $"{pingMs} ms" : "timeout")}";
                });
                listPanel.Children.Add(ipCheckBtn);
                listPanel.Children.Add(ipDiagText);
            }

            void Render()
            {
                if (!panelAlive) return;
                listPanel.Children.Clear();
                if (winRtAccessNote != null)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = winRtAccessNote,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(2, 0, 0, 6)
                    });
                }
                if (!hasWlan)
                {
                    if (wlanOpenError == WifiService.ErrorServiceNotActive)
                    {
                        // ERROR_SERVICE_NOT_ACTIVE from WlanOpenHandle:
                        // WlanSvc is stopped — very different from "no
                        // adapter", and the old text sent users nowhere.
                        statusText.Text = "Wi-Fi service is not running";
                        subText.Text = "The Windows WLAN AutoConfig service (WlanSvc) is stopped, so no Wi-Fi feature can work. Start it in the Services app (services.msc) or set it to Automatic, then reopen this panel.";
                    }
                    else
                    {
                        statusText.Text = "No Wi-Fi adapter found";
                        subText.Text = "This PC has no wireless interface Windows can see. Ethernet and network tools are below.";
                    }
                    AddNicDetails();
                    return;
                }

                bool? radioOn = WifiService.GetRadioOn(wlan, iface);
                var current = WifiService.GetCurrentConnection(wlan, iface);
                statusText.Text = current != null ? $"Connected to {current.Ssid}" : "Not connected";
                subText.Text = current != null
                    ? $"Signal {current.SignalQuality}%  •  Profile: {current.ProfileName}"
                    : "Pick a network below to connect.";

                // Radio on/off row
                var radioRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                radioRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                radioRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                radioRow.Children.Add(new TextBlock
                {
                    Text = "Wi-Fi radio",
                    Foreground = ThemeEngine.TextBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var radioBtn = MakeActionButton(radioOn == true ? "On — tap to turn off" : "Off — tap to turn on", () =>
                {
                    bool target = radioOn != true;
                    var (radioOk, radioErr) = WifiService.SetRadio(wlan, iface, target);
                    if (!radioOk)
                    {
                        // Never fail silently again (the toggle used to
                        // ignore the result entirely): say what happened
                        // and offer the Windows Settings fallback below.
                        radioHint = radioErr == WifiService.ErrorAccessDenied
                            ? "Windows refused the radio change (access denied). The radio may be controlled by a hardware switch, a driver or group policy — use Windows Wi-Fi Settings instead:"
                            : $"The radio change failed (Windows error {radioErr}). Try Windows Wi-Fi Settings:";
                        NotificationService.AddToast("Wi-Fi", "Radio change failed", radioHint);
                    }
                    else radioHint = null;
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        await System.Threading.Tasks.Task.Delay(900);
                        _ = Dispatcher.BeginInvoke(() => Render());
                    });
                });
                Grid.SetColumn(radioBtn, 1);
                radioRow.Children.Add(radioBtn);
                listPanel.Children.Add(radioRow);

                if (radioHint != null)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = radioHint,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(2, 0, 0, 4)
                    });
                    // 19.9.1 dedup: no "Open Windows Wi-Fi Settings"
                    // button here — the panel footer always shows
                    // "Wi-Fi Settings" (same ms-settings:network-wifi
                    // page). The hint text stays; one button path.
                }

                if (radioOn == false)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = "The Wi-Fi radio is off. Turn it on to see networks.",
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap
                    });
                    return;
                }

                var networks = WifiService.GetAvailableNetworks(wlan, iface);
                if (networks.Count == 0)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = "Scanning… no networks seen yet. This list refreshes in a few seconds.",
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap
                    });
                }

                foreach (var net in networks)
                {
                    var captured = net;
                    var rowBtn = new Button
                    {
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(10, 7, 10, 7),
                        Margin = new Thickness(2),
                        Background = captured.IsConnected ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush,
                        Foreground = captured.IsConnected ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
                        BorderBrush = captured.IsConnected ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    var rowGrid = new Grid();
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var nameStack = new StackPanel();
                    nameStack.Children.Add(new TextBlock
                    {
                        Text = captured.Ssid,
                        FontWeight = FontWeights.SemiBold,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    nameStack.Children.Add(new TextBlock
                    {
                        Text = captured.IsConnected ? "Connected" : (captured.HasProfile ? "Saved" : captured.AuthLabel),
                        FontSize = 10.5,
                        Opacity = 0.8
                    });
                    rowGrid.Children.Add(nameStack);
                    var sig = new TextBlock
                    {
                        Text = (captured.SecurityEnabled ? "\U0001F512 " : "") + captured.SignalQuality + "%",
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 11.5
                    };
                    Grid.SetColumn(sig, 1);
                    rowGrid.Children.Add(sig);
                    rowBtn.Content = rowGrid;
                    rowBtn.Click += (_, _) =>
                    {
                        if (captured.IsConnected || (captured.SecurityEnabled && !captured.HasProfile))
                        {
                            expandedSsid = expandedSsid == captured.Ssid ? null : captured.Ssid;
                            Render();
                        }
                        else
                        {
                            var (ok, err) = WifiService.Connect(wlan, iface, captured, null);
                            if (!ok) NotificationService.AddToast("Wi-Fi", "Connect failed", err);
                            else NotificationService.AddToast("Wi-Fi", "Connecting…", captured.Ssid);
                            RefreshWifiSoon();
                        }
                    };
                    listPanel.Children.Add(rowBtn);

                    if (expandedSsid == captured.Ssid)
                    {
                        if (captured.IsConnected)
                        {
                            var ops = new UniformGrid { Columns = 2, Margin = new Thickness(2, 2, 2, 4) };
                            ops.Children.Add(MakeActionButton("Disconnect", () =>
                            {
                                WifiService.Disconnect(wlan, iface);
                                expandedSsid = null;
                                RefreshWifiSoon();
                            }));
                            ops.Children.Add(MakeActionButton("Forget", () =>
                            {
                                WifiService.Forget(wlan, iface, captured);
                                expandedSsid = null;
                                RefreshWifiSoon();
                            }));
                            listPanel.Children.Add(ops);
                        }
                        else if (captured.SecurityEnabled && !captured.HasProfile)
                        {
                            var pwd = new PasswordBox
                            {
                                Margin = new Thickness(2, 4, 2, 4),
                                Padding = new Thickness(8, 5, 8, 5),
                                Background = ThemeEngine.SurfaceBrush,
                                Foreground = ThemeEngine.TextBrush,
                                BorderBrush = ThemeEngine.BorderBrush
                            };
                            listPanel.Children.Add(pwd);
                            var connectBtn = MakeActionButton($"Connect to {captured.Ssid}", () =>
                            {
                                var (ok, err) = WifiService.Connect(wlan, iface, captured, pwd.Password);
                                if (!ok) NotificationService.AddToast("Wi-Fi", "Connect failed", err);
                                else NotificationService.AddToast("Wi-Fi", "Connecting…", captured.Ssid);
                                expandedSsid = null;
                                RefreshWifiSoon();
                            });
                            listPanel.Children.Add(connectBtn);
                            pwd.Focus();
                        }
                    }
                }

                AddNicDetails();
            }

            void RefreshWifiSoon()
            {
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    await System.Threading.Tasks.Task.Delay(2200);
                    _ = Dispatcher.BeginInvoke(() => Render());
                });
            }

            void StartNativeEngine()
            {
                hasWlan = WifiService.TryOpenEx(out wlan, out iface, out wlanOpenError);
                if (hasWlan) WifiService.RegisterNotifications(wlan);
                WifiService.ConnectionCompleted += onConnectionResult;
                engineCleanup = () =>
                {
                    WifiService.ConnectionCompleted -= onConnectionResult;
                    WifiService.Close(wlan);
                };
                Render();
                if (hasWlan)
                {
                    WifiService.Scan(wlan, iface);
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        await System.Threading.Tasks.Task.Delay(3600);
                        _ = Dispatcher.BeginInvoke(() => Render());
                    });
                }
            }

            // -------------------------------------------------------
            // 19.8.6: WinRT Wi-Fi engine. The native wlanapi path kept
            // failing on Nia's machine (radio changes rejected, the
            // error-87 ladder exhausted) while the WinRT Radio path
            // demonstrably works there for Bluetooth — so Wi-Fi now
            // runs on Windows.Devices.WiFi, and the native engine
            // above stays only as the fallback when WinRT access is
            // refused at runtime. Same panel shape, same friendly
            // errors, no silent failures.
            // -------------------------------------------------------
            var winRtNetworks = new List<WifiNetInfo>();
            string? winRtRadioHint = null;
            var winRtNeedsPassword = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool winRtBusy = false;
            Windows.Devices.WiFi.WiFiAdapter? winRtAdapter = null;
            Windows.Devices.Radios.Radio? winRtRadio = null;
            Windows.Foundation.TypedEventHandler<Windows.Devices.WiFi.WiFiAdapter, object>? winRtNetworksHandler = null;

            void RenderWinRt()
            {
                if (!panelAlive || winRtAdapter == null) return;
                listPanel.Children.Clear();

                bool radioOn = winRtRadio == null || winRtRadio.State == Windows.Devices.Radios.RadioState.On;
                string connected = WifiWinRtService.ConnectedSsid(winRtAdapter);
                var connectedNet = connected.Length > 0 ? winRtNetworks.FirstOrDefault(n => n.IsConnected) : null;
                statusText.Text = connected.Length > 0 ? $"Connected to {connected}" : "Not connected";
                subText.Text = connectedNet != null
                    ? $"Signal {connectedNet.SignalQuality}%  •  {connectedNet.AuthLabel}"
                    : connected.Length > 0 ? "Connected." : "Pick a network below to connect.";

                // Radio on/off row — WinRT Radio.SetStateAsync, the
                // exact mechanism that works on her machine for
                // Bluetooth.
                var radioRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                radioRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                radioRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                radioRow.Children.Add(new TextBlock
                {
                    Text = "Wi-Fi radio",
                    Foreground = ThemeEngine.TextBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var radioBtn = MakeActionButton(radioOn ? "On — tap to turn off" : "Off — tap to turn on", async () =>
                {
                    if (winRtBusy) return;
                    winRtBusy = true;
                    string res = await WifiWinRtService.SetWifiRadioAsync(!radioOn);
                    winRtBusy = false;
                    if (res == "ok")
                    {
                        winRtRadioHint = null;
                        winRtRadio = await WifiWinRtService.GetWifiRadioAsync();
                    }
                    else winRtRadioHint = res;
                    RefreshWinRtSoon();
                });
                Grid.SetColumn(radioBtn, 1);
                radioRow.Children.Add(radioBtn);
                listPanel.Children.Add(radioRow);

                if (winRtRadioHint != null)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = winRtRadioHint,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(2, 0, 0, 4)
                    });
                    // 19.9.1 dedup: same as the native engine's hint —
                    // the footer's "Wi-Fi Settings" button is the one
                    // path to ms-settings:network-wifi in this panel.
                }

                if (!radioOn)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = "The Wi-Fi radio is off. Turn it on to see networks.",
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap
                    });
                    AddNicDetails();
                    return;
                }

                // Networks header + Rescan
                var rescanRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                rescanRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rescanRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rescanRow.Children.Add(new TextBlock
                {
                    Text = "Networks",
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var rescanBtn = MakeActionButton("Rescan", () => { _ = ScanAndRenderWinRtAsync(); });
                Grid.SetColumn(rescanBtn, 1);
                rescanRow.Children.Add(rescanBtn);
                listPanel.Children.Add(rescanRow);

                if (winRtNetworks.Count == 0)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = "Scanning… no networks seen yet. This list refreshes while the panel is open.",
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap
                    });
                }

                foreach (var net in winRtNetworks)
                {
                    var captured = net;
                    var rowBtn = new Button
                    {
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(10, 7, 10, 7),
                        Margin = new Thickness(2),
                        Background = captured.IsConnected ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush,
                        Foreground = captured.IsConnected ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
                        BorderBrush = captured.IsConnected ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    var rowGrid = new Grid();
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var nameStack = new StackPanel();
                    nameStack.Children.Add(new TextBlock
                    {
                        Text = captured.Ssid,
                        FontWeight = FontWeights.SemiBold,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    nameStack.Children.Add(new TextBlock
                    {
                        Text = captured.IsConnected ? "Connected" : captured.AuthLabel,
                        FontSize = 10.5,
                        Opacity = 0.8
                    });
                    rowGrid.Children.Add(nameStack);
                    var sig = new TextBlock
                    {
                        Text = (captured.SecurityEnabled ? "\U0001F512 " : "") + captured.SignalQuality + "%",
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 11.5
                    };
                    Grid.SetColumn(sig, 1);
                    rowGrid.Children.Add(sig);
                    rowBtn.Content = rowGrid;
                    rowBtn.Click += (_, _) =>
                    {
                        if (captured.IsConnected || (captured.SecurityEnabled && winRtNeedsPassword.Contains(captured.Ssid)))
                        {
                            expandedSsid = expandedSsid == captured.Ssid ? null : captured.Ssid;
                            RenderWinRt();
                        }
                        else if (captured.IsEnterprise)
                        {
                            NotificationService.AddToast("Wi-Fi", "Work or school network", $"{captured.Ssid} uses sign-in security (802.1X) that apps can't join directly — connect once in Windows Wi-Fi Settings.");
                        }
                        else
                        {
                            // Open network, or a secured one Windows
                            // may already have a saved profile for.
                            _ = TryConnectWinRtAsync(captured, null);
                        }
                    };
                    listPanel.Children.Add(rowBtn);

                    if (expandedSsid == captured.Ssid)
                    {
                        if (captured.IsConnected)
                        {
                            var ops = new UniformGrid { Columns = 2, Margin = new Thickness(2, 2, 2, 4) };
                            ops.Children.Add(MakeActionButton("Disconnect", () =>
                            {
                                WifiWinRtService.Disconnect(winRtAdapter!);
                                expandedSsid = null;
                                RefreshWinRtSoon();
                            }));
                            ops.Children.Add(MakeActionButton("Forget", () =>
                            {
                                // WinRT has no forget API for apps:
                                // this one operation still goes through
                                // the native service (profile delete by
                                // SSID name) — see WifiWinRtService.
                                bool forgot = WifiWinRtService.ForgetViaNativeApi(captured.Ssid);
                                NotificationService.AddToast("Wi-Fi", forgot ? "Network forgotten" : "Couldn't forget network",
                                    forgot ? $"{captured.Ssid} was removed from saved networks." : "Windows would not delete the saved profile — use Windows Wi-Fi Settings.");
                                expandedSsid = null;
                                RefreshWinRtSoon();
                            }));
                            listPanel.Children.Add(ops);
                        }
                        else if (captured.SecurityEnabled)
                        {
                            var pwd = new PasswordBox
                            {
                                Margin = new Thickness(2, 4, 2, 4),
                                Padding = new Thickness(8, 5, 8, 5),
                                Background = ThemeEngine.SurfaceBrush,
                                Foreground = ThemeEngine.TextBrush,
                                BorderBrush = ThemeEngine.BorderBrush
                            };
                            pwd.KeyDown += (_, ke) =>
                            {
                                if (ke.Key == System.Windows.Input.Key.Enter)
                                    _ = TryConnectWinRtAsync(captured, pwd.Password);
                            };
                            listPanel.Children.Add(pwd);
                            var connectBtn = MakeActionButton($"Connect to {captured.Ssid}", () =>
                            {
                                _ = TryConnectWinRtAsync(captured, pwd.Password);
                            });
                            listPanel.Children.Add(connectBtn);
                            pwd.Focus();
                        }
                    }
                }

                AddNicDetails();
            }

            async System.Threading.Tasks.Task TryConnectWinRtAsync(WifiNetInfo net, string? password)
            {
                if (winRtBusy || winRtAdapter == null) return;
                winRtBusy = true;
                statusText.Text = $"Connecting to {net.Ssid}…";
                subText.Text = "Waiting for Windows Wi-Fi…";
                NotificationService.AddToast("Wi-Fi", "Connecting…", net.Ssid);
                var (status, friendly) = await WifiWinRtService.ConnectAsync(net, password);
                winRtBusy = false;
                if (!panelAlive) return;
                if (status == Windows.Devices.WiFi.WiFiConnectionStatus.Success)
                {
                    NotificationService.AddToast("Wi-Fi", $"Connected to {net.Ssid}", "The connection is up.");
                    expandedSsid = null;
                    winRtNeedsPassword.Remove(net.Ssid);
                    winRtNetworks = WifiWinRtService.BuildNetworkList(winRtAdapter);
                    RenderWinRt();
                }
                else if (status == Windows.Devices.WiFi.WiFiConnectionStatus.InvalidCredential && password == null)
                {
                    // No saved profile (or it no longer matches):
                    // ask for the password inline instead of failing.
                    winRtNeedsPassword.Add(net.Ssid);
                    expandedSsid = net.Ssid;
                    winRtNetworks = WifiWinRtService.BuildNetworkList(winRtAdapter);
                    RenderWinRt();
                    statusText.Text = $"Password needed for {net.Ssid}";
                    subText.Text = "Enter the network security key below.";
                    NotificationService.AddToast("Wi-Fi", "Password needed", $"Enter the password for {net.Ssid}.");
                }
                else
                {
                    NotificationService.AddToast("Wi-Fi", $"Couldn't connect to {net.Ssid}", friendly);
                    if (password != null) expandedSsid = net.Ssid; // keep the box open to retry
                    winRtNetworks = WifiWinRtService.BuildNetworkList(winRtAdapter);
                    RenderWinRt();
                    statusText.Text = $"Couldn't connect to {net.Ssid}";
                    subText.Text = friendly;
                }
                RefreshWinRtSoon();
            }

            void RefreshWinRtSoon()
            {
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    await System.Threading.Tasks.Task.Delay(1800);
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive || winRtAdapter == null) return;
                        winRtNetworks = WifiWinRtService.BuildNetworkList(winRtAdapter);
                        RenderWinRt();
                    });
                });
            }

            async System.Threading.Tasks.Task ScanAndRenderWinRtAsync()
            {
                if (winRtAdapter == null) return;
                await WifiWinRtService.ScanAsync(winRtAdapter);
                if (!panelAlive) return;
                winRtNetworks = WifiWinRtService.BuildNetworkList(winRtAdapter);
                RenderWinRt();
            }

            void StartWinRtEngine(Windows.Devices.WiFi.WiFiAdapter adapter, Windows.Devices.Radios.Radio? radio)
            {
                winRtAdapter = adapter;
                winRtRadio = radio;
                winRtNetworksHandler = (sender, args) =>
                {
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive) return;
                        winRtNetworks = WifiWinRtService.BuildNetworkList(sender);
                        RenderWinRt();
                    });
                };
                adapter.AvailableNetworksChanged += winRtNetworksHandler;
                engineCleanup = () =>
                {
                    try { if (winRtNetworksHandler != null) adapter.AvailableNetworksChanged -= winRtNetworksHandler; }
                    catch { }
                };
                winRtNetworks = WifiWinRtService.BuildNetworkList(adapter);
                RenderWinRt();
                _ = ScanAndRenderWinRtAsync();
            }

            async System.Threading.Tasks.Task SelectEngineAsync()
            {
                // Engine choice is logged either way (app.log):
                // "WiFi engine: WinRT" / "WiFi engine: native
                // fallback (reason)".
                try
                {
                    var (accessStatus, accessNote) = await WifiWinRtService.RequestAccessAsync();
                    if (!panelAlive) return;
                    if (accessStatus == Windows.Devices.WiFi.WiFiAccessStatus.Allowed)
                    {
                        var adapters = await WifiWinRtService.GetAdaptersAsync();
                        if (!panelAlive) return;
                        if (adapters.Count > 0)
                        {
                            var radio = await WifiWinRtService.GetWifiRadioAsync();
                            if (!panelAlive) return;
                            WifiWinRtService.LogPanel("WiFi engine: WinRT");
                            StartWinRtEngine(adapters[0], radio);
                            return;
                        }
                        winRtAccessNote = "The Windows Wi-Fi engine reported no Wi-Fi adapter, so the classic engine below is in use.";
                    }
                    else
                    {
                        winRtAccessNote = accessNote;
                    }
                }
                catch (Exception ex)
                {
                    if (!panelAlive) return;
                    winRtAccessNote = $"The Windows Wi-Fi engine could not be used ({ex.Message}), so the classic engine below is in use.";
                }
                WifiWinRtService.LogPanel($"WiFi engine: native fallback ({winRtAccessNote})");
                StartNativeEngine();
            }

            var footer = new UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
            footer.Children.Add(MakeActionButton("Flush DNS", () =>
            {
                try
                {
                    using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ipconfig.exe", "/flushdns")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    NotificationService.AddToast("Network", "DNS Cache Flushed", "Resolver cache cleared.");
                }
                catch { }
            }));
            footer.Children.Add(MakeActionButton("Wi-Fi Settings", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:network-wifi");
                _activeFlyout?.CloseSafe();
            }));
            root.Children.Add(footer);
            root.Children.Add(MakeActionButton("Network & Internet Settings", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:network");
                _activeFlyout?.CloseSafe();
            }));

            statusText.Text = "Loading Wi-Fi…";
            subText.Text = "Asking Windows which Wi-Fi engine this PC allows…";
            ShowFlyout(root, 340, 60);
            if (_activeFlyout != null)
            {
                _activeFlyout.Closed += (_, _) =>
                {
                    panelAlive = false;
                    try { engineCleanup?.Invoke(); } catch { }
                };
            }
            _ = SelectEngineAsync();
        }

        private void BtnVolume_Click(object sender, RoutedEventArgs e)
        {
            var (vol, muted) = AudioService.GetMasterVolume();
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader("Master Volume"));

            var row = new Grid { Margin = new Thickness(0, 8, 0, 10) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lblPct = new TextBlock
            {
                Text = $"{vol}%",
                Width = 42,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeEngine.TextBrush,
                FontWeight = FontWeights.SemiBold
            };

            var muteBtn = MakeActionButton(muted ? "Unmute" : "Mute", () => { });
            muteBtn.Margin = new Thickness(0, 0, 8, 0);
            muteBtn.Click += (_, _) =>
            {
                muted = !muted;
                AudioService.SetMute(muted);
                muteBtn.Content = muted ? "Unmute" : "Mute";
                UpdateLiveStatus();
            };

            var slider = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = vol,
                VerticalAlignment = VerticalAlignment.Center
            };
            slider.ValueChanged += (_, args) =>
            {
                int v = (int)Math.Round(args.NewValue);
                AudioService.SetMasterVolume(v);
                lblPct.Text = $"{v}%";
                UpdateLiveStatus();
            };

            Grid.SetColumn(muteBtn, 0);
            Grid.SetColumn(slider, 1);
            Grid.SetColumn(lblPct, 2);
            row.Children.Add(muteBtn);
            row.Children.Add(slider);
            row.Children.Add(lblPct);
            stack.Children.Add(row);

            var outDevs = AudioService.GetOutputDevices();
            bool micMuted = AudioService.GetMicMute();
            var micBtn = MakeActionButton(micMuted ? "🎙 Mic: MUTED (Click to Unmute)" : "🎙 Mic: Active (Click to Mute)", () => { });
            micBtn.Click += (_, _) =>
            {
                micMuted = !micMuted;
                AudioService.SetMicMute(micMuted);
                micBtn.Content = micMuted ? "🎙 Mic: MUTED (Click to Unmute)" : "🎙 Mic: Active (Click to Mute)";
            };
            stack.Children.Add(micBtn);

            if (outDevs.Count > 0)
            {
                stack.Children.Add(new Separator { Margin = new Thickness(0, 4, 0, 6) });
                stack.Children.Add(MakeFlyoutHeader("Output Devices"));
                var currentDefId = outDevs.FirstOrDefault(d => d.IsDefault)?.Id;
                foreach (var dev in outDevs)
                {
                    string label = (dev.IsDefault ? "✓ " : "   ") + dev.Name;
                    var devId = dev.Id;
                    var dBtn = MakeActionButton(label, () =>
                    {
                        if (!string.IsNullOrEmpty(currentDefId))
                            ConfigService.Current.DeviceVolumes[currentDefId] = AudioService.GetMasterVolume().Percent;
                        AudioService.SetDefaultOutputDevice(devId);
                        if (ConfigService.Current.DeviceVolumes.TryGetValue(devId, out int savedVol))
                            AudioService.SetMasterVolume(savedVol);
                        ConfigService.Save();
                        _activeFlyout?.CloseSafe();
                        UpdateLiveStatus();
                    });
                    if (dev.IsDefault)
                    {
                        dBtn.BorderBrush = ThemeEngine.AccentBrush;
                        dBtn.BorderThickness = new Thickness(1.5);
                    }
                    stack.Children.Add(dBtn);
                }
            }

            stack.Children.Add(new Separator { Margin = new Thickness(0, 4, 0, 8) });
            stack.Children.Add(MakeFlyoutHeader("Windows Sound Mixer"));

            var sessions = AudioService.GetAudioSessions();
            var mixerScroll = new ScrollViewer { MaxHeight = 240, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var mixerList = new StackPanel();

            foreach (var sess in sessions)
            {
                var card = new Border
                {
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 2, 0, 4)
                };
                var sp = new StackPanel();

                var topRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
                if (sess.Icon != null)
                {
                    var img = new Image { Source = sess.Icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    topRow.Children.Add(img);
                }
                topRow.Children.Add(new TextBlock
                {
                    Text = sess.DisplayName,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeEngine.TextBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                sp.Children.Add(topRow);

                var ctrlRow = new Grid();
                ctrlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                ctrlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                ctrlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                uint pid = sess.ProcessId;
                bool sMuted = sess.IsMuted;
                var sMuteBtn = MakeActionButton(sMuted ? "Unmute" : "Mute", () => { });
                sMuteBtn.Padding = new Thickness(6, 3, 6, 3);
                sMuteBtn.Margin = new Thickness(0, 0, 6, 0);
                sMuteBtn.Click += (_, _) =>
                {
                    sMuted = !sMuted;
                    AudioService.SetSessionMute(pid, sMuted);
                    sMuteBtn.Content = sMuted ? "Unmute" : "Mute";
                };
                Grid.SetColumn(sMuteBtn, 0);

                var sPctLbl = new TextBlock
                {
                    Text = $"{sess.VolumePercent}%",
                    Width = 36,
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    FontSize = 11.5
                };
                Grid.SetColumn(sPctLbl, 2);

                var sSlider = new Slider
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = sess.VolumePercent,
                    VerticalAlignment = VerticalAlignment.Center
                };
                sSlider.ValueChanged += (_, args) =>
                {
                    int v = (int)Math.Round(args.NewValue);
                    AudioService.SetSessionVolume(pid, v);
                    sPctLbl.Text = $"{v}%";
                };
                Grid.SetColumn(sSlider, 1);

                ctrlRow.Children.Add(sMuteBtn);
                ctrlRow.Children.Add(sSlider);
                ctrlRow.Children.Add(sPctLbl);
                sp.Children.Add(ctrlRow);

                card.Child = sp;
                mixerList.Children.Add(card);
            }

            if (sessions.Count == 0)
            {
                mixerList.Children.Add(new TextBlock
                {
                    Text = "No active audio sessions.",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    FontSize = 11.5
                });
            }
            mixerScroll.Content = mixerList;
            stack.Children.Add(mixerScroll);

            var footer = new UniformGrid { Columns = 3, Margin = new Thickness(0, 8, 0, 0) };
            footer.Children.Add(MakeActionButton("🔔 Test Sound", () => System.Media.SystemSounds.Asterisk.Play()));
            footer.Children.Add(MakeActionButton("Sound Settings", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:sound");
                _activeFlyout?.CloseSafe();
            }));
            footer.Children.Add(MakeActionButton("Classic Mixer", () =>
            {
                Win32ShellService.Launch("sndvol.exe");
                _activeFlyout?.CloseSafe();
            }));
            stack.Children.Add(footer);

            ShowFlyout(stack, 350, 30);
        }

        private int _quickSettingsPage = 0;

        private void BtnQuickSettings_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            headerGrid.Children.Add(new TextBlock
            {
                Text = "Windows Quick Settings",
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });

            var pageBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnP1 = MakeMiniIconButton("\uE70E", "Page 1 (Connectivity & Accessibility)", () => { });
            var btnP2 = MakeMiniIconButton("\uE70D", "Page 2 (Display, Sharing & Hotspot)", () => { });
            pageBtns.Children.Add(btnP1);
            pageBtns.Children.Add(btnP2);
            headerGrid.Children.Add(pageBtns);
            stack.Children.Add(headerGrid);

            var grid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 2, 0, 10) };

            void RenderPage()
            {
                grid.Children.Clear();
                if (_quickSettingsPage == 0)
                {
                    var net = SystemMonitorService.GetNetworkSummary();
                    string wifiLabel = "Wi-Fi";
                    if (net.IsWifiConnected)
                    {
                        try
                        {
                            var prof = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile();
                            string? ssid = prof?.WlanConnectionProfileDetails?.GetConnectedSsid();
                            if (!string.IsNullOrWhiteSpace(ssid)) wifiLabel = ssid;
                        }
                        catch { }
                    }
                    var wifiTile = MakeQuickTile("\uE701", net.IsWifiConnected ? wifiLabel : "Available", net.IsWifiConnected, () =>
                    {
                        BtnNetwork_Click(this, new RoutedEventArgs());
                    });

                    bool btPresent = SystemMonitorService.IsBluetoothPresent();
                    string? connectedBt = null;
                    try { connectedBt = BluetoothService.GetKnownDevices().FirstOrDefault(d => d.Connected)?.Name; } catch { }
                    string btLabel = !string.IsNullOrWhiteSpace(connectedBt) ? connectedBt : QuickSettingsService.GetBluetoothLabel();
                    var btTile = MakeQuickTile("\uE702", btLabel, btPresent || btLabel != "Bluetooth", () =>
                    {
                        BtnBluetooth_Click(this, new RoutedEventArgs());
                    });

                    bool flightOn = QuickSettingsService.IsFlightModeEnabled();
                    var flightTile = MakeQuickTile("\uE709", "Flight mode", flightOn, () =>
                    {
                        QuickSettingsService.OpenFlightModeSettings();
                        _activeFlyout?.CloseSafe();
                    });

                    var accessTile = MakeQuickTile("\uE776", "Accessibility", false, () =>
                    {
                        QuickSettingsService.OpenAccessibilitySettings();
                        _activeFlyout?.CloseSafe();
                    });

                    var powerTile = MakeQuickTile("\uE83F", "Power", false, () =>
                    {
                        QuickSettingsService.OpenPowerSettings();
                        _activeFlyout?.CloseSafe();
                    });

                    var captionsTile = MakeQuickTile("\uED1E", "Live captions", false, () =>
                    {
                        _activeFlyout?.CloseSafe();
                        QuickSettingsService.ToggleLiveCaptions();
                    });

                    grid.Children.Add(wifiTile);
                    grid.Children.Add(btTile);
                    grid.Children.Add(flightTile);
                    grid.Children.Add(accessTile);
                    grid.Children.Add(powerTile);
                    grid.Children.Add(captionsTile);
                }
                else
                {
                    bool nightOn = QuickSettingsService.IsNightLightEnabled();
                    var nightTile = MakeQuickTile("\uE708", "Night light", nightOn, () => { });
                    nightTile.Click += (_, _) =>
                    {
                        nightOn = QuickSettingsService.ToggleNightLight();
                        StyleQuickTile(nightTile, nightOn);
                    };
                    nightTile.MouseRightButtonUp += (_, _) =>
                    {
                        var nm = new ContextMenu();
                        foreach (var (lbl, lvl) in new[] { ("Overlay: Off", 0), ("Warmth: 30%", 30), ("Warmth: 50%", 50), ("Warmth: 65%", 65) })
                        {
                            int capL = lvl;
                            var mi = new MenuItem { Header = lbl };
                            mi.Click += (_, _) =>
                            {
                                _nightLight ??= new NightLightOverlayWindow();
                                _nightLight.SetLevel(capL);
                            };
                            nm.Items.Add(mi);
                        }
                        var miSys = new MenuItem { Header = "Windows Night Light Settings..." };
                        miSys.Click += (_, _) => { Win32ShellService.OpenWindowsSettings("ms-settings:nightlight"); _activeFlyout?.CloseSafe(); };
                        nm.Items.Add(miSys);
                        nightTile.ContextMenu = nm;
                        nm.IsOpen = true;
                    };

                    var hotspotTile = MakeQuickTile("\uE704", "Mobile hotspot", false, () =>
                    {
                        QuickSettingsService.OpenMobileHotspot();
                        _activeFlyout?.CloseSafe();
                    });

                    bool nearOn = QuickSettingsService.IsNearbySharingEnabled();
                    var nearTile = MakeQuickTile("\uE72D", "Nearby sharing", nearOn, () => { });
                    nearTile.Click += (_, _) =>
                    {
                        nearOn = QuickSettingsService.ToggleNearbySharing();
                        StyleQuickTile(nearTile, nearOn);
                    };
                    nearTile.MouseRightButtonUp += (_, _) => { Win32ShellService.OpenWindowsSettings("ms-settings:crossdevice"); _activeFlyout?.CloseSafe(); };

                    var wiredTile = MakeQuickTile("\uEC15", "Wired display", false, () =>
                    {
                        _activeFlyout?.CloseSafe();
                        QuickSettingsService.OpenWiredDisplayCast();
                    });

                    var projectTile = MakeQuickTile("\uE7F4", "Project", false, () =>
                    {
                        _activeFlyout?.CloseSafe();
                        QuickSettingsService.OpenProjectPanel();
                    });

                    var sharedAudioTile = MakeQuickTile("\uE90B", "Shared audio", false, () =>
                    {
                        QuickSettingsService.OpenSharedAudio();
                        _activeFlyout?.CloseSafe();
                    });

                    grid.Children.Add(nightTile);
                    grid.Children.Add(hotspotTile);
                    grid.Children.Add(nearTile);
                    grid.Children.Add(wiredTile);
                    grid.Children.Add(projectTile);
                    grid.Children.Add(sharedAudioTile);
                }

                btnP1.Background = _quickSettingsPage == 0 ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
                btnP1.Foreground = _quickSettingsPage == 0 ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
                btnP2.Background = _quickSettingsPage == 1 ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
                btnP2.Foreground = _quickSettingsPage == 1 ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            }

            btnP1.Click += (_, _) => { _quickSettingsPage = 0; RenderPage(); };
            btnP2.Click += (_, _) => { _quickSettingsPage = 1; RenderPage(); };
            RenderPage();
            stack.Children.Add(grid);

            // Volume slider row matching Windows 11 Quick Settings
            var (vol, muted) = AudioService.GetMasterVolume();
            var volRow = new Grid { Margin = new Thickness(0, 4, 0, 10) };
            volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var volIconBtn = MakeMiniIconButton(muted ? "\uE74F" : "\uE767", "Mute / Unmute", () => { });
            volIconBtn.Click += (_, _) =>
            {
                muted = !muted;
                AudioService.SetMute(muted);
                volIconBtn.Content = muted ? "\uE74F" : "\uE767";
                UpdateLiveStatus();
            };
            Grid.SetColumn(volIconBtn, 0);

            var volSlider = new Slider { Minimum = 0, Maximum = 100, Value = vol, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            volSlider.ValueChanged += (_, args) =>
            {
                AudioService.SetMasterVolume((int)Math.Round(args.NewValue));
                UpdateLiveStatus();
            };
            Grid.SetColumn(volSlider, 1);

            var mixerBtn = MakeMiniIconButton("\uE9E9", "Open Sound Mixer", () =>
            {
                _activeFlyout?.CloseSafe();
                BtnVolume_Click(sender, e);
            });
            Grid.SetColumn(mixerBtn, 2);

            volRow.Children.Add(volIconBtn);
            volRow.Children.Add(volSlider);
            volRow.Children.Add(mixerBtn);
            stack.Children.Add(volRow);

            // Night Light Warmth / Screen Dimmer slider
            var nlRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            nlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            nlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            nlRow.Children.Add(new TextBlock
            {
                Text = "🌙",
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 8, 0),
                ToolTip = "Night Light Warmth"
            });
            var nlPct = new TextBlock
            {
                Text = $"{ConfigService.Current.NightLightPercent}%",
                FontSize = 11,
                Width = 34,
                TextAlignment = TextAlignment.Right,
                Foreground = ThemeEngine.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            var nlSlider = new Slider { Minimum = 0, Maximum = 70, Value = ConfigService.Current.NightLightPercent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            nlSlider.ValueChanged += (_, args) =>
            {
                int lv = (int)Math.Round(args.NewValue);
                ConfigService.Current.NightLightPercent = lv;
                ConfigService.Save();
                nlPct.Text = $"{lv}%";
                _nightLight ??= new NightLightOverlayWindow();
                _nightLight.SetLevel(lv);
            };
            Grid.SetColumn(nlSlider, 1);
            Grid.SetColumn(nlPct, 2);
            nlRow.Children.Add(nlSlider);
            nlRow.Children.Add(nlPct);
            stack.Children.Add(nlRow);

            // Quick Theme & Accent Switcher row
            var themeCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var themeRow = new Grid();
            themeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            themeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var themePills = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            string currentTheme = ConfigService.Current.ThemeName;
            foreach (var (tName, tLabel) in new[] { ("Dark", "Dark"), ("Light", "Light"), ("Shattered Glass", "Glass"), ("Pastel Dream", "Pastel") })
            {
                bool activeTheme = currentTheme.Equals(tName, StringComparison.OrdinalIgnoreCase);
                var pill = new Button
                {
                    Content = tLabel,
                    FontSize = 10.5,
                    FontWeight = activeTheme ? FontWeights.Bold : FontWeights.SemiBold,
                    Padding = new Thickness(7, 3, 7, 3),
                    Margin = new Thickness(0, 0, 4, 0),
                    BorderThickness = new Thickness(1),
                    Background = activeTheme ? ThemeEngine.AccentBrush : ThemeEngine.BgBrush,
                    Foreground = activeTheme ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
                    BorderBrush = activeTheme ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = $"Switch to {tName} theme"
                };
                pill.Click += (_, _) =>
                {
                    ThemeEngine.SetTheme(tName);
                    _activeFlyout?.CloseSafe();
                };
                themePills.Children.Add(pill);
            }
            Grid.SetColumn(themePills, 0);

            var accentDots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var hex in new[] { "#38BDF8", "#8B5CF6", "#10B981", "#F43F5E", "#F59E0B" })
            {
                bool activeAccent = ConfigService.Current.AccentColor.Equals(hex, StringComparison.OrdinalIgnoreCase);
                var dotBtn = new Button
                {
                    Width = 16,
                    Height = 16,
                    Margin = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(0),
                    Background = ThemeEngine.BrushFromHex(hex),
                    BorderBrush = activeAccent ? ThemeEngine.TextBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(activeAccent ? 2 : 1),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = $"Accent {hex}"
                };
                dotBtn.Resources.Add(typeof(Border), new Style(typeof(Border))
                {
                    Setters = { new Setter(Border.CornerRadiusProperty, new CornerRadius(8)) }
                });
                dotBtn.Click += (_, _) =>
                {
                    ThemeEngine.SetTheme(ConfigService.Current.ThemeName, hex);
                    _activeFlyout?.CloseSafe();
                };
                accentDots.Children.Add(dotBtn);
            }
            Grid.SetColumn(accentDots, 1);

            themeRow.Children.Add(themePills);
            themeRow.Children.Add(accentDots);
            themeCard.Child = themeRow;
            stack.Children.Add(themeCard);

            // Power Plan, Game Mode & Display Switcher
            var powerCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var powerStack = new StackPanel();

            var powerTop = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            bool gameOn = PowerPlanService.IsGameModeActive;
            var gameBtn = new Button
            {
                Content = gameOn ? "🎮 Game Mode: ON" : "🎮 Game Mode",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 4, 2),
                BorderThickness = new Thickness(1),
                Background = gameOn ? ThemeEngine.AccentBrush : ThemeEngine.BgBrush,
                Foreground = gameOn ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
                BorderBrush = gameOn ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Boost power plan & enable Focus/DND"
            };
            gameBtn.Click += (_, _) =>
            {
                bool nowOn = PowerPlanService.ToggleGameMode();
                NotificationService.IsFocusMode = nowOn;
                BtnFocusMode.Background = nowOn ? ThemeEngine.AccentBrush : Brushes.Transparent;
                BtnFocusMode.Foreground = nowOn ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
                _activeFlyout?.CloseSafe();
            };
            powerTop.Children.Add(gameBtn);

            bool dimOn = _focusDimmer != null && _focusDimmer.IsVisible;
            var dimBtn = new Button
            {
                Content = dimOn ? "💡 Dimmer: ON" : "💡 Dimmer",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 4, 2),
                BorderThickness = new Thickness(1),
                Background = dimOn ? ThemeEngine.AccentBrush : ThemeEngine.BgBrush,
                Foreground = dimOn ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
                BorderBrush = dimOn ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Dim desktop background behind active window"
            };
            dimBtn.Click += (_, _) =>
            {
                if (_focusDimmer != null && _focusDimmer.IsVisible)
                    _focusDimmer.Hide();
                else
                {
                    _focusDimmer ??= new FocusDimmerOverlayWindow();
                    _focusDimmer.Show();
                }
                _activeFlyout?.CloseSafe();
            };
            powerTop.Children.Add(dimBtn);

            bool awakeOn = PowerPlanService.IsKeepAwakeActive;
            var awakeBtn = new Button
            {
                Content = awakeOn ? "☕ Awake: ON" : "☕ Keep Awake",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 4, 2),
                BorderThickness = new Thickness(1),
                Background = awakeOn ? ThemeEngine.AccentBrush : ThemeEngine.BgBrush,
                Foreground = awakeOn ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
                BorderBrush = awakeOn ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Prevent Windows sleep & screen turn-off (Caffeine Mode)"
            };
            awakeBtn.Click += (_, _) =>
            {
                bool nowOn = PowerPlanService.ToggleKeepAwake();
                NotificationService.AddToast("Keep Awake", nowOn ? "Caffeine Enabled" : "Caffeine Disabled",
                    nowOn ? "Display & system sleep prevented." : "Normal power sleep restored.");
                _activeFlyout?.CloseSafe();
            };
            powerTop.Children.Add(awakeBtn);

            foreach (var plan in PowerPlanService.GetPowerPlans().Take(3))
            {
                string shortName = plan.Name.Contains("High", StringComparison.OrdinalIgnoreCase) ? "Perf"
                    : plan.Name.Contains("Saver", StringComparison.OrdinalIgnoreCase) ? "Saver"
                    : "Balanced";
                var pBtn = new Button
                {
                    Content = shortName,
                    FontSize = 10.5,
                    FontWeight = plan.IsActive ? FontWeights.Bold : FontWeights.Normal,
                    Padding = new Thickness(7, 3, 7, 3),
                    Margin = new Thickness(0, 0, 4, 2),
                    BorderThickness = new Thickness(1),
                    Background = plan.IsActive ? ThemeEngine.AccentBrush : ThemeEngine.BgBrush,
                    Foreground = plan.IsActive ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
                    BorderBrush = plan.IsActive ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = $"Activate {plan.Name}"
                };
                string guidCopy = plan.Guid;
                pBtn.Click += (_, _) =>
                {
                    PowerPlanService.SetActivePlan(guidCopy);
                    _activeFlyout?.CloseSafe();
                };
                powerTop.Children.Add(pBtn);
            }
            powerStack.Children.Add(powerTop);

            var dispRow = new WrapPanel { Orientation = Orientation.Horizontal };
            dispRow.Children.Add(new TextBlock
            {
                Text = "Display:",
                FontSize = 10.5,
                Foreground = ThemeEngine.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });
            foreach (var (lbl, arg) in new[] { ("PC", "/internal"), ("Dup", "/clone"), ("Extend", "/extend"), ("2nd", "/external") })
            {
                var dBtn = new Button
                {
                    Content = lbl,
                    FontSize = 10.5,
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(0, 0, 4, 0),
                    BorderThickness = new Thickness(1),
                    Background = ThemeEngine.BgBrush,
                    Foreground = ThemeEngine.TextBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                string argCopy = arg;
                dBtn.Click += (_, _) =>
                {
                    PowerPlanService.SwitchDisplayMode(argCopy);
                    _activeFlyout?.CloseSafe();
                };
                dispRow.Children.Add(dBtn);
            }
            powerStack.Children.Add(dispRow);
            powerCard.Child = powerStack;
            stack.Children.Add(powerCard);

            var footer = new Grid();
            var winSettingsBtn = MakeMiniIconButton("\uE713", "Windows Settings", () =>
            {
                Win32ShellService.OpenWindowsSettings();
                _activeFlyout?.CloseSafe();
            });
            winSettingsBtn.HorizontalAlignment = HorizontalAlignment.Right;
            footer.Children.Add(winSettingsBtn);
            stack.Children.Add(footer);

            ShowFlyout(stack, 360, 40);
        }

        private Button MakeQuickTile(string glyph, string label, bool isActive, Action onClick)
        {
            var btn = new Button
            {
                Margin = new Thickness(4),
                Padding = new Thickness(6, 10, 6, 10),
                BorderThickness = new Thickness(isActive ? 1.5 : 1),
                BorderBrush = isActive ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            if (isActive)
            {
                sp.Children.Add(new Border
                {
                    Width = 14,
                    Height = 3,
                    CornerRadius = new CornerRadius(1.5),
                    Background = ThemeEngine.ContrastOnAccentBrush,
                    Opacity = 0.85,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 4)
                });
            }
            sp.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
                FontSize = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            });
            sp.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            btn.Content = sp;
            StyleQuickTile(btn, isActive);
            btn.Click += (_, _) => onClick();
            return btn;
        }

        private static void StyleQuickTile(Button btn, bool active)
        {
            btn.Background = active ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
            btn.Foreground = active ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            btn.BorderBrush = active ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
        }

        private readonly List<string> _dropShelfFiles = new();

        private void UpdateDropShelfBadge()
        {
            TxtDropCount.Text = _dropShelfFiles.Count > 0 ? _dropShelfFiles.Count.ToString() : "";
            TxtDropCount.Visibility = _dropShelfFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnDropShelf_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private void BtnDropShelf_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                foreach (var f in files)
                {
                    if (!_dropShelfFiles.Contains(f, StringComparer.OrdinalIgnoreCase))
                        _dropShelfFiles.Add(f);
                }
                UpdateDropShelfBadge();
                e.Handled = true;
            }
        }

        private void BtnDropShelf_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader($"File Drop Shelf ({_dropShelfFiles.Count})"));

            var dropZone = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.AccentBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 8),
                AllowDrop = true,
                Child = new TextBlock
                {
                    Text = "Drop files here to hold across workspaces.\nDrag items below out into any app.",
                    FontSize = 11,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    TextAlignment = TextAlignment.Center
                }
            };
            dropZone.DragOver += (_, ev) =>
            {
                if (ev.Data.GetDataPresent(DataFormats.FileDrop)) { ev.Effects = DragDropEffects.Copy; ev.Handled = true; }
            };
            dropZone.Drop += (_, ev) =>
            {
                BtnDropShelf_Drop(sender, ev);
                _activeFlyout?.CloseSafe();
                BtnDropShelf_Click(sender, e);
            };
            stack.Children.Add(dropZone);

            var scroll = new ScrollViewer { MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var list = new StackPanel();
            foreach (var f in _dropShelfFiles.ToList())
            {
                string fileCopy = f;
                var row = new Border
                {
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 2, 0, 2),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = $"{fileCopy}\nDrag to another app"
                };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var fIcon = IconHelper.GetIconForPath(fileCopy, Directory.Exists(fileCopy));
                if (fIcon != null)
                {
                    var img = new Image { Source = fIcon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    Grid.SetColumn(img, 0);
                    g.Children.Add(img);
                }
                string szLabel = "";
                try { if (File.Exists(fileCopy)) szLabel = $" ({StorageCleanupService.FormatBytes(new FileInfo(fileCopy).Length)})"; } catch { }
                var nameTb = new TextBlock
                {
                    Text = Path.GetFileName(fileCopy) + szLabel,
                    FontSize = 11.5,
                    Foreground = ThemeEngine.TextBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(nameTb, 1);
                g.Children.Add(nameTb);
                Point rowStart = default;
                row.PreviewMouseLeftButtonDown += (_, ev) => rowStart = ev.GetPosition(row);
                row.MouseMove += (_, ev) =>
                {
                    if (ev.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
                    {
                        var cur = ev.GetPosition(row);
                        if (Math.Abs(cur.X - rowStart.X) > 6 || Math.Abs(cur.Y - rowStart.Y) > 6)
                            DragDrop.DoDragDrop(row, new DataObject(DataFormats.FileDrop, new[] { fileCopy }), DragDropEffects.Copy);
                    }
                };
                var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
                var shaBtn = new Button
                {
                    Content = "#",
                    FontSize = 10.5,
                    FontWeight = FontWeights.Bold,
                    Background = Brushes.Transparent,
                    Foreground = ThemeEngine.AccentBrush,
                    BorderThickness = new Thickness(0),
                    Margin = new Thickness(0, 0, 6, 0),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Compute & Copy SHA-256"
                };
                shaBtn.Click += async (_, ev) =>
                {
                    ev.Handled = true;
                    if (!File.Exists(fileCopy)) return;
                    string hex = await System.Threading.Tasks.Task.Run(() =>
                    {
                        using var fs = File.OpenRead(fileCopy);
                        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs)).ToLowerInvariant();
                    });
                    ClipboardService.CopyToClipboard(hex);
                    NotificationService.AddToast("SHA-256 Copied", Path.GetFileName(fileCopy), hex[..16] + "…");
                };
                rightBtns.Children.Add(shaBtn);

                var rmBtn = new Button
                {
                    Content = "✕",
                    FontSize = 10,
                    Background = Brushes.Transparent,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    BorderThickness = new Thickness(0),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                rmBtn.Click += (_, ev) =>
                {
                    ev.Handled = true;
                    _dropShelfFiles.Remove(fileCopy);
                    UpdateDropShelfBadge();
                    _activeFlyout?.CloseSafe();
                    BtnDropShelf_Click(sender, e);
                };
                rightBtns.Children.Add(rmBtn);
                Grid.SetColumn(rightBtns, 2);
                g.Children.Add(rightBtns);
                row.Child = g;

                Point dragStart = default;
                row.MouseLeftButtonDown += (_, ev) => dragStart = ev.GetPosition(row);
                row.MouseMove += (_, ev) =>
                {
                    if (ev.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
                    {
                        var pos = ev.GetPosition(row);
                        if (Math.Abs(pos.X - dragStart.X) > 6 || Math.Abs(pos.Y - dragStart.Y) > 6)
                        {
                            var data = new DataObject(DataFormats.FileDrop, new[] { fileCopy });
                            DragDrop.DoDragDrop(row, data, DragDropEffects.Copy | DragDropEffects.Move);
                        }
                    }
                };
                list.Children.Add(row);
            }
            if (_dropShelfFiles.Count == 0)
            {
                list.Children.Add(new TextBlock { Text = "Shelf is empty.", FontSize = 11.5, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(4) });
            }
            scroll.Content = list;
            stack.Children.Add(scroll);

            if (_dropShelfFiles.Count > 0)
            {
                var actions = new UniformGrid { Columns = 3, Margin = new Thickness(0, 8, 0, 0) };
                actions.Children.Add(MakeActionButton("Drag All", () =>
                {
                    var data = new DataObject(DataFormats.FileDrop, _dropShelfFiles.ToArray());
                    DragDrop.DoDragDrop(BtnMoreTools, data, DragDropEffects.Copy);
                }));
                actions.Children.Add(MakeActionButton("Zip to Desktop", () =>
                {
                    try
                    {
                        string dest = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                            $"DropShelf-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
                        using var archive = System.IO.Compression.ZipFile.Open(dest, System.IO.Compression.ZipArchiveMode.Create);
                        foreach (var file in _dropShelfFiles.Where(File.Exists))
                        {
                            var entry = archive.CreateEntry(Path.GetFileName(file));
                            using var es = entry.Open();
                            using var fs = File.OpenRead(file);
                            fs.CopyTo(es);
                        }
                        NotificationService.AddToast("Drop Shelf", "Archive Created", Path.GetFileName(dest));
                    }
                    catch { }
                    _activeFlyout?.CloseSafe();
                }));
                actions.Children.Add(MakeActionButton("Clear", () =>
                {
                    _dropShelfFiles.Clear();
                    UpdateDropShelfBadge();
                    _activeFlyout?.CloseSafe();
                }));
                stack.Children.Add(actions);
            }

            ShowFlyout(stack, 330, 75);
        }

        private void BtnScratchpad_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader("Quick Scratchpad & Checklist"));

            var notesBox = new TextBox
            {
                Text = ConfigService.Current.ScratchpadNotes,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 110,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 8)
            };
            notesBox.TextChanged += (_, _) =>
            {
                ConfigService.Current.ScratchpadNotes = notesBox.Text;
                ConfigService.Save();
            };
            stack.Children.Add(notesBox);

            var todoList = new StackPanel();
            void RenderTodos()
            {
                todoList.Children.Clear();
                foreach (var todo in ConfigService.Current.ScratchpadTodos.ToList())
                {
                    var itemCopy = todo;
                    var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var cb = new CheckBox
                    {
                        Content = itemCopy.Text,
                        IsChecked = itemCopy.Done,
                        Foreground = itemCopy.Done ? ThemeEngine.TextSecondaryBrush : ThemeEngine.TextBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    cb.Checked += (_, _) => { itemCopy.Done = true; ConfigService.Save(); RenderTodos(); };
                    cb.Unchecked += (_, _) => { itemCopy.Done = false; ConfigService.Save(); RenderTodos(); };

                    var del = new Button
                    {
                        Content = "✕",
                        FontSize = 10,
                        Background = Brushes.Transparent,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        BorderThickness = new Thickness(0),
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    del.Click += (_, _) =>
                    {
                        ConfigService.Current.ScratchpadTodos.Remove(itemCopy);
                        ConfigService.Save();
                        RenderTodos();
                    };
                    Grid.SetColumn(del, 1);

                    row.Children.Add(cb);
                    row.Children.Add(del);
                    todoList.Children.Add(row);
                }
            }
            RenderTodos();

            var todoScroll = new ScrollViewer { MaxHeight = 140, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = todoList };
            stack.Children.Add(todoScroll);

            var addRow = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            addRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var addTb = new TextBox
            {
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 4, 0)
            };
            void AddTodo()
            {
                string txt = addTb.Text.Trim();
                if (string.IsNullOrEmpty(txt)) return;
                ConfigService.Current.ScratchpadTodos.Add(new ScratchpadTodoItem { Text = txt, Done = false });
                ConfigService.Save();
                addTb.Text = "";
                RenderTodos();
            }
            addTb.KeyDown += (_, ev) => { if (ev.Key == System.Windows.Input.Key.Enter) AddTodo(); };
            var addBtn = MakeActionButton("+ Task", AddTodo);
            addBtn.Padding = new Thickness(10, 4, 10, 4);
            Grid.SetColumn(addBtn, 1);
            addRow.Children.Add(addTb);
            addRow.Children.Add(addBtn);
            stack.Children.Add(addRow);

            stack.Children.Add(MakeActionButton("💾 Save to Desktop (.md)", () =>
            {
                try
                {
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine("# Smart DE Scratchpad");
                    sb.AppendLine();
                    if (!string.IsNullOrWhiteSpace(ConfigService.Current.ScratchpadNotes))
                    {
                        sb.AppendLine(ConfigService.Current.ScratchpadNotes);
                        sb.AppendLine();
                    }
                    if (ConfigService.Current.ScratchpadTodos.Count > 0)
                    {
                        sb.AppendLine("## Checklist");
                        foreach (var t in ConfigService.Current.ScratchpadTodos)
                            sb.AppendLine($"- [{(t.Done ? "x" : " ")}] {t.Text}");
                    }
                    string dest = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                        $"Scratchpad-{DateTime.Now:yyyyMMdd-HHmm}.md");
                    File.WriteAllText(dest, sb.ToString());
                    NotificationService.AddToast("Scratchpad", "Saved to Desktop", Path.GetFileName(dest));
                }
                catch { }
                _activeFlyout?.CloseSafe();
            }));

            ShowFlyout(stack, 330, 55);
        }

        private bool _privacyModeActive = false;
        private bool _privacyPrevMuted = false;

        private void TogglePrivacyMode()
        {
            _privacyModeActive = !_privacyModeActive;
            if (_privacyModeActive)
            {
                _privacyPrevMuted = AudioService.GetMasterVolume().IsMuted;
                AudioService.SetMute(true);
                foreach (var w in Win32ShellService.GetOpenWindows())
                {
                    if (!w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase))
                        Win32ShellService.MinimizeWindow(w.Hwnd);
                }
                NotificationService.AddToast("Privacy Mode", "Privacy Mode Enabled", "Audio muted and windows minimized.");
            }
            else
            {
                AudioService.SetMute(_privacyPrevMuted);
                NotificationService.AddToast("Privacy Mode", "Privacy Mode Disabled", "Audio mute state restored.");
            }
            UpdateLiveStatus();
        }

        private void BtnMoreTools_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader("More Tools"));
            string dropLabel = _dropShelfFiles.Count > 0 ? $"File Drop Shelf ({_dropShelfFiles.Count})" : "File Drop Shelf";
            stack.Children.Add(MakeActionButton(dropLabel, () => BtnDropShelf_Click(sender, e)));
            stack.Children.Add(MakeActionButton("Quick Scratchpad & Checklist", () => BtnScratchpad_Click(sender, e)));
            stack.Children.Add(MakeActionButton("Flipper Login", () => { _activeFlyout?.CloseSafe(); FlipperLoginRequested?.Invoke(); }));
            stack.Children.Add(MakeActionButton("Quick Emoji Picker", () => BtnEmojiPicker_Click(sender, e)));
            ShowFlyout(stack, 260, 80);
        }

        private void BtnFlipperLogin_Click(object sender, RoutedEventArgs e) => FlipperLoginRequested?.Invoke();

        private void BtnEmojiPicker_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader("Quick Emoji Picker"));
            var search = new TextBox
            {
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 8),
                ToolTip = "Search emojis (e.g. star, music, heart, work)"
            };
            stack.Children.Add(search);

            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            void Populate(string q)
            {
                wrap.Children.Clear();
                foreach (var em in EmojiFolderIconService.Search(q).Take(72))
                {
                    string captured = em;
                    var b = new Button
                    {
                        Content = captured,
                        FontFamily = new FontFamily("Segoe UI Emoji"),
                        FontSize = 19,
                        Width = 36,
                        Height = 36,
                        Margin = new Thickness(2),
                        Background = ThemeEngine.SurfaceBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    b.Click += (_, _) =>
                    {
                        ClipboardService.CopyToClipboard(captured);
                        NotificationService.AddToast("Emoji Copied", captured, "Ready to paste (Ctrl+V).");
                        _activeFlyout?.CloseSafe();
                    };
                    wrap.Children.Add(b);
                }
            }
            search.TextChanged += (_, _) => Populate(search.Text);
            Populate("");
            stack.Children.Add(new ScrollViewer { MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = wrap });
            ShowFlyout(stack, 330, 50);
        }

        private void BtnScreenshot_Click(object sender, RoutedEventArgs e) => ScreenshotRequested?.Invoke();

        private void BtnColorPicker_Click(object sender, RoutedEventArgs e) => ColorPickerRequested?.Invoke();

        private int _focusDimPercent = 45;

        private void BtnFocusMode_Click(object sender, RoutedEventArgs e)
        {
            NotificationService.IsFocusMode = !NotificationService.IsFocusMode;
            bool on = NotificationService.IsFocusMode;
            if (ConfigService.Current.EnableAutoAudioDucking)
                AudioService.SetAudioDucking(on);
            if (on && ConfigService.Current.MinimizeOthersOnFocus)
            {
                foreach (var w in Win32ShellService.GetOpenWindows())
                {
                    if (!w.IsActive && !w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase))
                        Win32ShellService.MinimizeWindow(w.Hwnd);
                }
            }
            if (on && _focusDimPercent > 0)
            {
                _focusDimmer ??= new FocusDimmerOverlayWindow();
                _focusDimmer.SetDimLevel(_focusDimPercent);
                _focusDimmer.Show();
            }
            else
            {
                _focusDimmer?.Hide();
            }
            BtnFocusMode.Background = on ? ThemeEngine.AccentBrush : Brushes.Transparent;
            BtnFocusMode.Foreground = on ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            FocusModeToggled?.Invoke(on);
        }

        private void BtnNotifications_Click(object sender, RoutedEventArgs e)
        {
            NotificationService.MarkAllRead();
            NotificationService.LoadFromWindowsDatabase();

            var stack = new StackPanel();
            var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            headerGrid.Children.Add(new TextBlock
            {
                Text = "Notification Center",
                FontSize = 14,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var clearBtn = MakeActionButton("Clear", () =>
            {
                NotificationService.ClearAll();
                _activeFlyout?.CloseSafe();
            });
            clearBtn.HorizontalAlignment = HorizontalAlignment.Right;
            clearBtn.Padding = new Thickness(8, 3, 8, 3);
            headerGrid.Children.Add(clearBtn);
            stack.Children.Add(headerGrid);

            var items = NotificationService.GetNotifications();
            string notifFilter = "All";
            var filterRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var scroll = new ScrollViewer { MaxHeight = 310, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var list = new StackPanel();

            void RenderNotifs()
            {
                list.Children.Clear();
                var filtered = items.Where(n => notifFilter switch
                {
                    "Errors" => (n.Title + " " + n.Body).Contains("error", StringComparison.OrdinalIgnoreCase)
                             || (n.Title + " " + n.Body).Contains("fail", StringComparison.OrdinalIgnoreCase)
                             || (n.Title + " " + n.Body).Contains("cannot", StringComparison.OrdinalIgnoreCase),
                    "System" => n.AppName.Equals("Smart DE", StringComparison.OrdinalIgnoreCase)
                             || n.AppName.Equals("Windows", StringComparison.OrdinalIgnoreCase)
                             || n.AppName.Equals("System", StringComparison.OrdinalIgnoreCase),
                    _ => true
                });

                foreach (var grp in filtered.GroupBy(x => x.AppName))
                {
                    var grpHeader = new Grid { Margin = new Thickness(0, 6, 0, 2) };
                    grpHeader.Children.Add(new TextBlock
                    {
                        Text = $"{grp.Key} ({grp.Count()})",
                        FontSize = 11,
                        FontWeight = FontWeights.Bold,
                        Foreground = ThemeEngine.AccentBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    var grpList = grp.ToList();
                    var clearAppBtn = MakeActionButton("Clear group", () =>
                    {
                        foreach (var x in grpList) NotificationService.RemoveNotification(x);
                        _activeFlyout?.CloseSafe();
                        BtnNotifications_Click(this, new RoutedEventArgs());
                    });
                    clearAppBtn.Padding = new Thickness(6, 2, 6, 2);
                    clearAppBtn.FontSize = 10;
                    clearAppBtn.HorizontalAlignment = HorizontalAlignment.Right;
                    grpHeader.Children.Add(clearAppBtn);
                    list.Children.Add(grpHeader);

                    foreach (var n in grpList)
                    {
                        var card = new Border
                        {
                            Background = ThemeEngine.SurfaceBrush,
                            BorderBrush = ThemeEngine.BorderBrush,
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(10),
                            Padding = new Thickness(10),
                            Margin = new Thickness(0, 2, 0, 2)
                        };
                        var sp = new StackPanel();
                        var topRow = new Grid();
                        var appBadge = new Border
                        {
                            Background = ThemeEngine.AccentBrush,
                            CornerRadius = new CornerRadius(6),
                            Padding = new Thickness(6, 2, 6, 2),
                            HorizontalAlignment = HorizontalAlignment.Left
                        };
                        appBadge.Child = new TextBlock
                        {
                            Text = $"{n.AppName}  •  {n.Timestamp:HH:mm}",
                            FontSize = 10,
                            Foreground = ThemeEngine.ContrastOnAccentBrush,
                            FontWeight = FontWeights.Bold
                        };
                        topRow.Children.Add(appBadge);

                        var hoverActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed };
                        var capturedNotif = n;
                        var copyBtn = new Button
                        {
                            Content = "📋",
                            ToolTip = "Copy Notification Text",
                            Background = Brushes.Transparent,
                            Foreground = ThemeEngine.TextSecondaryBrush,
                            BorderThickness = new Thickness(0),
                            Padding = new Thickness(4, 1, 4, 1),
                            Cursor = System.Windows.Input.Cursors.Hand
                        };
                        copyBtn.Click += (_, _) =>
                        {
                            ClipboardService.CopyToClipboard($"[{capturedNotif.AppName}] {capturedNotif.Title}\n{capturedNotif.Body}".Trim());
                            NotificationService.AddToast("Notifications", "Copied", "Notification text copied to clipboard.");
                        };
                        var dismissBtn = new Button
                        {
                            Content = "✕",
                            Background = Brushes.Transparent,
                            Foreground = ThemeEngine.DangerBrush,
                            BorderThickness = new Thickness(0),
                            Padding = new Thickness(5, 1, 5, 1),
                            Cursor = System.Windows.Input.Cursors.Hand
                        };
                        var capturedCard = card;
                        dismissBtn.Click += (_, _) =>
                        {
                            NotificationService.RemoveNotification(capturedNotif);
                            list.Children.Remove(capturedCard);
                        };
                        hoverActions.Children.Add(copyBtn);
                        hoverActions.Children.Add(dismissBtn);
                        card.MouseEnter += (_, _) => hoverActions.Visibility = Visibility.Visible;
                        card.MouseLeave += (_, _) => hoverActions.Visibility = Visibility.Collapsed;
                        topRow.Children.Add(hoverActions);

                    sp.Children.Add(topRow);
                    sp.Children.Add(new TextBlock
                    {
                        Text = n.Title,
                        FontSize = 12.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemeEngine.TextBrush,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 2, 0, 0)
                    });
                    if (!string.IsNullOrWhiteSpace(n.Body))
                    {
                        sp.Children.Add(new TextBlock
                        {
                            Text = n.Body,
                            FontSize = 11.5,
                            Foreground = ThemeEngine.TextSecondaryBrush,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 2, 0, 0)
                        });
                    }
                    card.Child = sp;
                    list.Children.Add(card);
                }
            }
                if (list.Children.Count == 0)
                {
                    list.Children.Add(new TextBlock
                    {
                        Text = notifFilter == "All" ? "No new Windows notifications." : $"No {notifFilter.ToLowerInvariant()} notifications.",
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        Margin = new Thickness(4, 10, 4, 10)
                    });
                }
            }

            foreach (var f in new[] { "All", "System", "Errors" })
            {
                string capF = f;
                var fb = MakeActionButton(capF, () => { notifFilter = capF; RenderNotifs(); });
                fb.Padding = new Thickness(10, 3, 10, 3);
                fb.Margin = new Thickness(0, 0, 4, 0);
                fb.FontSize = 11;
                filterRow.Children.Add(fb);
            }
            stack.Children.Add(filterRow);
            RenderNotifs();
            scroll.Content = list;
            stack.Children.Add(scroll);

            var footer = new UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
            footer.Children.Add(MakeActionButton("Windows Action Center", () =>
            {
                _activeFlyout?.CloseSafe();
                NotificationService.OpenWindowsNotificationCenter();
            }));
            footer.Children.Add(MakeActionButton("Notification Settings", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:notifications");
                _activeFlyout?.CloseSafe();
            }));
            stack.Children.Add(footer);

            ShowFlyout(stack, 350, 20);
        }

        private void BtnUser_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader($"Signed in as {TxtUserName.Text}"));
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            string upText = up.TotalHours >= 1 ? $"{(int)up.TotalHours}h {up.Minutes}m" : $"{up.Minutes}m";
            stack.Children.Add(new TextBlock
            {
                Text = $"Smart DE v{ver?.Major}.{ver?.Minor}.{ver?.Build}  •  OS Uptime: {upText}",
                FontSize = 11,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, -4, 0, 8)
            });

            stack.Children.Add(MakeActionButton("User Folder", () => { Win32ShellService.OpenUserFolder(); _activeFlyout?.CloseSafe(); }));
            stack.Children.Add(MakeActionButton("User Settings", () => { Win32ShellService.OpenWindowsSettings("ms-settings:yourinfo"); _activeFlyout?.CloseSafe(); }));
            stack.Children.Add(MakeActionButton("Windows Settings", () => { Win32ShellService.OpenWindowsSettings(); _activeFlyout?.CloseSafe(); }));
            stack.Children.Add(MakeActionButton("Control Panel", () => { Win32ShellService.OpenControlPanel(); _activeFlyout?.CloseSafe(); }));
            stack.Children.Add(MakeActionButton("God Mode", () => { Win32ShellService.OpenGodMode(); _activeFlyout?.CloseSafe(); }));
            stack.Children.Add(MakeActionButton("Desktop Environment Themes & Settings", () =>
            {
                _activeFlyout?.CloseSafe();
                SettingsRequested?.Invoke();
            }));

            stack.Children.Add(new Separator { Margin = new Thickness(0, 6, 0, 6) });

            var powerGrid = new UniformGrid { Columns = 2 };
            powerGrid.Children.Add(MakeActionButton("Lock", () => { _activeFlyout?.CloseSafe(); Win32ShellService.LockScreen(); }));
            powerGrid.Children.Add(MakeActionButton("Sign Out", () => { _activeFlyout?.CloseSafe(); Win32ShellService.SignOut(); }));
            powerGrid.Children.Add(MakeActionButton("Sleep", () => { _activeFlyout?.CloseSafe(); Win32ShellService.Sleep(); }));
            powerGrid.Children.Add(MakeActionButton("Restart", () => { _activeFlyout?.CloseSafe(); Win32ShellService.Restart(); }));
            stack.Children.Add(powerGrid);

            stack.Children.Add(MakeActionButton("Power & Session Overlay...", () =>
            {
                _activeFlyout?.CloseSafe();
                PowerOverlayRequested?.Invoke();
            }));
            stack.Children.Add(MakeActionButton("Restart Smart DE", () =>
            {
                _activeFlyout?.CloseSafe();
                try
                {
                    string? exe = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exe))
                    {
                        using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
                    }
                }
                catch { }
                Application.Current.Shutdown();
            }));
            // 19.8.4: shell/service mode is gone (the safety restore
            // clears RunAsWindowsShellService at startup and
            // IsServiceModeActive() is permanently false), so Exit
            // restored the Windows taskbar — the old disabled
            // "Service Mode" variant of this button was removed with
            // the feature it belonged to.
            // 19.8.6 (Nia's rule): while the GrouvyaSmartDE service is
            // INSTALLED this action is disabled completely. This menu
            // is rebuilt on every open, so the check below is live;
            // the handler also routes through
            // App.RequestRestoreTaskbarShutdown(), which refuses at
            // the action level if it is ever invoked while blocked.
            var restoreExitBtn = MakeActionButton("Exit & Restore Windows Taskbar", () =>
            {
                _activeFlyout?.CloseSafe();
                App.RequestRestoreTaskbarShutdown();
            });
            if (App.IsRestoreTaskbarExitBlocked())
            {
                restoreExitBtn.IsEnabled = false;
                restoreExitBtn.Opacity = 0.5;
                restoreExitBtn.ToolTip = "Disabled while the Smart DE service is installed. Uninstall the service to use this.";
            }
            stack.Children.Add(restoreExitBtn);

            ShowFlyout(stack, 290, 10);
        }

        private TextBlock MakeFlyoutHeader(string title) => new()
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.Bold,
            Foreground = ThemeEngine.TextBrush,
            Margin = new Thickness(0, 0, 0, 8)
        };

        private Button MakeActionButton(string text, Action onClick)
        {
            var b = new Button
            {
                Content = text,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(2),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            b.Click += (_, _) => onClick();
            return b;
        }

        private Button MakeMiniIconButton(string glyph, string tip, Action onClick)
        {
            var b = new Button
            {
                Content = glyph,
                FontFamily = (FontFamily)Application.Current.Resources["IconFont"],
                ToolTip = tip,
                Padding = new Thickness(7, 5, 7, 5),
                Margin = new Thickness(2),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            b.Click += (_, _) => onClick();
            return b;
        }
    }
}
