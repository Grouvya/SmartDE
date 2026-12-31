using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using FlipperLogin.App.Tray;
using FlipperLogin.Core.Models;
using FlipperLogin.Core.Security;
using FlipperLogin.Core.Services;
using FlipperLogin.Core.Usb;
using Microsoft.Win32;
using WpfApplication = System.Windows.Application;

namespace FlipperLogin.App.Views;

public partial class MainWindow : Window
{
    private const long MaximumFlipperInstallerBytes = 512L * 1024 * 1024;
    private const int MaximumChecksumFileBytes = 1024 * 1024;
    private const int MaximumReleaseMetadataBytes = 2 * 1024 * 1024;
    private readonly FlipperLoginBackend _backend;
    private readonly TrayIconManager? _tray;
    private readonly UnplugLockMonitor _unplugMonitor;
    private readonly BluetoothLeProximity _bleProximity;
    private readonly DispatcherTimer _pollTimer;

    private SystemSnapshot? _snapshot;
    private FlipperHostThemeSnapshot? _hostTheme;
    private bool _suppressUiEvents;
    private bool _hostMonitorPaused;
    private bool _isDirty;
    private bool _reallyExiting;
    private bool _pollInFlight;
    private bool _lockOnUnplugEnabled;
    private bool _isSessionLocked;
    private bool _notifiedDisconnectCountdown;
    private DeviceMode _lastHostNotifiedMode = DeviceMode.Disconnected;
    private bool _hasHostModeSample;
    private bool _deviceEventPending;
    private bool _showReadinessCard = true;
    private DateTime _settingsStamp;
    private int _settingsCheckTicks;
    private IntPtr _usbNotifyHandle;
    private IntPtr _hidNotifyHandle;
    private HwndSource? _hwndSource;

    /// <summary>When hosted inside Smart DE, Close/Quit hides instead of shutting down Smart DE and uses Smart DE's notifications &amp; themes.</summary>
    public bool EmbeddedInHost { get; }
    public bool AllowHostClose { get; set; }
    public event Action<string>? HostThemeSelected;
    public event Action<string, string, string>? HostNotificationRequested;
    public event Action? HostAdminRestartRequested;

    public MainWindow(FlipperLoginBackend backend, bool startInTray, bool embeddedInHost = false)
    {
        EmbeddedInHost = embeddedInHost;
        InitializeComponent();
        _backend = backend;
        _unplugMonitor = new UnplugLockMonitor();
        _bleProximity = new BluetoothLeProximity();
        if (!embeddedInHost)
        {
            _tray = new TrayIconManager();
            _tray.OpenRequested += () => Dispatcher.Invoke(ShowAndActivate);
            _tray.TestLoginRequested += () => Dispatcher.Invoke(() => { ShowAndActivate(); OpenTestLogin(); });
            _tray.LockNowRequested += () => UnplugLockMonitor.TriggerLockScreenNow();
            _tray.LockOnUnplugToggled += enabled => Dispatcher.Invoke(() => ApplyUnplugLockPreference(enabled));
            _tray.ExitRequested += () => Dispatcher.Invoke(QuitApplication);
        }
        else
        {
            // Smart DE already runs Flipper Login in-process and manages Windows startup
            if (StartWithWindowsRow != null) StartWithWindowsRow.Visibility = Visibility.Collapsed;
            if (StartWithWindowsSeparator != null) StartWithWindowsSeparator.Visibility = Visibility.Collapsed;
            if (QuitMenuItem != null) QuitMenuItem.Header = "Close Window";
        }

        SourceInitialized += (_, _) =>
        {
            RegisterUsbNotifications();
            if (_hostTheme != null)
                FlipperThemeHost.ApplyChromeBorderStyle(RootBorder, HeaderStrip, HeaderTitleText, _hostTheme, WindowState == WindowState.Maximized);
        };
        SizeChanged += (_, e) => UpdateResponsiveLayout(e.NewSize.Width);
        Loaded += (_, _) => UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width);
        StateChanged += (_, _) => UpdateWindowStateChrome();
        SystemEvents.SessionSwitch += OnSessionSwitch;

        _pollTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(1000)
        };
        _pollTimer.Tick += (_, _) => PollUsbAndMonitor();

        if (embeddedInHost && startInTray)
        {
            Hide();
            Dispatcher.BeginInvoke(() =>
            {
                if (_reallyExiting) return;
                try { RefreshAll(); } catch { }
                _pollTimer.Start();
            }, DispatcherPriority.Background);
        }
        else
        {
            RefreshAll();
            _pollTimer.Start();
            if (startInTray)
            {
                Hide();
            }
        }
    }

    public void OpenForHost()
    {
        if (_hostMonitorPaused && !_reallyExiting)
        {
            _hostMonitorPaused = false;
            try { _pollTimer.Start(); } catch { }
        }
        RefreshKeepingEdits();
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width);
        Activate();
    }

    public void ApplyHostTheme(FlipperHostThemeSnapshot theme)
    {
        if (theme == null) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplyHostTheme(theme));
            return;
        }

        _hostTheme = theme;
        FlipperThemeHost.ApplyHostTheme(theme);
        FlipperThemeHost.ApplySnapshotToResources(Resources, theme);
        FlipperThemeHost.ApplyChromeBorderStyle(RootBorder, HeaderStrip, HeaderTitleText, theme, WindowState == WindowState.Maximized);

        if (TopHairline != null)
            TopHairline.Visibility = (theme.IsClassicRetroMode || WindowState == WindowState.Maximized) ? Visibility.Collapsed : Visibility.Visible;

        RebuildHostAppearanceMenu(theme);
        if (_snapshot != null)
        {
            UpdateHeroCard(_snapshot);
            RenderKeysList(_snapshot);
            UpdateReadinessChecklist(_snapshot);
        }
    }

    private void RebuildHostAppearanceMenu(FlipperHostThemeSnapshot theme)
    {
        if (AppearanceMenuItem == null || theme.AvailableThemeNames.Count == 0) return;
        AppearanceMenuItem.Items.Clear();
        foreach (string name in theme.AvailableThemeNames)
        {
            string captured = name;
            var mi = new System.Windows.Controls.MenuItem
            {
                Header = captured,
                IsCheckable = true,
                IsChecked = string.Equals(captured, theme.ThemeName, StringComparison.OrdinalIgnoreCase)
            };
            mi.Click += (_, _) => HostThemeSelected?.Invoke(captured);
            AppearanceMenuItem.Items.Add(mi);
        }
    }

    private void UpdateWindowStateChrome()
    {
        bool maximized = WindowState == WindowState.Maximized;
        if (BtnMaximize != null)
            BtnMaximize.Content = maximized ? "\uE923" : "\uE922";
        if (_hostTheme != null)
            FlipperThemeHost.ApplyChromeBorderStyle(RootBorder, HeaderStrip, HeaderTitleText, _hostTheme, maximized);
        else if (RootBorder != null)
        {
            RootBorder.Margin = new Thickness(maximized ? 0 : 8);
            RootBorder.CornerRadius = new CornerRadius(maximized ? 0 : 16);
            RootBorder.BorderThickness = new Thickness(maximized ? 0 : 1);
        }
        if (TopHairline != null)
            TopHairline.Visibility = (maximized || _hostTheme?.IsClassicRetroMode == true) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateResponsiveLayout(double width)
    {
        if (width <= 0 || double.IsNaN(width)) return;
        try
        {
            bool narrow = width < 620;
            if (KeysHeaderBtnCol != null && KeysHeaderTextPanel != null && KeysHeaderBtnPanel != null)
            {
                if (narrow)
                {
                    KeysHeaderBtnCol.Width = new GridLength(0);
                    Grid.SetColumnSpan(KeysHeaderTextPanel, 2);
                    Grid.SetRow(KeysHeaderBtnPanel, 1);
                    Grid.SetColumn(KeysHeaderBtnPanel, 0);
                    Grid.SetColumnSpan(KeysHeaderBtnPanel, 2);
                    KeysHeaderBtnPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                    KeysHeaderBtnPanel.Margin = new Thickness(0, 8, 0, 0);
                }
                else
                {
                    KeysHeaderBtnCol.Width = GridLength.Auto;
                    Grid.SetColumnSpan(KeysHeaderTextPanel, 1);
                    Grid.SetRow(KeysHeaderBtnPanel, 0);
                    Grid.SetColumn(KeysHeaderBtnPanel, 1);
                    Grid.SetColumnSpan(KeysHeaderBtnPanel, 1);
                    KeysHeaderBtnPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
                    KeysHeaderBtnPanel.Margin = new Thickness(0);
                }
            }

            if (BleControlsCol != null && BleInfoPanel != null && BleControlsPanel != null)
            {
                if (narrow)
                {
                    BleControlsCol.Width = new GridLength(0);
                    Grid.SetColumnSpan(BleInfoPanel, 2);
                    Grid.SetRow(BleControlsPanel, 1);
                    Grid.SetColumn(BleControlsPanel, 0);
                    Grid.SetColumnSpan(BleControlsPanel, 2);
                    BleControlsPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                    BleControlsPanel.Margin = new Thickness(0, 8, 0, 0);
                }
                else
                {
                    BleControlsCol.Width = GridLength.Auto;
                    Grid.SetColumnSpan(BleInfoPanel, 1);
                    Grid.SetRow(BleControlsPanel, 0);
                    Grid.SetColumn(BleControlsPanel, 1);
                    Grid.SetColumnSpan(BleControlsPanel, 1);
                    BleControlsPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
                    BleControlsPanel.Margin = new Thickness(0);
                }
            }
        }
        catch { }
    }

    private void HeaderStrip_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            e.Handled = true;
            return;
        }
        if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
            try { DragMove(); } catch { }
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnMaximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        if (EmbeddedInHost && !AllowHostClose) { Hide(); return; }
        Close();
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock)
            {
                _isSessionLocked = true;
                _unplugMonitor.NotifySessionLocked();
            }
            else if (e.Reason == SessionSwitchReason.SessionUnlock)
            {
                _isSessionLocked = false;
                if (_hostMonitorPaused) return;
                _unplugMonitor.Enabled = _lockOnUnplugEnabled;
                _unplugMonitor.Update(FlipperUsbDetector.DetectFlipper(), _bleProximity.IsFlipperNearby);
            }
        });
    }

    private void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    private void QuitApplication()
    {
        if (EmbeddedInHost && !AllowHostClose)
        {
            Hide();
            return;
        }
        _reallyExiting = true;
        UnregisterUsbNotifications();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _pollTimer.Stop();
        _bleProximity.Dispose();
        _tray?.Dispose();
        if (!EmbeddedInHost)
            WpfApplication.Current.Shutdown();
        else
            Close();
    }

    public void PauseBackgroundServicesForHost()
    {
        _hostMonitorPaused = true;
        try { _pollTimer.Stop(); } catch { }
        try { _unplugMonitor.Enabled = false; } catch { }
        try { StopBleProximity(); } catch { }
        try { Hide(); } catch { }
    }

    public void ResumeBackgroundServicesForHost()
    {
        if (_reallyExiting) return;
        _hostMonitorPaused = false;
        try { _pollTimer.Start(); } catch { }
        try { _unplugMonitor.Enabled = _lockOnUnplugEnabled; } catch { }
    }

    public void StopBackgroundServicesForHost()
    {
        AllowHostClose = true;
        _reallyExiting = true;
        try { _pollTimer.Stop(); } catch { }
        try { UnregisterUsbNotifications(); } catch { }
        try { SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }
        try { _bleProximity.Dispose(); } catch { }
        try { _tray?.Dispose(); } catch { }
    }

    public void CloseForHost()
    {
        AllowHostClose = true;
        _reallyExiting = true;
        try
        {
            UnregisterUsbNotifications();
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            _pollTimer.Stop();
            _bleProximity.Dispose();
            _tray?.Dispose();
        }
        catch { }
        try { Close(); } catch { }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (EmbeddedInHost && !AllowHostClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (!AllowHostClose && !_reallyExiting && (_snapshot?.Settings.MinimizeToTray ?? true))
        {
            e.Cancel = true;
            Hide();
            return;
        }
        UnregisterUsbNotifications();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _pollTimer.Stop();
        _bleProximity.Dispose();
        _tray?.Dispose();
        base.OnClosing(e);
    }

    private async void PollUsbAndMonitor()
    {
        if (_pollInFlight || _reallyExiting) return;
        if (_hostMonitorPaused) return;
        ReloadExternallyChangedSettings();
        // When hidden inside Smart DE with Lock-on-Unplug and BLE both off,
        // skip the periodic 1s USB/disk/DPAPI poll (WM_DEVICECHANGE still wakes us on USB events).
        if (!_deviceEventPending && EmbeddedInHost && !IsVisible && !_lockOnUnplugEnabled && !(_snapshot?.Settings.EnableBleProximity ?? false))
            return;

        _deviceEventPending = false;
        _pollInFlight = true;
        try
        {
            var flipper = await Task.Run(() => FlipperUsbDetector.DetectFlipper());
            if (_reallyExiting) return;
            _bleProximity.EnsureRunning();
            if (!_isSessionLocked)
            {
                _unplugMonitor.Enabled = _lockOnUnplugEnabled;
                bool bleNearby = _bleProximity.IsFlipperNearby;
                _unplugMonitor.Update(flipper, bleNearby);

                if (_unplugMonitor.IsCountingDown)
                {
                    if (!_notifiedDisconnectCountdown && (_snapshot?.Settings.NotifyOnChange ?? true))
                    {
                        _notifiedDisconnectCountdown = true;
                        string devName = _snapshot?.PrimaryDeviceName ?? "Flipper Zero";
                        _tray?.ShowUnplugWarning(devName, _unplugMonitor.Debounce.TotalSeconds);
                        if (EmbeddedInHost)
                            HostNotificationRequested?.Invoke("Flipper Login", $"{devName} Unplugged",
                                $"Locking screen in {_unplugMonitor.Debounce.TotalSeconds:0.#}s unless reconnected.");
                    }
                }
                else
                {
                    _notifiedDisconnectCountdown = false;
                }
            }

            var prevFlipper = _snapshot?.Flipper;
            bool deviceChanged = prevFlipper is null || prevFlipper != flipper;
            if (!IsVisible && !deviceChanged && _snapshot is not null)
                return;

            var snap = await Task.Run(() => _backend.GetSnapshot(flipper));
            if (_reallyExiting) return;
            _snapshot = snap;

            _tray?.UpdateStatus(snap.Flipper, snap.Settings.NotifyOnChange);
            if (EmbeddedInHost)
            {
                if (snap.Settings.NotifyOnChange && _hasHostModeSample && snap.Flipper.Mode != _lastHostNotifiedMode)
                {
                    if (snap.Flipper.IsU2fReady)
                        HostNotificationRequested?.Invoke("Flipper Login", "U2F Ready", $"{snap.Flipper.DisplayName} is ready in U2F mode.");
                    else if (snap.Flipper.Mode == DeviceMode.NormalUsb)
                        HostNotificationRequested?.Invoke("Flipper Login", "USB Connected", $"{snap.Flipper.DisplayName} connected. Open Apps → USB → U2F to authenticate.");
                }
                _lastHostNotifiedMode = snap.Flipper.Mode;
                _hasHostModeSample = true;
            }

            if (deviceChanged)
            {
                UpdateHeroCard(snap);
            }
            if (IsVisible)
            {
                UpdateReadinessChecklist(snap);
                UpdateBleStatusUi(snap.Settings);
            }
        }
        catch
        {
            // Transient USB enumeration errors shouldn't disrupt polling
        }
        finally
        {
            _pollInFlight = false;
        }
    }

    private static DateTime GetSettingsStamp()
    {
        try { return File.GetLastWriteTimeUtc(AppConstants.UserSettingsPath); }
        catch { return default; }
    }

    // Preferences saved in the separate administrator window must reach the background monitor.
    private void ReloadExternallyChangedSettings()
    {
        if (!EmbeddedInHost || _snapshot is null || ++_settingsCheckTicks < 3) return;
        _settingsCheckTicks = 0;
        if (GetSettingsStamp() == _settingsStamp) return;
        try { RefreshKeepingEdits(); } catch { _settingsStamp = GetSettingsStamp(); }
    }

    private UserSettings SaveUserSettings(UserSettings settings)
    {
        try
        {
            var saved = ConfigStore.SaveUserSettings(settings);
            _settingsStamp = GetSettingsStamp();
            if (_snapshot is not null) _snapshot = _snapshot with { Settings = saved };
            return saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ThemedMessageDialog.Show(this, $"Could not save this preference: {ex.Message}", "Flipper Login",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return settings.Normalized();
        }
    }

    private void StopBleProximity()
    {
        // Turning tracking off is not the same as the device walking away.
        if (_bleProximity.IsFlipperNearby) _unplugMonitor.Reset();
        _bleProximity.Stop();
    }

    private void RefreshKeepingEdits()
    {
        if (!_isDirty) { RefreshAll(); return; }

        int mode = AuthModeCombo.SelectedIndex;
        bool? logon = EnableLogonToggle.IsChecked, unlock = EnableUnlockToggle.IsChecked,
              uac = EnableUacToggle.IsChecked, autoPrompt = AutoPromptU2fToggle.IsChecked;
        RefreshAll();
        _suppressUiEvents = true;
        try
        {
            AuthModeCombo.SelectedIndex = mode;
            EnableLogonToggle.IsChecked = logon;
            EnableUnlockToggle.IsChecked = unlock;
            EnableUacToggle.IsChecked = uac;
            AutoPromptU2fToggle.IsChecked = autoPrompt;
            UpdateAuthModeSubtitle(SelectedAuthMode, _snapshot?.PrimaryDeviceName ?? "Flipper Zero");
            SetDirty(true);
        }
        finally { _suppressUiEvents = false; }
    }

    private void RefreshAll()
    {
        _suppressUiEvents = true;
        try
        {
            _settingsStamp = GetSettingsStamp();
            var snap = _backend.GetSnapshot();
            _snapshot = snap;
            if (!_hasHostModeSample || IsVisible)
            {
                _lastHostNotifiedMode = snap.Flipper.Mode;
                _hasHostModeSample = true;
            }

            AdminBadge.Visibility = snap.IsElevated ? Visibility.Visible : Visibility.Collapsed;
            AdminNoticeBanner.Visibility = snap.IsElevated ? Visibility.Collapsed : Visibility.Visible;

            UpdateThemeMenuChecks(snap.Settings.Theme);
            UpdateHeroCard(snap);
            RenderKeysList(snap);

            // Sync AuthMode combo
            AuthModeCombo.SelectedIndex = snap.AuthConfig.ParsedMode switch
            {
                AuthMode.Standalone => 1,
                AuthMode.TwoFactor => 2,
                _ => 0
            };
            UpdateAuthModeSubtitle(snap.AuthConfig.ParsedMode, snap.PrimaryDeviceName);

            string secretKindLabel = snap.StoredCredentialKind == CredentialSecretKind.Pin ? "Windows Hello PIN" : "Windows Password";
            if (snap.HasStoredPassword)
            {
                VaultStatusSubtitle.Text = $"Linked {secretKindLabel} for {snap.Domain}\\{snap.Username} (encrypted with DPAPI LocalMachine).";
                LinkAccountBtn.Content = snap.StoredCredentialKind == CredentialSecretKind.Pin ? "Update PIN" : "Update Password";
            }
            else if (snap.HasWindowsHelloPin)
            {
                VaultStatusSubtitle.Text = "Windows Hello PIN detected — link your PIN for Passwordless & Standalone modes.";
                LinkAccountBtn.Content = "Link PIN";
            }
            else
            {
                VaultStatusSubtitle.Text = "Not linked yet — required for Passwordless & Standalone modes.";
                LinkAccountBtn.Content = "Link Password";
            }

            _lockOnUnplugEnabled = snap.Settings.LockOnUnplug;
            LockOnUnplugToggle.IsChecked = _lockOnUnplugEnabled;
            _unplugMonitor.Debounce = TimeSpan.FromMilliseconds(snap.Settings.UnplugDebounceMs);
            _unplugMonitor.PauseInPresentation = snap.Settings.PauseLockInPresentation;
            _unplugMonitor.Enabled = _lockOnUnplugEnabled && !_hostMonitorPaused;
            _tray?.SetUnplugLockChecked(_lockOnUnplugEnabled);
            SelectDebounceCombo(snap.Settings.UnplugDebounceMs);

            PauseInPresentationToggle.IsChecked = snap.Settings.PauseLockInPresentation;
            QuickLockHotkeyToggle.IsChecked = snap.Settings.QuickLockHotkeyEnabled;
            UpdateQuickLockHotkey(snap.Settings.QuickLockHotkeyEnabled);
            BleProximityToggle.IsChecked = snap.Settings.EnableBleProximity;
            _bleProximity.RssiThreshold = (short)snap.Settings.BleRssiThreshold;
            _bleProximity.TargetBluetoothAddress = snap.Settings.BleDeviceAddress;
            SelectBleRssiCombo(snap.Settings.BleRssiThreshold);
            if (_hostMonitorPaused)
                StopBleProximity();
            else if (snap.Settings.EnableBleProximity)
                _bleProximity.Start();
            else
                StopBleProximity();
            if (!_isSessionLocked && !_hostMonitorPaused)
                _unplugMonitor.Update(snap.Flipper, _bleProximity.IsFlipperNearby);
            UpdateBleStatusUi(snap.Settings);

            bool providerActive = snap.ProviderRegistered;
            EnableLogonToggle.IsChecked = providerActive && snap.AuthConfig.EnableLogon;
            EnableUnlockToggle.IsChecked = providerActive && snap.AuthConfig.EnableUnlock;
            EnableUacToggle.IsChecked = providerActive && snap.AuthConfig.EnableUac;
            AutoPromptU2fToggle.IsChecked = snap.AuthConfig.AutoPromptU2f;
            StartWithWindowsToggle.IsChecked = snap.Settings.StartWithWindows;

            _tray?.UpdateStatus(snap.Flipper, notifyOnChange: false);
            UpdateReadinessChecklist(snap);
            SetDirty(false);
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void FlipperInlineTheme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button b && b.Tag is string mode)
        {
            var mi = new System.Windows.Controls.MenuItem { Tag = mode };
            Theme_Click(mi, e);
        }
    }

    private void FlipperNav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string section) return;
        foreach (var nb in new[] { NavSetupBtn, NavKeysBtn, NavAuthBtn, NavProximityBtn, NavDiagnosticsBtn, NavBackupBtn, NavAppearanceBtn })
        {
            if (nb == btn)
            {
                nb.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x50, 0x39, 0x2D));
                nb.SetResourceReference(BorderBrushProperty, "FlipperOrangeBrush");
                nb.SetResourceReference(ForegroundProperty, "FlipperOrangeBrush");
            }
            else
            {
                nb.ClearValue(BackgroundProperty);
                nb.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
                nb.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
            }
        }
        bool all = section == "setup";
        HeroCard.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
        _showReadinessCard = all;
        if (_snapshot != null) UpdateReadinessChecklist(_snapshot);
        else ReadinessCard.Visibility = all ? Visibility.Visible : Visibility.Collapsed;
        KeysHeaderGrid.Visibility = (all || section == "keys") ? Visibility.Visible : Visibility.Collapsed;
        KeysCardBorder.Visibility = (all || section == "keys") ? Visibility.Visible : Visibility.Collapsed;
        IntegrationHeaderPanel.Visibility = (all || section is "auth" or "proximity") ? Visibility.Visible : Visibility.Collapsed;
        IntegrationCardBorder.Visibility = (all || section is "auth" or "proximity") ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsInlineCard.Visibility = section == "diagnostics" ? Visibility.Visible : Visibility.Collapsed;
        BackupInlineCard.Visibility = section == "backup" ? Visibility.Visible : Visibility.Collapsed;
        AppearanceInlineCard.Visibility = section == "appearance" ? Visibility.Visible : Visibility.Collapsed;
        FlipperBodyScroll.ScrollToHome();
        if (section == "proximity") BleRowGrid.BringIntoView();
    }

    private void UpdateHeroCard(SystemSnapshot snap)
    {
        UsbLookupProgress.Visibility = Visibility.Collapsed;
        var f = snap.Flipper;
        HeroTitle.Text = f.Mode == DeviceMode.Disconnected ? "Flipper Zero" : f.DisplayName;
        UsbGuidancePanel.Visibility = Visibility.Collapsed;

        switch (f.Mode)
        {
            case DeviceMode.U2fReady:
            case DeviceMode.OtherFidoReady:
                HeroCard.SetResourceReference(BorderBrushProperty, "ReadyGreenBorderBrush");
                StatusPill.SetResourceReference(BackgroundProperty, "ReadyGreenSoftBrush");
                StatusPillText.SetResourceReference(ForegroundProperty, "ReadyGreenBrush");
                StatusPillText.Text = "U2F Ready";
                HeroSubtitle.Text = $"Connected in U2F Security Key mode · USB {f.VendorId}:{f.ProductId}" +
                                    (f.HidAccessible ? "" : " · Run as Admin to register/test");
                break;

            case DeviceMode.NormalUsb:
                HeroCard.SetResourceReference(BorderBrushProperty, "FlipperOrangeBorderBrush");
                StatusPill.SetResourceReference(BackgroundProperty, "FlipperOrangeSoftBrush");
                StatusPillText.SetResourceReference(ForegroundProperty, "FlipperOrangeBrush");
                StatusPillText.Text = "Open U2F App";
                HeroSubtitle.Text = "Flipper Zero is connected over USB. Switch it into U2F mode to register or log in:";
                UsbGuidancePanel.Visibility = Visibility.Visible;
                break;

            case DeviceMode.Dfu:
                HeroCard.SetResourceReference(BorderBrushProperty, "FlipperOrangeBorderBrush");
                StatusPill.SetResourceReference(BackgroundProperty, "FlipperOrangeSoftBrush");
                StatusPillText.SetResourceReference(ForegroundProperty, "FlipperOrangeBrush");
                StatusPillText.Text = "DFU Mode";
                HeroSubtitle.Text = "Flipper Zero is in firmware update (DFU) mode. Reboot it and open Apps → USB → U2F.";
                break;

            default:
                HeroCard.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
                StatusPill.SetResourceReference(BackgroundProperty, "OfflineSoftBrush");
                StatusPillText.SetResourceReference(ForegroundProperty, "TextSecondaryBrush");
                StatusPillText.Text = "Disconnected";
                HeroSubtitle.Text = "Plug in your Flipper Zero via USB-C and open Apps → USB → U2F.";
                break;
        }

        RegisterBtn.IsEnabled = f.IsU2fReady;
        TestLoginBtn.IsEnabled = f.IsU2fReady && snap.Keys.Count > 0;
    }

    private void UpdateReadinessChecklist(SystemSnapshot snap)
    {
        bool s1 = snap.Flipper.IsU2fReady;
        bool s2 = snap.Keys.Count > 0;
        bool s3 = snap.HasStoredPassword || snap.AuthConfig.ParsedMode == AuthMode.TwoFactor;
        bool s4 = snap.ProviderRegistered && (snap.AuthConfig.EnableLogon || snap.AuthConfig.EnableUnlock);

        if (!_showReadinessCard || (s1 && s2 && s3 && s4))
        {
            ReadinessCard.Visibility = Visibility.Collapsed;
            return;
        }

        ReadinessCard.Visibility = Visibility.Visible;
        SetStepState(StepU2fText, s1, "Open Apps → USB → U2F");
        SetStepState(StepKeyText, s2, "Register Flipper Key");
        SetStepState(StepCredText, s3, snap.AuthConfig.ParsedMode == AuthMode.TwoFactor ? "2FA Mode (No Vault Needed)" : "Link Password / PIN");
        SetStepState(StepEnableText, s4, "Enable & Apply Windows Login");
    }

    private static void SetStepState(TextBlock tb, bool done, string label)
    {
        tb.Text = (done ? "✓ " : "○ ") + label;
        tb.SetResourceReference(ForegroundProperty, done ? "ReadyGreenBrush" : "TextSecondaryBrush");
    }

    private void RenderKeysList(SystemSnapshot snap)
    {
        KeysListPanel.Children.Clear();

        if (snap.Keys.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = "No Flipper Zero keys registered yet. Plug in your Flipper Zero, open Apps → USB → U2F, and click Register Flipper.",
                Margin = new Thickness(16, 16, 16, 16),
                FontSize = 15.625,
                TextWrapping = TextWrapping.Wrap
            };
            empty.SetResourceReference(ForegroundProperty, "TextSecondaryBrush");
            KeysListPanel.Children.Add(empty);
            return;
        }

        for (int i = 0; i < snap.Keys.Count; i++)
        {
            var key = snap.Keys[i];
            if (i > 0)
            {
                var sep = new Separator { Margin = new Thickness(0) };
                sep.SetResourceReference(BackgroundProperty, "DividerBrush");
                KeysListPanel.Children.Add(sep);
            }

            var grid = new Grid { Margin = new Thickness(16, 12, 16, 12) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new TextBlock
            {
                Text = "🔑",
                FontSize = 20,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            Grid.SetColumn(icon, 0);
            grid.Children.Add(icon);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            info.Children.Add(new TextBlock { Text = key.Label, FontSize = 16.875, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            string lastUsed = string.IsNullOrWhiteSpace(key.LastUsedAt) ? "Never" : key.LastUsedAt;
            var sub = new TextBlock
            {
                Text = $"Account: {key.Username} · Uses: {key.Counter} · Last used: {lastUsed}",
                FontSize = 15,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            };
            sub.SetResourceReference(ForegroundProperty, "TextSecondaryBrush");
            info.Children.Add(sub);
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var renameBtn = new System.Windows.Controls.Button
            {
                Content = "✎",
                FontSize = 17.5,
                ToolTip = "Rename this Flipper key",
                Margin = new Thickness(0, 0, 6, 0),
                Tag = key
            };
            renameBtn.SetResourceReference(StyleProperty, "SecondaryButton");
            renameBtn.Padding = new Thickness(8, 5, 8, 5);
            renameBtn.Click += RenameKeyBtn_Click;
            actions.Children.Add(renameBtn);

            var removeBtn = new System.Windows.Controls.Button
            {
                Content = "🗑",
                FontSize = 17.5,
                ToolTip = "Remove this Flipper key",
                Tag = key
            };
            removeBtn.SetResourceReference(StyleProperty, "DangerIconButton");
            removeBtn.Click += RemoveKeyBtn_Click;
            actions.Children.Add(removeBtn);

            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);

            KeysListPanel.Children.Add(grid);
        }
    }

    private void SetDirty(bool dirty)
    {
        _isDirty = dirty;
        ApplyBar.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
    }

    private AuthMode SelectedAuthMode => AuthModeCombo.SelectedIndex switch
    {
        1 => AuthMode.Standalone,
        2 => AuthMode.TwoFactor,
        _ => AuthMode.Passwordless
    };

    private void UpdateAuthModeSubtitle(AuthMode mode, string deviceName)
    {
        AuthModeSubtitle.Text = mode switch
        {
            AuthMode.Standalone =>
                $"Flipper-only: hides Windows Password & PIN tiles (Safe Mode always bypasses filter for recovery).",
            AuthMode.TwoFactor =>
                $"Two-Factor (2FA): enter your Windows password AND press OK on {deviceName}. No stored password needed.",
            _ =>
                $"Passwordless: press OK on {deviceName} to unlock Windows; standard Windows Password/PIN remains available."
        };
    }

    private bool EnsureElevatedOrPrompt(string actionName)
    {
        if (CredentialProviderRegistrar.IsElevated())
            return true;

        if (EmbeddedInHost)
        {
            var hostResult = ThemedMessageDialog.Show(
                this,
                $"Administrator privileges are required to {actionName}. Open a separate administrator window for Flipper Login and retry the action there?",
                "Administrator Required", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (hostResult == MessageBoxResult.Yes)
                HostAdminRestartRequested?.Invoke();
            return false;
        }

        var res = ThemedMessageDialog.Show(
            this,
            $"Administrator privileges are required to {actionName}.\n\nRestart Flipper Login as Administrator now?",
            "Administrator Required",
            MessageBoxButton.YesNo,
            MessageBoxImage.Information);

        if (res == MessageBoxResult.Yes && FlipperLoginBackend.RestartAsAdministrator())
        {
            QuitApplication();
        }
        return false;
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => RefreshAll();

    private void ElevateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (EmbeddedInHost)
        {
            HostAdminRestartRequested?.Invoke();
            return;
        }
        if (FlipperLoginBackend.RestartAsAdministrator())
            QuitApplication();
    }

    private void MenuBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MenuBtn.ContextMenu is not null)
        {
            MenuBtn.ContextMenu.PlacementTarget = MenuBtn;
            MenuBtn.ContextMenu.IsOpen = true;
        }
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.MenuItem item || item.Tag is not string theme) return;
        if (EmbeddedInHost)
        {
            string target = theme switch { "light" => "Light", _ => "Dark" };
            HostThemeSelected?.Invoke(target);
            return;
        }
        var settings = ConfigStore.LoadUserSettings();
        settings.Theme = theme;
        SaveUserSettings(settings);
        UpdateThemeMenuChecks(theme);
    }

    private void UpdateThemeMenuChecks(string theme)
    {
        if (_hostTheme != null) return;
        ThemeSystemItem.IsChecked = theme == "system";
        ThemeDarkItem.IsChecked = theme == "dark";
        ThemeLightItem.IsChecked = theme == "light";
    }

    private void LockNow_Click(object sender, RoutedEventArgs e) => UnplugLockMonitor.TriggerLockScreenNow();

    private void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        var snap = _backend.GetSnapshot();
        var dlg = new DiagnosticsDialog(snap) { Owner = this };
        dlg.ShowDialog();
    }

    private void RestoreDefault_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureElevatedOrPrompt("restore default Windows login")) return;

        var res = ThemedMessageDialog.Show(
            this,
            "This will unregister the Flipper Login Windows Credential Provider and restore standard Windows Password/PIN login.\n\nProceed?",
            "Restore Default Windows Login",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (res != MessageBoxResult.Yes) return;

        try
        {
            _backend.RestoreDefaultWindowsLogin(wipeStoredCredentials: false);
            RefreshAll();
            ThemedMessageDialog.Show(
                this,
                "Default Windows login has been restored.",
                "Flipper Login",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void QuitMenu_Click(object sender, RoutedEventArgs e) => QuitApplication();

    private void RegisterBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureElevatedOrPrompt("register a Flipper Zero U2F key")) return;

        string suggested = _snapshot?.Flipper.DisplayName ?? "Flipper Zero";
        var dlg = new RegisterDialog(_backend, suggested) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            RefreshKeepingEdits();
        }
    }

    private void TestLoginBtn_Click(object sender, RoutedEventArgs e) => OpenTestLogin();

    private void OpenTestLogin()
    {
        if (!EnsureElevatedOrPrompt("run a live cryptographic U2F test")) return;

        var dlg = new TestAuthDialog(_backend) { Owner = this };
        dlg.ShowDialog();
        try { RefreshKeepingEdits(); } catch { }
    }

    private void RemoveKeyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not KeyRecord key) return;
        if (!EnsureElevatedOrPrompt("remove a registered key")) return;

        var confirm = ThemedMessageDialog.Show(
            this,
            $"Remove registered key '{key.Label}' (ID: {key.Id})?",
            "Remove Flipper Key",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            _backend.RemoveKey(key.Id);
            RefreshKeepingEdits();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void LinkAccountBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureElevatedOrPrompt("link your Windows account password")) return;

        var dlg = new CredentialSetupDialog(_backend) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            RefreshKeepingEdits();
        }
    }

    private void AuthModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        UpdateAuthModeSubtitle(SelectedAuthMode, _snapshot?.PrimaryDeviceName ?? "Flipper Zero");
        SetDirty(true);
    }

    private void AuthToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        SetDirty(true);
    }

    private void SettingsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        ApplyUnplugLockPreference(LockOnUnplugToggle.IsChecked == true);
    }

    private void ApplyUnplugLockPreference(bool enabled)
    {
        _lockOnUnplugEnabled = enabled;
        _unplugMonitor.Enabled = enabled && !_hostMonitorPaused;
        _tray?.SetUnplugLockChecked(enabled);

        var settings = ConfigStore.LoadUserSettings();
        settings.LockOnUnplug = enabled;
        SaveUserSettings(settings);

        if (!_suppressUiEvents)
        {
            _suppressUiEvents = true;
            LockOnUnplugToggle.IsChecked = enabled;
            _suppressUiEvents = false;
        }
    }

    private void StartWithWindowsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        bool enabled = StartWithWindowsToggle.IsChecked == true;
        string exe = Environment.ProcessPath ?? string.Empty;
        if (!string.IsNullOrEmpty(exe))
        {
            CredentialProviderRegistrar.SetStartWithWindows(enabled, exe);
        }
        var settings = ConfigStore.LoadUserSettings();
        settings.StartWithWindows = enabled;
        SaveUserSettings(settings);
    }

    private void DiscardBtn_Click(object sender, RoutedEventArgs e) => RefreshAll();

    private void ApplyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureElevatedOrPrompt("apply Windows Login integration settings")) return;

        bool anyEnabled = EnableLogonToggle.IsChecked == true || EnableUnlockToggle.IsChecked == true || EnableUacToggle.IsChecked == true;
        if (anyEnabled && SelectedAuthMode == AuthMode.Standalone &&
            !CredentialProviderRegistrar.IsCredentialProviderFilterRegistered() &&
            ThemedMessageDialog.Show(this,
                "Standalone mode hides the standard Windows Password and PIN sign-in options. " +
                "If your Flipper Zero is lost or broken, you will need Safe Mode to get back in.\n\nEnable Standalone mode?",
                "Enable Standalone Mode", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        try
        {
            _backend.ApplyWindowsLoginSettings(
                mode: SelectedAuthMode,
                enableLogon: EnableLogonToggle.IsChecked == true,
                enableUnlock: EnableUnlockToggle.IsChecked == true,
                enableUac: EnableUacToggle.IsChecked == true,
                lockOnUnplug: LockOnUnplugToggle.IsChecked == true,
                primaryDeviceName: _snapshot?.PrimaryDeviceName ?? "Flipper Zero",
                autoPromptU2f: AutoPromptU2fToggle.IsChecked == true);

            RefreshAll();
            ThemedMessageDialog.Show(
                this,
                "Windows Login integration updated successfully!",
                "Flipper Login",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, ex.Message, "Cannot Apply Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OpenU2fCliBtn_Click(object sender, RoutedEventArgs e)
    {
        OpenU2fCliBtn.IsEnabled = false;
        try
        {
            var (ok, msg) = await Task.Run(() =>
            {
                bool launched = _backend.TryLaunchU2fViaCli(out string m);
                return (launched, m);
            });
            if (_reallyExiting) return;
            if (ok)
            {
                PollUsbAndMonitor();
            }
            else
            {
                ThemedMessageDialog.Show(this, msg, "Flipper Login", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            if (!_reallyExiting)
                ThemedMessageDialog.Show(this, ex.Message, "Flipper Login", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (!_reallyExiting) OpenU2fCliBtn.IsEnabled = true;
        }
    }

    private void RenameKeyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not KeyRecord key) return;
        if (!EnsureElevatedOrPrompt("rename a registered key")) return;

        string? newLabel = PromptForText("Rename Flipper Key", "Enter a new label for this key:", key.Label);
        if (string.IsNullOrWhiteSpace(newLabel) || string.Equals(newLabel.Trim(), key.Label, StringComparison.Ordinal))
            return;

        try
        {
            _backend.RenameKey(key.Id, newLabel);
            RefreshKeepingEdits();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UnplugDebounceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (UnplugDebounceCombo.SelectedItem is ComboBoxItem item &&
            item.Tag is string msStr &&
            int.TryParse(msStr, out int ms))
        {
            var settings = ConfigStore.LoadUserSettings();
            settings.UnplugDebounceMs = ms;
            settings = SaveUserSettings(settings);
            _unplugMonitor.Debounce = TimeSpan.FromMilliseconds(settings.UnplugDebounceMs);
        }
    }

    private void PresentationToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        bool pause = PauseInPresentationToggle.IsChecked == true;
        _unplugMonitor.PauseInPresentation = pause;
        var settings = ConfigStore.LoadUserSettings();
        settings.PauseLockInPresentation = pause;
        SaveUserSettings(settings);
    }

    private void BleProximityToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        bool enable = BleProximityToggle.IsChecked == true;
        if (enable)
            _bleProximity.Start();
        else
            StopBleProximity();

        var settings = ConfigStore.LoadUserSettings();
        settings.EnableBleProximity = enable;
        UpdateBleStatusUi(SaveUserSettings(settings));
    }

    private void QuickLockHotkeyToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        bool enabled = QuickLockHotkeyToggle.IsChecked == true;
        UpdateQuickLockHotkey(enabled);
        // In the administrator window the background host usually owns this hotkey already.
        if (enabled && !_hotkeyRegistered && !AllowHostClose)
        {
            _suppressUiEvents = true;
            QuickLockHotkeyToggle.IsChecked = false;
            _suppressUiEvents = false;
            ThemedMessageDialog.Show(this, "Ctrl+Alt+Shift+L is already in use by another application.",
                "Flipper Login", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var settings = ConfigStore.LoadUserSettings();
        settings.QuickLockHotkeyEnabled = enabled;
        SaveUserSettings(settings);
    }

    private void BleRssiCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (BleRssiCombo.SelectedItem is ComboBoxItem item &&
            item.Tag is string rssiStr &&
            int.TryParse(rssiStr, out int rssi))
        {
            var settings = ConfigStore.LoadUserSettings();
            settings.BleRssiThreshold = rssi;
            settings = SaveUserSettings(settings);
            _bleProximity.RssiThreshold = (short)settings.BleRssiThreshold;
        }
    }

    private void SelectBleRssiCombo(int rssi)
    {
        int bestIndex = 1; // -78 Medium
        int bestDiff = int.MaxValue;
        for (int i = 0; i < BleRssiCombo.Items.Count; i++)
        {
            if (BleRssiCombo.Items[i] is ComboBoxItem item &&
                item.Tag is string tag &&
                int.TryParse(tag, out int val))
            {
                int diff = Math.Abs(val - rssi);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    bestIndex = i;
                }
            }
        }
        BleRssiCombo.SelectedIndex = bestIndex;
    }

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export Flipper Login Backup",
            Filter = "Flipper Backup (*.json)|*.json",
            FileName = $"flipper-login-backup-{DateTime.Now:yyyyMMdd}.json"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            ConfigStore.ExportBackupBundle(dlg.FileName, _backend.Username);
            ThemedMessageDialog.Show(
                this,
                "Backup exported (public keys and preferences; Windows DPAPI vault credentials are never exported).",
                "Flipper Login",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, ex.Message, "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureElevatedOrPrompt("import registered keys and settings")) return;

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import Flipper Login Backup",
            Filter = "Flipper Backup (*.json)|*.json"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            int count = ConfigStore.ImportBackupBundle(dlg.FileName, _backend.Username);
            RefreshKeepingEdits();
            ThemedMessageDialog.Show(
                this,
                $"Imported settings and {count} key(s) successfully.",
                "Flipper Login",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, ex.Message, "Import Failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void UpdateBleStatusUi(UserSettings settings)
    {
        bool bound = settings.BleDeviceAddress != 0;
        BleBindBtn.Content = bound ? "Unbind" : "Bind";

        if (!settings.EnableBleProximity)
        {
            BleStatusText.Text = bound
                ? $"Bound to BLE {settings.BleDeviceAddress:X12} (currently disabled)."
                : "Keep Windows unlocked while your Flipper Zero is nearby over Bluetooth LE (requires Flipper BLE on).";
            return;
        }

        if (_bleProximity.IsFlipperNearby)
        {
            string name = string.IsNullOrWhiteSpace(_bleProximity.LastDeviceName) ? "Flipper Zero" : _bleProximity.LastDeviceName;
            BleStatusText.Text = $"{name} nearby ({_bleProximity.LastRssi} dBm)" + (bound ? " · Bound" : " · Click Bind to lock to this Flipper");
        }
        else
        {
            BleStatusText.Text = bound
                ? $"Listening for bound Flipper ({settings.BleDeviceAddress:X12})..."
                : "Listening for Flipper Zero BLE advertisements...";
        }
    }

    private void BleBindBtn_Click(object sender, RoutedEventArgs e)
    {
        var settings = ConfigStore.LoadUserSettings();
        if (settings.BleDeviceAddress != 0)
        {
            settings.BleDeviceAddress = 0;
            _bleProximity.TargetBluetoothAddress = 0;
            SaveUserSettings(settings);
            UpdateBleStatusUi(settings);
            return;
        }

        if (_bleProximity.LastAddress == 0 || !_bleProximity.IsFlipperNearby)
        {
            ThemedMessageDialog.Show(
                this,
                "Enable Bluetooth LE Proximity and make sure your Flipper Zero's Bluetooth is on and nearby first.",
                "Flipper Login",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        settings.BleDeviceAddress = _bleProximity.LastAddress;
        _bleProximity.TargetBluetoothAddress = settings.BleDeviceAddress;
        SaveUserSettings(settings);
        UpdateBleStatusUi(settings);
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (EmbeddedInHost)
        {
            ThemedMessageDialog.Show(
                this,
                $"Flipper Login v{AppConstants.AppVersion} is integrated inside Smart DE and updates automatically with Smart DE.\n\nUse Smart DE Settings → About Me → Check for Updates.",
                "Flipper Login",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }
        if (CredentialProviderRegistrar.IsRunningAsMsix())
        {
            ThemedMessageDialog.Show(
                this,
                "Updates for the Microsoft Store version are delivered automatically through the Microsoft Store.",
                "Flipper Login",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"FlipperLogin-Windows/{AppConstants.AppVersion}");
            string json = await ReadBoundedResponseAsStringAsync(
                http,
                "https://api.github.com/repos/Grouvya/FlipperLogin-Windows/releases/latest",
                MaximumReleaseMetadataBytes,
                "GitHub release metadata");
            using var doc = JsonDocument.Parse(json);
            string tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
            string htmlUrl = doc.RootElement.TryGetProperty("html_url", out var u) ? (u.GetString() ?? "https://github.com/Grouvya/FlipperLogin-Windows/releases") : "https://github.com/Grouvya/FlipperLogin-Windows/releases";

            string latest = tag.TrimStart('v', 'V');
            if (Version.TryParse(latest, out var latestVer) &&
                Version.TryParse(AppConstants.AppVersion, out var currentVer) &&
                latestVer > currentVer)
            {
                string? exeUrl = null;
                string? exeName = null;
                string? sumsUrl = null;
                if (doc.RootElement.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                        string dl = asset.TryGetProperty("browser_download_url", out var d) ? (d.GetString() ?? "") : "";
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(dl))
                        {
                            exeUrl = dl;
                            exeName = Path.GetFileName(name);
                        }
                        else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(dl))
                        {
                            sumsUrl = dl;
                        }
                    }
                }

                bool canAutoInstall = exeUrl is not null && !string.IsNullOrWhiteSpace(exeName) && sumsUrl is not null;
                string prompt = canAutoInstall
                    ? $"A newer version ({tag}) is available! You are running v{AppConstants.AppVersion}.\n\nDownload, verify SHA-256, and launch the installer now?"
                    : $"A newer version ({tag}) is available! You are running v{AppConstants.AppVersion}.\n\nOpen the GitHub Releases page?";

                var res = ThemedMessageDialog.Show(
                    this,
                    prompt,
                    "Update Available",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (res != MessageBoxResult.Yes) return;

                if (!canAutoInstall || exeUrl is null || exeName is null || sumsUrl is null)
                {
                    if (!IsTrustedFlipperReleasePage(htmlUrl))
                        throw new InvalidOperationException("GitHub returned an unexpected release page URL. Refusing to open it.");
                    Process.Start(new ProcessStartInfo(htmlUrl) { UseShellExecute = true });
                    return;
                }

                string safeExeName = Path.GetFileName(exeName);
                if (!IsTrustedFlipperReleaseAsset(exeUrl) || !IsTrustedFlipperReleaseAsset(sumsUrl) ||
                    !safeExeName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The update assets did not come from the Flipper Login GitHub Releases page.");

                (string destPath, string actualHash) = await DownloadInstallerToTempAsync(http, exeUrl, safeExeName);
                bool launched = false;
                try
                {
                    string sumsText = await ReadBoundedChecksumFileAsync(http, sumsUrl);
                    string? expectedHash = sumsText
                        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                        .Select(line => line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                        .FirstOrDefault(parts => parts.Length >= 2 &&
                            Path.GetFileName(parts[^1].TrimStart('*')).Equals(safeExeName, StringComparison.OrdinalIgnoreCase))
                        ?[0].ToLowerInvariant();

                    if (expectedHash is null || expectedHash.Length != 64 || expectedHash.Any(c => !Uri.IsHexDigit(c)))
                        throw new InvalidOperationException($"SHA-256 entry for {safeExeName} was missing or invalid. Refusing to run an unverified installer.");
                    if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"SHA-256 verification failed for {safeExeName}. Expected {expectedHash}, got {actualHash}.");

                    using var installer = Process.Start(new ProcessStartInfo(destPath) { UseShellExecute = true });
                    if (installer is null)
                        throw new InvalidOperationException("Windows did not start the verified Flipper Login installer.");
                    launched = true;
                    QuitApplication();
                }
                finally
                {
                    if (!launched)
                        try { File.Delete(destPath); } catch { }
                }
            }
            else
            {
                ThemedMessageDialog.Show(
                    this,
                    $"You are running the latest version (v{AppConstants.AppVersion}).",
                    "Flipper Login",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(this, $"Could not check for updates: {ex.Message}", "Update Check Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static bool IsTrustedFlipperReleaseAsset(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        uri.UserInfo.Length == 0 &&
        uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.StartsWith("/Grouvya/FlipperLogin-Windows/releases/download/", StringComparison.OrdinalIgnoreCase);

    private static bool IsTrustedFlipperReleasePage(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
        uri.UserInfo.Length == 0 &&
        uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
        (uri.AbsolutePath.Equals("/Grouvya/FlipperLogin-Windows/releases", StringComparison.OrdinalIgnoreCase) ||
         uri.AbsolutePath.StartsWith("/Grouvya/FlipperLogin-Windows/releases/", StringComparison.OrdinalIgnoreCase));

    private static async Task<string> ReadBoundedResponseAsStringAsync(
        HttpClient http, string url, int maxBytes, string description)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && (length < 0 || length > maxBytes))
            throw new InvalidDataException($"{description} exceeded the {maxBytes / (1024 * 1024)} MiB limit.");

        await using var input = await response.Content.ReadAsStreamAsync();
        using var output = new MemoryStream(Math.Min(maxBytes, 64 * 1024));
        byte[] buffer = new byte[8192];
        int total = 0;
        while (true)
        {
            int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length));
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"{description} exceeded the {maxBytes / (1024 * 1024)} MiB limit.");
            await output.WriteAsync(buffer.AsMemory(0, read));
        }
        return System.Text.Encoding.UTF8.GetString(output.ToArray());
    }

    private static async Task<(string Path, string Hash)> DownloadInstallerToTempAsync(HttpClient http, string url, string safeFileName)
    {
        string destPath = Path.Combine(Path.GetTempPath(), $"FlipperLoginUpdate-{Guid.NewGuid():N}-{safeFileName}");
        bool completed = false;
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is long length &&
                (length < 1024 || length > MaximumFlipperInstallerBytes))
                throw new InvalidDataException("The Flipper Login installer size is outside the allowed range.");

            await using var input = await response.Content.ReadAsStreamAsync();
            await using var output = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 81920, useAsync: true);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] header = new byte[2];
            int headerCount = 0;
            while (headerCount < header.Length)
            {
                int read = await input.ReadAsync(header.AsMemory(headerCount, header.Length - headerCount));
                if (read == 0) throw new InvalidDataException("The downloaded Flipper Login installer is incomplete.");
                headerCount += read;
            }
            if (header[0] != (byte)'M' || header[1] != (byte)'Z')
                throw new InvalidDataException("The downloaded Flipper Login file is not a Windows installer.");

            long total = header.Length;
            hash.AppendData(header);
            await output.WriteAsync(header);
            byte[] buffer = new byte[81920];
            while (true)
            {
                int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length));
                if (read == 0) break;
                total += read;
                if (total > MaximumFlipperInstallerBytes)
                    throw new InvalidDataException("The downloaded Flipper Login installer exceeds the 512 MiB limit.");
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read));
            }
            if (total < 1024)
                throw new InvalidDataException("The downloaded Flipper Login installer is too small.");

            string actualHash = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            completed = true;
            return (destPath, actualHash);
        }
        finally
        {
            if (!completed)
                try { File.Delete(destPath); } catch { }
        }
    }

    private static async Task<string> ReadBoundedChecksumFileAsync(HttpClient http, string url)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length > MaximumChecksumFileBytes)
            throw new InvalidDataException("SHA256SUMS.txt exceeded the 1 MiB limit.");

        await using var input = await response.Content.ReadAsStreamAsync();
        using var output = new MemoryStream();
        byte[] buffer = new byte[8192];
        int total = 0;
        while (true)
        {
            int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length));
            if (read == 0) break;
            total += read;
            if (total > MaximumChecksumFileBytes)
                throw new InvalidDataException("SHA256SUMS.txt exceeded the 1 MiB limit.");
            await output.WriteAsync(buffer.AsMemory(0, read));
        }
        return System.Text.Encoding.UTF8.GetString(output.ToArray());
    }

    private void SelectDebounceCombo(int ms)
    {
        int bestIndex = 1; // 2.5s default
        int bestDiff = int.MaxValue;
        for (int i = 0; i < UnplugDebounceCombo.Items.Count; i++)
        {
            if (UnplugDebounceCombo.Items[i] is ComboBoxItem item &&
                item.Tag is string tag &&
                int.TryParse(tag, out int val))
            {
                int diff = Math.Abs(val - ms);
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    bestIndex = i;
                }
            }
        }
        UnplugDebounceCombo.SelectedIndex = bestIndex;
    }

    private string? PromptForText(string title, string prompt, string initialValue)
    {
        var dlg = new Window
        {
            Title = title,
            Width = 410,
            MinWidth = 340,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            Owner = this,
            FontFamily = FontFamily
        };
        if (_hostTheme != null)
            FlipperThemeHost.ApplySnapshotToResources(dlg.Resources, _hostTheme);
        foreach (var dict in Resources.MergedDictionaries)
            dlg.Resources.MergedDictionaries.Add(dict);

        var rootBorder = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(8),
            ClipToBounds = true
        };
        rootBorder.SetResourceReference(Border.BackgroundProperty, "WindowBgBrush");
        rootBorder.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

        var shell = new Grid();
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var hdr = new Border { Padding = new Thickness(14, 8, 10, 8), BorderThickness = new Thickness(0, 0, 0, 1) };
        hdr.SetResourceReference(Border.BackgroundProperty, "HeaderBgBrush");
        hdr.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        hdr.MouseLeftButtonDown += (_, ev) => { if (ev.ButtonState == System.Windows.Input.MouseButtonState.Pressed) try { dlg.DragMove(); } catch { } };
        var hdrTitle = new TextBlock { Text = title, FontSize = 17.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        hdrTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        hdr.Child = hdrTitle;
        Grid.SetRow(hdr, 0);
        shell.Children.Add(hdr);

        var root = new StackPanel { Margin = new Thickness(18) };
        var promptTb = new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 8), FontSize = 16.25, TextWrapping = TextWrapping.Wrap };
        promptTb.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        root.Children.Add(promptTb);
        var tb = new System.Windows.Controls.TextBox { Text = initialValue, Padding = new Thickness(8, 6, 8, 6), FontSize = 16.25 };
        tb.SetResourceReference(System.Windows.Controls.TextBox.BackgroundProperty, "InputBgBrush");
        tb.SetResourceReference(System.Windows.Controls.TextBox.ForegroundProperty, "TextPrimaryBrush");
        tb.SetResourceReference(System.Windows.Controls.TextBox.CaretBrushProperty, "TextPrimaryBrush");
        tb.SetResourceReference(System.Windows.Controls.TextBox.BorderBrushProperty, "CardBorderBrush");
        tb.SelectAll();
        root.Children.Add(tb);

        var btns = new WrapPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var cancel = new System.Windows.Controls.Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        cancel.SetResourceReference(StyleProperty, "SecondaryButton");
        var ok = new System.Windows.Controls.Button { Content = "Save", IsDefault = true };
        ok.SetResourceReference(StyleProperty, "FlipperAccentButton");
        ok.Click += (_, _) => dlg.DialogResult = true;
        btns.Children.Add(cancel);
        btns.Children.Add(ok);
        root.Children.Add(btns);

        Grid.SetRow(root, 1);
        shell.Children.Add(root);
        rootBorder.Child = shell;
        dlg.Content = rootBorder;

        void SyncDlgTheme(FlipperHostThemeSnapshot t)
        {
            dlg.Dispatcher.BeginInvoke(() =>
            {
                FlipperThemeHost.ApplySnapshotToResources(dlg.Resources, t);
                FlipperThemeHost.ApplyChromeBorderStyle(rootBorder, hdr, hdrTitle, t);
            });
        }
        if (_hostTheme != null) FlipperThemeHost.ApplyChromeBorderStyle(rootBorder, hdr, hdrTitle, _hostTheme);
        FlipperThemeHost.ThemeUpdated += SyncDlgTheme;
        dlg.Closed += (_, _) => FlipperThemeHost.ThemeUpdated -= SyncDlgTheme;
        _hostTheme?.AttachHostWindow?.Invoke(dlg);
        dlg.Loaded += (_, _) => tb.Focus();

        return dlg.ShowDialog() == true ? tb.Text : null;
    }

    private const int WM_DEVICECHANGE = 0x0219;
    private const int WM_HOTKEY = 0x0312;
    private const int HOTKEY_LOCK_ID = 0x464C; // "FL"
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;
    private const uint VK_L = 0x4C;
    private bool _hotkeyRegistered;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVNODES_CHANGED = 0x0007;
    private const int DBT_DEVTYP_DEVICEINTERFACE = 0x00000005;

    private static readonly Guid GUID_DEVINTERFACE_USB_DEVICE = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");
    private static readonly Guid GUID_DEVINTERFACE_HID = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    private void RegisterUsbNotifications()
    {
        var helper = new WindowInteropHelper(this);
        if (helper.Handle == IntPtr.Zero) return;

        _hwndSource = HwndSource.FromHwnd(helper.Handle);
        _hwndSource?.AddHook(WndProc);

        _usbNotifyHandle = RegisterInterfaceNotification(helper.Handle, GUID_DEVINTERFACE_USB_DEVICE);
        _hidNotifyHandle = RegisterInterfaceNotification(helper.Handle, GUID_DEVINTERFACE_HID);
        UpdateQuickLockHotkey(_snapshot?.Settings.QuickLockHotkeyEnabled ?? false);
    }

    private void UnregisterUsbNotifications()
    {
        UpdateQuickLockHotkey(false);
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;

        if (_usbNotifyHandle != IntPtr.Zero)
        {
            UnregisterDeviceNotification(_usbNotifyHandle);
            _usbNotifyHandle = IntPtr.Zero;
        }
        if (_hidNotifyHandle != IntPtr.Zero)
        {
            UnregisterDeviceNotification(_hidNotifyHandle);
            _hidNotifyHandle = IntPtr.Zero;
        }
    }

    private static IntPtr RegisterInterfaceNotification(IntPtr hwnd, Guid interfaceGuid)
    {
        var dbi = new DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
            dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
            dbcc_classguid = interfaceGuid
        };
        IntPtr buffer = Marshal.AllocHGlobal(dbi.dbcc_size);
        try
        {
            Marshal.StructureToPtr(dbi, buffer, false);
            return RegisterDeviceNotification(hwnd, buffer, 0);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private void UpdateQuickLockHotkey(bool enabled)
    {
        var helper = new WindowInteropHelper(this);
        if (helper.Handle == IntPtr.Zero) return;

        if (_hotkeyRegistered)
        {
            UnregisterHotKey(helper.Handle, HOTKEY_LOCK_ID);
            _hotkeyRegistered = false;
        }

        if (enabled)
        {
            _hotkeyRegistered = RegisterHotKey(
                helper.Handle,
                HOTKEY_LOCK_ID,
                MOD_CONTROL | MOD_ALT | MOD_SHIFT | MOD_NOREPEAT,
                VK_L);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_LOCK_ID)
        {
            UnplugLockMonitor.TriggerLockScreenNow();
            handled = true;
            return IntPtr.Zero;
        }
        if (msg == WM_DEVICECHANGE)
        {
            int evt = wParam.ToInt32();
            if (evt is DBT_DEVICEARRIVAL or DBT_DEVICEREMOVECOMPLETE or DBT_DEVNODES_CHANGED)
            {
                _deviceEventPending = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Normal, PollUsbAndMonitor);
            }
        }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEV_BROADCAST_DEVICEINTERFACE
    {
        public int dbcc_size;
        public int dbcc_devicetype;
        public int dbcc_reserved;
        public Guid dbcc_classguid;
        public short dbcc_name;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterDeviceNotification(IntPtr hRecipient, IntPtr notificationFilter, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterDeviceNotification(IntPtr handle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
