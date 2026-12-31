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
        public event Action? TerminalRequested;
        public event Action? DevicesChanged;
        public event Action? PowerOverlayRequested;
        public event Action<bool>? FocusModeToggled;
        public event Action? ScreenshotRequested;
        public event Action? ColorPickerRequested;
        public event Action<int>? WorkspaceChanged;
        public event Action? EmojiFolderIconRequested;

        private NightLightOverlayWindow? _nightLight;
        private Slider? _warmthSlider;
        private TextBlock? _warmthPct;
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
        private Button? _flyoutOwner;
        private Button? _pressedBarButton;
        private bool _suppressFlyoutOpen;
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
                // Compact height depends on the real width, which is unknown during construction.
                ApplyCompactMode();
            };
            SizeChanged += (_, _) =>
            {
                if (_syncingBar) return;
                if (Math.Abs(Height - CurrentBarHeightDip()) > 0.5 || Math.Abs(Width - _placedWidthDip) > 0.5)
                    ApplyCompactMode();
            };

            LoadUserInfo();
            ApplyTheme();
            PreviewMouseLeftButtonDown += (_, e) =>
            {
                _pressedBarButton = FindBarButton(e.OriginalSource as DependencyObject);
                if (_activeFlyout is { IsVisible: true } && _pressedBarButton != null && ReferenceEquals(_pressedBarButton, _flyoutOwner))
                {
                    _suppressFlyoutOpen = true;
                    _activeFlyout.CloseSafe();
                    _activeFlyout = null;
                    _flyoutOwner = null;
                }
            };
            // 19.9.0: workspace dots + sliding indicator, and the weather
            // glyph's gentle pulse (both no-ops visually beyond this).
            RefreshWorkspaceIndicator(animate: false);
            UiAnimationHelper.StartGentlePulse(TxtWeather);
            MotionSettings.Changed += () => Dispatcher.BeginInvoke(() =>
            {
                if (TxtWeather == null) return;
                if (MotionSettings.AnimationsEnabled) UiAnimationHelper.StartGentlePulse(TxtWeather);
                else UiAnimationHelper.StopGentlePulse(TxtWeather);
            });
            Action themeHandler = ThemeEngine.QueueRefresh(this, () =>
            {
                ApplyTheme();
                ThemeEngine.ApplyGlassBackdrop(this, rounded: false);
            });
            ThemeEngine.ThemeChanged += themeHandler;
            Action notifHandler = () => Dispatcher.BeginInvoke(UpdateNotificationBadge);
            Action focusUpdatedHandler = () => Dispatcher.BeginInvoke(UpdateClock);
            Action<bool> tilingHandler = on => Dispatcher.BeginInvoke(() =>
            {
                BtnWsTile.Background = on ? ThemeEngine.AccentBrush : Brushes.Transparent;
                BtnWsTile.Foreground = on ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            });
            Action<bool> dndHandler = dnd => Dispatcher.BeginInvoke(() =>
            {
                bool on = NotificationService.IsFocusMode;
                BtnFocusMode.Background = on ? ThemeEngine.AccentBrush : Brushes.Transparent;
                BtnFocusMode.Foreground = on ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
                _ = System.Threading.Tasks.Task.Run(AudioService.TickAutoDucking);
                if (on && dnd && _dimWithTimer) ShowFocusDimmer();
            });
            Action weatherHandler = () => Dispatcher.BeginInvoke(() => ShowWeather(WeatherService.Current));
            WeatherService.Changed += weatherHandler;
            Closed += (_, _) =>
            {
                WeatherService.Changed -= weatherHandler;
                ThemeEngine.ThemeChanged -= themeHandler;
                NotificationService.NotificationsChanged -= notifHandler;
                FocusTimerService.Updated -= focusUpdatedHandler;
                AutoTilingService.TilingStateChanged -= tilingHandler;
                FocusTimerService.FocusDndSyncRequested -= dndHandler;
                try { _focusDimmer?.Close(); } catch { }
                _focusDimmer = null;
                _clockTimer?.Stop();
                _statusTimer?.Stop();
                _hotCornerTimer?.Stop();
            };

            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clockTimer.Tick += (_, _) => UpdateClock();
            _clockTimer.Start();
            UpdateClock();

            _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            _statusTimer.Tick += (_, _) => { UpdateLiveStatus(); };
            _statusTimer.Start();
            UpdateLiveStatus();

            NotificationService.NotificationsChanged += notifHandler;
            FocusTimerService.Updated += focusUpdatedHandler;
            AutoTilingService.TilingStateChanged += tilingHandler;
            FocusTimerService.FocusDndSyncRequested += dndHandler;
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

            foreach (var hb in new[] { BtnTray, BtnUsb, BtnLang, BtnBluetooth, BtnNetwork, BtnBattery, BtnVolume, BtnScreenshot, BtnColorPicker, BtnClipboard, BtnDropShelf, BtnScratchpad, BtnFlipperLogin, BtnAniviaLight, BtnHardwareInfo, BtnEmojiPicker, BtnQuickSettings, BtnFocusMode, BtnNotifications })
            {
                var capturedBtn = hb;
                capturedBtn.MouseEnter += (_, _) =>
                {
                    if (capturedBtn == BtnFocusMode && NotificationService.IsFocusMode) return;
                    capturedBtn.Background = ThemeEngine.SurfaceHoverBrush;
                };
                capturedBtn.MouseLeave += (_, _) =>
                {
                    if (capturedBtn == BtnFocusMode && NotificationService.IsFocusMode)
                        capturedBtn.Background = ThemeEngine.AccentBrush;
                    else
                        capturedBtn.Background = Brushes.Transparent;
                };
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
                return cm;
            });

            AttachRightClickMenu(BtnScreenshot, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Open Screenshots Folder", () =>
                {
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
                    Directory.CreateDirectory(dir);
                    Win32ShellService.OpenFolder(dir);
                }));
                return cm;
            });

            AttachRightClickMenu(BtnClipboard, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Clear Clipboard History", () =>
                {
                    ClipboardService.ClearHistory();
                    NotificationService.AddToast("Clipboard", "History Cleared", "Smart DE clipboard history cleared.");
                }));
                cm.Items.Add(Mk("Clear System Clipboard", () =>
                {
                    try
                    {
                        Clipboard.Clear();
                        NotificationService.AddToast("Clipboard", "System Clipboard Cleared", "Current Windows clipboard emptied.");
                    }
                    catch
                    {
                        NotificationService.AddToast("Clipboard", "Could Not Clear Clipboard", "Another app is using the clipboard. Try again.");
                    }
                }));
                return cm;
            });

            AttachRightClickMenu(BtnDropShelf, () =>
            {
                var cm = new ContextMenu();
                if (_dropShelfFiles.Count > 0)
                {
                    cm.Items.Add(Mk("Clear Drop Shelf", () =>
                    {
                        _dropShelfFiles.Clear();
                        UpdateDropShelfBadge();
                    }));
                }
                else
                {
                    cm.Items.Add(new MenuItem { Header = "Drop shelf is empty", IsEnabled = false });
                }
                return cm;
            });

            AttachRightClickMenu(BtnQuickSettings, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Windows Settings", () => Win32ShellService.OpenWindowsSettings()));
                return cm;
            });

            AttachRightClickMenu(BtnFocusMode, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk(NotificationService.IsFocusMode ? "Disable Do Not Disturb" : "Enable Do Not Disturb", () => ToggleDndFocusMode()));
                cm.Items.Add(Mk("Open Focus Timer…", () => OpenFocusTimerFlyout()));
                foreach (var (lbl, mins) in new[] { ("Focus: 5 minutes", 5), ("Focus: 10 minutes", 10), ("Focus: 30 minutes", 30) })
                {
                    int capMins = mins;
                    cm.Items.Add(Mk(lbl, () =>
                    {
                        bool wasOn = NotificationService.IsFocusMode;
                        FocusTimerService.StartSession(capMins, 5);
                        if (!wasOn)
                        {
                            _dimWithTimer = true;
                            ApplyFocusStartEffects();
                        }
                        NotificationService.AddPriorityToast("Focus timer", $"{capMins} minute session started", "Notifications silenced.");
                    }));
                }
                cm.Items.Add(Mk("Stop focus session", () =>
                {
                    FocusTimerService.Reset();
                    if (NotificationService.IsFocusMode)
                        ToggleDndFocusMode();
                    else FocusModeToggled?.Invoke(false);
                    _manualDim = false;
                    _focusDimmer?.Hide();
                }));
                cm.Items.Add(new Separator());
                foreach (var (lbl, pct) in new[] { ("Dim: Off", 0), ("Dim: Light (25%)", 25), ("Dim: Medium (45%)", 45), ("Dim: Deep (65%)", 65) })
                {
                    int capPct = pct;
                    var item = Mk(lbl, () =>
                    {
                        _focusDimPercent = capPct;
                        _dimWithTimer = capPct > 0;
                        if (capPct == 0) { _manualDim = false; _focusDimmer?.Hide(); }
                        else if (NotificationService.IsFocusMode || _manualDim) ShowFocusDimmer();
                        else NotificationService.AddToast("Focus", $"Dim set to {capPct}%", "Inactive windows will dim when focus mode starts.");
                    });
                    item.IsChecked = capPct == _focusDimPercent;
                    cm.Items.Add(item);
                }
                return cm;
            });

            AttachRightClickMenu(BtnNotifications, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Mark All Read", () => { NotificationService.MarkAllRead(); UpdateNotificationBadge(); }));
                cm.Items.Add(Mk("Clear All Notifications", () => { NotificationService.ClearAll(); ToastBannerWindow.DismissAll(); UpdateNotificationBadge(); }));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Notification Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:notifications")));
                return cm;
            });

            AttachRightClickMenu(BtnUsb, () =>
            {
                var cm = new ContextMenu();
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
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Language Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:regionlanguage")));
                return cm;
            });

            AttachRightClickMenu(BtnBluetooth, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Windows Bluetooth Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:bluetooth")));
                return cm;
            });

            AttachRightClickMenu(BtnNetwork, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Windows Wi-Fi Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:network-wifi")));
                cm.Items.Add(Mk("Windows Network & Internet Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:network")));
                cm.Items.Add(Mk("Network Connections (ncpa.cpl)", () => Win32ShellService.Launch("ncpa.cpl")));
                return cm;
            });

            AttachRightClickMenu(BtnBattery, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk(PowerPlanService.IsGameModeActive ? "Disable Game Mode" : "Enable Game Mode", () =>
                {
                    ToggleGameModeFromFlyout();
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
                    var current = AudioService.GetMasterVolume();
                    AudioService.SetMute(!current.IsMuted);
                    var applied = AudioService.GetMasterVolume();
                    TxtVolPct.Text = !AudioService.HasMasterVolume ? "—" : applied.IsMuted ? "Mute" : $"{applied.Percent}%";
                    _volumeOsd ??= new VolumeOsdWindow();
                    _volumeOsd.ShowVolume(applied.Percent, applied.IsMuted);
                }));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Sound Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:sound")));
                cm.Items.Add(Mk("Classic Sound Panel (mmsys.cpl)", () => Win32ShellService.Launch("mmsys.cpl")));
                return cm;
            });

            AttachRightClickMenu(BtnWeather, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Refresh Live Weather", () => _ = WeatherService.RefreshAsync()));
                return cm;
            });

            AttachRightClickMenu(BtnUser, () =>
            {
                var cm = new ContextMenu();
                cm.Items.Add(Mk("Power Menu", () => PowerOverlayRequested?.Invoke()));
                cm.Items.Add(new Separator());
                cm.Items.Add(Mk("Windows Account Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:yourinfo")));
                return cm;
            });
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
            if (ClipboardService.CopyToClipboard(stamp))
                NotificationService.AddToast("Clock", "Timestamp Copied", stamp);
            else
                NotificationService.AddToast("Clock", "Copy Failed", "The clipboard is in use by another app. Try again.");
            e.Handled = true;
        }

        private void BtnVolume_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            var (vol, muted) = AudioService.GetMasterVolume();
            if (!AudioService.HasMasterVolume) { e.Handled = true; return; }
            int next = Math.Clamp(vol + (e.Delta > 0 ? 4 : -4), 0, 100);
            if (muted && e.Delta > 0) { AudioService.SetMute(false); muted = false; }
            AudioService.SetMasterVolume(next);
            var appliedWheel = AudioService.GetMasterVolume();
            TxtVolPct.Text = !AudioService.HasMasterVolume ? "—" : appliedWheel.IsMuted ? "Mute" : $"{appliedWheel.Percent}%";
            _volumeOsd ??= new VolumeOsdWindow();
            _volumeOsd.ShowVolume(appliedWheel.Percent, appliedWheel.IsMuted);
            e.Handled = true;
        }

        private void BtnVolume_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ChangedButton == System.Windows.Input.MouseButton.Middle)
            {
                if (!AudioService.HasMasterVolume) { e.Handled = true; return; }
                var (vol, muted) = AudioService.GetMasterVolume();
                bool nextMute = !muted;
                AudioService.SetMute(nextMute);
                var appliedMiddle = AudioService.GetMasterVolume();
                TxtVolPct.Text = appliedMiddle.IsMuted ? "Mute" : $"{appliedMiddle.Percent}%";
                _volumeOsd ??= new VolumeOsdWindow();
                _volumeOsd.ShowVolume(appliedMiddle.Percent, appliedMiddle.IsMuted);
                e.Handled = true;
            }
        }

        private static ImageSource? ResolveQuickAppIcon(PinnedApp app)
        {
            if (app.ExecutablePath.Equals("smartde://emoji-folder-icon", StringComparison.OrdinalIgnoreCase))
                return ColorfulIconHelper.GetEmojiFolderLogo();
            if (app.ExecutablePath.Equals("smartde://flipper-login", StringComparison.OrdinalIgnoreCase))
                return ColorfulIconHelper.GetFlipperLogo();
            if (app.ExecutablePath.Equals("smartde://anivia-light", StringComparison.OrdinalIgnoreCase))
                return ColorfulIconHelper.GetAniviaLightLogo();
            if (app.ExecutablePath.Equals("smartde://hardware-info", StringComparison.OrdinalIgnoreCase))
                return ColorfulIconHelper.GetHardwareInfoLogo();
            if (app.ExecutablePath.Equals("smartde://batch-rename", StringComparison.OrdinalIgnoreCase))
                return GetFmIcon("fm-batch.png");
            if (app.ExecutablePath.Equals("smartde://command-palette", StringComparison.OrdinalIgnoreCase))
                return GetFmIcon("fm-run.png");
            if (app.ExecutablePath.Equals("smartde://run-dialog", StringComparison.OrdinalIgnoreCase))
                return GetFmIcon("fm-terminal.png");
            return IconHelper.GetIconForPath(app.ExecutablePath);
        }

        public void RenderTopBarQuickApps()
        {
            TopBarQuickPanel.Children.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var app in ConfigService.Current.TopBarQuickApps.ToList())
            {
                if (string.IsNullOrWhiteSpace(app.ExecutablePath)) continue;
                if (!seen.Add(app.ExecutablePath)) continue;
                if (TopBarQuickPanel.Children.Count >= 8) break;
                var captured = app;
                bool isEmojiFolder = captured.ExecutablePath.Equals("smartde://emoji-folder-icon", StringComparison.OrdinalIgnoreCase);
                bool isBatchRename = captured.ExecutablePath.Equals("smartde://batch-rename", StringComparison.OrdinalIgnoreCase);
                string tip = isEmojiFolder
                    ? $"{captured.Name} (Click to open • Drop folder to customize icon • Right-click to manage)"
                    : isBatchRename
                        ? $"{captured.Name} (Click to open • Drop files to rename • Right-click to manage)"
                        : $"{captured.Name} (Right-click to unpin • Drop file to open)";
                var btn = new Button
                {
                    Padding = new Thickness(4, 3, 4, 3),
                    Margin = new Thickness(0, 0, 1, 0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    AllowDrop = true,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = tip
                };
                btn.DragOver += (_, de) =>
                {
                    if (de.Data.GetDataPresent(DataFormats.FileDrop)) { de.Effects = DragDropEffects.Copy; de.Handled = true; }
                };
                btn.Drop += (_, de) =>
                {
                    if (de.Data.GetDataPresent(DataFormats.FileDrop) && de.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                    {
                        if (isEmojiFolder && Application.Current is App appHost)
                        {
                            string? firstDir = files.FirstOrDefault(Directory.Exists);
                            appHost.OpenEmojiFolderIcon(firstDir);
                        }
                        else if (isBatchRename && Application.Current is App appHost2)
                        {
                            appHost2.OpenBatchRename(files);
                        }
                        else
                        {
                            Win32ShellService.Launch(captured.ExecutablePath, $"\"{files[0]}\"", displayName: captured.Name);
                        }
                        de.Handled = true;
                    }
                };
                var icon = ResolveQuickAppIcon(captured);
                if (icon != null)
                {
                    var img = new Image { Source = icon, Width = 15, Height = 15, VerticalAlignment = VerticalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    btn.Content = img;
                }
                else
                {
                    btn.Content = new TextBlock { Text = captured.Name.Length > 0 ? captured.Name[..1].ToUpperInvariant() : "•", FontSize = 13.75, FontWeight = FontWeights.Bold, Foreground = ThemeEngine.TextBrush };
                }
                btn.Click += (_, _) => Win32ShellService.Launch(captured.ExecutablePath, captured.Arguments, displayName: captured.Name);
                btn.MouseRightButtonUp += (_, _) =>
                {
                    var m = new ContextMenu();
                    int idx = ConfigService.Current.TopBarQuickApps.FindIndex(a => a.ExecutablePath.Equals(captured.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                    if (idx > 0)
                    {
                        var miLeft = new MenuItem { Header = "Move Left", Icon = EmptyStateCard.MakeIcon("fm-arrow-left.png") };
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
                        var miRight = new MenuItem { Header = "Move Right", Icon = EmptyStateCard.MakeIcon("fm-arrow-right.png") };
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
                        var miLoc = new MenuItem { Header = "Open File Location", Icon = EmptyStateCard.MakeIcon("fm-folder.png") };
                        miLoc.Click += (_, _) => Win32ShellService.Launch("explorer.exe", $"/select,\"{captured.ExecutablePath}\"");
                        m.Items.Add(miLoc);
                    }
                    var miUnpin = new MenuItem { Header = "Unpin from TopBar", Icon = EmptyStateCard.MakeIcon("fm-trash.png") };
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

        private double _placedWidthDip;
        private bool _syncingBar;

        private bool IsCompactBar()
        {
            double width = ActualWidth > 0 ? ActualWidth : Width;
            if (!(width > 0))
            {
                var screen = System.Windows.Forms.Screen.PrimaryScreen;
                if (screen != null)
                    width = screen.Bounds.Width / MonitorPlacement.GetScale(screen.Bounds);
            }
            return ConfigService.Current.CompactTopBar || (width > 0 && width < 1440);
        }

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
            _placedWidthDip = Width;
            _syncingBar = true;
            try
            {
                Height = heightDip;
                MainRow.Height = new GridLength(BaseBarHeightDip());
                SecondRow.Height = new GridLength(BaseBarHeightDip());
                Win32ShellService.CurrentTopBarHeightDip = heightDip;
                ApplyNarrowTopBarGuard();
                if (fullRegister)
                    Win32ShellService.RegisterAppBar(this, Win32ShellService.ABE_TOP, heightDip);
                else
                    Win32ShellService.UpdateAppBarPosition(this, Win32ShellService.ABE_TOP, heightDip);
                _placedWidthDip = Width;
            }
            finally { _syncingBar = false; }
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
            ApplyNarrowTopBarGuard();
            Win32ShellService.UpdateAppBarPosition(this, Win32ShellService.ABE_TOP, heightDip, sizeWindow: false);
        }

        private bool _hotCornerLatched;

        private void CheckHotCorners()
        {
            if (!ConfigService.Current.EnableHotCorners) { _hotCornerLatched = false; return; }

            var pt = System.Windows.Forms.Cursor.Position;
            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            if (!bounds.Contains(pt)) { _hotCornerLatched = false; return; }

            string action = "None";
            if (pt.X <= bounds.Left + 2 && pt.Y <= bounds.Top + 2) action = ConfigService.Current.HotCornerTopLeft;
            else if (pt.X >= bounds.Right - 3 && pt.Y <= bounds.Top + 2) action = ConfigService.Current.HotCornerTopRight;
            else if (pt.X <= bounds.Left + 2 && pt.Y >= bounds.Bottom - 3) action = ConfigService.Current.HotCornerBottomLeft;
            else if (pt.X >= bounds.Right - 3 && pt.Y >= bounds.Bottom - 3) action = ConfigService.Current.HotCornerBottomRight;

            if (string.IsNullOrEmpty(action) || action == "None") { _hotCornerLatched = false; return; }
            // Fire once per visit to the corner, and never in the middle of a drag.
            if (_hotCornerLatched || (DateTime.UtcNow - _lastHotCornerUtc).TotalSeconds < 1.8) return;
            if (System.Windows.Forms.Control.MouseButtons != System.Windows.Forms.MouseButtons.None) return;
            _hotCornerLatched = true;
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
            => ShowWeather(await WeatherService.RefreshAsync());

        private void ShowWeather(WeatherSnapshot snap)
        {
            if (snap.IsLoaded)
            {
                ImgWeather.Source = GetFmIcon(EmptyStateCard.GetWeatherIconFile(snap.Condition, snap.IconGlyph));
                TxtWeather.Text = $"{WeatherService.ConvertTemp(snap.TempC):F0}{WeatherService.UnitSuffix}";
                BtnWeather.ToolTip = $"{snap.Location}: {snap.Condition} ({WeatherService.ConvertTemp(snap.TempC):F1}{WeatherService.UnitSuffix})";
            }
        }

        private DateTime _lastAppBarAssertUtc = DateTime.MinValue;

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_DEVICECHANGE = 0x0219;
            if (msg == 0x0021 /* WM_MOUSEACTIVATE */) RememberPasteTarget();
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
            BarRoot.CornerRadius = new CornerRadius(0, 0, classic ? 0 : 18, classic ? 0 : 18);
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
                BtnTray, BtnUsb, BtnLang, BtnBluetooth, BtnNetwork, BtnBattery, BtnVolume, BtnScreenshot, BtnColorPicker, BtnClipboard, BtnDropShelf, BtnScratchpad, BtnFlipperLogin, BtnAniviaLight, BtnHardwareInfo, BtnEmojiPicker, BtnQuickSettings, BtnFocusMode, BtnNotifications })
            {
                btn.Background = Brushes.Transparent;
                btn.Foreground = fg;
            }
            if (NotificationService.IsFocusMode)
            {
                BtnFocusMode.Background = ThemeEngine.AccentBrush;
                BtnFocusMode.Foreground = ThemeEngine.ContrastOnAccentBrush;
            }
            BtnCloseActiveApp.Foreground = ThemeEngine.DangerBrush;

            foreach (var cap in new[] { MediaPill, ActiveAppPill, MonitorsCapsule, ClockCapsule, LaunchCapsule, TrayCapsule, SystemCapsule, ToolsCapsule })
            {
                cap.Background = surf;
                cap.BorderBrush = border;
                cap.BorderThickness = new Thickness(classic ? 1.5 : 1);
                cap.CornerRadius = new CornerRadius(classic ? 6 : 12);
            }
            ApplyCompactMode();
            WorkspacePill.Background = surf;
            WorkspacePill.BorderBrush = classic ? border : ThemeEngine.BrushFromHex(ThemeEngine.AccentHex, 0.42);
            WorkspacePill.BorderThickness = new Thickness(classic ? 1.5 : 1);
            WorkspacePill.CornerRadius = new CornerRadius(classic ? 6 : 12);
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
            ImgTopSearch.Source = GetFmIcon("fm-search.png");
            ImgTopTerminal.Source = GetFmIcon("fm-terminal.png");
            ImgTopWsl.Source = GetFmIcon("fm-wsl.png");
            ImgTopTaskMgr.Source = GetFmIcon("fm-process.png");
            ImgTopUsb.Source = GetFmIcon("fm-usb.png");
            ImgTopBluetooth.Source = GetFmIcon("fm-bluetooth.png");
            ImgTopNet.Source = GetFmIcon("fm-wifi.png");
            ImgTopVol.Source = GetFmIcon("fm-volume.png");
            ImgTopScreenshot.Source = GetFmIcon("fm-crop.png");
            ImgTopColorPicker.Source = GetFmIcon("fm-eyedropper.png");
            ImgTopClipboard.Source = GetFmIcon("fm-copy.png");
            ImgTopDropShelf.Source = GetFmIcon("fm-tray-shelf.png");
            ImgTopScratchpad.Source = GetFmIcon("fm-snippet.png");
            ImgTopFlipper.Source = ColorfulIconHelper.GetFlipperLogo();
            ImgTopAnivia.Source = ColorfulIconHelper.GetAniviaLightLogo();
            ImgTopHardware.Source = ColorfulIconHelper.GetHardwareInfoLogo();
            ImgTopEmojiPicker.Source = ColorfulIconHelper.GetEmojiPickerIcon();
            ImgTopQuickSet.Source = GetFmIcon("fm-sliders.png");
            ImgTopFocus.Source = GetFmIcon("fm-timer.png");
            ImgTopNotif.Source = GetFmIcon("fm-bell.png");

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
                int pct = ReadBatteryPercent(ps);
                bool charging = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                string rem = ps.BatteryLifeRemaining > 0
                    ? $"{ps.BatteryLifeRemaining / 3600}h {(ps.BatteryLifeRemaining % 3600) / 60}m remaining"
                    : (charging ? "Plugged in" : "Estimating…");

                bool lowBattery = pct >= 0 && pct <= 20;
                stack.Children.Add(new TextBlock
                {
                    Text = pct < 0 ? "Unknown" : $"{pct}%",
                    FontSize = 32.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = lowBattery && !charging ? ThemeEngine.DangerBrush : ThemeEngine.AccentBrush
                });
                var stateRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 8) };
                var stateBadge = new Border
                {
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 7),
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(0, 0, 8, 0),
                    Background = charging ? ThemeEngine.SuccessTintBrush : (lowBattery ? ThemeEngine.DangerTintBrush : ThemeEngine.InfoTintBrush)
                };
                stateBadge.Child = new TextBlock
                {
                    Text = charging ? "Charging" : (pct < 0 ? "Charge unknown" : (lowBattery ? "Low battery" : "On battery")),
                    FontSize = 13.125,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = charging ? ThemeEngine.SuccessBrush : (lowBattery ? ThemeEngine.DangerBrush : ThemeEngine.InfoBrush)
                };
                stateRow.Children.Add(stateBadge);
                stateRow.Children.Add(new TextBlock
                {
                    Text = rem,
                    FontSize = 14.375,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });
                stack.Children.Add(stateRow);
                stack.Children.Add(new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = pct < 0 ? 0 : Math.Clamp(pct, 0, 100),
                    Height = 6,
                    Margin = new Thickness(0, 0, 0, 10),
                    Foreground = lowBattery && !charging ? ThemeEngine.DangerBrush : ThemeEngine.AccentBrush,
                    Background = ThemeEngine.SurfaceBrush,
                    BorderThickness = new Thickness(0)
                });
            }
            catch { }

            stack.Children.Add(new TextBlock
            {
                Text = "Power Plan",
                FontSize = 13.75,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var plansGrid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 8) };
            foreach (var plan in PowerPlanService.GetQuickPlans())
            {
                string shortName = PowerPlanService.ShortName(plan);
                string guid = plan.Guid;
                var pBtn = MakeIconActionButton(shortName, plan.IsActive ? "fm-check.png" : "fm-power.png", () =>
                {
                    PowerPlanService.SetActivePlan(guid);
                    _activeFlyout?.CloseSafe();
                });
                pBtn.ToolTip = $"Activate {plan.Name}";
                plansGrid.Children.Add(pBtn);
            }
            stack.Children.Add(plansGrid);

            bool awake = PowerPlanService.IsKeepAwakeActive;
            var keepAwakeBtn = MakeActionButton("", () =>
            {
                bool wasOn = PowerPlanService.IsKeepAwakeActive;
                bool on = PowerPlanService.ToggleKeepAwake();
                if (!wasOn && !on)
                    NotificationService.AddToast("Power", "Keep Awake Failed", "Windows did not keep this PC awake.");
                else
                    NotificationService.AddToast("Power", on ? "Keep Awake Enabled" : "Keep Awake Disabled", on ? "PC will stay awake." : "Normal sleep restored.");
                _activeFlyout?.CloseSafe();
            });
            var kaRow = new StackPanel { Orientation = Orientation.Horizontal };
            var kaIcon = new Image { Source = GetFmIcon("fm-coffee.png"), Width = 14, Height = 14, Margin = new Thickness(0, 0, 7, 0) };
            RenderOptions.SetBitmapScalingMode(kaIcon, BitmapScalingMode.HighQuality);
            kaRow.Children.Add(kaIcon);
            kaRow.Children.Add(new TextBlock { Text = awake ? "Keep Awake: ON (Click to disable)" : "Keep Awake (Prevent Sleep)", VerticalAlignment = VerticalAlignment.Center });
            keepAwakeBtn.Content = kaRow;
            stack.Children.Add(keepAwakeBtn);

            var batReportBtn = MakeActionButton("", () =>
            {
                _activeFlyout?.CloseSafe();
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        string rep = Path.Combine(Path.GetTempPath(), $"smartde-battery-report-{Guid.NewGuid():N}.html");
                        var psi = new System.Diagnostics.ProcessStartInfo("powercfg.exe", $"/batteryreport /output \"{rep}\"")
                        {
                            CreateNoWindow = true,
                            UseShellExecute = false
                        };
                        using (var p = System.Diagnostics.Process.Start(psi))
                        {
                            if (p == null) throw new IOException("Windows could not start powercfg.exe.");
                            if (!p.WaitForExit(15000))
                            {
                                try { p.Kill(entireProcessTree: true); } catch { }
                                throw new TimeoutException("Battery report generation timed out.");
                            }
                            if (p.ExitCode != 0 || !File.Exists(rep))
                                throw new IOException($"powercfg.exe did not create a battery report (exit code {p.ExitCode}).");
                        }
                        using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(rep) { UseShellExecute = true });
                    }
                    catch (Exception ex)
                    {
                        Dispatcher.BeginInvoke(() => NotificationService.AddToast("Battery Health Report", "Could Not Create Report", ex.Message));
                    }
                });
            });
            var brRow = new StackPanel { Orientation = Orientation.Horizontal };
            var brIcon = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-chart.png")), Width = 14, Height = 14, Margin = new Thickness(0, 0, 7, 0) };
            RenderOptions.SetBitmapScalingMode(brIcon, BitmapScalingMode.HighQuality);
            brRow.Children.Add(brIcon);
            brRow.Children.Add(new TextBlock { Text = "Battery Health Report", VerticalAlignment = VerticalAlignment.Center });
            batReportBtn.Content = brRow;
            stack.Children.Add(batReportBtn);

            stack.Children.Add(MakeIconActionButton("Windows Battery Settings", "fm-props.png", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:batterysaver");
                _activeFlyout?.CloseSafe();
            }));

            ShowFlyout(stack, 310, 40);
        }

        private string? _lastBatteryIcon;

        /// <summary>Status-capsule battery indicator (UI polish pass): hidden on
        /// desktops without a battery, otherwise percent + transparent Ember icon.</summary>
        private static int ReadBatteryPercent(System.Windows.Forms.PowerStatus ps)
        {
            // Windows reports unknown charge as 255%, which WinForms exposes as 2.55.
            if (!float.IsFinite(ps.BatteryLifePercent) || ps.BatteryLifePercent < 0f || ps.BatteryLifePercent > 1f)
                return -1;
            return (int)Math.Round(ps.BatteryLifePercent * 100);
        }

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
                int pct = ReadBatteryPercent(ps);
                bool charging = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                TxtBattery.Text = pct < 0 ? "—" : $"{pct}%";
                string batIcon = charging
                    ? "fm-bolt.png"
                    : (pct >= 0 && pct <= 20 ? "fm-battery-low.png" : "fm-battery.png");
                if (_lastBatteryIcon != batIcon)
                {
                    _lastBatteryIcon = batIcon;
                    ImgBattery.Source = GetFmIcon(batIcon);
                }
                BtnBattery.ToolTip = pct < 0
                    ? (charging ? "Battery charge unknown (Charging)" : "Battery charge unknown")
                    : (charging ? $"Battery {pct}% (Charging)" : $"Battery {pct}%");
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
                    int pct = ReadBatteryPercent(ps);
                    if (pct >= 0)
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
                    NotificationService.AddPriorityToast("Timer Finished", "Countdown Complete", "Your quick countdown timer has ended.");
                }
                else
                {
                    baseClock = $"{baseClock}  ⏳ {FocusTimerService.Format((int)Math.Ceiling(rem.TotalSeconds))}";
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
                    if (!task.RequiresApproval && !string.IsNullOrWhiteSpace(task.Command) &&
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
                    if (_statusTickCount % 3 == 0)
                        AudioService.TickAutoDucking();
                    return (stats, volInfo, langs, net, fgWin, media);
                });

                if (ConfigService.Current.EnableAiAbstractBg)
                    AiBackgroundGeneratorService.SetCpuActivity(snap.stats.CpuPercent / 100.0);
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
                        !ThemeEngine.CurrentTheme.Equals(desiredTheme, StringComparison.OrdinalIgnoreCase) &&
                        ThemeEngine.Palettes.ContainsKey(desiredTheme))
                    {
                        ConfigService.Current.UseCustomColors = false;
                        ConfigService.Current.ThemeName = desiredTheme;
                        ConfigService.Save();
                        ThemeEngine.SetCustomColors(false);
                        ThemeEngine.SetTheme(desiredTheme);
                    }
                }
                TxtVolPct.Text = !AudioService.HasMasterVolume ? "—" : snap.volInfo.IsMuted ? "Mute" : $"{snap.volInfo.Percent}%";
                UpdateBatteryIndicator();

                var cur = snap.langs.FirstOrDefault(l => l.IsCurrent) ?? snap.langs.FirstOrDefault();
                if (cur != null) TxtLang.Text = cur.ShortCode;

                _statusTickCount++;
                // About every 30 minutes, or every 5 while offline.
                if (_statusTickCount % (WeatherService.Current.IsLoaded ? 720 : 120) == 0)
                    _ = RefreshWeatherAsync();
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
                    var smtc = MediaService.GetCachedSmtc();
                    bool playing = smtc.HasSession && smtc.IsPlaying;
                    ImgMediaPlay.Source = GetFmIcon(playing ? "fm-pause.png" : "fm-play.png");
                    if (playing)
                    {
                        var rng = Random.Shared;
                        VizBar1.Height = rng.Next(4, 13);
                        VizBar2.Height = rng.Next(5, 14);
                        VizBar3.Height = rng.Next(4, 13);
                        VizBar4.Height = rng.Next(5, 14);
                    }
                    else
                    {
                        VizBar1.Height = 4;
                        VizBar2.Height = 6;
                        VizBar3.Height = 5;
                        VizBar4.Height = 7;
                    }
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

        private bool _shownDnd;

        private void UpdateNotificationBadge()
        {
            int c = NotificationService.UnreadCount;
            TxtNotifCount.Text = c > 99 ? "99+" : c > 0 ? c.ToString() : "";
            TxtNotifCount.Foreground = ThemeEngine.AccentBrush;
            // Game mode and the focus timer can change Do Not Disturb from elsewhere.
            bool dnd = NotificationService.IsFocusMode;
            if (dnd != _shownDnd)
            {
                _shownDnd = dnd;
                BtnFocusMode.Background = dnd ? ThemeEngine.AccentBrush : Brushes.Transparent;
                BtnFocusMode.Foreground = dnd ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
                if (!dnd && !_manualDim) _focusDimmer?.Hide();
                else if (dnd) ShowFocusDimmer();
            }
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

                // Rebuild the tiles when an app restarts with the same tray
                // registration and tooltip. The click handlers capture the
                // process identity, so a signature without PID/start time
                // leaves dead handlers attached to a visually unchanged icon.
                string sig = string.Join("|", visible.Select(v =>
                    $"{v.ExecutablePath}:{v.RegistryId}:{v.Tooltip}:{v.ProcessId}:{v.ProcessStartTimeUtcTicks}"));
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
                        ToolTip = $"{item.Tooltip}\n(Left-click: Open • Right-click: Native Windows tray menu • Middle-click: Smart DE options • Drag to reorder/hide)",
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
                            FontSize = 13.75,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            IsHitTestVisible = false
                        };
                    }

                    bool didDrag = false;
                    bool pressed = false;
                    tile.MouseEnter += (_, _) => tile.Background = ThemeEngine.SurfaceHoverBrush;
                    tile.MouseLeave += (_, _) => { tile.Background = ThemeEngine.ChipBrush; pressed = false; };
                    tile.MouseLeftButtonDown += (_, e) =>
                    {
                        didDrag = false;
                        pressed = true;
                        _trayDragStart = e.GetPosition(this);
                    };
                    tile.MouseMove += (_, e) =>
                    {
                        if (pressed && e.LeftButton == System.Windows.Input.MouseButtonState.Pressed && !didDrag)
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
                        if (e.Data.GetDataPresent("GrouvyaTrayIcon"))
                        {
                            e.Handled = true;
                            TrayIconsPanel.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
                        }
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
                        pressed = false;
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
                    tile.PreviewMouseRightButtonUp += async (_, e) =>
                    {
                        e.Handled = true;
                        try
                        {
                            int barBottomPx = (int)Math.Ceiling((Top + ActualHeight) * (PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M22 ?? 1.0));
                            bool shown = await NativeTrayForwarderService.TryShowNativeContextMenuAsync(item, clickPt: null, minTopPx: barBottomPx);
                            if (!shown)
                                AppLog.Write($"Native tray menu was unavailable for '{item.Tooltip}' (PID {item.ProcessId}); no Smart DE menu was substituted.");
                        }
                        catch (Exception ex)
                        {
                            AppLog.Write($"Native tray menu failed for '{item.Tooltip}': {ex.GetType().Name}: {ex.Message}");
                        }
                    };
                    TrayIconsPanel.Children.Add(tile);
                }
            }
            catch (Exception ex) { AppLog.Write($"TopBar tray refresh failed: {ex.GetType().Name}: {ex.Message}"); }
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

        private List<TrayAppItem> VisibleTrayItems() =>
            TrayIconsPanel.Children.OfType<FrameworkElement>().Select(c => c.Tag).OfType<TrayAppItem>().ToList();

        // Membership in TrayIconOrder pins an icon to the bar, so only add the ones already shown.
        private void EnsureTrayOrderInitialized()
        {
            foreach (var t in VisibleTrayItems())
            {
                if (!ConfigService.Current.TrayIconOrder.Any(p => p.Equals(t.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                    ConfigService.Current.TrayIconOrder.Add(t.ExecutablePath);
            }
        }

        private void ReorderTrayIcon(string sourceExe, string targetExe)
        {
            var previousOrder = ConfigService.Current.TrayIconOrder.ToList();
            EnsureTrayOrderInitialized();
            var order = ConfigService.Current.TrayIconOrder;
            // Dropping an overflow icon onto a bar icon pins it there.
            ConfigService.Current.HiddenTrayIcons.RemoveAll(p => p.Equals(sourceExe, StringComparison.OrdinalIgnoreCase));
            if (!order.Contains(sourceExe, StringComparer.OrdinalIgnoreCase)) order.Add(sourceExe);
            int srcIdx = order.FindIndex(p => p.Equals(sourceExe, StringComparison.OrdinalIgnoreCase));
            int dstIdx = order.FindIndex(p => p.Equals(targetExe, StringComparison.OrdinalIgnoreCase));
            if (srcIdx < 0 || dstIdx < 0 || srcIdx == dstIdx) return;

            string item = order[srcIdx];
            order.RemoveAt(srcIdx);
            order.Insert(dstIdx, item);
            ConfigService.Save();
            _lastTraySignature = "";
            RefreshTrayIconsAsync();
            NotificationService.AddToast("Tray", "Tray icon order changed", "The new order is saved.", "Undo",
                () => RestoreTrayOrder(previousOrder));
        }

        private void MoveTrayIconByOffset(string exe, int delta)
        {
            // Step past hidden or stale entries to the neighbouring visible icon.
            var visible = VisibleTrayItems().Select(t => t.ExecutablePath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            int idx = visible.FindIndex(p => p.Equals(exe, StringComparison.OrdinalIgnoreCase));
            int newIdx = idx + delta;
            if (idx < 0 || newIdx < 0 || newIdx >= visible.Count) return;
            ReorderTrayIcon(exe, visible[newIdx]);
        }

        private void RestoreTrayOrder(List<string> previousOrder)
        {
            ConfigService.Current.TrayIconOrder = previousOrder.ToList();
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
            bool wasHidden = ConfigService.Current.HiddenTrayIcons.Any(p => p.Equals(exe, StringComparison.OrdinalIgnoreCase));
            var previousOrder = ConfigService.Current.TrayIconOrder.ToList();
            ConfigService.Current.HiddenTrayIcons.RemoveAll(p => p.Equals(exe, StringComparison.OrdinalIgnoreCase));
            if (hide)
            {
                ConfigService.Current.HiddenTrayIcons.Add(exe);
            }
            else if (!ConfigService.Current.TrayIconOrder.Any(p => p.Equals(exe, StringComparison.OrdinalIgnoreCase)))
            {
                // Keep icons that were only shown by the fallback selection.
                EnsureTrayOrderInitialized();
                if (!ConfigService.Current.TrayIconOrder.Any(p => p.Equals(exe, StringComparison.OrdinalIgnoreCase)))
                    ConfigService.Current.TrayIconOrder.Add(exe);
            }
            ConfigService.Save();
            _lastTraySignature = "";
            RefreshTrayIconsAsync();
            string name = _trayItems.FirstOrDefault(t => t.ExecutablePath.Equals(exe, StringComparison.OrdinalIgnoreCase))?.Tooltip
                          ?? Path.GetFileNameWithoutExtension(exe);
            NotificationService.AddToast("Tray", hide ? "Tray icon hidden" : "Tray icon restored", name, "Undo",
                () =>
                {
                    ConfigService.Current.HiddenTrayIcons.RemoveAll(p => p.Equals(exe, StringComparison.OrdinalIgnoreCase));
                    if (wasHidden) ConfigService.Current.HiddenTrayIcons.Add(exe);
                    RestoreTrayOrder(previousOrder);
                });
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
                e.Data.GetData("GrouvyaTrayIcon") is TrayAppItem dragged &&
                !VisibleTrayItems().Any(t => t.ExecutablePath.Equals(dragged.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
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
        private static async void ActivateTrayItem(TrayAppItem item)
        {
            try
            {
                if (!TrayAppControlService.IsItemIdentityCurrent(item))
                {
                    AppLog.Write($"Tray activation skipped stale process identity for {item.Name} (PID {item.ProcessId}, start {item.ProcessStartTimeUtcTicks}).");
                    return;
                }

                // The native tray callback is the app's intended default action
                // (restore a minimized-to-tray window, open its panel, etc.). Try
                // it before touching process window handles, which may point at a
                // hidden helper or tiny blank host window.
                bool nativeActivated = await Task.Run(() => NativeTrayForwarderService.TryInvokeNativeLeftClick(item));
                if (nativeActivated)
                    return;
                if (!TrayAppControlService.IsItemIdentityCurrent(item))
                {
                    AppLog.Write($"Tray activation aborted because {item.Name} exited during native tray matching (PID {item.ProcessId}).");
                    return;
                }

                if (Win32ShellService.IsUserFacingWindow(item.Hwnd, (uint)item.ProcessId))
                {
                    Win32ShellService.FocusWindow(item.Hwnd);
                    return;
                }
                if (item.Hwnd != IntPtr.Zero)
                    AppLog.Write($"Tray activation skipped non-user-facing HWND {item.Hwnd} for {item.Name} (PID {item.ProcessId}).");

                IntPtr found = await Task.Run(() => Win32ShellService.FindBestWindowForProcess(item.ProcessName, item.ProcessId));
                if (App.IsShuttingDown || !TrayAppControlService.IsItemIdentityCurrent(item)) return;
                if (Win32ShellService.IsUserFacingWindow(found, (uint)item.ProcessId))
                {
                    item.Hwnd = found;
                    Win32ShellService.FocusWindow(found);
                    return;
                }
                if (found != IntPtr.Zero)
                    AppLog.Write($"Tray activation rejected fallback HWND {found} for {item.Name} (PID {item.ProcessId}).");

                if (item.ProcessName.Equals("SecurityHealthSystray", StringComparison.OrdinalIgnoreCase))
                {
                    Win32ShellService.Launch("windowsdefender:");
                    return;
                }

                if (!string.IsNullOrEmpty(item.ExecutablePath))
                {
                    AppLog.Write($"Tray activation is launching {item.Name} because the native callback and a user-facing window were unavailable.");
                    Win32ShellService.Launch(item.ExecutablePath);
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"ActivateTrayItem failed for {item?.Name}: {ex}");
            }
        }

        private void ShowTrayItemContextMenu(TrayAppItem item, FrameworkElement anchor, bool fromOverflow)
        {
            var menu = new ContextMenu { PlacementTarget = anchor };

            var miNative = new MenuItem { Header = $"Open Native {item.Name} Tray Menu", Icon = EmptyStateCard.MakeIcon("fm-props.png") };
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

            var miOpen = new MenuItem { Header = $"Open / Focus {item.Name}", Icon = EmptyStateCard.MakeIcon("fm-target.png") };
            miOpen.Click += (_, _) =>
            {
                ActivateTrayItem(item);
                if (fromOverflow) _activeFlyout?.CloseSafe();
            };
            menu.Items.Add(miOpen);

            IntPtr liveHwnd = Win32ShellService.IsUserFacingWindow(item.Hwnd, (uint)item.ProcessId)
                ? item.Hwnd
                : Win32ShellService.FindBestWindowForProcess(item.ProcessName, item.ProcessId);
            if (Win32ShellService.IsUserFacingWindow(liveHwnd, (uint)item.ProcessId))
            {
                item.Hwnd = liveHwnd;
                var miMin = new MenuItem { Header = $"Minimize {item.Name}", Icon = EmptyStateCard.MakeIcon("fm-dock-left.png") };
                miMin.Click += (_, _) => Win32ShellService.MinimizeWindow(liveHwnd);
                menu.Items.Add(miMin);
            }

            menu.Items.Add(new Separator());

            if (!fromOverflow)
            {
                var miLeft = new MenuItem { Header = "Move Left", Icon = EmptyStateCard.MakeIcon("fm-arrow-left.png") };
                miLeft.Click += (_, _) => MoveTrayIconByOffset(item.ExecutablePath, -1);
                menu.Items.Add(miLeft);

                var miRight = new MenuItem { Header = "Move Right", Icon = EmptyStateCard.MakeIcon("fm-arrow-right.png") };
                miRight.Click += (_, _) => MoveTrayIconByOffset(item.ExecutablePath, +1);
                menu.Items.Add(miRight);
            }

            bool isHidden = ConfigService.Current.HiddenTrayIcons.Contains(item.ExecutablePath, StringComparer.OrdinalIgnoreCase);
            var miVis = new MenuItem { Header = isHidden ? "Show on Top Bar" : "Hide from Top Bar", Icon = EmptyStateCard.MakeIcon(isHidden ? "fm-preview.png" : "fm-eye-off.png") };
            miVis.Click += (_, _) =>
            {
                ToggleTrayIconHidden(item.ExecutablePath, hide: !isHidden);
                if (fromOverflow) _activeFlyout?.CloseSafe();
            };
            menu.Items.Add(miVis);

            menu.Items.Add(new Separator());
            if (!string.IsNullOrWhiteSpace(item.ExecutablePath))
            {
                var miLoc = new MenuItem { Header = "Open File Location", Icon = EmptyStateCard.MakeIcon("fm-folder.png") };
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
                    Icon = EmptyStateCard.MakeIcon("fm-shield.png"),
                    IsEnabled = false
                });
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(item.ExecutablePath) && File.Exists(item.ExecutablePath))
                {
                    var miRestart = new MenuItem { Header = $"Restart {item.Name}", Icon = EmptyStateCard.MakeIcon("fm-sync.png") };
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

                var miQuit = new MenuItem { Header = $"Quit {item.Name}", Icon = EmptyStateCard.MakeIcon("fm-exit.png") };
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
                    var ask = EmberMessageDialog.Show(
                        this,
                        $"{item.Name} didn't quit. Force kill it now?\n\nUnsaved work in {item.Name} will be lost.",
                        "Smart DE — Tray App Still Running",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "System tray", isDanger: true);
                    if (ask == MessageBoxResult.Yes)
                        ForceKillTrayApp(item, alreadyConfirmed: true);
                    break;
                case TrayAppControlService.QuitOutcome.Protected:
                    EmberMessageDialog.Show(this, $"{item.Name} is a protected system process and can't be quit from here.",
                        "Smart DE", MessageBoxButton.OK, MessageBoxImage.Information, origin: "System tray");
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
                var ask = EmberMessageDialog.Show(
                    this,
                    $"Force kill {item.Name}?\n\nUnsaved work in {item.Name} will be lost.",
                    "Smart DE — Force Kill",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "System tray", isDanger: true);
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

        private void ShowFlyout(UIElement content, double width, double rightMargin = 12, double maxHeight = 520)
        {
            if (_suppressFlyoutOpen) { _suppressFlyoutOpen = false; return; }
            _activeFlyout?.CloseSafe();
            _flyoutOwner = _pressedBarButton;
            _pressedBarButton = null;
            _activeFlyout = new QuickFlyoutWindow(content, width, maxHeight);
            double top = Math.Max(46, Win32ShellService.EffectiveTopBarHeightDip + 4);
            _activeFlyout.ShowNearTopRight(rightMargin, top);
        }

        private void ShowFlyoutLeft(UIElement content, double width, double left, double maxHeight = 520)
        {
            if (_suppressFlyoutOpen) { _suppressFlyoutOpen = false; return; }
            _activeFlyout?.CloseSafe();
            _flyoutOwner = _pressedBarButton;
            _pressedBarButton = null;
            _activeFlyout = new QuickFlyoutWindow(content, width, maxHeight);
            double top = Math.Max(46, Win32ShellService.EffectiveTopBarHeightDip + 4);
            _activeFlyout.ShowAt(left, top);
        }

        private void KeepFlyoutOpenForMenu(ContextMenu menu)
        {
            var flyout = _activeFlyout;
            if (flyout == null) return;
            flyout.SuppressCloseOnDeactivate = true;
            menu.Closed += (_, _) => flyout.SuppressCloseOnDeactivate = false;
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
            if (_wslControlWindow == null)
            {
                _wslControlWindow = new WslControlWindow();
                _wslControlWindow.Closed += (_, _) => _wslControlWindow = null;
            }
            double anchorX = 0;
            try
            {
                if (PresentationSource.FromVisual(BtnWslPill) != null)
                {
                    var pt = BtnWslPill.PointToScreen(new System.Windows.Point(0, 0));
                    double scaleX = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                    anchorX = pt.X / scaleX;
                }
            }
            catch { }
            _wslControlWindow.OpenAtTopBar(anchorX);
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
                FontSize = 14.375,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var themeCmb = new ComboBox { Margin = new Thickness(0, 0, 0, 8) };
            themeCmb.Items.Add("(Keep Current)");
            foreach (var k in ThemeEngine.Palettes.Keys) themeCmb.Items.Add(k);
            themeCmb.SelectedItem = ConfigService.Current.WorkspaceThemes.TryGetValue(_workspaceIndex, out var wt) ? wt : "(Keep Current)";
            stack.Children.Add(themeCmb);

            var row = new UniformGrid { Columns = 2 };
            row.Children.Add(MakeIconActionButton("Save Profile", "fm-save.png", () =>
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
            row.Children.Add(MakeIconActionButton("Workspace Overview (Thumbnails)", "fm-windows.png", () =>
            {
                _activeFlyout?.CloseSafe();
                var ov = new WorkspaceOverviewWindow(_workspaceIndex);
                ov.NewWorkspaceRequested += () => Dispatcher.BeginInvoke(() => BtnWsNew_Click(this, new RoutedEventArgs()));
                ov.WorkspaceSelected += ws =>
                {
                    int delta = ws - _workspaceIndex;
                    if (delta == 0) return;
                    ApplyWorkspaceThemeProfile(ws);
                    _workspaceIndex = ws;
                    TxtWorkspace.Text = GetWorkspaceLabel(_workspaceIndex);
                    RefreshWorkspaceIndicator(animate: true);
                    WorkspaceChanged?.Invoke(_workspaceIndex);
                    if (delta != 0)
                    {
                        int steps = Math.Abs(delta);
                        for (int s = 0; s < steps; s++)
                        {
                            if (delta > 0) Win32ShellService.SwitchWorkspaceRight();
                            else Win32ShellService.SwitchWorkspaceLeft();
                        }
                    }
                };
                UiAnimationHelper.AnimatePopIn(ov, 130);
                ov.Show();
                ov.Activate();
            }));
            row.Children.Add(MakeIconActionButton("Windows Task View", "fm-tile.png", () =>
            {
                _activeFlyout?.CloseSafe();
                Win32ShellService.OpenTaskView();
            }));
            row.Children.Add(MakeIconActionButton("Set WS Wallpaper...", "fm-palette.png", () =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = $"Select Wallpaper for {GetWorkspaceLabel(_workspaceIndex)}",
                    Filter = "Image Files|*.jpg;*.jpeg;*.png;*.bmp;*.webp|All Files|*.*"
                };
                bool? picked;
                if (_activeFlyout != null) _activeFlyout.SuppressCloseOnDeactivate = true;
                try { picked = dlg.ShowDialog(); }
                finally { if (_activeFlyout != null) _activeFlyout.SuppressCloseOnDeactivate = false; }
                if (picked == true && File.Exists(dlg.FileName))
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
                Text = "Workspace snapshots (non-minimized windows)",
                FontSize = 14.375,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 10, 0, 4)
            });
            stack.Children.Add(MakeIconActionButton("Save Current Layout", "fm-save.png", () =>
            {
                string snapName = string.IsNullOrWhiteSpace(nameBox.Text) ? $"Layout {ConfigService.Current.WorkspaceSnapshots.Count + 1}" : nameBox.Text.Trim();
                var entries = new List<SnapshotWindowEntry>();
                foreach (var w in Win32ShellService.GetOpenWindows(includeIcons: false))
                {
                    if (w.IsMinimized || string.IsNullOrWhiteSpace(w.ExecutablePath)) continue;
                    var bounds = Win32ShellService.GetWindowBounds(w.Hwnd);
                    if (bounds == null) continue;
                    entries.Add(new SnapshotWindowEntry
                    {
                        ProcessName = w.ProcessName,
                        ExecutablePath = w.ExecutablePath,
                        X = bounds.Value.X,
                        Y = bounds.Value.Y,
                        Width = bounds.Value.Width,
                        Height = bounds.Value.Height,
                        IsMaximized = w.IsMaximized,
                        Title = w.Title
                    });
                }
                if (entries.Count == 0)
                {
                    NotificationService.AddToast("Workspace", "Layout unchanged", "Open or restore a window before saving.");
                    return;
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

                var restoreBtn = MakeIconActionButton($"{snap.Name} ({snap.Windows.Count})", "fm-play.png", () =>
                {
                    _activeFlyout?.CloseSafe();
                    _ = WorkspaceLayoutService.RestoreAsync(snap);
                });
                Grid.SetColumn(restoreBtn, 0);

                var delBtn = MakeMiniFmIconButton("fm-trash.png", "Delete Snapshot", () =>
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

        private MiniMediaPlayerWindow? _miniPlayerWindow;

        private void BtnMediaPrev_Click(object sender, RoutedEventArgs e) => MediaService.PrevTrack();
        private void BtnMediaPlay_Click(object sender, RoutedEventArgs e)
        {
            MediaService.PlayPause();
            BtnMediaPlay.ToolTip = MediaService.GetNowPlayingLabel();
            var smtc = MediaService.GetCachedSmtc();
            ImgMediaPlay.Source = GetFmIcon(smtc.HasSession && smtc.IsPlaying ? "fm-pause.png" : "fm-play.png");
        }
        private void BtnMediaNext_Click(object sender, RoutedEventArgs e) => MediaService.NextTrack();

        private void BtnMediaInfo_Click(object sender, RoutedEventArgs e)
        {
            var info = MediaService.GetNowPlayingInfo();
            var smtc = MediaService.GetCachedSmtc();
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader("Now Playing"));

            var card = new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var artImg = new Image { Width = 48, Height = 48, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(artImg, BitmapScalingMode.HighQuality);
            var artBox = new Border { CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = artImg, Margin = new Thickness(0, 0, 10, 0) };
            row.Children.Add(artBox);
            var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleText = new TextBlock
            {
                FontSize = 16.25,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 66,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            var subText = new TextBlock
            {
                FontSize = 13.75,
                Foreground = ThemeEngine.TextSecondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            };
            meta.Children.Add(titleText);
            meta.Children.Add(subText);
            Button? playPauseBtn = null;
            void RefreshMediaCard()
            {
                var now = MediaService.GetNowPlayingInfo();
                var s = MediaService.GetCachedSmtc();
                bool has = s.HasSession;
                artImg.Source = has ? s.Thumbnail : now.Icon;
                artBox.Visibility = artImg.Source == null ? Visibility.Collapsed : Visibility.Visible;
                titleText.Text = now.Label;
                subText.Text = has ? string.Join(" • ", new[] { s.Artist, s.AlbumTitle, s.IsPlaying ? "" : "Paused" }.Where(x => !string.IsNullOrWhiteSpace(x))) : "";
                subText.Visibility = subText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                if (playPauseBtn != null)
                    SetIconActionButton(playPauseBtn, "Play/Pause", s.IsPlaying ? "fm-pause.png" : "fm-play.png", 13);
            }
            RefreshMediaCard();
            var mediaTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            mediaTimer.Tick += (_, _) => RefreshMediaCard();
            Action mediaChanged = () => Dispatcher.BeginInvoke(RefreshMediaCard);
            Grid.SetColumn(meta, 1);
            row.Children.Add(meta);
            card.Child = row;
            stack.Children.Add(card);

            var controls = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 8) };
            controls.Children.Add(MakeIconActionButton("Prev", "fm-prev.png", () => MediaService.PrevTrack()));
            playPauseBtn = MakeIconActionButton("Play/Pause", smtc.IsPlaying ? "fm-pause.png" : "fm-play.png", () => MediaService.PlayPause());
            controls.Children.Add(playPauseBtn);
            controls.Children.Add(MakeIconActionButton("Next", "fm-next.png", () => MediaService.NextTrack()));
            stack.Children.Add(controls);

            stack.Children.Add(MakeIconActionButton("Pop Out Mini Player", "fm-pip.png", () =>
            {
                _activeFlyout?.CloseSafe();
                if (_miniPlayerWindow == null || !_miniPlayerWindow.IsLoaded)
                {
                    _miniPlayerWindow = new MiniMediaPlayerWindow();
                    _miniPlayerWindow.Closed += (_, _) => _miniPlayerWindow = null;
                }
                if (_miniPlayerWindow.WindowState == WindowState.Minimized) _miniPlayerWindow.WindowState = WindowState.Normal;
                _miniPlayerWindow.Show();
                _miniPlayerWindow.Activate();
            }));

            if (info.HasMedia)
            {
                stack.Children.Add(MakeIconActionButton("Focus Media App", "fm-target.png", () =>
                {
                    _activeFlyout?.CloseSafe();
                    MediaService.TryFocusCurrent();
                }));
            }

            var pt = MediaPill.TransformToAncestor(this).Transform(new Point(0, 0));
            ShowFlyoutLeft(stack, 310, pt.X);
            if (_activeFlyout is { IsVisible: true } mediaFlyout)
            {
                MediaService.Changed += mediaChanged;
                mediaTimer.Start();
                mediaFlyout.Closed += (_, _) => { MediaService.Changed -= mediaChanged; mediaTimer.Stop(); };
            }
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
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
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

                infoStack.Children.Add(new TextBlock { Text = memText, FontSize = 13.75, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(0, 4, 0, 2) });
                if (!string.IsNullOrEmpty(_activeWindow.ExecutablePath))
                {
                    infoStack.Children.Add(new TextBlock { Text = _activeWindow.ExecutablePath, FontSize = 13.125, Foreground = ThemeEngine.TextSecondaryBrush, TextTrimming = TextTrimming.CharacterEllipsis });
                }

                var appOps = new UniformGrid { Columns = 3, Margin = new Thickness(0, 8, 0, 0) };
                var targetWin = _activeWindow;
                appOps.Children.Add(MakeIconActionButton("Minimize", "fm-dock-left.png", () => { Win32ShellService.MinimizeWindow(targetWin.Hwnd); _activeFlyout?.CloseSafe(); }));
                appOps.Children.Add(MakeIconActionButton("Maximize", "fm-windows.png", () => { Win32ShellService.MaximizeWindow(targetWin.Hwnd); _activeFlyout?.CloseSafe(); }));
                appOps.Children.Add(MakeIconActionButton("Close App", "fm-delete-perm.png", () => { Win32ShellService.CloseWindow(targetWin.Hwnd); _activeFlyout?.CloseSafe(); }));
                infoStack.Children.Add(appOps);

                bool isTop = Win32ShellService.IsWindowTopMost(targetWin.Hwnd);
                var winExtras = new UniformGrid { Columns = 4, Margin = new Thickness(0, 4, 0, 0) };
                winExtras.Children.Add(MakeIconActionButton(isTop ? "Unpin Top" : "Pin Top", "fm-pin.png", () => { Win32ShellService.ToggleAlwaysOnTop(targetWin.Hwnd); _activeFlyout?.CloseSafe(); }, 12));
                winExtras.Children.Add(MakeActionButton("100% Op.", () => { Win32ShellService.SetWindowOpacity(targetWin.Hwnd, 100); _activeFlyout?.CloseSafe(); }));
                winExtras.Children.Add(MakeActionButton("80% Op.", () => { Win32ShellService.SetWindowOpacity(targetWin.Hwnd, 80); _activeFlyout?.CloseSafe(); }));
                winExtras.Children.Add(MakeActionButton("60% Op.", () => { Win32ShellService.SetWindowOpacity(targetWin.Hwnd, 60); _activeFlyout?.CloseSafe(); }));
                infoStack.Children.Add(winExtras);

                var opSliderRow = new Grid { Margin = new Thickness(0, 6, 0, 2) };
                opSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                opSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                opSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                opSliderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                opSliderRow.Children.Add(new TextBlock { Text = "Opacity:", FontSize = 13.125, Foreground = ThemeEngine.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
                var opSlider = new Slider { Minimum = 30, Maximum = 100, Value = 100, VerticalAlignment = VerticalAlignment.Center };
                var opPct = new TextBlock { Text = "100%", FontSize = 13.125, Foreground = ThemeEngine.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, Width = 34, TextAlignment = TextAlignment.Right, Margin = new Thickness(4, 0, 0, 0) };
                opSlider.ValueChanged += (_, args) =>
                {
                    int pct = (int)Math.Round(args.NewValue);
                    opPct.Text = $"{pct}%";
                    Win32ShellService.SetWindowOpacity(targetWin.Hwnd, pct);
                };
                Grid.SetColumn(opSlider, 1);
                Grid.SetColumn(opPct, 2);
                var ghostBtn = MakeIconActionButton("Ghost", "fm-ghost.png", () =>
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
                snapOps.Children.Add(MakeIconActionButton("Snap 1/2 L", "fm-dock-left.png", () => { Win32ShellService.SnapWindowLeft(targetWin.Hwnd); _activeFlyout?.CloseSafe(); }, 12));
                snapOps.Children.Add(MakeIconActionButton("Snap 1/2 R", "fm-dock-right.png", () => { Win32ShellService.SnapWindowRight(targetWin.Hwnd); _activeFlyout?.CloseSafe(); }, 12));
                snapOps.Children.Add(MakeIconActionButton("Snap 1/3 L", "fm-dock-left.png", () => { Win32ShellService.SnapWindowZone(targetWin.Hwnd, 0, 0, 0.34, 1.0); _activeFlyout?.CloseSafe(); }, 12));
                snapOps.Children.Add(MakeIconActionButton("Snap 2/3 R", "fm-dock-right.png", () => { Win32ShellService.SnapWindowZone(targetWin.Hwnd, 0.34, 0, 0.66, 1.0); _activeFlyout?.CloseSafe(); }, 12));
                snapOps.Children.Add(MakeIconActionButton("Top-Left", "fm-tile.png", () => { Win32ShellService.SnapWindowZone(targetWin.Hwnd, 0, 0, 0.5, 0.5); _activeFlyout?.CloseSafe(); }, 12));
                snapOps.Children.Add(MakeIconActionButton("Top-Right", "fm-tile.png", () => { Win32ShellService.SnapWindowZone(targetWin.Hwnd, 0.5, 0, 0.5, 0.5); _activeFlyout?.CloseSafe(); }, 12));
                infoStack.Children.Add(snapOps);
                infoStack.Children.Add(MakeIconActionButton("Center Active Window (75%)", "fm-float.png", () =>
                {
                    Win32ShellService.SaveWindowBoundsSnapshot(Win32ShellService.GetOpenWindows(includeIcons: false));
                    Win32ShellService.SnapWindowZone(targetWin.Hwnd, 0.125, 0.10, 0.75, 0.80);
                    _activeFlyout?.CloseSafe();
                }));

                if (!string.IsNullOrEmpty(targetWin.ExecutablePath))
                {
                    infoStack.Children.Add(MakeIconActionButton("Open App Location", "fm-folder.png", () =>
                    {
                        Win32ShellService.Launch("explorer.exe", $"/select,\"{targetWin.ExecutablePath}\"");
                        _activeFlyout?.CloseSafe();
                    }));
                }
                infoStack.Children.Add(MakeIconActionButton("Save Rule for App (WS / Top)", "fm-pin.png", () =>
                {
                    string ruleProcess = WindowRulesService.NormalizeProcess(targetWin.ProcessName);
                    int ruleWorkspace = VirtualDesktopService.GetCurrentDesktopIndex();
                    if (ruleWorkspace <= 0) ruleWorkspace = _workspaceIndex;
                    ConfigService.Current.WindowRules.RemoveAll(r =>
                        WindowRulesService.NormalizeProcess(r.ProcessName).Equals(ruleProcess, StringComparison.OrdinalIgnoreCase));
                    ConfigService.Current.WindowRules.Add(new WindowRule
                    {
                        ProcessName = ruleProcess,
                        TargetWorkspace = ruleWorkspace,
                        AlwaysOnTop = Win32ShellService.IsWindowTopMost(targetWin.Hwnd),
                        OpacityPercent = 100
                    });
                    ConfigService.Save();
                    NotificationService.AddToast("Window Rules", "Rule Saved", $"{ruleProcess} → WS {ruleWorkspace}");
                    _activeFlyout?.CloseSafe();
                }));
                infoStack.Children.Add(MakeIconActionButton("Copy Window Info", "fm-copy.png", () =>
                {
                    string info = $"{targetWin.ProcessName} | PID {targetWin.ProcessId} | {targetWin.Title} | {targetWin.ExecutablePath}";
                    if (ClipboardService.CopyToClipboard(info))
                        NotificationService.AddToast("Window Info", "Copied", targetWin.ProcessName);
                    else
                        NotificationService.AddToast("Window Info", "Copy Failed", "The clipboard is in use by another app. Try again.");
                    _activeFlyout?.CloseSafe();
                }));
                infoStack.Children.Add(MakeIconActionButton("Focus Only This (Minimize Others)", "fm-target.png", () =>
                {
                    var all = Win32ShellService.GetOpenWindows(includeIcons: false);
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
            btnRow.Children.Add(MakeIconActionButton("Cascade Stack", "fm-windows.png", () =>
            {
                var wins = Win32ShellService.GetOpenWindows(includeIcons: false);
                Win32ShellService.SaveWindowBoundsSnapshot(wins);
                Win32ShellService.CascadeStackWindows(wins);
                _activeFlyout?.CloseSafe();
            }));
            btnRow.Children.Add(MakeIconActionButton("Tile Vertical", "fm-tile.png", () =>
            {
                var wins = Win32ShellService.GetOpenWindows(includeIcons: false);
                Win32ShellService.SaveWindowBoundsSnapshot(wins);
                Win32ShellService.TileWindowsVertical(wins);
                _activeFlyout?.CloseSafe();
            }));
            btnRow.Children.Add(MakeIconActionButton("50/50 Split Pair", "fm-split.png", () =>
            {
                var allWins = Win32ShellService.GetOpenWindows(includeIcons: false);
                Win32ShellService.SaveWindowBoundsSnapshot(allWins);
                var wins = allWins.Where(w => !w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                if (wins.Count >= 1) Win32ShellService.SnapWindowLeft(wins[0].Hwnd);
                if (wins.Count >= 2) Win32ShellService.SnapWindowRight(wins[1].Hwnd);
                _activeFlyout?.CloseSafe();
            }));
            btnRow.Children.Add(MakeIconActionButton("70/30 Focus Pair", "fm-split.png", () =>
            {
                var allWins = Win32ShellService.GetOpenWindows(includeIcons: false);
                Win32ShellService.SaveWindowBoundsSnapshot(allWins);
                var wins = allWins.Where(w => !w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                if (wins.Count >= 1) Win32ShellService.SnapWindowZone(wins[0].Hwnd, 0, 0, 0.70, 1.0);
                if (wins.Count >= 2) Win32ShellService.SnapWindowZone(wins[1].Hwnd, 0.70, 0, 0.30, 1.0);
                _activeFlyout?.CloseSafe();
            }));

            var privacyBtn = MakeIconActionButton(_privacyModeActive ? "Exit Privacy Mode" : "Privacy / Boss Mode", "fm-lock.png", () =>
            {
                TogglePrivacyMode();
                _activeFlyout?.CloseSafe();
            });
            privacyBtn.Margin = new Thickness(0, 0, 0, 6);
            stack.Children.Add(privacyBtn);

            if (Win32ShellService.HasGhostWindows)
            {
                var unghostBtn = MakeIconActionButton("Restore All Ghost Windows", "fm-restore.png", () =>
                {
                    Win32ShellService.RestoreAllGhostWindows();
                    _activeFlyout?.CloseSafe();
                });
                unghostBtn.Margin = new Thickness(0, 0, 0, 6);
                stack.Children.Add(unghostBtn);
            }

            if (ConfigService.Current.LastSessionApps.Count > 0)
            {
                var reopenBtn = MakeIconActionButton($"Reopen Last Session ({ConfigService.Current.LastSessionApps.Count} apps)", "fm-sync.png", () =>
                {
                    foreach (var exe in ConfigService.Current.LastSessionApps.ToList())
                        if (File.Exists(exe)) Win32ShellService.Launch(exe);
                    _activeFlyout?.CloseSafe();
                });
                reopenBtn.Margin = new Thickness(0, 0, 0, 6);
                stack.Children.Add(reopenBtn);
            }
            btnRow.Children.Add(MakeIconActionButton("Grid Stack", "fm-tile.png", () =>
            {
                var wins = Win32ShellService.GetOpenWindows(includeIcons: false);
                Win32ShellService.SaveWindowBoundsSnapshot(wins);
                Win32ShellService.TileWindowsGrid(wins);
                _activeFlyout?.CloseSafe();
            }));
            btnRow.Children.Add(MakeIconActionButton("Show Desktop", "fm-windows.png", () =>
            {
                Win32ShellService.MinimizeAllWindows();
                _activeFlyout?.CloseSafe();
            }));
            stack.Children.Add(btnRow);

            if (Win32ShellService.HasSavedArrangement)
            {
                var undoLayoutBtn = MakeIconActionButton("Undo Last Arrangement", "fm-restore.png", () =>
                {
                    int n = Win32ShellService.UndoLastArrangement();
                    NotificationService.AddToast("Window Manager", "Arrangement Restored", $"Restored {n} window(s).");
                    _activeFlyout?.CloseSafe();
                });
                undoLayoutBtn.Margin = new Thickness(0, 0, 0, 6);
                stack.Children.Add(undoLayoutBtn);
            }

            var windows = Win32ShellService.GetOpenWindows(includeIcons: false);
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
                ops.Children.Add(MakeMiniFmIconButton("fm-dock-left.png", "Snap Left", () => Win32ShellService.SnapWindowLeft(w.Hwnd)));
                ops.Children.Add(MakeMiniFmIconButton("fm-dock-right.png", "Snap Right", () => Win32ShellService.SnapWindowRight(w.Hwnd)));
                ops.Children.Add(MakeMiniFmIconButton("fm-kill.png", "Close", () =>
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
                winList.Children.Add(EmptyStateCard.Create("No open windows", "Open an app to arrange its windows.", "🪟"));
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
                stack.Children.Add(EmptyStateCard.Create("Forecast unavailable", "Check your connection and refresh the forecast.", "☁"));
            }
            else
            {
                var hero = new Border
                {
                    Background = ThemeEngine.InfoTintBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 12),
                    Padding = new Thickness(14, 12, 14, 12),
                    Margin = new Thickness(0, 0, 0, 10)
                };
                var heroGrid = new Grid();
                heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var heroIcon = EmptyStateCard.MakeIcon(EmptyStateCard.GetWeatherIconFile(snap.Condition, snap.IconGlyph), 36);
                heroIcon.Margin = new Thickness(0, 0, 12, 0);
                heroGrid.Children.Add(heroIcon);
                var tempTxt = new TextBlock
                {
                    Text = $"{WeatherService.ConvertTemp(snap.TempC):F0}{WeatherService.UnitSuffix}",
                    FontSize = 37.5,
                    FontWeight = FontWeights.Bold,
                    Foreground = ThemeEngine.TextBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 12, 0)
                };
                Grid.SetColumn(tempTxt, 1);
                heroGrid.Children.Add(tempTxt);
                var condStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                condStack.Children.Add(new TextBlock
                {
                    Text = snap.Condition,
                    FontSize = 16.875,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeEngine.TextBrush,
                    TextWrapping = TextWrapping.Wrap
                });
                condStack.Children.Add(new TextBlock
                {
                    Text = ConfigService.Current.WeatherUseFahrenheit ? "Fahrenheit (°F)" : "Celsius (°C)",
                    FontSize = 13.125,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                Grid.SetColumn(condStack, 2);
                heroGrid.Children.Add(condStack);
                hero.Child = heroGrid;
                stack.Children.Add(hero);

                var forecastStrip = new UniformGrid { Columns = Math.Max(1, Math.Min(5, snap.Forecast.Count)), Margin = new Thickness(0, 0, 0, 10) };
                foreach (var day in snap.Forecast.Take(5))
                {
                    var card = new Border
                    {
                        Background = ThemeEngine.SurfaceBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                        Padding = new Thickness(6, 8, 6, 8),
                        Margin = new Thickness(2)
                    };
                    var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                    sp.Children.Add(new TextBlock { Text = day.DateLabel, Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 13.125, HorizontalAlignment = HorizontalAlignment.Center });
                    var dayIcon = EmptyStateCard.MakeIcon(EmptyStateCard.GetWeatherIconFile(day.Condition), 22);
                    dayIcon.HorizontalAlignment = HorizontalAlignment.Center;
                    dayIcon.Margin = new Thickness(0, 5, 0, 2);
                    sp.Children.Add(dayIcon);
                    sp.Children.Add(new TextBlock { Text = $"{WeatherService.ConvertTemp(day.MaxTempC):F0}°", Foreground = ThemeEngine.AccentBrush, FontWeight = FontWeights.Bold, FontSize = 17.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 2) });
                    sp.Children.Add(new TextBlock { Text = $"{WeatherService.ConvertTemp(day.MinTempC):F0}°", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 13.125, HorizontalAlignment = HorizontalAlignment.Center });
                    sp.Children.Add(new TextBlock { Text = day.Condition, Foreground = ThemeEngine.TextBrush, FontSize = 11.875, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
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
                try
                {
                    ConfigService.Current.WeatherUseFahrenheit = !ConfigService.Current.WeatherUseFahrenheit;
                    ConfigService.Save();
                    await RefreshWeatherAsync();
                }
                catch (Exception ex) { AppLog.Write($"Weather unit toggle failed: {ex.Message}"); }
                finally { _activeFlyout?.CloseSafe(); }
            });
            unitBtn.Padding = new Thickness(8, 4, 8, 4);
            unitBtn.Margin = new Thickness(0, 0, 4, 0);
            var setCityBtn = MakeIconActionButton("Set", "fm-check.png", async () =>
            {
                try
                {
                    ConfigService.Current.WeatherCity = cityTb.Text.Trim();
                    ConfigService.Save();
                    await RefreshWeatherAsync();
                }
                catch (Exception ex) { AppLog.Write($"Weather set city failed: {ex.Message}"); }
                finally { _activeFlyout?.CloseSafe(); }
            });
            setCityBtn.Padding = new Thickness(8, 4, 8, 4);
            Grid.SetColumn(unitBtn, 1);
            Grid.SetColumn(setCityBtn, 2);
            cityRow.Children.Add(cityTb);
            cityRow.Children.Add(unitBtn);
            cityRow.Children.Add(setCityBtn);
            stack.Children.Add(cityRow);

            stack.Children.Add(MakeIconActionButton("Refresh Forecast", "fm-sync.png", async () =>
            {
                try { await RefreshWeatherAsync(); }
                catch (Exception ex) { AppLog.Write($"Weather refresh failed: {ex.Message}"); }
                finally { _activeFlyout?.CloseSafe(); }
            }));

            var pt = BtnWeather.TransformToAncestor(this).Transform(new Point(0, 0));
            ShowFlyoutLeft(stack, 330, pt.X - 110);
        }

        private IntPtr _pasteTarget;

        private void RememberPasteTarget()
        {
            IntPtr fg = Win32ShellService.GetForegroundWindowHandle();
            if (fg == IntPtr.Zero || fg == new System.Windows.Interop.WindowInteropHelper(this).Handle) return;
            if (_activeFlyout != null && fg == new System.Windows.Interop.WindowInteropHelper(_activeFlyout).Handle) return;
            _pasteTarget = fg;
        }

        private static string ClipboardPayload(string text, bool isPinned) =>
            isPinned ? ClipboardService.ExpandSnippetVariables(text) : text;

        private void BtnClipboard_Click(object sender, RoutedEventArgs e)
        {
            RememberPasteTarget();
            var stack = new StackPanel();
            var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            header.Children.Add(MakeIconLabel("Clipboard history", "fm-copy.png", 16, 8));
            header.Children.Add(new TextBlock
            {
                Text = HotkeyService.IsDisabledBinding(ConfigService.Current.Hotkeys.Clipboard) ? ""
                    : (ConfigService.Current.Hotkeys.Clipboard ?? "").Replace("+", " + "),
                FontSize = 14.375,
                Foreground = ThemeEngine.TextSecondaryBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            });
            var plainBtn = MakeIconActionButton("Plain text", "fm-copy.png", () =>
            {
                try
                {
                    if (ClipboardService.IsCurrentContentPrivate())
                        NotificationService.AddToast("Clipboard", "Protected content", "The app that copied this marked it as private, so it was left unchanged.");
                    else if (Clipboard.ContainsText())
                    {
                        string plain = Clipboard.GetText().Trim();
                        if (ClipboardService.CopyToClipboard(plain))
                            NotificationService.AddToast("Clipboard", "Formatting Stripped", "Plain text ready to paste.");
                    }
                }
                catch { NotificationService.AddToast("Clipboard", "Clipboard busy", "Another app is using the clipboard. Try again."); }
                _activeFlyout?.CloseSafe();
            });
            plainBtn.Padding = new Thickness(10, 5, 10, 5);
            plainBtn.HorizontalAlignment = HorizontalAlignment.Left;
            var exportBtn = MakeIconActionButton("Export", "fm-save.png", () =>
            {
                try
                {
                    string outPath = ScreenshotOverlayWindow.GetUniqueCapturePath(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"Clipboard-{DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)}", ".txt");
                    var lines = new List<string> { $"Smart DE Clipboard Export ({DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)})", "" };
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
                    NotificationService.AddToast("Clipboard", "History exported", Path.GetFileName(outPath));
                }
                catch (Exception ex) { NotificationService.AddToast("Clipboard", "Export failed", ex.Message); }
                _activeFlyout?.CloseSafe();
            });
            exportBtn.Padding = new Thickness(12, 5, 12, 5);
            exportBtn.Margin = new Thickness(0, 0, 6, 0);
            var clearBtn = MakeIconActionButton("Clear", "fm-trash.png", () => { ClipboardService.ClearHistory(); _activeFlyout?.CloseSafe(); });
            clearBtn.Padding = new Thickness(12, 5, 12, 5);
            stack.Children.Add(header);

            var qrContainer = new Border
            {
                Background = Brushes.White,
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            var qrImg = new Image { Width = 156, Height = 156 };
            qrContainer.Child = qrImg;
            stack.Children.Add(qrContainer);

            var scroll = new ScrollViewer { MaxHeight = 500, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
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
                        Text = "PINNED",
                        FontSize = 13.75,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemeEngine.AccentBrush,
                        Margin = new Thickness(2, 2, 0, 6)
                    });
                    foreach (var pText in pinned)
                    {
                        list.Children.Add(BuildClipboardRow(pText, null, "Pinned", true, qrContainer, qrImg));
                    }
                }

                var history = ClipboardService.GetHistory()
                    .Where(entry => string.IsNullOrEmpty(q) || entry.Text.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (pinned.Count > 0 && history.Count > 0)
                {
                    list.Children.Add(new TextBlock
                    {
                        Text = "RECENT",
                        FontSize = 13.75,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        Margin = new Thickness(2, 8, 0, 6)
                    });
                }
                foreach (var entry in history)
                {
                    list.Children.Add(BuildClipboardRow(entry.Text, entry.Image, entry.CopiedAt.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), ClipboardService.IsPinned(entry.Text), qrContainer, qrImg));
                }
                if (history.Count == 0 && pinned.Count == 0)
                {
                    list.Children.Add(q.Length > 0
                        ? EmptyStateCard.Create("No matches", "Nothing in the clipboard history matches this filter.", "📋")
                        : EmptyStateCard.Create("Clipboard history is empty", "Copy text or an image to see it here.", "📋"));
                }
            }

            searchBox.TextChanged += (_, _) => PopulateClipboard(searchBox.Text);
            bool clipClosed = false;
            Action liveRefresh = () => Dispatcher.BeginInvoke(() => { if (!clipClosed) PopulateClipboard(searchBox.Text); });
            PopulateClipboard("");
            scroll.Content = list;
            stack.Children.Add(scroll);
            stack.Children.Add(new Border { Height = 1, Background = ThemeEngine.BorderBrush, Margin = new Thickness(0, 8, 0, 8) });
            var clipFooter = new Grid();
            clipFooter.Children.Add(plainBtn);
            var clipRight = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            clipRight.Children.Add(exportBtn);
            clipRight.Children.Add(clearBtn);
            clipFooter.Children.Add(clipRight);
            stack.Children.Add(clipFooter);
            ShowFlyout(stack, 589, 80, maxHeight: 680);
            if (_activeFlyout is { IsVisible: true } clipFlyout)
            {
                ClipboardService.HistoryChanged += liveRefresh;
                clipFlyout.Closed += (_, _) => { clipClosed = true; ClipboardService.HistoryChanged -= liveRefresh; };
            }
        }

        private UIElement BuildClipboardRow(string text, BitmapSource? img, string sub, bool isPinned, Border qrContainer, Image qrImg)
        {
            var card = new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                Margin = new Thickness(0, 0, 0, 6),
                ClipToBounds = true
            };
            var cardOuter = new Grid();
            cardOuter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cardOuter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (isPinned)
            {
                cardOuter.Children.Add(new Border
                {
                    Width = 4,
                    Background = ThemeEngine.AccentBrush,
                    CornerRadius = new CornerRadius(2, 0, 0, 2)
                });
            }
            var cardStack = new StackPanel { Margin = new Thickness(isPinned ? 10 : 12, 8, 12, 8) };
            Grid.SetColumn(cardStack, 1);
            cardOuter.Children.Add(cardStack);
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cardStack.Children.Add(row);

            Border? inlineQr = null;
            Image? inlineQrImg = null;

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
                sp.Children.Add(new Image { Source = img, Width = 140, Height = 96, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 12, 0) });
                sp.Children.Add(new TextBlock { Text = $"{text}\n({sub})", Foreground = ThemeEngine.TextBrush, FontSize = 14.375, VerticalAlignment = VerticalAlignment.Center });
                mainBtn.Content = sp;
                mainBtn.Click += (_, _) =>
                {
                    if (!ClipboardService.CopyImageToClipboard(img))
                        NotificationService.AddToast("Clipboard", "Copy failed", "Another app is using the clipboard. Try again.");
                    _activeFlyout?.CloseSafe();
                };

                var ocrBtn = MakeActionButton("", async () =>
                {
                    var ocrFlyout = _activeFlyout;
                    try
                    {
                        string extracted = await OcrService.ExtractTextFromImageAsync(img);
                        if (!string.IsNullOrWhiteSpace(extracted))
                        {
                            if (ClipboardService.CopyToClipboard(extracted))
                                NotificationService.AddToast("Clipboard OCR", "Copied to clipboard", extracted.Length > 80 ? extracted[..80] + "…" : extracted);
                            else
                                NotificationService.AddToast("Clipboard OCR", "Copy failed", "Another app is using the clipboard. Try again.");
                        }
                        else
                        {
                            NotificationService.AddToast("Clipboard OCR", "No text detected", "Try a clearer screenshot.");
                        }
                    }
                    catch (Exception ex)
                    {
                        NotificationService.AddToast("Clipboard OCR", "Extraction failed", ex.Message);
                    }
                    finally
                    {
                        ocrFlyout?.CloseSafe();
                    }
                });
                var ocrRow = new StackPanel { Orientation = Orientation.Horizontal };
                var ocrIcon = new Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-ocr.png")), Width = 13, Height = 13, Margin = new Thickness(0, 0, 5, 0) };
                RenderOptions.SetBitmapScalingMode(ocrIcon, BitmapScalingMode.HighQuality);
                ocrRow.Children.Add(ocrIcon);
                ocrRow.Children.Add(new TextBlock { Text = "Extract text", VerticalAlignment = VerticalAlignment.Center });
                ocrBtn.Content = ocrRow;
                ocrBtn.Padding = new Thickness(8, 3, 8, 3);
                ocrBtn.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(ocrBtn, 1);
                row.Children.Add(ocrBtn);
            }
            else
            {
                string preview = ClipboardService.Preview(text, 70);
                var contentPanel = new DockPanel { LastChildFill = true };
                string trimmed = text.Trim();
                if (trimmed.Length <= 9 && System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8}|[0-9A-Fa-f]{3})$"))
                {
                    string swatch = trimmed.Length == 4 ? $"#{trimmed[1]}{trimmed[1]}{trimmed[2]}{trimmed[2]}{trimmed[3]}{trimmed[3]}" : trimmed;
                    try
                    {
                        contentPanel.Children.Add(new Border
                        {
                            Width = 18,
                            Height = 18,
                            CornerRadius = new CornerRadius(4),
                            Background = ThemeEngine.BrushFromHex(swatch),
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
                    var urlImg = EmptyStateCard.MakeIcon("fm-globe.png", 13);
                    urlImg.Margin = new Thickness(0, 0, 6, 0);
                    contentPanel.Children.Add(urlImg);
                }
                contentPanel.Children.Add(new TextBlock { Text = $"{preview}\n({sub}  •  {text.Length} chars)", Foreground = ThemeEngine.TextBrush, FontSize = 14.375, TextWrapping = TextWrapping.Wrap });
                mainBtn.Content = contentPanel;
                mainBtn.Click += (_, _) =>
                {
                    if (!ClipboardService.CopyToClipboard(ClipboardPayload(text, isPinned)))
                        NotificationService.AddToast("Clipboard", "Copy failed", "Another app is using the clipboard. Try again.");
                    _activeFlyout?.CloseSafe();
                };
            }
            Grid.SetColumn(mainBtn, 0);
            row.Children.Add(mainBtn);

            if (img == null)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                var pasteBtn = MakeIconActionButton("", "fm-run.png", () =>
                {
                    bool copied = ClipboardService.CopyToClipboard(ClipboardPayload(text, isPinned));
                    IntPtr target = _pasteTarget;
                    _activeFlyout?.CloseSafe();
                    if (!copied)
                    {
                        NotificationService.AddToast("Clipboard", "Clipboard busy", "Nothing was pasted. Try again.");
                        return;
                    }
                    if (target != IntPtr.Zero) Win32ShellService.FocusWindow(target);
                    else Win32ShellService.RestoreFocus(target);
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        await System.Threading.Tasks.Task.Delay(120);
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            IntPtr fg = Win32ShellService.GetForegroundWindowHandle();
                            if (fg == IntPtr.Zero || fg == new System.Windows.Interop.WindowInteropHelper(this).Handle) return;
                            Win32ShellService.SendPasteShortcut();
                        });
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
                    void AddTx(string title, Func<string, string> fn, string iconFile)
                    {
                        var mi = new MenuItem { Header = title, Icon = EmptyStateCard.MakeIcon(iconFile) };
                        mi.Click += (_, _) =>
                        {
                            string? result = null;
                            try { result = fn(text); }
                            catch (Exception ex) { NotificationService.AddToast("Clipboard", $"{title} failed", ex.Message); }
                            if (result != null && !ClipboardService.CopyToClipboard(result))
                                NotificationService.AddToast("Clipboard", "Copy failed", "Another app is using the clipboard. Try again.");
                            _activeFlyout?.CloseSafe();
                        };
                        m.Items.Add(mi);
                    }
                    AddTx("UPPERCASE", s => s.ToUpperInvariant(), "fm-rename.png");
                    AddTx("lowercase", s => s.ToLowerInvariant(), "fm-rename.png");
                    AddTx("Title Case", s => System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(s.ToLower()), "fm-rename.png");
                    AddTx("Trim Whitespace", s => s.Trim(), "fm-crop.png");
                    AddTx("URL Encode", Uri.EscapeDataString, "fm-globe.png");
                    AddTx("URL Decode", Uri.UnescapeDataString, "fm-globe.png");
                    AddTx("Pretty JSON", s =>
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(s);
                        return System.Text.Json.JsonSerializer.Serialize(doc, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                    }, "fm-code.png");
                    AddTx("Base64 Decode", s =>
                    {
                        return new System.Text.UTF8Encoding(false, true).GetString(Convert.FromBase64String(s.Trim()));
                    }, "fm-hash.png");
                    txBtn.ContextMenu = m;
                    m.PlacementTarget = txBtn;
                    m.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                    KeepFlyoutOpenForMenu(m);
                    m.IsOpen = true;
                };
                actions.Children.Add(txBtn);
                string trimmedUrl = text.Trim();
                if (trimmedUrl.Length <= 4096 && !trimmedUrl.Any(char.IsWhiteSpace) &&
                    Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var parsedUrl) &&
                    (parsedUrl.Scheme == Uri.UriSchemeHttp || parsedUrl.Scheme == Uri.UriSchemeHttps))
                {
                    var openUrlBtn = MakeIconActionButton("", "fm-globe.png", () =>
                    {
                        try { using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(parsedUrl.AbsoluteUri) { UseShellExecute = true }); } catch { }
                        _activeFlyout?.CloseSafe();
                    });
                    openUrlBtn.Padding = new Thickness(6, 3, 6, 3);
                    openUrlBtn.Margin = new Thickness(0, 0, 3, 0);
                    openUrlBtn.ToolTip = "Open URL in Browser";
                    actions.Children.Add(openUrlBtn);
                }

                var pinBtn = MakeIconActionButton(isPinned ? "Unpin" : "Pin", "fm-pin.png", () =>
                {
                    ClipboardService.TogglePin(text); // HistoryChanged refreshes the open list.
                });
                pinBtn.Padding = new Thickness(6, 3, 6, 3);
                pinBtn.Margin = new Thickness(0, 0, 4, 0);
                actions.Children.Add(pinBtn);

                var qrBtn = MakeIconActionButton("QR", "fm-qr.png", () =>
                {
                    if (inlineQr == null || inlineQrImg == null)
                    {
                        inlineQrImg = new Image { Width = 160, Height = 160 };
                        inlineQr = new Border
                        {
                            Background = Brushes.White,
                            CornerRadius = new CornerRadius(9),
                            Padding = new Thickness(10),
                            Margin = new Thickness(0, 10, 0, 4),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Visibility = Visibility.Collapsed,
                            Child = inlineQrImg
                        };
                        cardStack.Children.Add(inlineQr);
                    }
                    if (inlineQr.Visibility == Visibility.Visible)
                    {
                        inlineQr.Visibility = Visibility.Collapsed;
                        return;
                    }
                    var qr = QrCodeHelper.GenerateQr(text, 160);
                    if (qr != null)
                    {
                        inlineQrImg.Source = qr;
                        inlineQr.Visibility = Visibility.Visible;
                    }
                    else NotificationService.AddToast("QR Generator", "Text too long", QrCodeHelper.LengthHint);
                });
                qrBtn.Padding = new Thickness(8, 3, 8, 3);
                actions.Children.Add(qrBtn);

                Grid.SetColumn(actions, 1);
                row.Children.Add(actions);
            }

            card.Child = cardOuter;
            return card;
        }

        private void BtnClock_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader(DateTime.Now.ToString("dddd, MMMM dd, yyyy")));

            var liveClock = new TextBlock
            {
                Text = DateTime.Now.ToString("HH:mm:ss"),
                FontSize = 30,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.AccentBrush,
                Margin = new Thickness(0, 0, 0, 8)
            };
            stack.Children.Add(liveClock);

            var cal = new Calendar
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = Brushes.Transparent,
                SelectedDate = DateTime.Today
            };
            stack.Children.Add(cal);

            var utcNow = DateTime.UtcNow;
            var worldList = new StackPanel { Margin = new Thickness(0, 8, 0, 8) };
            (string Label, string TzId, int FallbackOffset)[] zones =
            {
                ("UTC", "UTC", 0),
                ("London", "GMT Standard Time", 0),
                ("New York", "Eastern Standard Time", -5),
                ("Tokyo", "Tokyo Standard Time", 9)
            };
            var monoWorld = TryFindResource("MonoFont") as FontFamily ?? new FontFamily("IBM Plex Mono, Cascadia Mono, Consolas");
            foreach (var z in zones)
            {
                DateTime zTime;
                try { zTime = TimeZoneInfo.ConvertTimeFromUtc(utcNow, TimeZoneInfo.FindSystemTimeZoneById(z.TzId)); }
                catch { zTime = utcNow.AddHours(z.FallbackOffset); }
                var capturedTime = zTime;
                string capturedLbl = z.Label;
                var rowBtn = new Button
                {
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 7, 12, 7),
                    Margin = new Thickness(0, 0, 0, 4),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Content = new Grid
                    {
                        Children =
                        {
                            new TextBlock { Text = capturedLbl, FontSize = 15.625, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center },
                            new TextBlock { Text = capturedTime.ToString("HH:mm"), FontFamily = monoWorld, FontSize = 16.25, Foreground = ThemeEngine.AccentBrush, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center }
                        }
                    }
                };
                rowBtn.Click += (_, _) =>
                {
                    string stamp = $"{capturedLbl}: {capturedTime:yyyy-MM-dd HH:mm}";
                    if (ClipboardService.CopyToClipboard(stamp))
                        NotificationService.AddToast("World Clock", "Time Copied", $"{capturedLbl} {capturedTime:HH:mm}");
                    else
                        NotificationService.AddToast("World Clock", "Copy Failed", "The clipboard is in use by another app. Try again.");
                };
                worldList.Children.Add(rowBtn);
            }
            stack.Children.Add(worldList);

            // Pomodoro Focus Timer Card
            var focusCard = new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 8, 0, 8)
            };
            var focusStack = new StackPanel();
            var focusHeader = new Grid();
            var focusStatus = new TextBlock
            {
                Text = $"Focus Timer ({FocusTimerService.StatusLabel})",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            var focusClock = new TextBlock
            {
                Text = FocusTimerService.FormatRemaining(),
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.AccentBrush,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            focusHeader.Children.Add(focusStatus);
            focusHeader.Children.Add(focusClock);
            focusStack.Children.Add(focusHeader);

            var presetRow = new UniformGrid { Columns = 3, Margin = new Thickness(0, 6, 0, 4) };
            presetRow.Children.Add(MakeIconActionButton("25 / 5m", "fm-timer.png", () => FocusTimerService.Configure(25, 5), 12));
            presetRow.Children.Add(MakeIconActionButton("50 / 10m", "fm-timer.png", () => FocusTimerService.Configure(50, 10), 12));
            presetRow.Children.Add(MakeIconActionButton("15m Quick", "fm-timer.png", () => FocusTimerService.Configure(15, 3), 12));
            focusStack.Children.Add(presetRow);

            var cdRow = new UniformGrid { Columns = 4, Margin = new Thickness(0, 2, 0, 4) };
            cdRow.Children.Add(MakeIconActionButton("5m", "fm-timer.png", () => { StartCountdown(5); _activeFlyout?.CloseSafe(); }, 12));
            cdRow.Children.Add(MakeIconActionButton("10m", "fm-timer.png", () => { StartCountdown(10); _activeFlyout?.CloseSafe(); }, 12));
            cdRow.Children.Add(MakeIconActionButton("30m", "fm-timer.png", () => { StartCountdown(30); _activeFlyout?.CloseSafe(); }, 12));
            cdRow.Children.Add(MakeIconActionButton("Stop", "fm-stop.png", () => { StartCountdown(0); _activeFlyout?.CloseSafe(); }, 12));
            focusStack.Children.Add(cdRow);

            var ambRow = new UniformGrid { Columns = 4, Margin = new Thickness(0, 2, 0, 4) };
            var refreshAmbient = FillAmbientRow(ambRow, new Thickness(2));
            focusStack.Children.Add(ambRow);

            Action refreshFocus = () => { };
            var ctrlRow = new UniformGrid { Columns = 2, Margin = new Thickness(0, 2, 0, 4) };
            bool shownRunning = FocusTimerService.IsRunning;
            var btnToggle = MakeIconActionButton(shownRunning ? "Pause" : "Start Focus", shownRunning ? "fm-pause.png" : "fm-play.png", () =>
            {
                if (FocusTimerService.IsRunning) FocusTimerService.Pause();
                else FocusTimerService.StartOrResume();
                refreshFocus();
            }, 13);
            ctrlRow.Children.Add(btnToggle);
            ctrlRow.Children.Add(MakeIconActionButton("Reset", "fm-restore.png", () => { FocusTimerService.Reset(); refreshFocus(); }, 13));
            focusStack.Children.Add(ctrlRow);

            var chkDnd = new CheckBox
            {
                Content = "Silence notifications (DND) while focusing",
                IsChecked = ConfigService.Current.SyncDndWithPomodoro,
                Foreground = ThemeEngine.TextSecondaryBrush,
                FontSize = 13.75,
                Margin = new Thickness(0, 2, 0, 0)
            };
            chkDnd.Checked += (_, _) => { ConfigService.Current.SyncDndWithPomodoro = true; ConfigService.Save(); FocusTimerService.SyncDnd(); };
            chkDnd.Unchecked += (_, _) => { ConfigService.Current.SyncDndWithPomodoro = false; ConfigService.Save(); FocusTimerService.SyncDnd(); };
            focusStack.Children.Add(chkDnd);

            focusCard.Child = focusStack;
            stack.Children.Add(focusCard);

            // Quick Reminders for selected date
            var remHeader = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 4) };
            var remIcon = EmptyStateCard.MakeIcon("fm-bell.png", 13);
            remIcon.Margin = new Thickness(0, 0, 6, 0);
            remHeader.Children.Add(remIcon);
            remHeader.Children.Add(new TextBlock
            {
                Text = "Reminders",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(remHeader);

            var remListPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
            void RebuildReminders()
            {
                remListPanel.Children.Clear();
                string dateKey = FocusTimerService.DateKey(cal.SelectedDate ?? DateTime.Today);
                var items = ConfigService.Current.Reminders.Where(r => r.Date == dateKey).ToList();
                if (items.Count == 0)
                {
                    remListPanel.Children.Add(EmptyStateCard.Create($"No reminders for {dateKey}", "Add a reminder below for this day.", "📅", new Thickness(0, 4, 0, 4)));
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
                        FontSize = 14.375
                    };
                    chk.Checked += (_, _) => { item.Done = true; ConfigService.Save(); RebuildReminders(); };
                    chk.Unchecked += (_, _) => { item.Done = false; ConfigService.Save(); RebuildReminders(); };
                    Grid.SetColumn(chk, 0);
                    rGrid.Children.Add(chk);

                    var delBtn = new Button
                    {
                        Content = EmptyStateCard.MakeIcon("fm-trash.png", 11),
                        Background = Brushes.Transparent,
                        Foreground = ThemeEngine.DangerBrush,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(6, 2, 6, 2),
                        ToolTip = "Delete reminder",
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
            void AddReminder()
            {
                if (string.IsNullOrWhiteSpace(remBox.Text)) return;
                var reminder = new ReminderItem
                {
                    Title = remBox.Text.Trim(),
                    Date = FocusTimerService.DateKey(cal.SelectedDate ?? DateTime.Today)
                };
                ConfigService.Current.Reminders.Add(reminder);
                FocusTimerService.MarkReminderSeen(reminder);
                ConfigService.Save();
                remBox.Clear();
                RebuildReminders();
            }
            remBox.KeyDown += (_, e) =>
            {
                if (e.Key != System.Windows.Input.Key.Enter) return;
                e.Handled = true;
                AddReminder();
            };
            var addBtn = MakeIconActionButton("Add", "fm-rename.png", AddReminder);
            Grid.SetColumn(addBtn, 1);
            addRow.Children.Add(addBtn);
            stack.Children.Add(addRow);

            refreshFocus = () =>
            {
                focusStatus.Text = $"Focus Timer ({FocusTimerService.StatusLabel})";
                focusClock.Text = FocusTimerService.FormatRemaining();
                refreshAmbient();
                if (shownRunning == FocusTimerService.IsRunning) return;
                shownRunning = FocusTimerService.IsRunning;
                SetIconActionButton(btnToggle, shownRunning ? "Pause" : "Start Focus", shownRunning ? "fm-pause.png" : "fm-play.png", 13);
            };
            var flyoutClockTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            flyoutClockTimer.Tick += (_, _) =>
            {
                liveClock.Text = DateTime.Now.ToString("HH:mm:ss");
                refreshFocus();
            };
            var pt = BtnClock.TransformToAncestor(this).Transform(new Point(0, 0));
            ShowFlyoutLeft(stack, 520, pt.X - 100, maxHeight: 660);
            if (_activeFlyout != null)
            {
                flyoutClockTimer.Start();
                _activeFlyout.Closed += (_, _) => flyoutClockTimer.Stop();
            }
        }

        private void BtnTray_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader($"Windows System Tray ({_trayItems.Count}) — Drag to Top Bar"));

            var bulkRow = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 6) };
            bulkRow.Children.Add(MakeIconActionButton("Show All on Top Bar", "fm-preview.png", () =>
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
            bulkRow.Children.Add(MakeIconActionButton("Hide All from Top Bar", "fm-eye-off.png", () =>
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
            var trayGrid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 2, 0, 4) };
            foreach (var item in _trayItems.ToList())
            {
                bool isHidden = hidden.Contains(item.ExecutablePath);
                var tile = new Border
                {
                    Width = 76,
                    Height = 64,
                    Margin = new Thickness(3),
                    Padding = new Thickness(4, 6, 4, 4),
                    CornerRadius = new CornerRadius(9),
                    Opacity = isHidden ? 0.45 : 1.0,
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = $"{item.Tooltip}\nLeft-click: Open • Right-click: Native menu • Middle-click: Smart DE options • Drag to Top Bar"
                };
                var ts = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
                var img = new Image
                {
                    Source = item.Icon ?? ColorfulIconHelper.GetAppLogo(),
                    Width = 28,
                    Height = 28,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 4)
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                ts.Children.Add(img);
                ts.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(item.Tooltip) ? Path.GetFileNameWithoutExtension(item.ExecutablePath) : item.Tooltip.Replace("\r", " ").Replace("\n", " "),
                    FontSize = 11.875,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 66,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                tile.Child = ts;

                Point dragStart = default;
                bool didDrag = false;
                var capItem = item;
                tile.MouseEnter += (_, _) => tile.Background = ThemeEngine.SurfaceHoverBrush;
                tile.MouseLeave += (_, _) => tile.Background = ThemeEngine.SurfaceBrush;
                tile.MouseLeftButtonDown += (_, args) => { didDrag = false; dragStart = args.GetPosition(tile); };
                tile.MouseMove += (_, args) =>
                {
                    if (args.LeftButton == System.Windows.Input.MouseButtonState.Pressed && !didDrag)
                    {
                        var pos = args.GetPosition(tile);
                        if (Math.Abs(pos.X - dragStart.X) > 6 || Math.Abs(pos.Y - dragStart.Y) > 6)
                        {
                            didDrag = true;
                            var data = new DataObject();
                            data.SetData("GrouvyaTrayIcon", capItem);
                            DragDrop.DoDragDrop(tile, data, DragDropEffects.Move);
                        }
                    }
                };
                tile.MouseLeftButtonUp += (_, args) =>
                {
                    args.Handled = true;
                    if (!didDrag) { ActivateTrayItem(capItem); _activeFlyout?.CloseSafe(); }
                    didDrag = false;
                };
                tile.MouseDown += (_, args) =>
                {
                    if (args.ChangedButton == System.Windows.Input.MouseButton.Middle)
                    {
                        args.Handled = true;
                        ShowTrayItemContextMenu(capItem, tile, fromOverflow: true);
                    }
                };
                tile.PreviewMouseRightButtonUp += async (_, args) =>
                {
                    args.Handled = true;
                    try
                    {
                        var clickPt = NativeTrayForwarderService.GetCurrentCursorPos();
                        int barBottomPx = (int)Math.Ceiling((Top + ActualHeight) * (PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M22 ?? 1.0));
                        _activeFlyout?.CloseSafe();
                        await NativeTrayForwarderService.TryShowNativeContextMenuAsync(capItem, clickPt: clickPt, minTopPx: barBottomPx);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Write($"Native tray menu failed for '{capItem.Tooltip}': {ex.GetType().Name}: {ex.Message}");
                    }
                };
                trayGrid.Children.Add(tile);
            }
            if (_trayItems.Count == 0)
            {
                list.Children.Add(EmptyStateCard.Create("No active tray apps detected", "Apps with tray icons will appear here.", "⚙"));
            }
            else
            {
                list.Children.Add(trayGrid);
            }
            scroll.Content = list;
            stack.Children.Add(scroll);

            stack.Children.Add(new Separator { Margin = new Thickness(0, 6, 0, 6) });
            stack.Children.Add(MakeIconActionButton("Taskbar Tray Settings", "fm-props.png", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:taskbar");
                _activeFlyout?.CloseSafe();
            }));
            ShowFlyout(stack, 355, 180);
        }

        private void BtnUsb_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader("Removable Drives & Plugged Devices"));

            var scroll = new ScrollViewer { MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var content = new StackPanel();
            content.Children.Add(new TextBlock
            {
                Text = "Scanning removable drives & USB devices…",
                Foreground = ThemeEngine.TextSecondaryBrush,
                FontSize = 14.375,
                Margin = new Thickness(2, 4, 0, 8)
            });
            scroll.Content = content;
            stack.Children.Add(scroll);

            stack.Children.Add(new Separator { Margin = new Thickness(0, 6, 0, 6) });
            var footer = new UniformGrid { Columns = 2 };
            footer.Children.Add(MakeIconActionButton("Device Manager", "fm-cpu.png", () =>
            {
                Win32ShellService.Launch("devmgmt.msc");
                _activeFlyout?.CloseSafe();
            }));
            footer.Children.Add(MakeIconActionButton("USB & Devices Settings", "fm-props.png", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:usb");
                _activeFlyout?.CloseSafe();
            }));
            stack.Children.Add(footer);

            bool usbPanelAlive = true;
            ShowFlyout(stack, 380, 140);
            if (_activeFlyout != null)
                _activeFlyout.Closed += (_, _) => usbPanelAlive = false;

            string usbSignature = "";
            bool usbLoading = false;
            void LoadUsbPanel()
            {
            if (usbLoading) return;
            usbLoading = true;
            _ = Task.Run(() =>
            {
                try
                {
                var drives = DeviceService.GetRemovableDrives();
                var usbDevices = DeviceService.GetPluggedUsbDevices();
                string signature = string.Join("|", drives.Select(d => d.DriveLetter)) + "#" + string.Join("|", usbDevices.Select(d => d.InstanceId));
                Dispatcher.BeginInvoke(() =>
                {
                    usbLoading = false;
                    if (!usbPanelAlive) return;
                    if (signature == usbSignature && content.Children.Count > 0) return;
                    usbSignature = signature;
                    content.Children.Clear();

                    content.Children.Add(new TextBlock
                    {
                        Text = $"Drives ({drives.Count})",
                        FontSize = 14.375,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemeEngine.AccentBrush,
                        Margin = new Thickness(0, 2, 0, 4)
                    });

                    if (drives.Count == 0)
                    {
                        content.Children.Add(EmptyStateCard.Create("No removable drives connected", "Insert a removable drive to see it here.", "⏏", new Thickness(0, 2, 0, 8)));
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
                                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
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
                                FontSize = 13.75,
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
                            btns.Children.Add(MakeIconActionButton("Open", "fm-folder.png", () =>
                            {
                                DeviceService.OpenDriveContent(dl);
                                _activeFlyout?.CloseSafe();
                            }, 13));
                            btns.Children.Add(MakeIconActionButton("Copy Path", "fm-copy.png", () =>
                            {
                                if (ClipboardService.CopyToClipboard(dl))
                                    NotificationService.AddToast("Drives", "Drive Path Copied", dl);
                                else
                                    NotificationService.AddToast("Drives", "Copy Failed", "The clipboard is in use by another app. Try again.");
                            }, 13));
                            btns.Children.Add(MakeIconActionButton("Eject", "fm-eject.png", async () =>
                            {
                                try
                                {
                                    _activeFlyout?.CloseSafe();
                                    var (ok, msg) = await Task.Run(() => DeviceService.SafelyRemoveDrive(dl));
                                    UpdateDeviceCountBadgeAsync();
                                    string title = !ok ? "Cannot Remove" : msg.StartsWith("Eject requested", StringComparison.Ordinal) ? "Eject Requested" : "Safe to Remove";
                                    NotificationService.AddToast("Drives", title, msg);
                                }
                                catch (Exception ex)
                                {
                                    NotificationService.AddToast("Drives", "Eject Failed", ex.Message);
                                }
                            }));
                            sp.Children.Add(btns);
                            card.Child = sp;
                            content.Children.Add(card);
                        }
                    }

                    content.Children.Add(new TextBlock
                    {
                        Text = $"Plugged-in USB Hardware ({usbDevices.Count})",
                        FontSize = 14.375,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemeEngine.AccentBrush,
                        Margin = new Thickness(0, 8, 0, 4)
                    });

                    if (usbDevices.Count == 0)
                    {
                        content.Children.Add(EmptyStateCard.Create("No external USB devices detected", "Check the device connection.", "🔌", new Thickness(0, 2, 0, 6)));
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
                                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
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
                                FontSize = 15,
                                Foreground = ThemeEngine.TextBrush,
                                TextTrimming = TextTrimming.CharacterEllipsis
                            });
                            info.Children.Add(new TextBlock
                            {
                                Text = dev.Category + (dev.IsRemovable ? " • Ejectable" : ""),
                                FontSize = 13.125,
                                Foreground = ThemeEngine.TextSecondaryBrush
                            });
                            Grid.SetColumn(info, 0);
                            g.Children.Add(info);

                            if (dev.IsRemovable)
                            {
                                string instanceId = dev.InstanceId;
                                var ejectBtn = MakeIconActionButton("Safely Remove", "fm-eject.png", async () =>
                                {
                                    try
                                    {
                                        _activeFlyout?.CloseSafe();
                                        var (ok, msg) = await Task.Run(() => DeviceService.SafelyEjectByInstanceId(instanceId));
                                        UpdateDeviceCountBadgeAsync();
                                        NotificationService.AddToast("USB hardware", ok ? "Hardware removed" : "Cannot remove device", msg);
                                    }
                                    catch (Exception ex)
                                    {
                                        NotificationService.AddToast("USB Hardware", "Eject Failed", ex.Message);
                                    }
                                });
                                ejectBtn.Padding = new Thickness(8, 4, 8, 4);
                                Grid.SetColumn(ejectBtn, 1);
                                g.Children.Add(ejectBtn);
                            }

                            card.Child = g;
                            content.Children.Add(card);
                        }
                    }
                });
                }
                catch
                {
                    Dispatcher.BeginInvoke(() => usbLoading = false);
                }
            });
            }

            LoadUsbPanel();
            var usbRefresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            usbRefresh.Tick += (_, _) =>
            {
                if (!usbPanelAlive) { usbRefresh.Stop(); return; }
                LoadUsbPanel();
            };
            usbRefresh.Start();
            if (_activeFlyout != null)
                _activeFlyout.Closed += (_, _) => usbRefresh.Stop();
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
            stack.Children.Add(MakeIconActionButton("Language Settings", "fm-keyboard.png", () =>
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
                FontSize = 14.375,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            root.Children.Add(statusText);
            root.Children.Add(subText);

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
            var resolveAttempted = new HashSet<(string Kind, ulong Address)>();
            int discoveryGeneration = 0;
            static string AddressKey(string kind, ulong address) => $"{kind}:{address:X12}";

            // 19.8.6: discovery merging. Watcher sightings arrive with a
            // DeviceInformation and key the dictionary by its Id;
            // advertisement / classic-inquiry sightings know only an
            // address and start as address-only entries, upgraded in
            // place once the address resolves to a DeviceInformation.
            void UpsertDevice(BtDevice dev)
            {
                if (dev.Address != 0 && dev.Info != null)
                    devices.Remove(AddressKey(dev.Kind, dev.Address));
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
                            _ = Dispatcher.BeginInvoke(() =>
                            {
                                if (!panelAlive || !devices.TryGetValue(dev.Id, out var current) || current != dev) return;
                                if (dev.Address != 0) devices.Remove(AddressKey(dev.Kind, dev.Address));
                                Render();
                            });
                        });
                    }
                }
            }

            bool AddAddressEntry(ulong address, string name, string kind, string source, bool isPaired = false)
            {
                if (address == 0 || devices.Values.Any(d => d.Kind == kind && d.Address == address && d.Info != null))
                    return false;
                string key = AddressKey(kind, address);
                if (devices.TryGetValue(key, out var existing))
                {
                    if (existing.Name == name && (!isPaired || existing.IsPaired)) return false;
                    if (!string.IsNullOrWhiteSpace(name)) existing.Name = name;
                    existing.IsPaired |= isPaired;
                    return true;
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
                BluetoothWinRtService.LogDiscovery($"Discovery: '{name}' ({kind}) found via {source} (address-only entry; resolving its DeviceInformation in the background).");
                return true;
            }

            async System.Threading.Tasks.Task<BtDevice?> EnsureResolvedAsync(BtDevice dev)
            {
                if (dev.Info != null) return dev;
                int generation = discoveryGeneration;
                var resolved = dev.Kind == "LE"
                    ? await BluetoothWinRtService.ResolveLeAsync(dev.Address, dev.Name, dev.Source)
                    : await BluetoothWinRtService.ResolveClassicAsync(dev.Address, dev.Name, dev.Source);
                if (resolved == null || generation != discoveryGeneration || !panelAlive) return null;
                if (panelAlive)
                {
                    devices.Remove(dev.Id);
                    UpsertDevice(resolved);
                }
                return resolved;
            }

            async System.Threading.Tasks.Task ResolveInBackgroundAsync(ulong address, string name, string kind, string source)
            {
                if (!resolveAttempted.Add((kind, address))) return;
                int generation = discoveryGeneration;
                var resolved = kind == "LE"
                    ? await BluetoothWinRtService.ResolveLeAsync(address, name, source)
                    : await BluetoothWinRtService.ResolveClassicAsync(address, name, source);
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!panelAlive || generation != discoveryGeneration || resolved == null) return;
                    UpsertDevice(resolved);
                    Render();
                });
            }

            async System.Threading.Tasks.Task RunInquiryAsync()
            {
                if (inquiryRunning || !RadioOn()) return;
                inquiryRunning = true;
                int generation = discoveryGeneration;
                try
                {
                    // Classic Win32 inquiry (bluetoothapis): no WinRT
                    // permission surface, finds discoverable classic
                    // devices (phones etc.). BLOCKS for ~7 s, so it
                    // runs off the UI thread.
                    var found = await System.Threading.Tasks.Task.Run(() => BluetoothService.ScanNearby(6));
                    if (!panelAlive || generation != discoveryGeneration) return;
                    BluetoothWinRtService.LogDiscovery($"Classic inquiry finished: {found.Count} device(s) returned.");
                    foreach (var d in found)
                    {
                        if (string.IsNullOrWhiteSpace(d.Name)) continue;
                        if (AddAddressEntry(d.Address, d.Name, "Classic", "Classic inquiry", d.Authenticated))
                            _ = ResolveInBackgroundAsync(d.Address, d.Name, "Classic", "Classic inquiry");
                    }
                    Render();
                }
                catch (Exception ex)
                {
                    BluetoothWinRtService.LogDiscovery($"Classic inquiry failed: {ex.Message}");
                }
                finally
                {
                    inquiryRunning = false;
                    if (RadioOn() && generation != discoveryGeneration) _ = RunInquiryAsync();
                }
            }

            void StartSession()
            {
                try
                {
                    var active = session = new BluetoothWinRtService.WatcherSession();
                    session.DeviceSeen += dev => Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive || session != active) return;
                        UpsertDevice(dev);
                        Render();
                    });
                    session.DeviceGone += id => Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive || session != active) return;
                        if (devices.Remove(id, out var removed))
                        {
                            resolveAttempted.Remove((removed.Kind, removed.Address));
                            Render();
                        }
                    });
                    session.EnumerationDone += () => Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive || session != active) return;
                        enumerationsDone++;
                        Render();
                    });
                    session.AdvertisementSeen += (addr, name) => Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive || session != active) return;
                        if (!AddAddressEntry(addr, name, "LE", "LE advertisement")) return;
                        _ = ResolveInBackgroundAsync(addr, name, "LE", "LE advertisement");
                        Render();
                    });
                    session.AccessIssue += detail => Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive || session != active) return;
                        accessIssue = detail;
                        Render();
                    });
                    session.Start();
                }
                catch (Exception)
                {
                    hint = "Bluetooth discovery could not be started on this PC.";
                    session?.Dispose();
                    session = null;
                }
            }

            bool RadioOn() => panelAlive && btRadio?.State == Windows.Devices.Radios.RadioState.On;

            void SyncDiscovery(bool restart = false)
            {
                bool on = RadioOn();
                if (!restart && on == (session != null)) return;
                ++discoveryGeneration;
                var previous = session;
                session = null;
                try { previous?.Dispose(); } catch { }
                devices.Clear();
                resolveAttempted.Clear();
                enumerationsDone = 0;
                accessIssue = null;
                if (!on) return;
                StartSession();
                _ = RunInquiryAsync();
            }

            void RadioChanged(Windows.Devices.Radios.Radio sender, object args)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (!panelAlive || sender != btRadio) return;
                    SyncDiscovery();
                    Render();
                });
            }

            void ObserveRadio(Windows.Devices.Radios.Radio? radio)
            {
                if (!panelAlive) return;
                if (btRadio != null) btRadio.StateChanged -= RadioChanged;
                btRadio = radio;
                radioLoaded = true;
                if (btRadio != null) btRadio.StateChanged += RadioChanged;
                SyncDiscovery();
            }

            void Rescan()
            {
                SyncDiscovery(restart: true);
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
                    FontSize = 13.75
                };
                b.Click += (_, _) => onClick();
                return b;
            }

            Button MakeSmallIconButton(string text, string fileName, Action onClick)
            {
                var b = MakeSmallButton("", onClick);
                b.Content = MakeIconLabel(text, fileName, 12, 5);
                return b;
            }

            string? ShowPinPrompt(string deviceName)
            {
                bool classic = ThemeEngine.IsClassicRetroMode;
                var prompt = new Window
                {
                    Title = "Bluetooth pairing PIN",
                    Width = 420,
                    SizeToContent = SizeToContent.Height,
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    Topmost = true,
                    Owner = this
                };
                ContentAwareWindowHelper.Attach(prompt);
                var card = new Border
                {
                    Background = ThemeEngine.PanelBgBrush,
                    BorderBrush = classic ? ThemeEngine.TextBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(classic ? 2 : 1),
                    CornerRadius = new CornerRadius(classic ? 0 : 14),
                    Padding = new Thickness(22),
                    Margin = new Thickness(14),
                    Effect = classic ? ThemeEngine.CreateClassicShadowEffect() : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 8, Opacity = 0.42 }
                };
                var stack = new StackPanel();
                var hdr = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                hdr.Children.Add(new TextBlock { Text = "Bluetooth pairing PIN", FontSize = 21.25, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush });
                var closeX = EmptyStateCard.MakeIcon("fm-close.png", 12);
                closeX.HorizontalAlignment = HorizontalAlignment.Right;
                closeX.VerticalAlignment = VerticalAlignment.Center;
                closeX.Cursor = System.Windows.Input.Cursors.Hand;
                closeX.ToolTip = "Close";
                closeX.MouseLeftButtonUp += (_, _) => { prompt.DialogResult = false; };
                hdr.Children.Add(closeX);
                stack.Children.Add(hdr);
                stack.Children.Add(new TextBlock
                {
                    Text = $"\"{deviceName}\" asks for a pairing PIN. Enter the PIN shown on the device (common defaults: 0000 or 1234).",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    FontSize = 15.625,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 12)
                });
                var pinBox = new TextBox
                {
                    Margin = new Thickness(0, 0, 0, 16),
                    Padding = new Thickness(10, 7, 10, 7),
                    Background = ThemeEngine.InputBrush,
                    Foreground = ThemeEngine.TextBrush,
                    CaretBrush = ThemeEngine.TextBrush,
                    BorderBrush = ThemeEngine.BorderBrush
                };
                stack.Children.Add(pinBox);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                string? result = null;
                var cancelBtn = new Button { MinWidth = 96, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, IsCancel = true };
                {
                    var cSp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                    var cImg = EmptyStateCard.MakeIcon("fm-close.png", 11); cImg.Margin = new Thickness(0, 0, 5, 0);
                    cSp.Children.Add(cImg); cSp.Children.Add(new TextBlock { Text = "Cancel", VerticalAlignment = VerticalAlignment.Center });
                    cancelBtn.Content = cSp;
                }
                cancelBtn.Click += (_, _) => { prompt.DialogResult = false; };
                var okBtn = new Button { MinWidth = 96, Padding = new Thickness(14, 7, 14, 7), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderBrush = ThemeEngine.AccentBrush, BorderThickness = new Thickness(1), FontWeight = FontWeights.SemiBold, Cursor = System.Windows.Input.Cursors.Hand, IsDefault = true };
                {
                    var oSp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                    var oImg = EmptyStateCard.MakeIcon("fm-bluetooth.png", 12); oImg.Margin = new Thickness(0, 0, 5, 0);
                    oSp.Children.Add(oImg); oSp.Children.Add(new TextBlock { Text = "Pair", VerticalAlignment = VerticalAlignment.Center });
                    okBtn.Content = oSp;
                }
                okBtn.Click += (_, _) => { result = pinBox.Text; prompt.DialogResult = true; };
                buttons.Children.Add(cancelBtn);
                buttons.Children.Add(okBtn);
                stack.Children.Add(buttons);
                card.Child = stack;
                prompt.Content = card;
                prompt.MouseLeftButtonDown += (_, ev) => { if (ev.ButtonState == System.Windows.Input.MouseButtonState.Pressed) try { prompt.DragMove(); } catch { } };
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
                    var radioBtn = MakeIconActionButton(on ? "On — tap to turn off" : "Off — tap to turn on", "fm-power.png", async () =>
                    {
                        if (busy) return;
                        busy = true;
                        try
                        {
                            string res = await BluetoothWinRtService.SetBluetoothRadioAsync(!on);
                            hint = res == "ok" ? null : res;
                            ObserveRadio(await BluetoothWinRtService.GetBluetoothRadioAsync());
                        }
                        catch (Exception ex)
                        {
                            hint = $"Radio toggle failed: {ex.Message}";
                        }
                        finally
                        {
                            busy = false;
                            Render();
                        }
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
                        FontSize = 14.375,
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
                        FontSize = 14.375,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(2, 0, 0, 4)
                    });
                    listPanel.Children.Add(MakeIconActionButton("Open Bluetooth app permissions", "fm-lock.png", () =>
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
                       FontSize = 13.75,
                       FontWeight = FontWeights.SemiBold,
                       Foreground = ThemeEngine.TextSecondaryBrush,
                       VerticalAlignment = VerticalAlignment.Center
                   });
                   var rescanBtn = MakeSmallIconButton("Rescan", "fm-sync.png", () => Rescan());
                   Grid.SetColumn(rescanBtn, 1);
                   devicesHeader.Children.Add(rescanBtn);
                   listPanel.Children.Add(devicesHeader);

                    var sorted = devices.Values
                        .OrderByDescending(d => d.IsPaired)
                        .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                        .ToList();
                    if (sorted.Count == 0)
                    {
                        bool done = enumerationsDone >= watcherTotal;
                        listPanel.Children.Add(EmptyStateCard.Create(
                            done ? "No devices found yet" : "Scanning…",
                            done ? "Put your device in pairing mode and try again." : "Looking for nearby and paired Bluetooth devices.",
                            "🔎",
                            new Thickness(0, 4, 0, 6)));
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
                            FontSize = 13.125,
                            Foreground = captured.IsConnected ? ThemeEngine.AccentBrush : ThemeEngine.TextSecondaryBrush
                        });
                        rowGrid.Children.Add(nameStack);

                        var btnStack = new StackPanel { Orientation = Orientation.Horizontal };
                        if (!captured.IsPaired)
                        {
                            var pairBtn = MakeSmallIconButton("Pair", "fm-bluetooth.png", async () =>
                            {
                                if (busy) return;
                                busy = true; Render();
                                try
                                {
                                    var target = await EnsureResolvedAsync(captured);
                                    if (target == null)
                                    {
                                        hint = $"\"{captured.Name}\" did not answer, so it cannot be paired yet. Keep it in pairing mode and tap Rescan.";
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
                                    Func<string, Task<bool>> confirmPin = pin =>
                                    {
                                        var tcs = new TaskCompletionSource<bool>();
                                        Dispatcher.BeginInvoke(() =>
                                        {
                                            try
                                            {
                                                if (!panelAlive) { tcs.TrySetResult(false); return; }
                                                if (_activeFlyout != null) _activeFlyout.SuppressCloseOnDeactivate = true;
                                                try
                                                {
                                                    tcs.TrySetResult(EmberMessageDialog.Show(
                                                        $"Does '{captured.Name}' display the pairing PIN:\n\n{pin}\n\nOnly click Yes if the codes match.",
                                                        "Confirm Bluetooth Pairing PIN",
                                                        MessageBoxButton.YesNo,
                                                        MessageBoxImage.Question,
                                                        origin: "Bluetooth") == MessageBoxResult.Yes);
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
                                            catch { tcs.TrySetResult(false); }
                                        });
                                        return tcs.Task;
                                    };
                                    string res = await BluetoothWinRtService.PairAsync(target, pinProvider, confirmPin);
                                    hint = res == "ok" ? null : res;
                                    if (res == "ok")
                                    {
                                        target.IsPaired = true;
                                        NotificationService.AddToast("Bluetooth", "Paired", target.Name);
                                        await BluetoothWinRtService.RefreshConnectionStateAsync(target);
                                    }
                                }
                                catch (Exception ex) { hint = $"Pairing failed: {ex.Message}"; }
                                finally { busy = false; Render(); }
                            });
                            pairBtn.IsEnabled = !busy;
                            btnStack.Children.Add(pairBtn);
                        }
                        else
                        {
                            if (captured.IsConnected)
                            {
                                var disconnectBtn = MakeSmallIconButton("Disconnect", "fm-exit.png", async () =>
                                {
                                    if (busy) return;
                                    busy = true; Render();
                                    try
                                    {
                                        var target = await EnsureResolvedAsync(captured);
                                        if (target == null)
                                        {
                                            hint = $"\"{captured.Name}\" did not answer. Tap Rescan and try again.";
                                            return;
                                        }
                                        string res = await BluetoothWinRtService.DisconnectAsync(target);
                                        hint = res == "ok" ? null : res;
                                        if (res == "ok")
                                        {
                                            target.IsConnected = false;
                                            NotificationService.AddToast("Bluetooth", "Disconnected", captured.Name);
                                        }
                                    }
                                    catch (Exception ex) { hint = $"Disconnect failed: {ex.Message}"; }
                                    finally { busy = false; Render(); }
                                });
                                disconnectBtn.IsEnabled = !busy;
                                btnStack.Children.Add(disconnectBtn);
                            }
                            else
                            {
                                var connectBtn = MakeSmallIconButton("Connect", "fm-bluetooth.png", async () =>
                                {
                                    if (busy) return;
                                    busy = true; Render();
                                    try
                                    {
                                        var target = await EnsureResolvedAsync(captured);
                                        if (target == null)
                                        {
                                            hint = $"\"{captured.Name}\" did not answer, so it cannot be connected yet. Keep it nearby and tap Rescan.";
                                            return;
                                        }
                                        string res = await BluetoothWinRtService.ConnectAsync(target);
                                        hint = res == "ok" ? null : res;
                                        if (res == "ok")
                                        {
                                            target.IsConnected = true;
                                            NotificationService.AddToast("Bluetooth", "Connected", captured.Name);
                                        }
                                    }
                                    catch (Exception ex) { hint = $"Connect failed: {ex.Message}"; }
                                    finally { busy = false; Render(); }
                                });
                                connectBtn.IsEnabled = !busy;
                                btnStack.Children.Add(connectBtn);
                            }
                            var unpairBtn = MakeSmallIconButton("Unpair", "fm-trash.png", async () =>
                            {
                                if (busy) return;
                                busy = true; Render();
                                try
                                {
                                    var target = await EnsureResolvedAsync(captured);
                                    if (target == null)
                                    {
                                        hint = $"\"{captured.Name}\" did not answer, so it cannot be unpaired yet. Keep it nearby and tap Rescan.";
                                        return;
                                    }
                                    string res = await BluetoothWinRtService.UnpairAsync(target);
                                    hint = res == "ok" ? null : res;
                                    if (res == "ok")
                                    {
                                        target.IsPaired = false;
                                        target.IsConnected = false;
                                        NotificationService.AddToast("Bluetooth", "Unpaired", captured.Name);
                                    }
                                }
                                catch (Exception ex) { hint = $"Unpair failed: {ex.Message}"; }
                                finally { busy = false; Render(); }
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

            root.Children.Add(MakeIconActionButton("Open Bluetooth Settings", "fm-bluetooth.png", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:bluetooth");
                _activeFlyout?.CloseSafe();
            }));

            // Watcher updates carry no connection state, so poll paired devices while the panel is open.
            var statePoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            bool polling = false;
            statePoll.Tick += async (_, _) =>
            {
                if (polling || busy || !panelAlive || btRadio?.State != Windows.Devices.Radios.RadioState.On) return;
                polling = true;
                try
                {
                    int generation = discoveryGeneration;
                    var paired = devices.Values.Where(d => d.IsPaired && d.Info != null).Select(d => (Dev: d, Was: d.IsConnected)).ToList();
                    if (paired.Count == 0) return;
                    await System.Threading.Tasks.Task.Run(() => System.Threading.Tasks.Task.WhenAll(
                        paired.Select(p => BluetoothWinRtService.RefreshConnectionStateAsync(p.Dev))));
                    if (panelAlive && !busy && generation == discoveryGeneration && paired.Any(p => p.Dev.IsConnected != p.Was))
                        Render();
                }
                catch (Exception ex) { AppLog.Write($"Bluetooth state refresh failed: {ex.Message}"); }
                finally { polling = false; }
            };

            ShowFlyout(root, 330, 90);
            if (_activeFlyout != null)
            {
                statePoll.Start();
                _activeFlyout.Closed += (_, _) =>
                {
                    statePoll.Stop();
                    panelAlive = false;
                    if (btRadio != null) btRadio.StateChanged -= RadioChanged;
                    try { session?.Dispose(); } catch { }
                    session = null;
                };
            }

            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                var radio = await BluetoothWinRtService.GetBluetoothRadioAsync();
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (!panelAlive) return;
                    ObserveRadio(radio);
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
                FontSize = 14.375,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            root.Children.Add(statusText);
            root.Children.Add(subText);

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
            PasswordBox? nativeWifiPassword = null;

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
                    FontSize = 13.75,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    Margin = new Thickness(2, 8, 0, 4)
                });
                var diagIpVal = new TextBlock { Text = "Checking…", FontSize = 15.625, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.AccentBrush, HorizontalAlignment = HorizontalAlignment.Right };
                var diagPingVal = new TextBlock { Text = "Waiting…", FontSize = 15.625, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextSecondaryBrush, HorizontalAlignment = HorizontalAlignment.Right };
                var diagBar = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = ThemeEngine.AccentBrush, HorizontalAlignment = HorizontalAlignment.Left, Width = 110 };
                var diagTrack = new Border
                {
                    Height = 5,
                    CornerRadius = new CornerRadius(2.5),
                    Background = ThemeEngine.BorderBrush,
                    Margin = new Thickness(0, 10, 0, 0),
                    Child = diagBar
                };
                var diagCardStack = new StackPanel();
                var diagIpRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                diagIpRow.Children.Add(new TextBlock { Text = "Public IP", FontSize = 15, Foreground = ThemeEngine.TextSecondaryBrush });
                diagIpRow.Children.Add(diagIpVal);
                var diagPingRow = new Grid();
                diagPingRow.Children.Add(new TextBlock { Text = "Ping  /  1.1.1.1", FontSize = 15, Foreground = ThemeEngine.TextSecondaryBrush });
                diagPingRow.Children.Add(diagPingVal);
                diagCardStack.Children.Add(diagIpRow);
                diagCardStack.Children.Add(diagPingRow);
                diagCardStack.Children.Add(diagTrack);
                var diagCard = new Border
                {
                    Background = ThemeEngine.InputBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                    Padding = new Thickness(14, 12, 14, 12),
                    Margin = new Thickness(0, 6, 0, 6),
                    Visibility = Visibility.Collapsed,
                    Child = diagCardStack
                };

                Button? ipCheckBtn = null;
                ipCheckBtn = MakeIconActionButton("Check public IP", "fm-globe.png", async () =>
                {
                    diagCard.Visibility = Visibility.Visible;
                    diagIpVal.Text = "Checking…";
                    diagIpVal.Foreground = ThemeEngine.AccentBrush;
                    diagPingVal.Text = "Waiting…";
                    diagPingVal.Foreground = ThemeEngine.TextSecondaryBrush;
                    diagBar.Background = ThemeEngine.AccentBrush;
                    diagBar.Width = 110;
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
                    {
                        diagIpVal.Text = pubIp;
                        diagIpVal.Foreground = pubIp == "unavailable" ? ThemeEngine.DangerBrush : ThemeEngine.TextBrush;
                        if (pingMs >= 0)
                        {
                            diagPingVal.Text = $"{pingMs} ms";
                            diagPingVal.Foreground = ThemeEngine.SuccessBrush;
                            diagBar.Background = ThemeEngine.SuccessBrush;
                            diagBar.Width = Math.Clamp(180 - pingMs, 40, 180);
                        }
                        else
                        {
                            diagPingVal.Text = "Timeout";
                            diagPingVal.Foreground = ThemeEngine.DangerBrush;
                            diagBar.Background = ThemeEngine.DangerBrush;
                            diagBar.Width = 0;
                        }
                        if (ipCheckBtn != null) SetIconActionButton(ipCheckBtn, "Check again", "fm-sync.png");
                    }
                });
                listPanel.Children.Add(diagCard);
                listPanel.Children.Add(ipCheckBtn);
            }

            void Render()
            {
                if (!panelAlive) return;
                if (nativeWifiPassword != null && nativeWifiPassword.IsVisible) return;
                nativeWifiPassword = null;
                listPanel.Children.Clear();
                if (winRtAccessNote != null)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = winRtAccessNote,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        FontSize = 14.375,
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
                var radioBtn = MakeIconActionButton(radioOn == true ? "On — tap to turn off" : "Off — tap to turn on", "fm-power.png", () =>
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
                        FontSize = 14.375,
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
                        FontSize = 14.375,
                        TextWrapping = TextWrapping.Wrap
                    });
                    return;
                }

                var networks = WifiService.GetAvailableNetworks(wlan, iface);
                if (networks.Count == 0)
                {
                    listPanel.Children.Add(EmptyStateCard.Create(
                        "No Wi-Fi networks found yet",
                        "Check your wireless connection or press Rescan to search again.",
                        "📶",
                        new Thickness(0, 4, 0, 6)));
                    listPanel.Children.Add(MakeIconActionButton("Rescan", "fm-sync.png", () => { try { WifiService.Scan(wlan, iface); } catch { } RefreshWifiSoon(); }));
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
                        FontSize = 13.125,
                        Opacity = 0.8
                    });
                    rowGrid.Children.Add(nameStack);
                    var sig = new TextBlock
                    {
                        Text = (captured.SecurityEnabled ? "\U0001F512 " : "") + captured.SignalQuality + "%",
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 14.375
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
                            if (!ok) NotificationService.AddToast("Wi-Fi", $"Couldn't connect to {captured.Ssid}", err);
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
                            ops.Children.Add(MakeIconActionButton("Disconnect", "fm-exit.png", () =>
                            {
                                if (!WifiService.Disconnect(wlan, iface))
                                    NotificationService.AddToast("Wi-Fi", "Disconnect Failed", captured.Ssid);
                                expandedSsid = null;
                                RefreshWifiSoon();
                            }));
                            ops.Children.Add(MakeIconActionButton("Forget", "fm-trash.png", () =>
                            {
                                if (!WifiService.Forget(wlan, iface, captured))
                                    NotificationService.AddToast("Wi-Fi", "Forget Failed", captured.Ssid);
                                expandedSsid = null;
                                RefreshWifiSoon();
                            }));
                            listPanel.Children.Add(ops);
                        }
                        else if (captured.SecurityEnabled && !captured.HasProfile)
                        {
                            var pwd = nativeWifiPassword = new PasswordBox
                            {
                                Margin = new Thickness(2, 4, 2, 4),
                                Padding = new Thickness(8, 5, 8, 5),
                                Background = ThemeEngine.SurfaceBrush,
                                Foreground = ThemeEngine.TextBrush,
                                BorderBrush = ThemeEngine.BorderBrush
                            };
                            listPanel.Children.Add(pwd);
                            var connectBtn = MakeIconActionButton($"Connect to {captured.Ssid}", "fm-wifi.png", () =>
                            {
                                var (ok, err) = WifiService.Connect(wlan, iface, captured, pwd.Password);
                                if (!ok) NotificationService.AddToast("Wi-Fi", $"Couldn't connect to {captured.Ssid}", err);
                                else NotificationService.AddToast("Wi-Fi", "Connecting…", captured.Ssid);
                                nativeWifiPassword = null;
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
                    _ = Dispatcher.BeginInvoke(() => { if (nativeWifiPassword == null) Render(); });
                });
            }

            void StartNativeEngine()
            {
                if (!panelAlive) return;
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
                        _ = Dispatcher.BeginInvoke(() => { if (nativeWifiPassword == null) Render(); });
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
            bool scanRunning = false;
            bool scanFailed = false;
            PasswordBox? editingWifiPassword = null;
            Windows.Devices.WiFi.WiFiAdapter? winRtAdapter = null;
            Windows.Devices.Radios.Radio? winRtRadio = null;
            Windows.Foundation.TypedEventHandler<Windows.Devices.WiFi.WiFiAdapter, object>? winRtNetworksHandler = null;

            void RenderWinRt()
            {
                if (!panelAlive || winRtAdapter == null) return;
                editingWifiPassword = null;
                listPanel.Children.Clear();

                bool radioOn = winRtRadio == null || winRtRadio.State == Windows.Devices.Radios.RadioState.On;
                string connected = radioOn ? WifiWinRtService.ConnectedSsid(winRtAdapter) : "";
                var connectedNet = connected.Length > 0 ? winRtNetworks.FirstOrDefault(n => n.IsConnected) : null;
                statusText.Text = connected.Length > 0 ? $"Connected to {connected}" : "Not connected";
                subText.Text = connectedNet != null
                    ? $"Signal {connectedNet.SignalQuality}%  •  {connectedNet.AuthLabel}"
                    : connected.Length > 0 ? "Connected." : "Pick a network below to connect.";
                if (!radioOn)
                {
                    statusText.Text = "Wi-Fi is off";
                    subText.Text = "";
                }
                else if (scanFailed)
                    subText.Text = "Scan interrupted. Results may be outdated. Press Rescan to retry.";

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
                var radioBtn = MakeIconActionButton(radioOn ? "On — tap to turn off" : "Off — tap to turn on", "fm-power.png", async () =>
                {
                    if (winRtBusy) return;
                    winRtBusy = true;
                    try
                    {
                        string res = await WifiWinRtService.SetWifiRadioAsync(!radioOn);
                        if (res == "ok")
                        {
                            winRtRadioHint = null;
                            winRtRadio = await WifiWinRtService.GetWifiRadioAsync();
                            expandedSsid = null;
                            editingWifiPassword = null;
                            scanFailed = false;
                            if (panelAlive && !radioOn) _ = ScanAndRenderWinRtAsync();
                        }
                        else
                        {
                            winRtRadioHint = res;
                            NotificationService.AddToast("Wi-Fi", "Radio change failed", res);
                        }
                    }
                    catch (Exception ex)
                    {
                        winRtRadioHint = $"Wi-Fi radio change failed: {ex.Message}";
                        NotificationService.AddToast("Wi-Fi", "Radio change failed", ex.Message);
                    }
                    finally
                    {
                        winRtBusy = false;
                        if (panelAlive && editingWifiPassword == null) RenderWinRt();
                        RefreshWinRtSoon();
                    }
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
                        FontSize = 14.375,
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
                        FontSize = 14.375,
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
                    FontSize = 13.75,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var rescanBtn = MakeIconActionButton(scanRunning ? "Scanning…" : "Rescan", "fm-sync.png", () => { _ = ScanAndRenderWinRtAsync(); });
                rescanBtn.IsEnabled = !scanRunning;
                Grid.SetColumn(rescanBtn, 1);
                rescanRow.Children.Add(rescanBtn);
                listPanel.Children.Add(rescanRow);

                if (winRtNetworks.Count == 0)
                {
                    listPanel.Children.Add(EmptyStateCard.Create(
                        "No Wi-Fi networks found yet",
                        "Check your wireless connection or press Rescan to search again.",
                        "📶",
                        new Thickness(0, 4, 0, 6)));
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
                        FontSize = 13.125,
                        Opacity = 0.8
                    });
                    rowGrid.Children.Add(nameStack);
                    var sig = new TextBlock
                    {
                        Text = (captured.SecurityEnabled ? "\U0001F512 " : "") + captured.SignalQuality + "%",
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 14.375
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
                            ops.Children.Add(MakeIconActionButton("Disconnect", "fm-exit.png", () =>
                            {
                                if (!WifiWinRtService.Disconnect(winRtAdapter!))
                                    NotificationService.AddToast("Wi-Fi", "Disconnect Failed", captured.Ssid);
                                expandedSsid = null;
                                RefreshWinRtSoon();
                            }));
                            ops.Children.Add(MakeIconActionButton("Forget", "fm-trash.png", () =>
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
                            var pwd = editingWifiPassword = new PasswordBox
                            {
                                Margin = new Thickness(2, 4, 2, 4),
                                Padding = new Thickness(8, 5, 8, 5),
                                Background = ThemeEngine.SurfaceBrush,
                                Foreground = ThemeEngine.TextBrush,
                                BorderBrush = ThemeEngine.BorderBrush
                            };
                            rescanBtn.IsEnabled = false;
                            pwd.KeyDown += (_, ke) =>
                            {
                                if (ke.Key == System.Windows.Input.Key.Enter)
                                    _ = TryConnectWinRtAsync(captured, pwd.Password);
                            };
                            listPanel.Children.Add(pwd);
                            var connectBtn = MakeIconActionButton($"Connect to {captured.Ssid}", "fm-wifi.png", () =>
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
                try
                {
                    statusText.Text = $"Connecting to {net.Ssid}…";
                    subText.Text = "Waiting for Windows Wi-Fi…";
                    NotificationService.AddToast("Wi-Fi", "Connecting…", net.Ssid);
                    var (status, friendly) = await WifiWinRtService.ConnectAsync(net, password);
                    if (!panelAlive) return;
                    if (status == Windows.Devices.WiFi.WiFiConnectionStatus.Success)
                    {
                        NotificationService.AddToast("Wi-Fi", $"Connected to {net.Ssid}", "The connection is up.");
                        expandedSsid = null;
                        winRtNeedsPassword.Remove(net.Ssid);
                        winRtNetworks = WifiWinRtService.BuildNetworkList(winRtAdapter);
                        RenderWinRt();
                    }
                    else if (net.IsEnterprise)
                    {
                        winRtNetworks = WifiWinRtService.BuildNetworkList(winRtAdapter);
                        RenderWinRt();
                        statusText.Text = $"Couldn't connect to {net.Ssid}";
                        subText.Text = "Connect once in Windows Wi-Fi Settings to save a profile for this work or school network.";
                        NotificationService.AddToast("Wi-Fi", "Work or school network",
                            $"{net.Ssid} uses sign-in security (802.1X). Connect once in Windows Wi-Fi Settings.",
                            "Open Settings", () => Win32ShellService.OpenWindowsSettings("ms-settings:network-wifi"));
                    }
                    else if (status == Windows.Devices.WiFi.WiFiConnectionStatus.InvalidCredential && password == null)
                    {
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
                        if (password != null) expandedSsid = net.Ssid;
                        winRtNetworks = WifiWinRtService.BuildNetworkList(winRtAdapter);
                        RenderWinRt();
                        statusText.Text = $"Couldn't connect to {net.Ssid}";
                        subText.Text = friendly;
                    }
                }
                catch (Exception ex)
                {
                    if (panelAlive)
                    {
                        statusText.Text = $"Couldn't connect to {net.Ssid}";
                        subText.Text = ex.Message;
                    }
                }
                finally
                {
                    winRtBusy = false;
                    RefreshWinRtSoon();
                }
            }

            void RefreshWinRtSoon()
            {
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    await System.Threading.Tasks.Task.Delay(1800);
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive || winRtAdapter == null || winRtBusy || editingWifiPassword != null) return;
                        winRtNetworks = WifiWinRtService.BuildNetworkList(winRtAdapter);
                        RenderWinRt();
                    });
                });
            }

            async System.Threading.Tasks.Task ScanAndRenderWinRtAsync()
            {
                if (!panelAlive || winRtAdapter == null || scanRunning || editingWifiPassword != null ||
                    (winRtRadio != null && winRtRadio.State != Windows.Devices.Radios.RadioState.On)) return;
                scanRunning = true;
                try
                {
                    if (editingWifiPassword == null) RenderWinRt();
                    scanFailed = !await WifiWinRtService.ScanAsync(winRtAdapter);
                }
                finally { scanRunning = false; }
                if (!panelAlive || editingWifiPassword != null || winRtBusy) return;
                winRtNetworks = WifiWinRtService.BuildNetworkList(winRtAdapter);
                RenderWinRt();
            }

            void StartWinRtEngine(Windows.Devices.WiFi.WiFiAdapter adapter, Windows.Devices.Radios.Radio? radio)
            {
                if (!panelAlive) return;
                winRtAdapter = adapter;
                winRtRadio = radio;
                winRtNetworksHandler = (sender, args) =>
                {
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (!panelAlive || winRtBusy || editingWifiPassword != null || scanRunning) return;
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
                            try { StartWinRtEngine(adapters[0], radio); }
                            catch
                            {
                                try { engineCleanup?.Invoke(); } catch { }
                                engineCleanup = null;
                                throw;
                            }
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
                if (!panelAlive) return;
                WifiWinRtService.LogPanel($"WiFi engine: native fallback ({winRtAccessNote})");
                StartNativeEngine();
            }

            var footer = new UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
            footer.Children.Add(MakeIconActionButton("Wi-Fi Settings", "fm-wifi.png", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:network-wifi");
                _activeFlyout?.CloseSafe();
            }));
            footer.Children.Add(MakeIconActionButton("Network Settings", "fm-network.png", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:network");
                _activeFlyout?.CloseSafe();
            }));
            root.Children.Add(footer);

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
                Text = !AudioService.HasMasterVolume ? "—" : muted ? "Mute" : $"{vol}%",
                Width = 48,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeEngine.TextBrush,
                FontWeight = FontWeights.SemiBold
            };

            var muteBtn = MakeIconActionButton(muted ? "Unmute" : "Mute", muted ? "fm-mute.png" : "fm-volume.png", () => { }, 13);
            muteBtn.Margin = new Thickness(0, 0, 8, 0);
            muteBtn.Click += (_, _) =>
            {
                var currentMute = AudioService.GetMasterVolume();
                AudioService.SetMute(!currentMute.IsMuted);
                var appliedMute = AudioService.GetMasterVolume();
                muted = appliedMute.IsMuted;
                SetIconActionButton(muteBtn, muted ? "Unmute" : "Mute", muted ? "fm-mute.png" : "fm-volume.png", 13);
                lblPct.Text = muted ? "Mute" : $"{appliedMute.Percent}%";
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
                if (v > 0 && AudioService.GetMasterVolume().IsMuted)
                {
                    AudioService.SetMute(false);
                    muted = false;
                    SetIconActionButton(muteBtn, "Mute", "fm-volume.png", 13);
                }
                var appliedSlider = AudioService.GetMasterVolume();
                lblPct.Text = appliedSlider.IsMuted ? "Mute" : $"{appliedSlider.Percent}%";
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
            var micBtn = MakeIconActionButton(micMuted ? "Mic: MUTED (Click to Unmute)" : "Mic: Active (Click to Mute)", micMuted ? "fm-mute.png" : "fm-mic.png", () => { });
            micBtn.Click += (_, _) =>
            {
                bool wanted = !micMuted;
                AudioService.SetMicMute(wanted);
                micMuted = AudioService.GetMicMute();
                if (micMuted != wanted)
                    NotificationService.AddToast("Audio", "Mic Mute Failed", "Windows did not change the microphone mute state.");
                SetIconActionButton(micBtn, micMuted ? "Mic: MUTED (Click to Unmute)" : "Mic: Active (Click to Mute)", micMuted ? "fm-mute.png" : "fm-mic.png");
            };
            stack.Children.Add(micBtn);

            if (outDevs.Count > 0)
            {
                stack.Children.Add(new Separator { Margin = new Thickness(0, 4, 0, 6) });
                stack.Children.Add(MakeFlyoutHeader("Output Devices"));
                var currentDefId = outDevs.FirstOrDefault(d => d.IsDefault)?.Id;
                foreach (var dev in outDevs)
                {
                    var devId = dev.Id;
                    bool isBt = dev.Name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)
                             || dev.Name.Contains("Headphone", StringComparison.OrdinalIgnoreCase)
                             || dev.Name.Contains("AirPods", StringComparison.OrdinalIgnoreCase)
                             || dev.Name.Contains("Headset", StringComparison.OrdinalIgnoreCase);
                    bool isDisplay = dev.Name.Contains("HDMI", StringComparison.OrdinalIgnoreCase)
                                  || dev.Name.Contains("DisplayPort", StringComparison.OrdinalIgnoreCase)
                                  || dev.Name.Contains("Monitor", StringComparison.OrdinalIgnoreCase)
                                  || dev.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                                  || dev.Name.Contains("AMD High", StringComparison.OrdinalIgnoreCase);
                    string devIcon = isBt ? "fm-headphones.png" : (isDisplay ? "fm-monitor.png" : "fm-volume.png");
                    string devSub = isBt ? "Bluetooth audio" : (isDisplay ? "Display audio" : "Built-in / output device");

                    var dCard = new Border
                    {
                        Background = dev.IsDefault ? ThemeEngine.InputBrush : ThemeEngine.SurfaceBrush,
                        BorderBrush = dev.IsDefault ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(dev.IsDefault ? 1.5 : 1),
                        CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                        Padding = new Thickness(10, 8, 10, 8),
                        Margin = new Thickness(0, 2, 0, 3),
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    var dGrid = new Grid();
                    dGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    dGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    dGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var iconWrap = new Border
                    {
                        Width = 30,
                        Height = 30,
                        CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 8),
                        Background = dev.IsDefault ? ThemeEngine.SuccessTintBrush : ThemeEngine.PanelBgBrush,
                        Margin = new Thickness(0, 0, 10, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var dImg = new Image { Source = GetFmIcon(devIcon), Width = 16, Height = 16 };
                    RenderOptions.SetBitmapScalingMode(dImg, BitmapScalingMode.HighQuality);
                    iconWrap.Child = dImg;
                    dGrid.Children.Add(iconWrap);
                    var dText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    dText.Children.Add(new TextBlock
                    {
                        Text = dev.Name,
                        FontSize = 15.625,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemeEngine.TextBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    dText.Children.Add(new TextBlock
                    {
                        Text = devSub,
                        FontSize = 13.125,
                        Foreground = ThemeEngine.TextSecondaryBrush
                    });
                    Grid.SetColumn(dText, 1);
                    dGrid.Children.Add(dText);
                    var statusPill = new Border
                    {
                        CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 7),
                        Padding = new Thickness(8, 3, 8, 3),
                        Margin = new Thickness(8, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = dev.IsDefault ? ThemeEngine.SuccessTintBrush : ThemeEngine.PanelBgBrush
                    };
                    statusPill.Child = new TextBlock
                    {
                        Text = dev.IsDefault ? "Active" : "Select",
                        FontSize = 13.125,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = dev.IsDefault ? ThemeEngine.SuccessBrush : ThemeEngine.TextSecondaryBrush
                    };
                    Grid.SetColumn(statusPill, 2);
                    dGrid.Children.Add(statusPill);
                    dCard.Child = dGrid;
                    dCard.MouseLeftButtonUp += (_, _) =>
                    {
                        if (!string.IsNullOrEmpty(currentDefId))
                            ConfigService.Current.DeviceVolumes[currentDefId] = AudioService.GetMasterVolume().Percent;
                        if (!AudioService.SetDefaultOutputDevice(devId)) return;
                        if (ConfigService.Current.DeviceVolumes.TryGetValue(devId, out int savedVol))
                            AudioService.SetMasterVolume(savedVol);
                        ConfigService.Save();
                        _activeFlyout?.CloseSafe();
                        UpdateLiveStatus();
                    };
                    stack.Children.Add(dCard);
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
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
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
                    FontSize = 15,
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
                var sMuteBtn = MakeIconActionButton(sMuted ? "Unmute" : "Mute", sMuted ? "fm-mute.png" : "fm-volume.png", () => { }, 12);
                sMuteBtn.Padding = new Thickness(6, 3, 6, 3);
                sMuteBtn.Margin = new Thickness(0, 0, 6, 0);
                sMuteBtn.Click += (_, _) =>
                {
                    sMuted = !sMuted;
                    AudioService.SetSessionMute(pid, sMuted);
                    SetIconActionButton(sMuteBtn, sMuted ? "Unmute" : "Mute", sMuted ? "fm-mute.png" : "fm-volume.png", 12);
                };
                Grid.SetColumn(sMuteBtn, 0);

                var sPctLbl = new TextBlock
                {
                    Text = $"{sess.VolumePercent}%",
                    Width = 36,
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    FontSize = 14.375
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
                mixerList.Children.Add(EmptyStateCard.Create("No active audio sessions", "Play audio in an app to see its volume here.", "🔊"));
            }
            mixerScroll.Content = mixerList;
            stack.Children.Add(mixerScroll);

            var footer = new UniformGrid { Columns = 3, Margin = new Thickness(0, 8, 0, 0) };
            footer.Children.Add(MakeIconActionButton("Test Sound", "fm-bell.png", () => System.Media.SystemSounds.Asterisk.Play()));
            footer.Children.Add(MakeIconActionButton("Sound Settings", "fm-volume.png", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:sound");
                _activeFlyout?.CloseSafe();
            }));
            footer.Children.Add(MakeIconActionButton("Classic Mixer", "fm-props.png", () =>
            {
                Win32ShellService.Launch("sndvol.exe");
                _activeFlyout?.CloseSafe();
            }));
            stack.Children.Add(footer);

            ShowFlyout(stack, 350, 30);
        }

        private void ApplyNarrowTopBarGuard()
        {
            double width = ActualWidth > 0 ? ActualWidth : Width;
            bool narrow = width > 0 && width < 1100;
            if (TxtActiveWindow != null) TxtActiveWindow.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            if (TxtUserName != null) TxtUserName.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            if (TxtWeather != null) TxtWeather.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            if (TxtMiniStats != null) TxtMiniStats.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        }

        private void BtnQuickSettings_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            headerGrid.Children.Add(MakeIconLabel("Quick settings", "fm-sliders.png", 16, 8));
            headerGrid.Children.Add(new TextBlock
            {
                Text = "Alt + Q",
                FontSize = 14.375,
                Foreground = ThemeEngine.TextSecondaryBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(headerGrid);

            var grid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 2, 0, 10) };

            void RenderPage()
            {
                grid.Children.Clear();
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
                    var wifiTile = MakeQuickTile("fm-wifi.png", net.IsWifiConnected ? wifiLabel : "Available", net.IsWifiConnected, () =>
                    {
                        BtnNetwork_Click(this, new RoutedEventArgs());
                    });

                    bool btPresent = SystemMonitorService.IsBluetoothPresent();
                    string? connectedBt = null;
                    try { connectedBt = BluetoothService.GetKnownDevices().FirstOrDefault(d => d.Connected)?.Name; } catch { }
                    string btLabel = !string.IsNullOrWhiteSpace(connectedBt) ? connectedBt : "Bluetooth";
                    var btTile = MakeQuickTile("fm-bluetooth.png", btLabel, !string.IsNullOrWhiteSpace(connectedBt), () =>
                    {
                        BtnBluetooth_Click(this, new RoutedEventArgs());
                    });

                    bool flightOn = QuickSettingsService.IsFlightModeEnabled();
                    var flightTile = MakeQuickTile("fm-plane.png", "Flight mode", flightOn, () =>
                    {
                        QuickSettingsService.OpenFlightModeSettings();
                        _activeFlyout?.CloseSafe();
                    });

                    var accessTile = MakeQuickTile("fm-access.png", "Accessibility", false, () =>
                    {
                        QuickSettingsService.OpenAccessibilitySettings();
                        _activeFlyout?.CloseSafe();
                    });

                    var powerTile = MakeQuickTile("fm-power.png", "Power", false, () =>
                    {
                        QuickSettingsService.OpenPowerSettings();
                        _activeFlyout?.CloseSafe();
                    });

                    var captionsTile = MakeQuickTile("fm-captions.png", "Live captions", false, () =>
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
                {
                    bool nightOn = QuickSettingsService.IsNightLightEnabled() || ConfigService.Current.NightLightPercent > 0;
                    var nightTile = MakeQuickTile("fm-moon.png", "Night light", nightOn, () => { });
                    nightTile.Click += (_, _) =>
                    {
                        nightOn = QuickSettingsService.ToggleNightLight() || ConfigService.Current.NightLightPercent > 0;
                        StyleQuickTile(nightTile, nightOn);
                    };
                    nightTile.MouseRightButtonUp += (_, _) =>
                    {
                        var nm = new ContextMenu();
                        foreach (var (lbl, lvl) in new[] { ("Overlay: Off", 0), ("Warmth: 30%", 30), ("Warmth: 50%", 50), ("Warmth: 65%", 65) })
                        {
                            int capL = lvl;
                            var mi = new MenuItem { Header = lbl, Icon = EmptyStateCard.MakeIcon(capL == 0 ? "fm-eye-off.png" : "fm-moon.png") };
                            mi.Click += (_, _) =>
                            {
                                ConfigService.Current.NightLightPercent = capL;
                                ConfigService.Save();
                                _nightLight ??= new NightLightOverlayWindow();
                                _nightLight.SetLevel(capL);
                                if (_warmthSlider != null && _warmthSlider.IsLoaded)
                                    _warmthSlider.Value = capL;
                                if (_warmthPct != null) _warmthPct.Text = $"{capL}%";
                            };
                            nm.Items.Add(mi);
                        }
                        var miSys = new MenuItem { Header = "Windows Night Light Settings...", Icon = EmptyStateCard.MakeIcon("fm-props.png") };
                        miSys.Click += (_, _) => { Win32ShellService.OpenWindowsSettings("ms-settings:nightlight"); _activeFlyout?.CloseSafe(); };
                        nm.Items.Add(miSys);
                        nightTile.ContextMenu = nm;
                        KeepFlyoutOpenForMenu(nm);
                        nm.IsOpen = true;
                    };

                    var hotspotTile = MakeQuickTile("fm-hotspot.png", "Mobile hotspot", false, () =>
                    {
                        QuickSettingsService.OpenMobileHotspot();
                        _activeFlyout?.CloseSafe();
                    });

                    bool nearOn = QuickSettingsService.IsNearbySharingEnabled();
                    var nearTile = MakeQuickTile("fm-share.png", "Nearby sharing", nearOn, () => { });
                    nearTile.Click += (_, _) =>
                    {
                        nearOn = QuickSettingsService.ToggleNearbySharing();
                        StyleQuickTile(nearTile, nearOn);
                    };
                    nearTile.MouseRightButtonUp += (_, _) => { Win32ShellService.OpenWindowsSettings("ms-settings:crossdevice"); _activeFlyout?.CloseSafe(); };

                    var wiredTile = MakeQuickTile("fm-monitor.png", "Wired display", false, () =>
                    {
                        _activeFlyout?.CloseSafe();
                        QuickSettingsService.OpenWiredDisplayCast();
                    });

                    var projectTile = MakeQuickTile("fm-pip.png", "Project", false, () =>
                    {
                        _activeFlyout?.CloseSafe();
                        QuickSettingsService.OpenProjectPanel();
                    });

                    var sharedAudioTile = MakeQuickTile("fm-headphones.png", "Shared audio", false, () =>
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
            }

            RenderPage();
            stack.Children.Add(grid);

            // Volume slider row matching Windows 11 Quick Settings
            var (vol, muted) = AudioService.GetMasterVolume();
            var volRow = new Grid { Margin = new Thickness(0, 4, 0, 10) };
            volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var volIconBtn = MakeMiniFmIconButton(muted ? "fm-mute.png" : "fm-volume.png", "Mute / Unmute", () => { }, 14);
            volIconBtn.Click += (_, _) =>
            {
                var currentQuickMute = AudioService.GetMasterVolume();
                AudioService.SetMute(!currentQuickMute.IsMuted);
                muted = AudioService.GetMasterVolume().IsMuted;
                volIconBtn.Content = MakeIconLabel("", muted ? "fm-mute.png" : "fm-volume.png", 14, 0);
                UpdateLiveStatus();
            };
            Grid.SetColumn(volIconBtn, 0);

            var volSlider = new Slider { Minimum = 0, Maximum = 100, Value = vol, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            volSlider.ValueChanged += (_, args) =>
            {
                int v = (int)Math.Round(args.NewValue);
                AudioService.SetMasterVolume(v);
                if (v > 0 && muted)
                {
                    AudioService.SetMute(false);
                    muted = false;
                    volIconBtn.Content = MakeIconLabel("", "fm-volume.png", 14, 0);
                }
                UpdateLiveStatus();
            };
            Grid.SetColumn(volSlider, 1);

            var mixerBtn = MakeMiniFmIconButton("fm-props.png", "Open Sound Mixer", () =>
            {
                _activeFlyout?.CloseSafe();
                BtnVolume_Click(sender, e);
            });
            Grid.SetColumn(mixerBtn, 2);

            volRow.Children.Add(new TextBlock { Text = "Volume", FontSize = 14.375, Foreground = ThemeEngine.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            volRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var volPct = new TextBlock { Text = $"{vol}%", FontSize = 13.75, Width = 34, TextAlignment = TextAlignment.Right, Foreground = ThemeEngine.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            volSlider.ValueChanged += (_, args) =>
            {
                var appliedQuick = AudioService.GetMasterVolume();
                volPct.Text = $"{appliedQuick.Percent}%";
            };
            Grid.SetColumn(volIconBtn, 0);
            Grid.SetColumn(volSlider, 1);
            Grid.SetColumn(volPct, 2);
            Grid.SetColumn(mixerBtn, 3);
            volRow.Children.Clear();
            volRow.Children.Add(volIconBtn);
            volRow.Children.Add(volSlider);
            volRow.Children.Add(volPct);
            volRow.Children.Add(mixerBtn);
            stack.Children.Add(new TextBlock { Text = "Volume", FontSize = 13.75, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(2, 0, 0, 2) });
            stack.Children.Add(volRow);

            // Night Light Warmth / Screen Dimmer slider
            stack.Children.Add(new TextBlock { Text = "Warmth", FontSize = 13.75, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(2, 0, 0, 2) });
            var nlRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            nlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            nlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nlIcon = EmptyStateCard.MakeIcon("fm-moon.png", 14);
            nlIcon.Margin = new Thickness(4, 0, 8, 0);
            nlIcon.ToolTip = "Night Light Warmth";
            nlRow.Children.Add(nlIcon);
            var nlPct = _warmthPct = new TextBlock
            {
                Text = $"{ConfigService.Current.NightLightPercent}%",
                FontSize = 13.75,
                Width = 34,
                TextAlignment = TextAlignment.Right,
                Foreground = ThemeEngine.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            var nlSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            nlSaveTimer.Tick += (_, _) => { nlSaveTimer.Stop(); ConfigService.Save(); };
            var nlSlider = _warmthSlider = new Slider { Minimum = 0, Maximum = 70, Value = ConfigService.Current.NightLightPercent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            nlSlider.ValueChanged += (_, args) =>
            {
                int lv = (int)Math.Round(args.NewValue);
                ConfigService.Current.NightLightPercent = lv;
                nlSaveTimer.Stop();
                nlSaveTimer.Start();
                nlPct.Text = $"{lv}%";
                _nightLight ??= new NightLightOverlayWindow();
                _nightLight.SetLevel(lv);
            };
            Grid.SetColumn(nlSlider, 1);
            Grid.SetColumn(nlPct, 2);
            nlRow.Children.Add(nlSlider);
            nlRow.Children.Add(nlPct);
            stack.Children.Add(nlRow);

            // Power Plan, Game Mode & Display Switcher
            var powerCard = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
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
                Content = MakeIconLabel(gameOn ? "Game Mode: ON" : "Game Mode", "fm-gamepad.png", 13, 5),
                FontSize = 13.125,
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
            gameBtn.Click += (_, _) => ToggleGameModeFromFlyout();
            powerTop.Children.Add(gameBtn);

            bool dimOn = _focusDimmer != null && _focusDimmer.IsVisible;
            bool awakeOn = PowerPlanService.IsKeepAwakeActive;
            StackPanel toggleRows = new StackPanel { Margin = new Thickness(0, 2, 0, 6) };
            void AddToggleRow(string label, bool isOn, Action onToggle)
            {
                var r = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                r.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                r.Children.Add(new TextBlock { Text = label, FontSize = 15, FontWeight = FontWeights.Medium, Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center });
                var chk = new CheckBox { IsChecked = isOn, VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand };
                chk.Click += (_, _) => onToggle();
                Grid.SetColumn(chk, 1);
                r.Children.Add(chk);
                toggleRows.Children.Add(new Border
                {
                    Background = ThemeEngine.BgBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 0, 0, 4),
                    Child = r
                });
            }
            AddToggleRow("Keep awake", awakeOn, () =>
            {
                bool wasOn = PowerPlanService.IsKeepAwakeActive;
                bool nowOn = PowerPlanService.ToggleKeepAwake();
                if (!wasOn && !nowOn)
                    NotificationService.AddToast("Keep Awake", "Caffeine Failed", "Windows did not keep this PC awake.");
                else
                    NotificationService.AddToast("Keep Awake", nowOn ? "Caffeine Enabled" : "Caffeine Disabled",
                        nowOn ? "Display & system sleep prevented." : "Normal power sleep restored.");
                _activeFlyout?.CloseSafe();
            });
            AddToggleRow("Dim inactive windows", dimOn, () =>
            {
                if (_focusDimmer != null && _focusDimmer.IsVisible) { _manualDim = false; _focusDimmer.Hide(); }
                else
                {
                    _manualDim = true;
                    _focusDimmer ??= new FocusDimmerOverlayWindow();
                    _focusDimmer.SetDimLevel(_focusDimPercent > 0 ? _focusDimPercent : 45);
                    _focusDimmer.Show();
                }
                _activeFlyout?.CloseSafe();
            });
            AddToggleRow("Boost power and focus", gameOn, ToggleGameModeFromFlyout);
            powerStack.Children.Add(toggleRows);

            foreach (var plan in PowerPlanService.GetQuickPlans())
            {
                string shortName = PowerPlanService.ShortName(plan);
                var pBtn = new Button
                {
                    Content = shortName,
                    FontSize = 13.125,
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
                FontSize = 13.125,
                Foreground = ThemeEngine.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });
            foreach (var (lbl, arg) in new[] { ("PC", "/internal"), ("Dup", "/clone"), ("Extend", "/extend"), ("2nd", "/external") })
            {
                var dBtn = new Button
                {
                    Content = lbl,
                    FontSize = 13.125,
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
            var winSettingsBtn = MakeMiniFmIconButton("fm-props.png", "Windows Settings", () =>
            {
                Win32ShellService.OpenWindowsSettings();
                _activeFlyout?.CloseSafe();
            });
            winSettingsBtn.HorizontalAlignment = HorizontalAlignment.Right;
            footer.Children.Add(winSettingsBtn);
            stack.Children.Add(footer);

            ShowFlyout(stack, 480, 40, maxHeight: 684);
        }

        private Button MakeQuickTile(string iconFile, string label, bool isActive, Action onClick)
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
            var tileImg = new Image
            {
                Source = GetFmIcon(iconFile),
                Width = 20,
                Height = 20,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            };
            RenderOptions.SetBitmapScalingMode(tileImg, BitmapScalingMode.HighQuality);
            sp.Children.Add(tileImg);
            sp.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 13.75,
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

            var dropZoneContent = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var dropImg = new Image { Source = GetFmIcon("fm-move.png"), Width = 18, Height = 18, Margin = new Thickness(0, 0, 0, 4), HorizontalAlignment = HorizontalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(dropImg, BitmapScalingMode.HighQuality);
            dropZoneContent.Children.Add(dropImg);
            dropZoneContent.Children.Add(new TextBlock
            {
                Text = "Drop files here to hold across workspaces.\nDrag items below out into any app.",
                FontSize = 13.75,
                Foreground = ThemeEngine.TextSecondaryBrush,
                TextAlignment = TextAlignment.Center
            });
            var dropZone = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.AccentBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 10, 10, 10),
                Margin = new Thickness(0, 0, 0, 8),
                AllowDrop = true,
                Child = dropZoneContent
            };
            dropZone.DragOver += (_, ev) =>
            {
                if (ev.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    dropZone.BorderBrush = ThemeEngine.SuccessBrush;
                    dropZone.BorderThickness = new Thickness(2);
                    ev.Effects = DragDropEffects.Copy;
                    ev.Handled = true;
                }
            };
            dropZone.DragLeave += (_, _) =>
            {
                dropZone.BorderBrush = ThemeEngine.AccentBrush;
                dropZone.BorderThickness = new Thickness(1);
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
                bool missing = !File.Exists(fileCopy) && !Directory.Exists(fileCopy);
                string szLabel = missing ? " (missing)" : "";
                try { if (!missing && File.Exists(fileCopy)) szLabel = $" ({StorageCleanupService.FormatBytes(new FileInfo(fileCopy).Length)})"; } catch { }
                var nameTb = new TextBlock
                {
                    Text = Path.GetFileName(fileCopy) + szLabel,
                    Opacity = missing ? 0.55 : 1,
                    FontSize = 14.375,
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
                    FontSize = 13.125,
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
                    try
                    {
                        if (!File.Exists(fileCopy)) return;
                        string hex = await System.Threading.Tasks.Task.Run(() =>
                        {
                            using var fs = File.OpenRead(fileCopy);
                            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs)).ToLowerInvariant();
                        });
                        if (ClipboardService.CopyToClipboard(hex))
                            NotificationService.AddToast("SHA-256 Copied", Path.GetFileName(fileCopy), hex[..16] + "…");
                        else
                            NotificationService.AddToast("SHA-256", "Copy failed", "Another app is using the clipboard. Try again.");
                    }
                    catch (Exception ex)
                    {
                        NotificationService.AddToast("SHA-256 Failed", Path.GetFileName(fileCopy), ex.Message);
                    }
                };
                rightBtns.Children.Add(shaBtn);

                var rmBtn = new Button
                {
                    Content = EmptyStateCard.MakeIcon("fm-close.png", 10),
                    Background = Brushes.Transparent,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(3),
                    ToolTip = "Remove from drop shelf",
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
                list.Children.Add(row);
            }
            if (_dropShelfFiles.Count == 0)
            {
                list.Children.Add(EmptyStateCard.Create("Drop shelf is empty", "Drag files here to hold them across workspaces.", "📁", new Thickness(0, 4, 0, 4)));
            }
            scroll.Content = list;
            stack.Children.Add(scroll);

            if (_dropShelfFiles.Count > 0)
            {
                var actions = new UniformGrid { Columns = 3, Margin = new Thickness(0, 8, 0, 0) };
                var dragAllBtn = MakeIconActionButton("Drag All", "fm-move.png", () => { }, 13);
                dragAllBtn.PreviewMouseLeftButtonDown += (_, ev) =>
                {
                    ev.Handled = true;
                    var present = _dropShelfFiles.Where(f => File.Exists(f) || Directory.Exists(f)).ToArray();
                    if (present.Length == 0)
                    {
                        NotificationService.AddToast("Drop Shelf", "Nothing to drag", "The files on the shelf are no longer on disk.");
                        return;
                    }
                    DragDrop.DoDragDrop(dragAllBtn, new DataObject(DataFormats.FileDrop, present), DragDropEffects.Copy);
                };
                actions.Children.Add(dragAllBtn);
                actions.Children.Add(MakeIconActionButton("Zip to Desktop", "fm-zip.png", async () =>
                {
                    var filesSnapshot = _dropShelfFiles.ToList();
                    _activeFlyout?.CloseSafe();
                    try
                    {
                        string dest = ScreenshotOverlayWindow.GetUniqueCapturePath(
                            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                            $"DropShelf-{DateTime.Now:yyyyMMdd-HHmmss}", ".zip");
                        await Task.Run(() =>
                        {
                            var present = filesSnapshot.Where(f => File.Exists(f) || Directory.Exists(f)).ToList();
                            if (present.Count == 0) throw new IOException("None of the items on the shelf exist anymore.");
                            SafeArchiveHelper.CreateZip(dest, present);
                        });
                        NotificationService.AddToast("Drop Shelf", "Archive Created", Path.GetFileName(dest));
                    }
                    catch (Exception ex)
                    {
                        NotificationService.AddToast("Drop Shelf", "Archive Failed", ex.Message);
                    }
                }));
                actions.Children.Add(MakeIconActionButton("Clear", "fm-trash.png", () =>
                {
                    _dropShelfFiles.Clear();
                    UpdateDropShelfBadge();
                    _activeFlyout?.CloseSafe();
                }, 13));
                stack.Children.Add(actions);
            }

            ShowFlyout(stack, 330, 75);
        }

        private void BtnFlipperLogin_Click(object sender, RoutedEventArgs e)
            => (Application.Current as App)?.OpenFlipperLogin();

        private void BtnAniviaLight_Click(object sender, RoutedEventArgs e)
            => (Application.Current as App)?.OpenAniviaLight();

        private void BtnHardwareInfo_Click(object sender, RoutedEventArgs e)
            => (Application.Current as App)?.OpenHardwareInfo();

        private void BtnScratchpad_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader("Quick Scratchpad & Checklist"));

            // Ember #42: Notes / Checklist underline tab strip
            var tabStrip = new Border
            {
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var tabRow = new StackPanel { Orientation = Orientation.Horizontal };
            var tabNotesLine = new Border { Height = 2.5, CornerRadius = new CornerRadius(1.5), Background = ThemeEngine.AccentBrush, Margin = new Thickness(0, 5, 0, 0) };
            var tabCheckLine = new Border { Height = 2.5, CornerRadius = new CornerRadius(1.5), Background = Brushes.Transparent, Margin = new Thickness(0, 5, 0, 0) };
            var tabNotesLbl = new TextBlock { Text = "Notes", FontSize = 16.25, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.AccentBrush };
            var tabCheckLbl = new TextBlock { Text = "Checklist", FontSize = 16.25, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextSecondaryBrush };
            var tabNotesBtn = new Button { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 2, 16, 0), Cursor = System.Windows.Input.Cursors.Hand, Content = new StackPanel { Children = { tabNotesLbl, tabNotesLine } } };
            var tabCheckBtn = new Button { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 2, 16, 0), Cursor = System.Windows.Input.Cursors.Hand, Content = new StackPanel { Children = { tabCheckLbl, tabCheckLine } } };
            tabRow.Children.Add(tabNotesBtn);
            tabRow.Children.Add(tabCheckBtn);
            tabStrip.Child = tabRow;
            stack.Children.Add(tabStrip);

            var notesBox = new TextBox
            {
                Text = ConfigService.Current.ScratchpadNotes,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 170,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var scratchSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            bool scratchDirty = false;
            scratchSaveTimer.Tick += (_, _) =>
            {
                scratchSaveTimer.Stop();
                if (!scratchDirty) return;
                scratchDirty = false;
                ConfigService.Save();
            };
            notesBox.TextChanged += (_, _) =>
            {
                ConfigService.Current.ScratchpadNotes = notesBox.Text;
                scratchDirty = true;
                scratchSaveTimer.Stop();
                scratchSaveTimer.Start();
            };
            notesBox.Unloaded += (_, _) =>
            {
                scratchSaveTimer.Stop();
                if (scratchDirty) { scratchDirty = false; ConfigService.Save(); }
            };
            stack.Children.Add(notesBox);

            var todoHeader = new Grid { Margin = new Thickness(2, 0, 2, 6) };
            todoHeader.Children.Add(new TextBlock { Text = "Checklist", FontSize = 16.875, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush });
            var todoCountTb = new TextBlock { FontSize = 14.375, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.SuccessBrush, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            todoHeader.Children.Add(todoCountTb);
            stack.Children.Add(todoHeader);

            var todoList = new StackPanel();
            void RenderTodos()
            {
                todoList.Children.Clear();
                var allTodos = ConfigService.Current.ScratchpadTodos.ToList();
                int doneCount = allTodos.Count(t => t.Done);
                todoCountTb.Text = $"{doneCount} of {allTodos.Count} complete";
                foreach (var todo in allTodos)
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
                        Content = EmptyStateCard.MakeIcon("fm-trash.png", 10),
                        Background = Brushes.Transparent,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(3),
                        ToolTip = "Delete task",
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

            var todoScroll = new ScrollViewer { MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = todoList };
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
            void SetActiveScratchTab(bool showChecklistFocus)
            {
                tabNotesLbl.Foreground = showChecklistFocus ? ThemeEngine.TextSecondaryBrush : ThemeEngine.AccentBrush;
                tabNotesLine.Background = showChecklistFocus ? Brushes.Transparent : ThemeEngine.AccentBrush;
                tabCheckLbl.Foreground = showChecklistFocus ? ThemeEngine.AccentBrush : ThemeEngine.TextSecondaryBrush;
                tabCheckLine.Background = showChecklistFocus ? ThemeEngine.AccentBrush : Brushes.Transparent;
                notesBox.Visibility = showChecklistFocus ? Visibility.Collapsed : Visibility.Visible;
                todoHeader.Visibility = showChecklistFocus ? Visibility.Visible : Visibility.Collapsed;
                todoScroll.Visibility = showChecklistFocus ? Visibility.Visible : Visibility.Collapsed;
                addRow.Visibility = showChecklistFocus ? Visibility.Visible : Visibility.Collapsed;
                if (showChecklistFocus) addTb.Focus();
                else notesBox.Focus();
            }
            tabNotesBtn.Click += (_, _) => SetActiveScratchTab(false);
            tabCheckBtn.Click += (_, _) => SetActiveScratchTab(true);
            todoHeader.Visibility = Visibility.Collapsed;
            todoScroll.Visibility = Visibility.Collapsed;
            addRow.Visibility = Visibility.Collapsed;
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
            var addBtn = MakeIconActionButton("Task", "fm-rename.png", AddTodo, 12);
            addBtn.Padding = new Thickness(10, 4, 10, 4);
            Grid.SetColumn(addBtn, 1);
            addRow.Children.Add(addTb);
            addRow.Children.Add(addBtn);
            stack.Children.Add(addRow);

            stack.Children.Add(MakeIconActionButton("Save to Desktop (.md)", "fm-save.png", () =>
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
                    string dest = ScreenshotOverlayWindow.GetUniqueCapturePath(
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                        $"Scratchpad-{DateTime.Now:yyyyMMdd-HHmmss}", ".md");
                    File.WriteAllText(dest, sb.ToString());
                    NotificationService.AddToast("Scratchpad", "Saved to Desktop", Path.GetFileName(dest));
                    _activeFlyout?.CloseSafe();
                }
                catch (Exception ex)
                {
                    NotificationService.AddToast("Scratchpad", "Save failed", ex.Message);
                }
            }));

            ShowFlyout(stack, 625, 55, maxHeight: 662);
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
                var appliedPrivacy = AudioService.GetMasterVolume();
                _volumeOsd ??= new VolumeOsdWindow();
                _volumeOsd.ShowVolume(appliedPrivacy.Percent, appliedPrivacy.IsMuted);
                foreach (var w in Win32ShellService.GetOpenWindows(includeIcons: false))
                {
                    if (!w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase))
                        Win32ShellService.MinimizeWindow(w.Hwnd);
                }
                NotificationService.AddToast("Privacy Mode", "Privacy Mode Enabled",
                    appliedPrivacy.IsMuted ? "Audio muted and windows minimized." : "Windows minimized. Audio could not be muted.");
            }
            else
            {
                AudioService.SetMute(_privacyPrevMuted);
                bool restored = AudioService.GetMasterVolume().IsMuted == _privacyPrevMuted;
                NotificationService.AddToast("Privacy Mode", "Privacy Mode Disabled",
                    restored ? "Audio mute state restored." : "Windows could not restore the previous mute state.");
            }
            UpdateLiveStatus();
        }

        private void BtnEmojiPicker_Click(object sender, RoutedEventArgs e)
        {
            var stack = new StackPanel();
            var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var hdrTitle = new TextBlock
            {
                Text = "Quick Emoji Picker",
                FontSize = 18.125,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            var lblCount = new TextBlock
            {
                FontSize = 13.75,
                Foreground = ThemeEngine.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(lblCount, 1);
            headerGrid.Children.Add(hdrTitle);
            headerGrid.Children.Add(lblCount);
            stack.Children.Add(headerGrid);

            var search = new TextBox
            {
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                CaretBrush = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 8),
                ToolTip = "Search emojis by name, keyword, or category (powered by Emoji Folder Icon)"
            };
            stack.Children.Add(search);

            string activeCategory = "All";
            var categoryButtons = new List<(string Cat, Button Btn)>();
            var catPanel = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };

            var categoryDefs = new List<(string FullName, string ShortLabel)> { ("All", "All") };
            foreach (var (catName, _, _) in EmojiFolderIconService.Categories)
            {
                string shortLabel = catName switch
                {
                    "Smileys & Emotion" => "Smileys",
                    "People & Body" => "People",
                    "Animals & Nature" => "Animals",
                    "Food & Drink" => "Food",
                    "Travel & Places" => "Travel",
                    _ => catName
                };
                categoryDefs.Add((catName, shortLabel));
            }

            void RefreshCategoryStyles()
            {
                foreach (var (cat, btn) in categoryButtons)
                {
                    bool selected = string.Equals(cat, activeCategory, StringComparison.OrdinalIgnoreCase);
                    btn.Background = selected ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
                    btn.Foreground = selected ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
                    btn.BorderBrush = selected ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
                }
            }

            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            System.Threading.CancellationTokenSource? renderCts = null;

            void Populate(string q)
            {
                renderCts?.Cancel();
                renderCts?.Dispose();
                renderCts = new System.Threading.CancellationTokenSource();
                var token = renderCts.Token;

                wrap.Children.Clear();
                var matches = EmojiFolderIconService.Search(q, activeCategory);
                var page = matches.Take(120).ToList();
                lblCount.Text = matches.Count > page.Count
                    ? $"{page.Count} / {matches.Count}"
                    : $"{page.Count}";

                var pending = new List<(string Emoji, Image Img)>();
                for (int i = 0; i < page.Count; i++)
                {
                    string captured = page[i];
                    var img = new Image
                    {
                        Width = 26,
                        Height = 26,
                        Stretch = Stretch.Uniform,
                        SnapsToDevicePixels = true
                    };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

                    var cached = EmojiFolderIconService.TryGetCachedIcon(captured, 96);
                    if (cached != null)
                    {
                        img.Source = cached;
                    }
                    else if (i < 28)
                    {
                        try { img.Source = EmojiFolderIconService.RenderEmojiIcon(captured, 96); }
                        catch { }
                    }
                    else
                    {
                        pending.Add((captured, img));
                    }

                    var b = new Button
                    {
                        Content = img,
                        Width = 40,
                        Height = 40,
                        Padding = new Thickness(4),
                        Margin = new Thickness(2),
                        Background = ThemeEngine.SurfaceBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        Cursor = System.Windows.Input.Cursors.Hand,
                        ToolTip = EmojiFolderIconService.GetEmojiName(captured)
                    };
                    b.Click += (_, _) =>
                    {
                        if (ClipboardService.CopyToClipboard(captured))
                            NotificationService.AddToast("Emoji Copied", $"{captured}  {EmojiFolderIconService.GetEmojiName(captured)}", "Ready to paste (Ctrl+V).");
                        else
                            NotificationService.AddToast("Emoji Copied", "Copy Failed", "The clipboard is in use by another app. Try again.");
                        _activeFlyout?.CloseSafe();
                    };
                    wrap.Children.Add(b);
                }

                if (pending.Count > 0)
                {
                    _ = Task.Run(async () =>
                    {
                        const int batchSize = 16;
                        var batch = new List<(Image Img, System.Windows.Media.Imaging.BitmapSource Src)>(batchSize);
                        for (int i = 0; i < pending.Count; i++)
                        {
                            if (token.IsCancellationRequested) return;
                            var (em, imgCtrl) = pending[i];
                            try
                            {
                                var src = EmojiFolderIconService.RenderEmojiIcon(em, 96);
                                batch.Add((imgCtrl, src));
                            }
                            catch { }

                            if (batch.Count >= batchSize || i == pending.Count - 1)
                            {
                                var toApply = batch.ToArray();
                                batch.Clear();
                                await Dispatcher.InvokeAsync(() =>
                                {
                                    if (token.IsCancellationRequested) return;
                                    foreach (var (target, bmp) in toApply)
                                        target.Source = bmp;
                                }, DispatcherPriority.Background);
                            }
                        }
                    }, token);
                }
            }

            foreach (var (fullName, shortLabel) in categoryDefs)
            {
                string capturedCat = fullName;
                var catBtn = new Button
                {
                    Content = shortLabel,
                    FontSize = 13.125,
                    FontWeight = FontWeights.SemiBold,
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(0, 0, 4, 4),
                    BorderThickness = new Thickness(1),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                catBtn.Click += (_, _) =>
                {
                    activeCategory = capturedCat;
                    RefreshCategoryStyles();
                    Populate(search.Text);
                };
                categoryButtons.Add((capturedCat, catBtn));
                catPanel.Children.Add(catBtn);
            }
            RefreshCategoryStyles();
            stack.Children.Add(catPanel);

            search.TextChanged += (_, _) => Populate(search.Text);
            Populate("");

            stack.Children.Add(new ScrollViewer
            {
                MaxHeight = 250,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = wrap
            });

            var openFullBtn = MakeIconActionButton("Open Emoji Folder Icon...", "fm-folder.png", () =>
            {
                _activeFlyout?.CloseSafe();
                EmojiFolderIconRequested?.Invoke();
            });
            openFullBtn.Margin = new Thickness(0, 8, 0, 0);
            stack.Children.Add(openFullBtn);

            ShowFlyout(stack, 380, 50);
            if (_activeFlyout != null)
            {
                _activeFlyout.Closed += (_, _) =>
                {
                    try { renderCts?.Cancel(); renderCts?.Dispose(); } catch { }
                };
            }
            Dispatcher.BeginInvoke(() => search.Focus(), DispatcherPriority.Input);
        }

        private void BtnScreenshot_Click(object sender, RoutedEventArgs e) => ScreenshotRequested?.Invoke();

        private void BtnColorPicker_Click(object sender, RoutedEventArgs e) => ColorPickerRequested?.Invoke();

        private int _focusDimPercent = 45;
        private bool _dimWithTimer;
        private bool _manualDim;

        private void ShowFocusDimmer()
        {
            if (_focusDimPercent <= 0) return;
            _focusDimmer ??= new FocusDimmerOverlayWindow();
            _focusDimmer.SetDimLevel(_focusDimPercent);
            _focusDimmer.Show();
        }

        private Action FillAmbientRow(UniformGrid row, Thickness margin)
        {
            var buttons = new List<(string Mode, Button Button)>();
            string shown = "";
            void Refresh()
            {
                string active = AmbientSoundService.ActiveMode;
                if (active == shown) return;
                shown = active;
                foreach (var (mode, button) in buttons)
                {
                    bool on = mode == active && mode != "Off";
                    button.Background = on ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
                    button.Foreground = on ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
                    button.BorderBrush = on ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
                }
            }
            foreach (var mode in new[] { "Brown", "Pink", "Rain", "Off" })
            {
                string icon = mode == "Off" ? "fm-stop.png" : (mode == "Rain" ? "fm-rain.png" : "fm-wave.png");
                var b = MakeIconActionButton(mode, icon, () =>
                {
                    if (mode == "Off") AmbientSoundService.Stop();
                    else AmbientSoundService.Play(mode);
                    Refresh();
                }, 12);
                b.ToolTip = mode == "Off" ? "Stop ambient sound" : $"Play {mode.ToLowerInvariant()} ambient sound";
                b.Margin = margin;
                buttons.Add((mode, b));
                row.Children.Add(b);
            }
            Refresh();
            return Refresh;
        }

        private void OpenFocusTimerFlyout()
        {
            var stack = new StackPanel();
            stack.Children.Add(MakeFlyoutHeader("Focus timer"));
            var phaseTb = new TextBlock
            {
                Text = FocusTimerService.IsBreak ? "BREAK SESSION" : "FOCUS SESSION",
                FontSize = 14.375,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.AccentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 2)
            };
            stack.Children.Add(phaseTb);

            var mono = TryFindResource("MonoFont") as FontFamily ?? new FontFamily("IBM Plex Mono, Cascadia Mono, Consolas");
            var timeTb = new TextBlock
            {
                Text = FocusTimerService.FormatRemaining(),
                FontFamily = mono,
                FontSize = 77.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12)
            };
            stack.Children.Add(timeTb);

            var elapsedFill = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = ThemeEngine.AccentBrush, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            var elapsedTrack = new Border { Height = 6, CornerRadius = new CornerRadius(3), Background = ThemeEngine.BorderBrush, Margin = new Thickness(24, 0, 24, 16), Child = elapsedFill };
            stack.Children.Add(elapsedTrack);

            var ctrlRow = new UniformGrid { Columns = 2, Margin = new Thickness(24, 0, 24, 14) };
            Action refresh = () => { };
            bool shownRunning = FocusTimerService.IsRunning;
            var btnStartPause = MakeIconActionButton(shownRunning ? "Pause" : "Start", shownRunning ? "fm-pause.png" : "fm-play.png", () =>
            {
                if (FocusTimerService.IsRunning) FocusTimerService.Pause();
                else FocusTimerService.StartOrResume();
                refresh();
            });
            btnStartPause.Background = ThemeEngine.AccentBrush;
            btnStartPause.Foreground = ThemeEngine.ContrastOnAccentBrush;
            btnStartPause.BorderBrush = ThemeEngine.AccentBrush;
            btnStartPause.FontWeight = FontWeights.SemiBold;
            btnStartPause.Margin = new Thickness(0, 0, 6, 0);
            var btnReset = MakeIconActionButton("Reset", "fm-restore.png", () =>
            {
                FocusTimerService.Reset();
                refresh();
            });
            btnReset.Margin = new Thickness(6, 0, 0, 0);
            ctrlRow.Children.Add(btnStartPause);
            ctrlRow.Children.Add(btnReset);
            stack.Children.Add(ctrlRow);

            stack.Children.Add(new Border { Height = 1, Background = ThemeEngine.BorderBrush, Margin = new Thickness(0, 0, 0, 12) });
            stack.Children.Add(new TextBlock { Text = "Session length", FontSize = 14.375, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(2, 0, 0, 6) });
            var lenRow = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 12) };
            foreach (var (lbl, w, brk) in new[] { ("25 / 5 min", 25, 5), ("50 / 10 min", 50, 10), ("15 min", 15, 3) })
            {
                int cw = w, cb = brk;
                var b = MakeIconActionButton(lbl, "fm-timer.png", () => { FocusTimerService.Configure(cw, cb); refresh(); }, 12);
                b.Margin = new Thickness(2, 0, 2, 0);
                lenRow.Children.Add(b);
            }
            stack.Children.Add(lenRow);

            stack.Children.Add(new TextBlock { Text = "Ambient sound", FontSize = 14.375, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(2, 0, 0, 6) });
            var ambRow = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 12) };
            var refreshAmbient = FillAmbientRow(ambRow, new Thickness(2, 0, 2, 0));
            stack.Children.Add(ambRow);

            var dndChk = new CheckBox
            {
                Content = "Silence notifications",
                IsChecked = NotificationService.IsFocusMode,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(2, 4, 0, 4)
            };
            dndChk.Click += (_, _) =>
            {
                if ((dndChk.IsChecked == true) != NotificationService.IsFocusMode) ToggleDndFocusMode();
                refresh();
            };
            stack.Children.Add(dndChk);

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            refresh = () =>
            {
                double rem = Math.Max(0, FocusTimerService.RemainingSeconds);
                phaseTb.Text = FocusTimerService.IsBreak ? "BREAK SESSION" : "FOCUS SESSION";
                timeTb.Text = FocusTimerService.FormatRemaining();
                if (shownRunning != FocusTimerService.IsRunning)
                {
                    shownRunning = FocusTimerService.IsRunning;
                    SetIconActionButton(btnStartPause, shownRunning ? "Pause" : "Start", shownRunning ? "fm-pause.png" : "fm-play.png");
                }
                dndChk.IsChecked = NotificationService.IsFocusMode;
                refreshAmbient();
                double trackW = elapsedTrack.ActualWidth > 0 ? elapsedTrack.ActualWidth : 400;
                double frac = Math.Clamp(1.0 - (rem / Math.Max(1.0, FocusTimerService.SessionSeconds)), 0.0, 1.0);
                elapsedFill.Width = trackW * frac;
            };
            timer.Tick += (_, _) => refresh();
            stack.Loaded += (_, _) => { refresh(); timer.Start(); };
            stack.Unloaded += (_, _) => timer.Stop();
            ShowFlyout(stack, 480, 60, maxHeight: 620);
            if (_activeFlyout != null) _activeFlyout.Closed += (_, _) => timer.Stop();
        }

        private void BtnFocusMode_Click(object sender, RoutedEventArgs e)
            => OpenFocusTimerFlyout();

        private void ToggleGameModeFromFlyout()
        {
            _activeFlyout?.CloseSafe();
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                bool on = PowerPlanService.ToggleGameMode();
                Dispatcher.BeginInvoke(() =>
                {
                    UpdateNotificationBadge();
                    NotificationService.AddToast("Power", on ? "Game Mode Enabled" : "Game Mode Disabled",
                        on ? "Focus mode is on. A performance power plan is used when one is available." : "Previous focus and power plan restored when possible.");
                });
            });
        }

        private void ToggleDndFocusMode()
        {
            bool on = !NotificationService.IsFocusMode;
            FocusTimerService.ReleaseDnd();
            NotificationService.IsFocusMode = on;
            BtnFocusMode.Background = on ? ThemeEngine.AccentBrush : Brushes.Transparent;
            BtnFocusMode.Foreground = on ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            if (on) { ApplyFocusStartEffects(); return; }

            _ = System.Threading.Tasks.Task.Run(AudioService.TickAutoDucking);
            _manualDim = false;
            _focusDimmer?.Hide();
            FocusModeToggled?.Invoke(false);
        }

        private void ApplyFocusStartEffects()
        {
            _ = System.Threading.Tasks.Task.Run(AudioService.TickAutoDucking);
            if (ConfigService.Current.MinimizeOthersOnFocus)
            {
                // Windows come back front to back. The flyout usually holds focus here,
                // so keep the frontmost window when none is marked active.
                var windows = Win32ShellService.GetOpenWindows(includeIcons: false).Where(w => !w.IsMinimized).ToList();
                var keep = windows.FirstOrDefault(w => w.IsActive) ?? windows.FirstOrDefault();
                foreach (var w in windows)
                {
                    if (w != keep && !w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase))
                        Win32ShellService.MinimizeWindow(w.Hwnd);
                }
            }
            ShowFocusDimmer();
            FocusModeToggled?.Invoke(true);
        }

        private void BtnNotifications_Click(object sender, RoutedEventArgs e)
        {
            NotificationService.MarkAllRead();

            var stack = new StackPanel();
            var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            headerGrid.Children.Add(MakeIconLabel("Notification Center", "fm-bell.png", 16, 8));
            var clearBtn = MakeIconActionButton("Clear", "fm-trash.png", () =>
            {
                NotificationService.ClearAll();
                ToastBannerWindow.DismissAll();
                _activeFlyout?.CloseSafe();
            }, 13);
            clearBtn.HorizontalAlignment = HorizontalAlignment.Right;
            clearBtn.Padding = new Thickness(8, 3, 8, 3);
            headerGrid.Children.Add(clearBtn);
            stack.Children.Add(headerGrid);

            var items = NotificationService.GetNotifications().ToList();
            string notifFilter = "All";
            var filterRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            stack.Children.Add(new TextBlock { Text = "NOTIFICATIONS", FontSize = 13.125, FontWeight = FontWeights.Bold, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(2, 0, 0, 4) });
            var scroll = new ScrollViewer { MaxHeight = 400, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var list = new StackPanel();

            void RenderNotifs()
            {
                list.Children.Clear();
                var filtered = items.Where(n => notifFilter switch
                {
                    "Errors" => ToastBannerWindow.IsErrorText(n.Title + " " + n.Body)
                             || (n.Title + " " + n.Body).Contains("cannot", StringComparison.OrdinalIgnoreCase),
                    "System" => !n.AppName.StartsWith("Windows", StringComparison.OrdinalIgnoreCase),
                    _ => true
                });

                foreach (var grp in filtered.GroupBy(x => x.AppName))
                {
                    var grpHeader = new Grid { Margin = new Thickness(0, 6, 0, 2) };
                    grpHeader.Children.Add(new TextBlock
                    {
                        Text = $"{grp.Key} ({grp.Count()})",
                        FontSize = 13.75,
                        FontWeight = FontWeights.Bold,
                        Foreground = ThemeEngine.AccentBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    var grpList = grp.ToList();
                    var clearAppBtn = MakeIconActionButton("Clear group", "fm-trash.png", () =>
                    {
                        NotificationService.RemoveNotifications(grpList);
                        foreach (var x in grpList) items.Remove(x);
                        ToastBannerWindow.DismissItems(grpList);
                        RenderNotifs();
                    });
                    clearAppBtn.Padding = new Thickness(6, 2, 6, 2);
                    clearAppBtn.FontSize = 12.5;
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
                            CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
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
                            Margin = new Thickness(0, 0, 110, 0),
                            HorizontalAlignment = HorizontalAlignment.Left
                        };
                        appBadge.Child = new TextBlock
                        {
                            Text = n.AppName == "Windows History" ? n.AppName : $"{n.AppName}  •  {n.Timestamp:HH:mm}",
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            FontSize = 12.5,
                            Foreground = ThemeEngine.ContrastOnAccentBrush,
                            FontWeight = FontWeights.Bold
                        };
                        topRow.Children.Add(appBadge);

                        var hoverActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Visible };
                        var capturedNotif = n;
                        var copyBtn = new Button
                        {
                            Content = "Copy text",
                            ToolTip = "Copy Notification Text",
                            Background = Brushes.Transparent,
                            Foreground = ThemeEngine.AccentBrush,
                            FontSize = 13.75,
                            BorderThickness = new Thickness(0),
                            Padding = new Thickness(6, 1, 6, 1),
                            Cursor = System.Windows.Input.Cursors.Hand
                        };
                        copyBtn.Click += (_, _) =>
                        {
                            // Confirm in place so copying does not add another notification.
                            copyBtn.Content = ClipboardService.CopyToClipboard($"[{capturedNotif.AppName}] {capturedNotif.Title}\n{capturedNotif.Body}".Trim())
                                ? "Copied" : "Try again";
                        };
                        var dismissBtn = new Button
                        {
                            Content = EmptyStateCard.MakeIcon("fm-close.png", 10),
                            Background = Brushes.Transparent,
                            Foreground = ThemeEngine.DangerBrush,
                            BorderThickness = new Thickness(0),
                            Padding = new Thickness(5, 2, 5, 2),
                            ToolTip = "Dismiss notification",
                            Cursor = System.Windows.Input.Cursors.Hand
                        };
                        dismissBtn.Click += (_, _) =>
                        {
                            NotificationService.RemoveNotification(capturedNotif);
                            items.Remove(capturedNotif);
                            ToastBannerWindow.DismissItem(capturedNotif);
                            RenderNotifs();
                        };
                        hoverActions.Children.Add(copyBtn);
                        hoverActions.Children.Add(dismissBtn);
                        card.MouseEnter += (_, _) => hoverActions.Opacity = 1.0;
                        card.MouseLeave += (_, _) => hoverActions.Opacity = 0.85;
                        topRow.Children.Add(hoverActions);

                    sp.Children.Add(topRow);
                    sp.Children.Add(new TextBlock
                    {
                        Text = n.Title,
                        FontSize = 15.625,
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
                            FontSize = 14.375,
                            Foreground = ThemeEngine.TextSecondaryBrush,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 2, 0, 0)
                        });
                    }
                    if (!string.IsNullOrWhiteSpace(n.ActionLabel) && n.ActionCallback != null)
                    {
                        var actBtn = MakeActionButton(n.ActionLabel, () =>
                        {
                            _activeFlyout?.CloseSafe();
                            NotificationService.InvokeAction(capturedNotif);
                        });
                        actBtn.HorizontalAlignment = HorizontalAlignment.Right;
                        actBtn.Margin = new Thickness(0, 6, 0, 0);
                        sp.Children.Add(actBtn);
                    }
                    card.Child = sp;
                    list.Children.Add(card);
                }
            }
                if (list.Children.Count == 0)
                {
                    string emptyTitle = notifFilter == "All"
                        ? "No new Windows notifications"
                        : $"No {notifFilter.ToLowerInvariant()} notifications";
                    string emptyHint = notifFilter == "All"
                        ? "New alerts from Windows and Smart DE will appear here."
                        : "Choose All to view recent notifications.";
                    list.Children.Add(EmptyStateCard.Create(emptyTitle, emptyHint, "🔔", new Thickness(0, 6, 0, 8)));
                }
            }

            var filterButtons = new List<(string Name, Button Btn)>();
            void RefreshFilterStyles()
            {
                foreach (var (name, btn) in filterButtons)
                {
                    bool active = name == notifFilter;
                    btn.Background = active ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
                    btn.Foreground = active ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
                    btn.BorderBrush = active ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
                }
            }

            foreach (var f in new[] { "All", "System", "Errors" })
            {
                string capF = f;
                var fb = MakeActionButton(capF, () => { notifFilter = capF; RefreshFilterStyles(); RenderNotifs(); });
                fb.Padding = new Thickness(12, 4, 12, 4);
                fb.Margin = new Thickness(0, 0, 6, 0);
                fb.FontSize = 14.375;
                fb.FontWeight = FontWeights.SemiBold;
                filterButtons.Add((capF, fb));
                filterRow.Children.Add(fb);
            }
            RefreshFilterStyles();
            stack.Children.Add(filterRow);
            RenderNotifs();
            scroll.Content = list;
            stack.Children.Add(scroll);

            var footer = new UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
            footer.Children.Add(MakeIconActionButton("Windows Action Center", "fm-bell.png", () =>
            {
                _activeFlyout?.CloseSafe();
                NotificationService.OpenWindowsNotificationCenter();
            }));
            footer.Children.Add(MakeIconActionButton("Notification Settings", "fm-props.png", () =>
            {
                Win32ShellService.OpenWindowsSettings("ms-settings:notifications");
                _activeFlyout?.CloseSafe();
            }));
            stack.Children.Add(footer);

            bool notifPanelAlive = true;
            ShowFlyout(stack, 497, 20, maxHeight: 615);
            bool refreshQueued = false;
            Action liveNotifs = () => Dispatcher.BeginInvoke(() =>
            {
                if (refreshQueued || !notifPanelAlive) return;
                refreshQueued = true;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () =>
                {
                    refreshQueued = false;
                    if (!notifPanelAlive) return;
                    NotificationService.MarkAllRead();
                    items = NotificationService.GetNotifications().ToList();
                    RenderNotifs();
                });
            });
            if (_activeFlyout is { IsVisible: true } notifFlyout)
            {
                NotificationService.NotificationsChanged += liveNotifs;
                notifFlyout.Closed += (_, _) => { notifPanelAlive = false; NotificationService.NotificationsChanged -= liveNotifs; };
            }
            else notifPanelAlive = false;

            _ = Task.Run(NotificationService.LoadFromWindowsDatabase);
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
                FontSize = 13.75,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, -4, 0, 8)
            });

            stack.Children.Add(MakeIconActionButton("User Settings", "fm-props.png", () => { Win32ShellService.OpenWindowsSettings("ms-settings:yourinfo"); _activeFlyout?.CloseSafe(); }));
            stack.Children.Add(new Separator { Margin = new Thickness(0, 6, 0, 6) });

            stack.Children.Add(MakeIconActionButton("More Power Options...", "fm-power.png", () =>
            {
                _activeFlyout?.CloseSafe();
                PowerOverlayRequested?.Invoke();
            }));
            // Exit is disabled while Smart DE is replacing the Windows
            // desktop. The menu is rebuilt on each open and the handler
            // also checks the active mode before shutting down.
            var restoreExitBtn = MakeIconActionButton("Exit & Restore Windows Taskbar", "fm-exit.png", () =>
            {
                _activeFlyout?.CloseSafe();
                App.RequestRestoreTaskbarShutdown();
            });
            if (App.IsRestoreTaskbarExitBlocked())
            {
                restoreExitBtn.IsEnabled = false;
                restoreExitBtn.Opacity = 0.5;
                restoreExitBtn.ToolTip = "Disabled while Smart DE desktop mode is active. Turn off desktop mode first.";
            }
            stack.Children.Add(restoreExitBtn);

            ShowFlyout(stack, 290, 10);
        }

        private FrameworkElement MakeFlyoutHeader(string title)
        {
            string t = title.ToLowerInvariant();
            string iconFile = t.Contains("battery") || t.Contains("power") ? "fm-battery.png"
                : t.Contains("workspace") ? "fm-grid.png"
                : t.Contains("now playing") ? "fm-music.png"
                : t.Contains("active app") ? "fm-apps.png"
                : t.Contains("window stacker") ? "fm-tile.png"
                : t.Contains("weather") ? "fm-partly-cloudy.png"
                : t.Contains("tray") ? "fm-pin.png"
                : t.Contains("removable") || t.Contains("usb") ? "fm-usb.png"
                : t.Contains("keyboard") ? "fm-keyboard.png"
                : t.Contains("bluetooth") ? "fm-bluetooth.png"
                : t.Contains("wi-fi") || t.Contains("wifi") ? "fm-wifi.png"
                : t.Contains("volume") ? "fm-volume.png"
                : t.Contains("output device") ? "fm-headphones.png"
                : t.Contains("sound mixer") ? "fm-sliders.png"
                : t.Contains("drop shelf") ? "fm-tray-shelf.png"
                : t.Contains("scratchpad") ? "fm-snippet.png"
                : t.Contains("focus timer") ? "fm-timer.png"
                : t.Contains("signed in") ? "fm-users.png"
                : "fm-calendar.png";

            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 8),
                VerticalAlignment = VerticalAlignment.Center
            };
            var img = new Image
            {
                Source = GetFmIcon(iconFile),
                Width = 16,
                Height = 16,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            row.Children.Add(img);
            row.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 17.5,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            return row;
        }

        private static readonly Dictionary<string, System.Windows.Media.Imaging.BitmapImage> _fmIconCache = new(StringComparer.OrdinalIgnoreCase);

        private static System.Windows.Media.Imaging.BitmapImage GetFmIcon(string fileName)
        {
            if (!_fmIconCache.TryGetValue(fileName, out var bmp))
            {
                bmp = LoadFmBitmap(fileName) ?? LoadFmBitmap("fm-folder.png")
                    ?? new System.Windows.Media.Imaging.BitmapImage();
                if (bmp.CanFreeze) bmp.Freeze();
                _fmIconCache[fileName] = bmp;
            }
            return bmp;
        }

        private static System.Windows.Media.Imaging.BitmapImage? LoadFmBitmap(string fileName)
        {
            try
            {
                var uri = new Uri($"pack://application:,,,/Assets/FileManager/{fileName}", UriKind.Absolute);
                if (Application.GetResourceStream(uri)?.Stream == null) return null;
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = uri;
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private static FrameworkElement MakeIconLabel(string text, string fileName, double size = 14, double gap = 7)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var img = new Image
            {
                Source = GetFmIcon(fileName),
                Width = size,
                Height = size,
                Margin = new Thickness(0, 0, string.IsNullOrEmpty(text) ? 0 : gap, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            sp.Children.Add(img);
            if (!string.IsNullOrEmpty(text))
                sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }

        private Button MakeIconActionButton(string text, string fileName, Action onClick, double iconSize = 14)
        {
            var b = MakeActionButton("", onClick);
            b.Content = MakeIconLabel(text, fileName, iconSize);
            return b;
        }

        private static void SetIconActionButton(Button b, string text, string fileName, double iconSize = 14)
        {
            b.Content = MakeIconLabel(text, fileName, iconSize);
        }

        internal static Button? FindBarButton(DependencyObject? source)
        {
            while (source != null)
            {
                if (source is Button button) return button;
                // OriginalSource may be a Run or Span inside the button label.
                source = source is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(source) ?? LogicalTreeHelper.GetParent(source)
                    : LogicalTreeHelper.GetParent(source);
            }
            return null;
        }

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

        private Button MakeMiniFmIconButton(string fileName, string tip, Action onClick, double size = 12)
        {
            var b = new Button
            {
                Content = MakeIconLabel("", fileName, size, 0),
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
