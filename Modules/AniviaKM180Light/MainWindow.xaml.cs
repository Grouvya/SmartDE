using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Application = System.Windows.Application;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace AniviaKM180Light;

public partial class MainWindow : Window
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    private AppConfig _config;
    private AniviaHostThemeSnapshot? _hostTheme;
    private bool _updatingUi;
    private bool _allowExit;
    private bool _lastReportedOn;
    private bool _hasReportedState;
    private readonly DispatcherTimer _pollTimer;
    private readonly DispatcherTimer _toastTimer;
    private DispatcherTimer? _traySingleClickTimer;
    private bool _setLightInFlight;
    private bool _inFlightTarget;
    private (bool On, bool Silent)? _pendingLight;
    private string? _lightError;
    private int _guardConsecutiveFailures;
    private long _nextGuardRetry;
    private List<KeyboardDeviceInfo> _devices = [];

    private Forms.NotifyIcon? _trayIcon;
    private Icon? _ownedTrayIcon;
    private Forms.ToolStripMenuItem? _trayGuardItem;
    private Forms.ToolStripMenuItem? _trayStatusItem;

    /// <summary>When hosted inside Smart DE, uses Smart DE's themes, Top Bar button, and notifications instead of a standalone tray icon.</summary>
    public bool EmbeddedInHost { get; }
    public bool AllowHostClose { get; set; }
    public event Action<string>? HostThemeSelected;
    public event Action<string, string, string>? HostNotificationRequested;
    public event Action<bool>? BacklightStateChanged;

    public MainWindow(bool startMinimized, bool embeddedInHost = false)
    {
        EmbeddedInHost = embeddedInHost;
        InitializeComponent();

        _config = ConfigManager.Load();
        if (!embeddedInHost)
        {
            _config.TurnOnStartup = ConfigManager.IsAutostartEnabled();
        }
        else
        {
            // Smart DE provides its own Top Bar button and startup lifecycle
            if (TrayRow != null) TrayRow.Visibility = Visibility.Collapsed;
            if (TraySeparator != null) TraySeparator.Visibility = Visibility.Collapsed;
            if (AutostartTitle != null) AutostartTitle.Text = "Turn On Automatically at Smart DE Startup";
            if (AutostartDesc != null) AutostartDesc.Text = "Automatically lights up your keyboard whenever Smart DE starts";
        }

        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(_config.PollIntervalMs)
        };
        _pollTimer.Tick += PollTimer_Tick;

        _toastTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.5)
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBanner.Visibility = Visibility.Collapsed;
        };

        SetupKeyBindings();
        if (!embeddedInHost)
        {
            SetupTrayIcon();
        }
        LoadUiFromConfig();

        SourceInitialized += (_, _) =>
        {
            UpdateWindowTheme(_hostTheme == null || !_hostTheme.IsLightTheme);
            if (_hostTheme != null)
            {
                AniviaThemeHost.ApplyChromeBorderStyle(RootBorder, HeaderStrip, HeaderTitleText, _hostTheme, WindowState == WindowState.Maximized);
            }
        };
        SizeChanged += (_, e) => UpdateResponsiveLayout(e.NewSize.Width);
        Loaded += (_, _) => UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width);
        StateChanged += (_, _) => UpdateWindowStateChrome();
        IsVisibleChanged += (_, _) => SyncPollIntervalForVisibility();

        if (embeddedInHost && startMinimized)
        {
            ShowInTaskbar = false;
            Hide();
            _lastReportedOn = KeyboardController.IsScrollLockOn();
            _hasReportedState = true;
            SyncPollIntervalForVisibility();
            _pollTimer.Start();
        }
        else
        {
            RefreshDevices();
            SyncPollIntervalForVisibility();
            _pollTimer.Start();
            if (startMinimized)
            {
                ShowInTaskbar = !embeddedInHost;
                Hide();
            }
        }
    }

    private void SyncPollIntervalForVisibility()
    {
        int ms = (IsVisible || _config.KeepOn)
            ? Math.Clamp(_config.PollIntervalMs, 200, 5000)
            : 2000;
        if ((int)_pollTimer.Interval.TotalMilliseconds != ms)
            _pollTimer.Interval = TimeSpan.FromMilliseconds(ms);
    }

    private void DisposeTrayResources()
    {
        try { _traySingleClickTimer?.Stop(); } catch { }
        try
        {
            if (_trayIcon is not null)
            {
                _trayIcon.Visible = false;
                var cms = _trayIcon.ContextMenuStrip;
                _trayIcon.ContextMenuStrip = null;
                _trayIcon.Icon = null;
                _trayIcon.Dispose();
                cms?.Dispose();
                _trayIcon = null;
            }
            _ownedTrayIcon?.Dispose();
            _ownedTrayIcon = null;
        }
        catch { }
    }

    public void StopBackgroundServicesForHost()
    {
        AllowHostClose = true;
        _allowExit = true;
        try { _pollTimer.Stop(); } catch { }
        try { _toastTimer.Stop(); } catch { }
        DisposeTrayResources();
    }

    public bool IsBacklightCurrentlyOn => KeyboardController.IsScrollLockOn();

    public void OpenForHost()
    {
        RefreshDevices();
        ShowInTaskbar = true;
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width);
        Activate();
    }

    public void ToggleBacklightFromHost() => ToggleLight();

    public void SetBacklightFromHost(bool on, bool silent = false) => SetLight(on, silent);

    public void ApplyHostTheme(AniviaHostThemeSnapshot theme)
    {
        if (theme == null) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ApplyHostTheme(theme));
            return;
        }

        _hostTheme = theme;
        AniviaThemeHost.ApplyHostTheme(theme);
        AniviaThemeHost.ApplySnapshotToResources(Resources, theme);
        AniviaThemeHost.ApplyChromeBorderStyle(RootBorder, HeaderStrip, HeaderTitleText, theme, WindowState == WindowState.Maximized);

        if (TopHairline != null)
        {
            TopHairline.Visibility = (theme.IsClassicRetroMode || WindowState == WindowState.Maximized)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        RebuildHostAppearanceMenu(theme);
        UpdateWindowTheme(!theme.IsLightTheme);
    }

    public void CloseForHost()
    {
        AllowHostClose = true;
        _allowExit = true;
        try
        {
            _pollTimer.Stop();
            _toastTimer.Stop();
            DisposeTrayResources();
        }
        catch { }
        try { Close(); } catch { }
    }

    private void RebuildHostAppearanceMenu(AniviaHostThemeSnapshot theme)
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
        if (TxtMaximizeIcon != null)
            TxtMaximizeIcon.Data = System.Windows.Media.Geometry.Parse(maximized
                ? "M 2,4.5 H 8.5 V 11 H 2 Z M 4,4.5 V 2.5 H 10.5 V 9 H 8.5"
                : "M 2,2 H 10 V 10 H 2 Z");

        if (_hostTheme != null)
        {
            AniviaThemeHost.ApplyChromeBorderStyle(RootBorder, HeaderStrip, HeaderTitleText, _hostTheme, maximized);
        }
        else if (RootBorder != null)
        {
            RootBorder.Margin = new Thickness(maximized ? 0 : 8);
            RootBorder.CornerRadius = new CornerRadius(maximized ? 0 : 16);
            RootBorder.BorderThickness = new Thickness(maximized ? 0 : 1);
        }
        if (TopHairline != null)
        {
            TopHairline.Visibility = (maximized || _hostTheme?.IsClassicRetroMode == true)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
    }

    private void UpdateResponsiveLayout(double width)
    {
        if (width <= 0 || double.IsNaN(width)) return;
        try
        {
            bool narrow = width < 430;
            if (IntervalControlsCol != null && IntervalInfoPanel != null && IntervalControlsPanel != null)
            {
                if (narrow)
                {
                    IntervalControlsCol.Width = new GridLength(0);
                    Grid.SetColumnSpan(IntervalInfoPanel, 2);
                    Grid.SetRow(IntervalControlsPanel, 1);
                    Grid.SetColumn(IntervalControlsPanel, 0);
                    Grid.SetColumnSpan(IntervalControlsPanel, 2);
                    IntervalControlsPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                    IntervalControlsPanel.Margin = new Thickness(0, 8, 0, 0);
                }
                else
                {
                    IntervalControlsCol.Width = GridLength.Auto;
                    Grid.SetColumnSpan(IntervalInfoPanel, 1);
                    Grid.SetRow(IntervalControlsPanel, 0);
                    Grid.SetColumn(IntervalControlsPanel, 1);
                    Grid.SetColumnSpan(IntervalControlsPanel, 1);
                    IntervalControlsPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
                    IntervalControlsPanel.Margin = new Thickness(0);
                }
            }
        }
        catch { }
    }

    private void HeaderStrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            e.Handled = true;
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void ThemeMenuBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ThemeMenuBtn?.ContextMenu != null)
        {
            ThemeMenuBtn.ContextMenu.PlacementTarget = ThemeMenuBtn;
            ThemeMenuBtn.ContextMenu.IsOpen = true;
        }
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnMaximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        if (EmbeddedInHost) { Hide(); return; }
        Close();
    }

    public void UpdateWindowTheme(bool dark)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int value = dark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
            }
        }
        catch
        {
            // Ignore on older Windows builds.
        }
        UpdateHeroVisuals(KeyboardController.IsScrollLockOn());
    }

    public void RestoreFromTray()
    {
        OpenForHost();
    }

    private void SetupKeyBindings()
    {
        InputBindings.Add(new KeyBinding(
            new RelayCommand(() => ToggleLight()),
            new KeyGesture(Key.T, ModifierKeys.Control)));

        InputBindings.Add(new KeyBinding(
            new RelayCommand(() => RefreshDevices(showToast: true)),
            new KeyGesture(Key.R, ModifierKeys.Control)));

        InputBindings.Add(new KeyBinding(
            new RelayCommand(() => RefreshDevices(showToast: true)),
            new KeyGesture(Key.F5)));

        InputBindings.Add(new KeyBinding(
            new RelayCommand(() =>
            {
                if (EmbeddedInHost) Hide();
                else ExitApplication();
            }),
            new KeyGesture(Key.Q, ModifierKeys.Control)));

        InputBindings.Add(new KeyBinding(
            new RelayCommand(() => { if (EmbeddedInHost) Hide(); }),
            new KeyGesture(Key.Escape)));
    }

    private void SetupTrayIcon()
    {
        Icon? trayIcon = null;
        try
        {
            var streamInfo = Application.GetResourceStream(new Uri("pack://application:,,,/AniviaKM180Light;component/app.ico"));
            if (streamInfo is not null)
            {
                using (streamInfo.Stream)
                {
                    _ownedTrayIcon = new Icon(streamInfo.Stream);
                    trayIcon = _ownedTrayIcon;
                }
            }
        }
        catch
        {
            trayIcon = SystemIcons.Application;
        }

        var menu = new Forms.ContextMenuStrip();

        _trayStatusItem = new Forms.ToolStripMenuItem("Backlight: OFF") { Enabled = false };
        menu.Items.Add(_trayStatusItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        menu.Items.Add("Turn Light On", null, (_, _) => Dispatcher.Invoke(() => SetLight(true)));
        menu.Items.Add("Turn Light Off", null, (_, _) => Dispatcher.Invoke(() => SetLight(false)));
        menu.Items.Add("Toggle Backlight", null, (_, _) => Dispatcher.Invoke(() => ToggleLight()));
        menu.Items.Add(new Forms.ToolStripSeparator());

        _trayGuardItem = new Forms.ToolStripMenuItem("Windows Guard (Keep On)")
        {
            CheckOnClick = true,
            Checked = _config.KeepOn
        };
        _trayGuardItem.Click += (_, _) => Dispatcher.Invoke(() =>
        {
            KeepOnToggle.IsChecked = _trayGuardItem.Checked;
        });
        menu.Items.Add(_trayGuardItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        menu.Items.Add("Open Anivia KM180 Light", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        menu.Items.Add("Exit", null, (_, _) => Dispatcher.Invoke(ExitApplication));

        _traySingleClickTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Math.Clamp(Forms.SystemInformation.DoubleClickTime, 200, 380))
        };
        _traySingleClickTimer.Tick += (_, _) =>
        {
            _traySingleClickTimer.Stop();
            ToggleLight();
        };

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = trayIcon ?? SystemIcons.Application,
            Text = "Anivia KM180 Light",
            Visible = true,
            ContextMenuStrip = menu
        };

        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    _traySingleClickTimer?.Stop();
                    _traySingleClickTimer?.Start();
                });
            }
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _traySingleClickTimer?.Stop();
            RestoreFromTray();
        });
    }

    private void LoadUiFromConfig()
    {
        _updatingUi = true;
        KeepOnToggle.IsChecked = _config.KeepOn;
        TrayToggle.IsChecked = _config.MinimizeToTray;
        AutostartToggle.IsChecked = _config.TurnOnStartup;
        IntervalLabel.Text = $"{_config.PollIntervalMs} ms";
        if (_trayGuardItem is not null)
        {
            _trayGuardItem.Checked = _config.KeepOn;
        }
        _updatingUi = false;
    }

    private bool _refreshingDevices;

    private async void RefreshDevices(bool showToast = false)
    {
        if (_refreshingDevices) return;
        _refreshingDevices = true;

        // Ember #357/#359: show async scan progress card while enumerating keyboards.
        DevicesPanel.Children.Clear();
        var scanStack = new StackPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new Thickness(16, 18, 16, 18) };
        var scanTitle = new TextBlock { Text = showToast ? "Refreshing connected keyboards" : "Checking keyboards", FontSize = 18.125, FontWeight = FontWeights.SemiBold, HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
        scanTitle.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
        var scanSub = new TextBlock { Text = "Reading the available keyboards…", FontSize = 15, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 10) };
        scanSub.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        var scanBar = new System.Windows.Controls.ProgressBar { Width = 220, Height = 5, IsIndeterminate = true, BorderThickness = new Thickness(0) };
        scanBar.SetResourceReference(System.Windows.Controls.ProgressBar.ForegroundProperty, "AccentBrush");
        scanBar.SetResourceReference(System.Windows.Controls.ProgressBar.BackgroundProperty, "CardBorderBrush");
        scanStack.Children.Add(scanTitle);
        scanStack.Children.Add(scanSub);
        scanStack.Children.Add(scanBar);
        DevicesPanel.Children.Add(scanStack);

        try
        {
            _devices = await System.Threading.Tasks.Task.Run(() => KeyboardController.DiscoverKeyboards());
        }
        catch
        {
            _devices = new();
        }
        finally
        {
            _refreshingDevices = false;
        }
        bool isOn = KeyboardController.IsScrollLockOn();

        DevicesPanel.Children.Clear();
        if (_devices.Count == 0)
        {
            var emptyStack = new StackPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new Thickness(16, 18, 16, 18) };
            var emptyTitle = new TextBlock { Text = "Keyboard disconnected", FontSize = 18.75, FontWeight = FontWeights.SemiBold, HorizontalAlignment = System.Windows.HorizontalAlignment.Center };
            emptyTitle.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            var emptySub = new TextBlock { Text = "Connect your KM180, then refresh the list.", FontSize = 15.625, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 12) };
            emptySub.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            var refreshKbBtn = new System.Windows.Controls.Button { Content = "Refresh keyboards", Padding = new Thickness(16, 7, 16, 7), HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand };
            refreshKbBtn.SetResourceReference(System.Windows.Controls.Button.BackgroundProperty, "AccentBrush");
            refreshKbBtn.SetResourceReference(System.Windows.Controls.Button.ForegroundProperty, "AccentTextBrush");
            refreshKbBtn.BorderThickness = new Thickness(0);
            refreshKbBtn.Click += (_, _) => RefreshDevices(showToast: true);
            emptyStack.Children.Add(emptyTitle);
            emptyStack.Children.Add(emptySub);
            emptyStack.Children.Add(refreshKbBtn);
            DevicesPanel.Children.Add(emptyStack);
        }
        else
        {
            for (int i = 0; i < _devices.Count; i++)
            {
                if (i > 0)
                {
                    var div = new Border { Height = 1 };
                    div.SetResourceReference(Border.BackgroundProperty, "CardBorderBrush");
                    DevicesPanel.Children.Add(div);
                }

                KeyboardDeviceInfo dev = _devices[i];
                var row = new Grid { Margin = new Thickness(16, 12, 16, 12) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var info = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
                var titleTb = new TextBlock
                {
                    Text = dev.DisplayName,
                    FontSize = 16.875,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                };
                titleTb.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
                info.Children.Add(titleTb);

                var subTb = new TextBlock
                {
                    Text = string.IsNullOrEmpty(dev.UsbVid) ? dev.Transport : $"USB {dev.UsbId}  •  {dev.Transport}",
                    FontSize = 14.375,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                subTb.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
                info.Children.Add(subTb);

                Grid.SetColumn(info, 0);
                row.Children.Add(info);

                var badge = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 4, 10, 4),
                    VerticalAlignment = VerticalAlignment.Center
                };
                badge.SetResourceReference(Border.BackgroundProperty, isOn ? "SuccessBgBrush" : "MutedSurfaceBrush");

                var badgeTb = new TextBlock
                {
                    Text = isOn ? "ON" : "OFF",
                    FontSize = 13.75,
                    FontWeight = FontWeights.Bold
                };
                badgeTb.SetResourceReference(TextBlock.ForegroundProperty, isOn ? "SuccessTextBrush" : "SecondaryTextBrush");
                badge.Child = badgeTb;

                Grid.SetColumn(badge, 1);
                row.Children.Add(badge);

                DevicesPanel.Children.Add(row);
            }
        }

        UpdateHeroVisuals(isOn);
        if (_lightError != null) ShowLightError(_lightError);

        if (!_hasReportedState || _lastReportedOn != isOn)
        {
            _hasReportedState = true;
            _lastReportedOn = isOn;
            BacklightStateChanged?.Invoke(isOn);
        }

        if (showToast)
        {
            ShowToast($"Detected {_devices.Count} keyboard{(_devices.Count == 1 ? "" : "s")}");
        }
    }

    private void UpdateHeroVisuals(bool isOn)
    {
        Color accentCol = _hostTheme?.AccentColor ?? Color.FromRgb(0xFF, 0xAD, 0x75);
        bool classic = _hostTheme?.IsClassicRetroMode == true;

        if (isOn)
        {
            RgbStrip.Background = new LinearGradientBrush(
                new GradientStopCollection
                {
                    new(Color.FromRgb(0xFF, 0x4D, 0x6D), 0.0),
                    new(Color.FromRgb(0xFF, 0xB7, 0x03), 0.25),
                    new(Color.FromRgb(0x2E, 0xC4, 0xB6), 0.50),
                    new(accentCol, 0.75),
                    new(Color.FromRgb(0x9B, 0x5D, 0xE5), 1.0)
                },
                new System.Windows.Point(0, 0.5),
                new System.Windows.Point(1, 0.5));

            HeroCard.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            HeroCard.Effect = classic
                ? null
                : new DropShadowEffect
                {
                    Color = accentCol,
                    BlurRadius = 22,
                    ShadowDepth = 0,
                    Opacity = 0.24
                };

            PowerButton.Background = classic
                ? (_hostTheme?.AccentBrush ?? new SolidColorBrush(accentCol))
                : new LinearGradientBrush(
                    new GradientStopCollection
                    {
                        new(Color.FromRgb(0x2E, 0xC4, 0xB6), 0.0),
                        new(accentCol, 0.52),
                        new(Color.FromRgb(0x9B, 0x5D, 0xE5), 1.0)
                    },
                    new System.Windows.Point(0, 0),
                    new System.Windows.Point(1, 1));
            PowerButton.BorderBrush = _hostTheme?.OutlineBrush ?? new SolidColorBrush(Color.FromRgb(0x37, 0x3B, 0x3F));
            PowerButton.Effect = classic
                ? null
                : new DropShadowEffect
                {
                    Color = accentCol,
                    BlurRadius = 24,
                    ShadowDepth = 0,
                    Opacity = 0.45
                };
            PowerIcon.Stroke = _hostTheme?.AccentTextBrush ?? new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x14));

            StatusTitle.Text = "Backlight is ON";
            StatusSubtitle.Text = _devices.Count > 0
                ? $"{_devices.Count} connected keyboard{(_devices.Count == 1 ? "" : "s")} lit"
                : "Scroll Lock LED is active";
        }
        else
        {
            RgbStrip.SetResourceReference(Border.BackgroundProperty, "MutedSurfaceBrush");
            HeroCard.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            HeroCard.Effect = null;

            PowerButton.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "MutedSurfaceBrush");
            PowerButton.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "CardBorderBrush");
            PowerButton.Effect = null;
            PowerIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "PrimaryTextBrush");

            StatusTitle.Text = "Backlight is OFF";
            StatusSubtitle.Text = "Click the power button or Turn Light On";
        }

        if (_trayStatusItem is not null)
        {
            _trayStatusItem.Text = isOn ? "Backlight: ON" : "Backlight: OFF";
        }
        if (_trayIcon is not null)
        {
            _trayIcon.Text = isOn ? "Anivia KM180 Light (ON)" : "Anivia KM180 Light (OFF)";
        }
    }

    private void ToggleLight()
    {
        bool current = _pendingLight?.On ?? (_setLightInFlight ? _inFlightTarget : KeyboardController.IsScrollLockOn());
        SetLight(!current);
    }

    private void ShowLightError(string detail)
    {
        StatusTitle.Text = "Backlight unavailable";
        StatusSubtitle.Text = detail.Contains("UIPI", StringComparison.Ordinal)
            ? "Windows blocked the change. Switch away from any administrator window and try again."
            : "Check your keyboard connection.";
    }

    private void RunPendingLight()
    {
        if (_pendingLight is not { } next) return;
        _pendingLight = null;
        if (!_allowExit && !Dispatcher.HasShutdownStarted) SetLight(next.On, next.Silent);
    }

    private void SetLight(bool on, bool silent = false)
    {
        _ = SetLightAsync(on, silent);
    }

    private async Task SetLightAsync(bool on, bool silent)
    {
        if (_setLightInFlight)
        {
            _pendingLight = (on, silent);
            return;
        }
        _setLightInFlight = true;
        _inFlightTarget = on;
        try
        {
            _config.DesiredOn = on;
            ConfigManager.Save(_config);

            (bool ok, string detail) = await KeyboardController.SetScrollLockAsync(on);
            if (_allowExit || Dispatcher.HasShutdownStarted) return;

            _lightError = ok ? null : detail;
            if (ok)
            {
                _guardConsecutiveFailures = 0;
                _nextGuardRetry = 0;
            }

            if (IsVisible || !EmbeddedInHost) RefreshDevices();
            else ReportState(KeyboardController.IsScrollLockOn());

            if (!ok) ShowLightError(detail);

            if (!silent)
            {
                string msg = ok ? $"Backlight turned {(on ? "ON" : "OFF")}" : $"Failed: {detail}";
                ShowToast(msg);
                if (EmbeddedInHost && !IsVisible)
                {
                    HostNotificationRequested?.Invoke("Anivia KM180 Light", ok ? $"Backlight {(on ? "ON" : "OFF")}" : "Backlight Error", msg);
                }
            }
        }
        catch { }
        finally
        {
            _setLightInFlight = false;
            RunPendingLight();
        }
    }

    private void ReportState(bool isOn)
    {
        if (_hasReportedState && _lastReportedOn == isOn) return;
        _lastReportedOn = isOn;
        _hasReportedState = true;
        BacklightStateChanged?.Invoke(isOn);
    }

    private async void PollTimer_Tick(object? sender, EventArgs e)
    {
        if (_allowExit || Dispatcher.HasShutdownStarted) return;
        try
        {
            bool isOn = KeyboardController.IsScrollLockOn();

            if (_config.KeepOn && _config.DesiredOn && !isOn && !_setLightInFlight)
            {
                if (Environment.TickCount64 >= _nextGuardRetry)
                {
                    _setLightInFlight = true;
                    _inFlightTarget = true;
                    try
                    {
                        var (ok, _) = await KeyboardController.SetScrollLockAsync(true);
                        if (_allowExit || Dispatcher.HasShutdownStarted) return;
                        if (ok)
                        {
                            _guardConsecutiveFailures = 0;
                            _nextGuardRetry = 0;
                            _lightError = null;
                        }
                        else
                        {
                            _guardConsecutiveFailures = Math.Min(_guardConsecutiveFailures + 1, 8);
                            int backoffSec = Math.Min(15, 2 * _guardConsecutiveFailures);
                            _nextGuardRetry = Environment.TickCount64 + backoffSec * 1000L;
                        }
                    }
                    finally
                    {
                        _setLightInFlight = false;
                        RunPendingLight();
                    }
                    isOn = KeyboardController.IsScrollLockOn();
                }
            }
            else if (isOn)
            {
                _guardConsecutiveFailures = 0;
                _nextGuardRetry = 0;
            }

            bool changed = _hasReportedState && _lastReportedOn != isOn;
            if (changed) _lightError = null;
            ReportState(isOn);

            if (!IsVisible || _setLightInFlight) return;

            bool lastState = StatusTitle.Text.EndsWith("ON", StringComparison.Ordinal);
            if (changed || (_lightError == null && isOn != lastState))
            {
                RefreshDevices();
            }
        }
        catch { }
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastBanner.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void PowerButton_Click(object sender, RoutedEventArgs e) => ToggleLight();
    private void TurnOnButton_Click(object sender, RoutedEventArgs e) => SetLight(true);
    private void TurnOffButton_Click(object sender, RoutedEventArgs e) => SetLight(false);
    private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshDevices(showToast: true);

    private void KeepOnToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;

        _config.KeepOn = KeepOnToggle.IsChecked == true;
        if (_trayGuardItem is not null)
        {
            _trayGuardItem.Checked = _config.KeepOn;
        }

        if (_config.KeepOn)
        {
            _config.DesiredOn = true;
            ConfigManager.Save(_config);
            SetLight(true, silent: true);
            ShowToast("Windows Guard enabled");
        }
        else
        {
            ConfigManager.Save(_config);
            ShowToast("Windows Guard paused");
        }
        SyncPollIntervalForVisibility();
    }

    private void TrayToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _config.MinimizeToTray = TrayToggle.IsChecked == true;
        ConfigManager.Save(_config);
        ShowToast(_config.MinimizeToTray ? "Will minimize to System Tray on close" : "Will exit on close");
    }

    private void AutostartToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;

        bool enabled = AutostartToggle.IsChecked == true;
        if (EmbeddedInHost)
        {
            // Managed directly by Smart DE startup without overwriting HKCU\Run with GrouvyaDesktop.exe
            _config.TurnOnStartup = enabled;
            ConfigManager.Save(_config);
            ShowToast(enabled ? "Will light up keyboard at Smart DE startup" : "Startup backlight disabled");
            return;
        }

        (bool ok, string msg) = ConfigManager.SetAutostart(enabled);
        if (!ok)
        {
            _updatingUi = true;
            AutostartToggle.IsChecked = !enabled;
            _updatingUi = false;
        }
        else
        {
            _config.TurnOnStartup = enabled;
            ConfigManager.Save(_config);
        }
        ShowToast(msg);
    }

    private void IntervalMinus_Click(object sender, RoutedEventArgs e)
    {
        UpdateInterval(_config.PollIntervalMs - 100);
    }

    private void IntervalPlus_Click(object sender, RoutedEventArgs e)
    {
        UpdateInterval(_config.PollIntervalMs + 100);
    }

    private void UpdateInterval(int newMs)
    {
        _config.PollIntervalMs = Math.Clamp(newMs, 200, 5000);
        IntervalLabel.Text = $"{_config.PollIntervalMs} ms";
        SyncPollIntervalForVisibility();
        ConfigManager.Save(_config);
    }

    private void AboutButton_Click(object sender, RoutedEventArgs e)
    {
        ShowThemedAboutDialog();
    }

    private void ShowThemedAboutDialog()
    {
        var dlg = new Window
        {
            Title = "About Anivia KM180 Light",
            Width = 430,
            MinWidth = 340,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ResizeMode = ResizeMode.NoResize,
            Owner = this,
            FontFamily = FontFamily
        };
        if (_hostTheme != null)
            AniviaThemeHost.ApplySnapshotToResources(dlg.Resources, _hostTheme);
        else
        {
            foreach (object key in Resources.Keys)
                dlg.Resources[key] = Resources[key];
        }

        var rootBorder = new Border
        {
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(8),
            ClipToBounds = true
        };
        rootBorder.SetResourceReference(Border.BackgroundProperty, "AppBackgroundBrush");
        rootBorder.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");

        var shell = new Grid();
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var hdr = new Border { Padding = new Thickness(14, 9, 10, 9), BorderThickness = new Thickness(0, 0, 0, 1) };
        hdr.SetResourceReference(Border.BackgroundProperty, "HeaderBgBrush");
        hdr.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
        hdr.MouseLeftButtonDown += (_, ev) => { if (ev.ButtonState == MouseButtonState.Pressed) try { dlg.DragMove(); } catch { } };
        var hdrTitle = new TextBlock { Text = "About Anivia KM180 Light", FontSize = 17.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        hdrTitle.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
        hdr.Child = hdrTitle;
        Grid.SetRow(hdr, 0);
        shell.Children.Add(hdr);

        var body = new StackPanel { Margin = new Thickness(18) };
        var verTb = new TextBlock
        {
            Text = "Anivia KM180 Light v1.3.1 (Integrated in Smart DE)",
            FontSize = 17.5,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        verTb.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
        body.Children.Add(verTb);

        var descTb = new TextBlock
        {
            Text = "Turns on and keeps on the keyboard backlight for the Anivia KM180 (and other Scroll Lock–backlit USB keyboards) without administrator privileges.\n\nShortcuts:\n  Ctrl+T  — Toggle Backlight\n  Ctrl+R / F5 — Refresh Keyboards\n  Esc / Ctrl+Q — Close Window",
            FontSize = 15.625,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16)
        };
        descTb.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        body.Children.Add(descTb);

        var footer = new WrapPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };
        var ghBtn = new System.Windows.Controls.Button
        {
            Content = "Open GitHub",
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(0, 0, 8, 0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        ghBtn.SetResourceReference(StyleProperty, "PillButtonStyle");
        ghBtn.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://github.com/Grouvya/AniviaKM180Light") { UseShellExecute = true });
            }
            catch { }
            dlg.Close();
        };
        var closeBtn = new System.Windows.Controls.Button
        {
            Content = "Close",
            IsCancel = true,
            IsDefault = true,
            Padding = new Thickness(16, 7, 16, 7),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        closeBtn.SetResourceReference(StyleProperty, "AccentPillButtonStyle");
        closeBtn.Click += (_, _) => dlg.Close();

        footer.Children.Add(ghBtn);
        footer.Children.Add(closeBtn);
        body.Children.Add(footer);

        Grid.SetRow(body, 1);
        shell.Children.Add(body);
        rootBorder.Child = shell;
        dlg.Content = rootBorder;

        // Copy styles so PillButtonStyle / AccentPillButtonStyle resolve inside dlg
        if (Resources["PillButtonStyle"] is Style pillStyle) dlg.Resources["PillButtonStyle"] = pillStyle;
        if (Resources["AccentPillButtonStyle"] is Style accentStyle) dlg.Resources["AccentPillButtonStyle"] = accentStyle;

        void SyncDlgTheme(AniviaHostThemeSnapshot t)
        {
            dlg.Dispatcher.BeginInvoke(() =>
            {
                AniviaThemeHost.ApplySnapshotToResources(dlg.Resources, t);
                AniviaThemeHost.ApplyChromeBorderStyle(rootBorder, hdr, hdrTitle, t);
            });
        }
        if (_hostTheme != null) AniviaThemeHost.ApplyChromeBorderStyle(rootBorder, hdr, hdrTitle, _hostTheme);
        AniviaThemeHost.ThemeUpdated += SyncDlgTheme;
        dlg.Closed += (_, _) => AniviaThemeHost.ThemeUpdated -= SyncDlgTheme;
        _hostTheme?.AttachHostWindow?.Invoke(dlg);
        dlg.ShowDialog();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (EmbeddedInHost && !AllowHostClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if (!AllowHostClose && !_allowExit && _config.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _pollTimer.Stop();
        _toastTimer.Stop();
        DisposeTrayResources();
        base.OnClosing(e);
    }

    private void ExitApplication()
    {
        _allowExit = true;
        Close();
        if (!EmbeddedInHost)
        {
            Application.Current.Shutdown();
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private sealed class RelayCommand(Action execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }
}
