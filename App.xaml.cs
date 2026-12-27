using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using GrouvyaDesktop.Services;
using GrouvyaDesktop.Views;

namespace GrouvyaDesktop
{
    public partial class App : Application
    {
        public static bool IsShuttingDown { get; private set; } = false;

        /// <summary>True when this UI instance was launched by the Smart DE
        /// watchdog Windows service (it passes --from-service). A service-launched
        /// UI hides the Windows taskbar while running; on a deliberate Exit it
        /// leaves a marker so the watchdog does not relaunch — and it does NOT
        /// restore the taskbar (while the service is in charge, Smart DE is the
        /// shell; the exit-and-restore function is disabled).</summary>
        public static bool LaunchedByService { get; private set; } = false;

        /// <summary>
        /// "Service mode" was RETIRED in 19.8.4 together with shell
        /// replacement: the watchdog service is now only an autostart
        /// mechanism, and a service-launched UI behaves exactly like a
        /// normal one — in particular, Exit always restores the Windows
        /// taskbar. This method therefore always returns false; it is
        /// kept so the existing call sites (taskbar-restore rules, menu
        /// states) compile unchanged and now always take their
        /// normal-mode branch.
        /// </summary>
        public static bool IsServiceModeActive() => false;
        private static System.Threading.Mutex? _singleInstanceMutex;
        private bool _isShellSession;
        private int _cleanedUp;

        private TopBarWindow? _topBar;
        private DockWindow? _dock;
        private DesktopIconsWindow? _desktop;
        private DesktopWidgetsWindow? _widgets;
        private StartMenuWindow? _startMenu;
        private ResourceMonitorWindow? _resourceMonitor;
        private SettingsWindow? _settings;
        private DropdownTerminalWindow? _terminal;
        private WindowSwitcherWindow? _switcher;
        private PowerOverlayWindow? _powerOverlay;
        private ScreenshotOverlayWindow? _screenshot;
        private ColorPickerOverlayWindow? _colorPicker;
        private QuickLookWindow? _quickLook;
        private EmojiFolderIconWindow? _emojiFolderIcon;
        private FlipperLoginWindow? _flipperLogin;
        private BatchRenameWindow? _batchRename;
        private CommandPaletteWindow? _commandPalette;
        private RunDialogWindow? _runDialog;
        private WebWallpaperWindow? _webWallpaper;
        private FileManagerWindow? _fileManager;
        private readonly System.Collections.Generic.List<SecondaryBarWindow> _secondaryBars = new();
        private readonly System.Collections.Generic.List<SecondaryDockWindow> _secondaryDocks = new();

        private static readonly object _logLock = new();

        private static void Log(string message)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop");
                lock (_logLock)
                {
                    Directory.CreateDirectory(dir);
                    File.AppendAllText(Path.Combine(dir, "app.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
                }
            }
            catch { }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            // 19.8.5: dispatcher crash capture into startup-crash.txt,
            // registered before ANY other startup work (the app's own
            // handler, registered later inside OnStartupCore, keeps its
            // app.log + Handled behaviour — this one only makes sure the
            // exception is also dumped to the crash file). The whole
            // startup body is wrapped: anything that escapes it is
            // written to the file BEFORE the rethrow takes the process
            // down, so a failed start can never again be invisible.
            DispatcherUnhandledException += (_, args) =>
            {
                StartupCrashLog.WriteCrash("App.DispatcherUnhandledException", args.Exception);
                Log($"DispatcherUnhandledException (handled): {args.Exception}");
                args.Handled = true;
            };
            try
            {
                OnStartupCore(e);
            }
            catch (Exception ex)
            {
                StartupCrashLog.WriteCrash("App.OnStartup", ex);
                throw;
            }
        }

        private void OnStartupCore(StartupEventArgs e)
        {
            if (Array.Exists(e.Args, a => a.Equals("--install-wsl-connector", StringComparison.OrdinalIgnoreCase)))
            {
                ConfigService.Load();
                WslService.EnsureConnectorInstalledAndSyncedAll();
                Shutdown(0);
                return;
            }

            bool isSmoke = Array.Exists(e.Args, a => a.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase))
                        || Array.Exists(e.Args, a => a.Equals("--stress-test", StringComparison.OrdinalIgnoreCase));
            int openFolderIdx = Array.FindIndex(e.Args, a => a.Equals("--open-folder", StringComparison.OrdinalIgnoreCase));
            if (openFolderIdx >= 0)
            {
                base.OnStartup(e);
                ConfigService.Load();
                GpuAccelerationService.InitializeOnStartup();
                ThemeEngine.SetTheme(
                    ConfigService.Current.ThemeName,
                    ConfigService.Current.AccentColor,
                    ConfigService.Current.TransparencyPercent);
                ThemeEngine.SetCustomColors(
                    ConfigService.Current.UseCustomColors,
                    ConfigService.Current.CustomBgHex,
                    ConfigService.Current.CustomSurfaceHex,
                    ConfigService.Current.CustomTextHex,
                    ConfigService.Current.CustomBorderHex);
                ThemeEngine.SetBackgroundPicture(
                    ConfigService.Current.BackgroundImagePath,
                    ConfigService.Current.BackgroundImageBlendPercent);
                string? folderArg = (openFolderIdx + 1 < e.Args.Length) ? e.Args[openFolderIdx + 1] : null;
                if (!string.IsNullOrWhiteSpace(folderArg))
                {
                    folderArg = folderArg.Trim().Trim('"');
                    if (folderArg.Length == 2 && folderArg[1] == ':') folderArg += "\\";
                }
                var fm = new FileManagerWindow(folderArg, standalone: true);
                fm.Closed += (_, _) => Environment.Exit(0);
                fm.Show();
                fm.Activate();
                return;
            }
            bool restoreOnly = Array.Exists(e.Args, a => a.Equals("--restore-taskbar", StringComparison.OrdinalIgnoreCase));
            if (restoreOnly)
            {
                ConfigService.Load();
                if (!ConfigService.Current.RunAsWindowsShellService)
                    Win32ShellService.SetWindowsTaskbarVisible(true);
                StartupCrashLog.WriteEvent("App.OnStartup: '--restore-taskbar' mode — handled and exiting by design (no UI).");
                Environment.Exit(0);
                return;
            }
            bool isReplace = Array.Exists(e.Args, a => a.Equals("--replace", StringComparison.OrdinalIgnoreCase));
            bool openTerminal = Array.Exists(e.Args, a => a.Equals("--open-terminal", StringComparison.OrdinalIgnoreCase));
            LaunchedByService = Array.Exists(e.Args, a => a.Equals("--from-service", StringComparison.OrdinalIgnoreCase));

            if (isReplace)
            {
                foreach (var p in System.Diagnostics.Process.GetProcessesByName("GrouvyaDesktop"))
                {
                    if (p.Id != Environment.ProcessId)
                    {
                        try { p.Kill(); p.WaitForExit(1500); } catch { }
                    }
                }
            }

            if (!isSmoke)
            {
                _singleInstanceMutex = new System.Threading.Mutex(true, @"Local\GrouvyaDesktop_SingleInstance_Mutex", out bool createdNew);
                if (!createdNew)
                {
                    bool acquired = false;
                    try { acquired = _singleInstanceMutex.WaitOne(TimeSpan.FromMilliseconds(2500)); }
                    catch (System.Threading.AbandonedMutexException) { acquired = true; }
                    catch { acquired = false; }

                    if (!acquired)
                    {
                        StartupCrashLog.WriteEvent("SILENT EXIT: the single-instance mutex is already held — another GrouvyaDesktop instance is running (possibly without visible windows). This instance exits by design.");
                        try { _singleInstanceMutex.Dispose(); } catch { }
                        _singleInstanceMutex = null;
                        Environment.Exit(0);
                        return;
                    }
                }
            }

            _isShellSession = true;
            base.OnStartup(e);
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.1.0";
            Log($"Starting Smart DE v{ver}...");

            AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanupShell();
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                Log($"FATAL UnhandledException: {args.ExceptionObject}");
                CleanupShell();
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Log($"UnobservedTaskException (observed): {args.Exception}");
                args.SetObserved();
            };

            ConfigService.Load();
            GpuAccelerationService.InitializeOnStartup();

            // 19.8.4 safety restore — must run BEFORE anything reads the
            // legacy shell/service-mode state below: if an older version
            // registered Smart DE as the Winlogon shell, this puts
            // "explorer.exe" back and clears the legacy config flags
            // (ShellCompatService.Start performs it; the later call site
            // is then a no-op). Also applies the Win-key block setting.
            // 19.8.5: both calls are additionally wrapped here — their
            // internals are individually guarded, but a failure in
            // either must NEVER be able to block startup; it is written
            // to startup-crash.txt and startup continues.
            try { ShellCompatService.Start(); }
            catch (Exception ex) { StartupCrashLog.WriteCrash("App.OnStartup/ShellCompatService.Start", ex); }
            try { WinKeyBlockService.ApplyFromConfig(); }
            catch (Exception ex) { StartupCrashLog.WriteCrash("App.OnStartup/WinKeyBlockService.ApplyFromConfig", ex); }
            if (ConfigService.Current.ReplaceWindowsExplorer)
                Win32ShellService.SetAsDefaultFileManager(true);

            ThemeEngine.SetTheme(
                ConfigService.Current.ThemeName,
                ConfigService.Current.AccentColor,
                ConfigService.Current.TransparencyPercent);
            ThemeEngine.SetCustomColors(
                ConfigService.Current.UseCustomColors,
                ConfigService.Current.CustomBgHex,
                ConfigService.Current.CustomSurfaceHex,
                ConfigService.Current.CustomTextHex,
                ConfigService.Current.CustomBorderHex);
            ThemeEngine.SetBackgroundPicture(
                ConfigService.Current.BackgroundImagePath,
                ConfigService.Current.BackgroundImageBlendPercent);

            Win32ShellService.OpenFolderRequested += p => OpenFileManager(p);

            // Normal mode only (19.8.4): the taskbar is hidden solely by
            // the "Replace Standard Windows Taskbar" overlay setting —
            // the old shell-mode / service-launch conditions were removed
            // with shell mode itself. Exit always restores the taskbar.
            if (ConfigService.Current.ReplaceWindowsTaskbar)
            {
                Win32ShellService.SetWindowsTaskbarVisible(false);
            }

            _desktop = new DesktopIconsWindow();
            _webWallpaper = new WebWallpaperWindow();
            _widgets = new DesktopWidgetsWindow();
            _topBar = new TopBarWindow();
            _dock = new DockWindow();
            _startMenu = new StartMenuWindow();
            _resourceMonitor = new ResourceMonitorWindow();
            _settings = new SettingsWindow();
            _terminal = new DropdownTerminalWindow();
            _switcher = new WindowSwitcherWindow();
            _powerOverlay = new PowerOverlayWindow();
            _screenshot = new ScreenshotOverlayWindow();
            _colorPicker = new ColorPickerOverlayWindow();
            _quickLook = new QuickLookWindow();
            _emojiFolderIcon = new EmojiFolderIconWindow();
            _flipperLogin = new FlipperLoginWindow();
            _batchRename = new BatchRenameWindow();
            _runDialog = new RunDialogWindow();
            _commandPalette = new CommandPaletteWindow();
            _commandPalette.RegisterCommand("Run Command...", "System", () => _runDialog.OpenDialog());
            _commandPalette.RegisterCommand("Keyboard Shortcuts Cheatsheet", "Help", () => { var cs = new ShortcutCheatsheetWindow(); UiAnimationHelper.AnimatePopIn(cs, 130); cs.Show(); cs.Activate(); });
            _commandPalette.RegisterCommand("Open Settings", "System", () => { _settings.Show(); _settings.Activate(); });
            _commandPalette.RegisterCommand("Open Dropdown Terminal", "Tools", () => _terminal.ToggleDropdown());
            _commandPalette.RegisterCommand("Open Emoji Folder Icon", "Tools", () => _emojiFolderIcon.OpenForFolder());
            _commandPalette.RegisterCommand("Open Batch File Renamer", "Tools", () => _batchRename.OpenWindow());
            _commandPalette.RegisterCommand("Open Flipper Login", "Security", () => _flipperLogin.OpenWindow());
            _commandPalette.RegisterCommand("Open Resource Monitor", "System", () => _resourceMonitor.OpenNearTopRight());
            _commandPalette.RegisterCommand("Open Window Switcher", "Windows", () => _switcher.OpenSwitcher());
            _commandPalette.RegisterCommand("Toggle Auto-Tiling", "Windows", () => AutoTilingService.Toggle());
            _commandPalette.RegisterCommand("Restore All Ghost Windows", "Windows", () => Win32ShellService.RestoreAllGhostWindows());
            _commandPalette.RegisterCommand("Pop Out Mini Media Player", "Media", () => new MiniMediaPlayerWindow().Show());
            _commandPalette.RegisterCommand("Ambient Noise: Brown", "Focus", () => AmbientSoundService.Play("Brown"));
            _commandPalette.RegisterCommand("Ambient Noise: Rain", "Focus", () => AmbientSoundService.Play("Rain"));
            _commandPalette.RegisterCommand("Ambient Noise: Stop", "Focus", () => AmbientSoundService.Stop());
            _commandPalette.RegisterCommand("Switch Theme: Dark", "Theme", () => ThemeEngine.SetTheme("Dark"));
            _commandPalette.RegisterCommand("Switch Theme: Light", "Theme", () => ThemeEngine.SetTheme("Light"));
            _commandPalette.RegisterCommand("Switch Theme: Shattered Glass", "Theme", () => ThemeEngine.SetTheme("Shattered Glass"));
            _commandPalette.RegisterCommand("Switch Theme: Pastel Dream", "Theme", () => ThemeEngine.SetTheme("Pastel Dream"));
            _commandPalette.RegisterCommand("Lock Screen", "Power", () => Win32ShellService.LockScreen());

            MainWindow = _topBar;

            // Wire events
            _topBar.StartMenuRequested += () => _startMenu.OpenMenu(focusSearch: false);
            _topBar.SearchRequested += () => _startMenu.OpenMenu(focusSearch: true);
            _topBar.ResourceMonitorRequested += () => _resourceMonitor.OpenNearTopRight();
            _topBar.SettingsRequested += () => { _settings.Show(); _settings.Activate(); };
            _topBar.TerminalRequested += () => _terminal.ToggleDropdown();
            _topBar.FlipperLoginRequested += () => _flipperLogin.OpenWindow();
            _topBar.WorkspaceChanged += ws => _desktop.SetWorkspace(ws);
            _topBar.DevicesChanged += () => _desktop.RefreshIcons();
            _topBar.PowerOverlayRequested += () => { _powerOverlay.Show(); _powerOverlay.Activate(); };
            _topBar.ScreenshotRequested += () => _screenshot.BeginCapture();
            _topBar.ColorPickerRequested += () => _colorPicker.BeginPick();
            _topBar.FocusModeToggled += isOn =>
            {
                if (isOn)
                {
                    ConfigService.Current.ShowDesktopWidgets = true;
                    _widgets.Show();
                    _widgets.StartFocusTimerIfStopped();
                }
            };

            _startMenu.PinToDockRequested += app => _dock.PinApp(app.Name, app.TargetPath, app.Arguments);
            _startMenu.DesktopRefreshRequested += () => _desktop.RefreshIcons();
            _startMenu.ResourceMonitorRequested += () => _resourceMonitor.OpenNearTopRight();
            _startMenu.ThemesSettingsRequested += () => { _settings.Show(); _settings.Activate(); };
            _startMenu.QuickLookRequested += path => _quickLook.PreviewPath(path);
            _startMenu.EmojiFolderIconRequested += () => _emojiFolderIcon.OpenForFolder();
            _startMenu.BatchRenameRequested += () => _batchRename.OpenWindow();
            _startMenu.CommandPaletteRequested += () => _commandPalette.OpenPalette();
            _startMenu.RunDialogRequested += () => _runDialog.OpenDialog();

            _desktop.PinToDockRequested += (name, target, args) => _dock.PinApp(name, target, args);
            _desktop.ThemesSettingsRequested += () => { _settings.Show(); _settings.Activate(); };
            _desktop.QuickLookRequested += path => _quickLook.PreviewPath(path);
            _desktop.EmojiFolderIconRequested += path => _emojiFolderIcon.OpenForFolder(path);
            _desktop.DesktopWallpaperChanged += ApplyAllDesktopWallpaper;
            _desktop.RunDialogRequested += () => _runDialog.OpenDialog();

            _emojiFolderIcon.FolderIconApplied += () => _desktop.RefreshIcons();
            _settings.EmojiFolderIconRequested += () => _emojiFolderIcon.OpenForFolder();

            _settings.DesktopIconsToggled += () => _desktop.RefreshIcons();
            // 19.9.0 (item D): one tint setting drives menus + desktop +
            // fences — refresh both surfaces live when it changes.
            _settings.IconTintChanged += () =>
            {
                _desktop.RefreshIcons();
                if (_startMenu.IsVisible) _startMenu.RefreshMenuVisuals();
            };
            _settings.DesktopWidgetsToggled += () =>
            {
                if (ConfigService.Current.ShowDesktopWidgets) _widgets.Show();
                else _widgets.Hide();
            };
            _settings.TraySettingsChanged += () => _topBar.ReloadTrayIconsFromSettings();
            _settings.NextWallpaperRequested += AdvanceWallpaperSlideshow;
            _settings.DesktopWallpaperChanged += ApplyAllDesktopWallpaper;

            var slideshowTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(Math.Max(1, ConfigService.Current.SlideshowIntervalMinutes)) };
            slideshowTimer.Tick += (_, _) => { if (ConfigService.Current.EnableWallpaperSlideshow) AdvanceWallpaperSlideshow(); };
            slideshowTimer.Start();

            _desktop.Show();
            ApplyAllDesktopWallpaper();
            if (ConfigService.Current.ShowDesktopWidgets) _widgets.Show();
            _topBar.Show();
            _dock.Show();

            // Multi-monitor secondary top bars & docks
            int monNum = 2;
            foreach (var scr in System.Windows.Forms.Screen.AllScreens)
            {
                if (!scr.Primary)
                {
                    var sec = new SecondaryBarWindow(scr, monNum++);
                    _secondaryBars.Add(sec);
                    sec.Show();

                    var secDock = new SecondaryDockWindow(scr);
                    _secondaryDocks.Add(secDock);
                    secDock.Show();
                }
            }

            // Display / DPI changes invalidate AppBar geometry (the bars keep
            // the size they registered with): re-assert both reservations.
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        GpuAccelerationService.RefreshMonitorRefreshRate();
                        _topBar?.ApplyCompactMode(); // re-asserts the TopBar AppBar at the current size
                        _dock?.ApplyDockAppBar();    // re-registers the Dock AppBar for the new display layout
                    }
                    catch { }
                });
            };

            // Enforcement layer: keep other programs' windows out of the
            // Top Bar / Dock reserved strips even when they ignore the work area.
            WorkAreaGuardService.Start();

            // 19.8.3: when the guard sees a MAXIMIZED window overlapping a
            // strip, the window itself must not be touched (touching it is
            // what caused the maximize flicker loop) — the fix is to
            // re-assert the AppBar positions so future maximizes land in
            // the work area. The guard raises this (throttled); re-assert
            // both bars on the UI thread.
            Win32ShellService.AppBarReassertRequested += () =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        _topBar?.ReassertAppBar();
                        // 19.9.0: lightweight Dock re-assert (SETPOS only).
                        // This handler used to call ApplyDockAppBar(),
                        // which unregisters + re-registers the Dock AppBar
                        // — the work area briefly lost the bottom
                        // reservation on every guard-triggered re-assert,
                        // making maximized windows expand/contract in a
                        // visible shake loop.
                        _dock?.ReassertDockAppBar();
                    }
                    catch { }
                });
            };

            // Shell Compatibility layer: RETIRED in 19.8.4 (shell mode
            // removed). Start() already ran early in OnStartup and
            // performed the one-time safety restore of the Winlogon
            // Shell value; this historical call site is a no-op now.
            ShellCompatService.Start();

            // Global Hotkeys, Window Rules, Window Styling, Auto-Tiling & Drag-to-Edge Snap Assist
            SnapAssistService.Start();
            WslgResizeAssistService.Start();
            WindowRulesService.Start();
            WindowStylingService.Start();
            WslAppHostService.Start();
            NotificationService.StartWslNotificationBridge();
            ThemeEngine.ThemeChanged += () => _ = System.Threading.Tasks.Task.Run(() => WslService.SyncThemeToWsl());
            if (ConfigService.Current.EnableWslDesktopIntegration)
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    WslService.EnsureConnectorInstalledAndSyncedAll();
                    WslService.SyncSharedEnvToWsl();
                    WslService.RunWslStartupCommands();
                });
            AutoTilingService.Start();
            HotkeyService.Register(_topBar);
            HotkeyService.StartSearchHotkey += () => _startMenu.OpenMenu(focusSearch: true);
            HotkeyService.TerminalHotkey += () => _terminal.ToggleDropdown();
            HotkeyService.WindowSwitcherHotkey += () => _switcher.OpenSwitcher();
            HotkeyService.RunDialogHotkey += () => _runDialog.OpenDialog();
            HotkeyService.ColorPickerHotkey += () => _colorPicker.BeginPick();
            HotkeyService.AlwaysOnTopHotkey += () => WindowRulesService.ToggleActiveAlwaysOnTop();
            HotkeyService.AutoTileHotkey += () => AutoTilingService.Toggle();
            HotkeyService.QuickSettingsHotkey += () => _topBar.Dispatcher.BeginInvoke(() =>
                _topBar.GetType().GetMethod("BtnQuickSettings_Click", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    ?.Invoke(_topBar, new object?[] { _topBar, new RoutedEventArgs() }));
            HotkeyService.ClipboardHotkey += () => _topBar.Dispatcher.BeginInvoke(() =>
                _topBar.GetType().GetMethod("BtnClipboard_Click", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    ?.Invoke(_topBar, new object?[] { _topBar, new RoutedEventArgs() }));
            Log("All shell windows shown successfully.");
            StartupCrashLog.WriteEvent("App.OnStartup completed — all shell windows shown.");

            // Pre-warm Start Menu app discovery in background and start live Windows + WSL install watcher
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                AppDiscoveryService.GetAllApps();
                AppDiscoveryService.StartAutoDiscovery();
            });

            NotificationService.ToastAdded += item => Dispatcher.BeginInvoke(() => ToastBannerWindow.ShowToast(item));

            if (openTerminal)
            {
                _terminal.ToggleDropdown();
            }

            if (Array.Exists(e.Args, a => a.Equals("--stress-test", StringComparison.OrdinalIgnoreCase)))
            {
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        Log("StressTest: starting...");
                        for (int i = 0; i < 20; i++) ConfigService.Save();
                        for (int i = 0; i < 20; i++) _ = SystemMonitorService.Capture();
                        for (int i = 0; i < 20; i++) { _ = Win32ShellService.GetOpenWindows(); _ = Win32ShellService.GetInputLanguages(); }
                        for (int i = 0; i < 10; i++) { _ = AudioService.GetMasterVolume(); _ = AudioService.GetOutputDevices(); _ = AudioService.GetAudioSessions(); }
                        for (int i = 0; i < 10; i++) { await MediaService.RefreshSmtcAsync(); _ = MediaService.GetNowPlayingInfo(); }
                        _ = BluetoothService.GetKnownDevices();
                        var wifiAccess = await WifiWinRtService.RequestAccessAsync();
                        var adapters = await WifiWinRtService.GetAdaptersAsync();
                        var apps = AppDiscoveryService.GetAllApps();
                        for (int i = 0; i < 10; i++) { _ = SearchActionService.EvaluateQuickAction("=2+2*10"); _ = QrCodeHelper.GenerateQr("https://example.com", 160); }

                        string tmpFile = Path.Combine(Path.GetTempPath(), $"smartde_stress_{Environment.ProcessId}.txt");
                        File.WriteAllText(tmpFile, "SmartDE-StressTest-Payload");
                        string enc = FileCryptoService.EncryptFile(tmpFile, "test-pass-123");
                        string dec = FileCryptoService.DecryptFile(enc, "test-pass-123");
                        string decText = File.ReadAllText(dec);
                        try { File.Delete(tmpFile); File.Delete(enc); File.Delete(dec); } catch { }
                        if (decText != "SmartDE-StressTest-Payload")
                            throw new InvalidOperationException("FileCryptoService roundtrip mismatch!");

                        await Dispatcher.InvokeAsync(() =>
                        {
                            foreach (var tName in new[] { "Dark", "Light", "Shattered Glass", "Pastel Dream", ConfigService.Current.ThemeName })
                                ThemeEngine.SetTheme(tName, ConfigService.Current.AccentColor, ConfigService.Current.TransparencyPercent);
                            for (int i = 0; i < 6; i++)
                                ToastBannerWindow.ShowToast(new Models.NotificationItem { AppName = "StressTest", Title = $"Toast {i + 1}", Body = "Concurrent toast reflow check" });
                            var ov = new WorkspaceOverviewWindow(1);
                            ov.Show();
                            ov.Close();
                            var lv = new LogViewerWindow();
                            lv.Show();
                            lv.Close();
                            _startMenu.OpenMenu(focusSearch: true);
                            _startMenu.Hide();
                            _resourceMonitor.OpenNearTopRight();
                            _resourceMonitor.Hide();
                            _settings.Show();
                            _settings.Hide();
                            OpenFileManager(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                            _fileManager?.RunSelfTest();
                            _fileManager?.Hide();
                        });

                        sw.Stop();
                        Log($"StressTest: PASSED in {sw.ElapsedMilliseconds} ms (apps={apps.Count}, wifi={wifiAccess.Status}, adapters={adapters.Count}).");
                    }
                    catch (Exception ex)
                    {
                        Log($"StressTest: FAILED — {ex}");
                    }
                    finally
                    {
                        _ = Dispatcher.BeginInvoke(RequestShutdown);
                    }
                });
            }
            else if (Array.Exists(e.Args, a => a.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase)))
            {
                _startMenu.OpenMenu(focusSearch: true);
                _resourceMonitor.OpenNearTopRight();
                _settings.Show();
                _terminal.ToggleDropdown();
                _switcher.OpenSwitcher();
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                t.Tick += (_, _) =>
                {
                    t.Stop();
                    Log("Smoke test completed cleanly.");
                    RequestShutdown();
                };
                t.Start();
            }
            else if (!ConfigService.Current.AutostartPromptDone)
            {
                // First-run question (19.8.4): "Start Smart DE with
                // Windows?" — offer to register the autostart service.
                // Asked exactly once. If the service is already
                // installed there is nothing to ask: mark the question
                // done silently and never show it.
                bool serviceInstalled = false;
                try { serviceInstalled = ServiceManager.IsInstalled(); } catch { }
                if (serviceInstalled)
                {
                    ConfigService.Current.AutostartPromptDone = true;
                    ConfigService.Current.HasCompletedFirstRunPrompt = true;
                    ConfigService.Save();
                }
                else
                {
                    try
                    {
                        var firstRun = new FirstRunSetupWindow();
                        firstRun.Show();
                        firstRun.Activate();
                    }
                    catch (Exception ex)
                    {
                        // A broken prompt must never break startup — and
                        // must not re-ask forever: count it as answered.
                        Log($"First-run prompt failed to open ({ex.Message}) — marking it answered; the choice remains available in Settings.");
                        try
                        {
                            ConfigService.Current.AutostartPromptDone = true;
                            ConfigService.Current.HasCompletedFirstRunPrompt = true;
                            ConfigService.Save();
                        }
                        catch { }
                    }
                }
            }
        }

        // ---------------------------------------------------------------
        // 19.8.6 — Nia's rule: "Restore Windows Taskbar & Exit" is
        // COMPLETELY disabled while the GrouvyaSmartDE service is
        // INSTALLED (running or not), and becomes available again as
        // soon as the service is uninstalled. The check queries the
        // SCM live on every call (ServiceManager.IsInstalled) — the
        // Settings footer and the Top Bar user menu re-evaluate it
        // every time they are shown, and Settings refreshes it after
        // every install/uninstall action, so no restart is needed for
        // the state to flip. Plain Exit (RequestShutdown) is NOT
        // affected; only this combined action and the exit-cleanup
        // taskbar restore are gated (see CleanupShell).
        // ---------------------------------------------------------------

        /// <summary>True while the Smart DE service is installed —
        /// the one condition that disables "Restore Windows Taskbar
        /// &amp; Exit" (19.8.6). Any SCM failure reads as NOT blocked,
        /// so a broken query can never trap the user in the app.</summary>
        public static bool IsRestoreTaskbarExitBlocked()
        {
            try { return ServiceManager.IsInstalled(); }
            catch (Exception ex)
            {
                Log($"Restore-exit check failed ({ex.Message}) — treating the service as not installed.");
                return false;
            }
        }

        /// <summary>The ONLY entry point the "Restore Windows Taskbar
        /// &amp; Exit" surfaces may use. Enforces the 19.8.6 rule at
        /// the action level: while the service is installed the call
        /// is refused (and logged), even if a stale enabled control
        /// somehow fires it.</summary>
        public static void RequestRestoreTaskbarShutdown()
        {
            if (IsRestoreTaskbarExitBlocked())
            {
                Log("Restore Windows Taskbar & Exit REFUSED: the Smart DE service is installed (19.8.6 rule). Uninstall the service to use this action.");
                return;
            }
            RequestShutdown();
        }

        public void OpenQuickLook(string path)
        {
            void Run() => _quickLook?.PreviewPath(path);
            if (Dispatcher.CheckAccess()) Run();
            else Dispatcher.BeginInvoke(Run);
        }

        public void OpenBatchRename()
        {
            void Run() => _batchRename?.OpenWindow();
            if (Dispatcher.CheckAccess()) Run();
            else Dispatcher.BeginInvoke(Run);
        }

        public void OpenFileManager(string? path = null)
        {
            void Run()
            {
                _fileManager ??= new FileManagerWindow(path, standalone: false);
                if (string.IsNullOrWhiteSpace(path))
                {
                    _fileManager.Show();
                    if (_fileManager.WindowState == WindowState.Minimized) _fileManager.WindowState = WindowState.Normal;
                    _fileManager.Activate();
                }
                else if (File.Exists(path))
                {
                    _fileManager.OpenPath(Path.GetDirectoryName(path), newTab: false, selectItemPath: path);
                }
                else
                {
                    _fileManager.OpenPath(path, newTab: false);
                }
            }
            if (Dispatcher.CheckAccess()) Run();
            else Dispatcher.BeginInvoke(Run);
        }

        public static void RequestShutdown()
        {
            IsShuttingDown = true;
            Current.Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            IsShuttingDown = true;
            if (LaunchedByService)
            {
                // Deliberate Exit of a service-launched UI: leave the exit
                // marker so the watchdog service treats this as "user chose
                // Exit" and does NOT relaunch the UI (it only restarts the UI
                // after a crash / non-zero exit, and only resumes watching at
                // the next logon/unlock). Since 19.8.4 the service is only
                // an autostart mechanism — Smart DE is never the shell —
                // so CleanupShell below restores the Windows taskbar on
                // exit (19.8.6: except while the service is installed —
                // Nia's rule, enforced inside CleanupShell).
                try
                {
                    string dir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GrouvyaDesktop");
                    Directory.CreateDirectory(dir);
                    int sessionId = System.Diagnostics.Process.GetCurrentProcess().SessionId;
                    File.WriteAllText(Path.Combine(dir, $"ui-exit-{sessionId}.flag"),
                        DateTime.UtcNow.Ticks.ToString());
                }
                catch { }
            }
            CleanupShell();
            base.OnExit(e);
            Environment.Exit(0);
        }

        private int _slideshowIndex = 0;

        private void AdvanceWallpaperSlideshow()
        {
            try
            {
                string folder = ConfigService.Current.SlideshowFolder;
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
                var imgs = Directory.GetFiles(folder)
                    .Where(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                                f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                                f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                f.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f)
                    .ToList();
                if (imgs.Count == 0) return;

                string next = imgs[_slideshowIndex % imgs.Count];
                _slideshowIndex = (_slideshowIndex + 1) % imgs.Count;

                ConfigService.Current.BackgroundImagePath = next;
                string? accent = ThemeEngine.ExtractDominantAccentHex(next);
                if (accent != null) ConfigService.Current.AccentColor = accent;
                ConfigService.Save();

                ThemeEngine.SetWindowsWallpaper(next);
                ThemeEngine.SetBackgroundPicture(next, ConfigService.Current.BackgroundImageBlendPercent);
                if (accent != null) ThemeEngine.SetTheme(ThemeEngine.CurrentTheme, accent);
            }
            catch { }
        }

        private void ApplyAllDesktopWallpaper()
        {
            if (ConfigService.Current.DesktopWallpaperType.Equals("Webpage", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(ConfigService.Current.DesktopWallpaperSource))
            {
                _webWallpaper?.SetTargetScreen(ConfigService.Current.WallpaperMonitorIndex);
                _webWallpaper?.LoadUrl(ConfigService.Current.DesktopWallpaperSource);
            }
            else
            {
                _webWallpaper?.StopAndHide();
            }
            _desktop?.ApplyDesktopWallpaper();
        }

        private void CleanupShell()
        {
            if (!_isShellSession) return;
            if (System.Threading.Interlocked.Exchange(ref _cleanedUp, 1) != 0) return;

            try
            {
                AmbientSoundService.Stop();
                AppDiscoveryService.StopAutoDiscovery();
                Win32ShellService.RestoreAllGhostWindows();
                var openExes = Win32ShellService.GetOpenWindows()
                    .Where(w => !w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(w.ExecutablePath) && File.Exists(w.ExecutablePath))
                    .Select(w => w.ExecutablePath)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(8)
                    .ToList();
                if (openExes.Count > 0)
                {
                    ConfigService.Current.LastSessionApps = openExes;
                    ConfigService.Save();
                }

                SnapAssistService.Stop();
                WorkAreaGuardService.Stop();
                ShellCompatService.Stop();
                WinKeyBlockService.Stop();
                HotkeyService.UnregisterAll();
                if (_topBar != null) Win32ShellService.UnregisterAppBar(_topBar);
                if (_dock != null)
                {
                    Win32ShellService.UnregisterAppBar(_dock);
                    Win32ShellService.UnregisterAutoHideAppBar(_dock, Win32ShellService.ABE_BOTTOM);
                }
                if (!ConfigService.Current.RunAsWindowsShellService)
                    WindowStylingService.ResetAllWindowsToDefault();
                WslgResizeAssistService.Stop();
                WslAppHostService.DetachAll();
            }
            catch { }
            finally
            {
                try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
                try { _singleInstanceMutex?.Dispose(); } catch { }
                _singleInstanceMutex = null;
            }
            if (IsRestoreTaskbarExitBlocked())
            {
                Log("Exit cleanup: Windows taskbar restore SKIPPED — the Smart DE service is installed (19.8.6 rule).");
            }
            else
            {
                Win32ShellService.EnsureTaskbarRestored();
                Log("Exit cleanup: Windows taskbar restored (service not installed).");
            }
        }
    }
}
