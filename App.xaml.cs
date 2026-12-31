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
        /// watchdog Windows service.</summary>
        public static bool LaunchedByService { get; private set; } = false;
        public static bool LaunchedInSafeRecoveryMode { get; private set; } = false;

        /// <summary>
        /// The desktop replacement is a supported user-session mode that
        /// keeps Explorer available. While it is enabled, explicit app exit
        /// is blocked and the watchdog restores the Windows taskbar before
        /// restarting after a crash.
        /// </summary>
        public static bool IsDesktopReplacementActive() =>
            ConfigService.Current.UseWindowsShellIntegration;
        private static System.Threading.Mutex? _singleInstanceMutex;
        private static System.Threading.EventWaitHandle? _activateExisting;
        private static bool _isTestRun;
        private bool _isShellSession;


        private System.Threading.EventWaitHandle? _flipperHelperMarker;
        private int _cleanedUp;
        private static volatile bool _crashed;
        private static bool _sessionEnding;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        private static bool IsWindowsShuttingDown => _sessionEnding || GetSystemMetrics(0x2000 /* SM_SHUTTINGDOWN */) != 0;

        protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
        {
            base.OnSessionEnding(e);
            _sessionEnding = !e.Cancel;
        }

        private TopBarWindow? _topBar;
        private DockWindow? _dock;
        private DesktopIconsWindow? _desktop;
        private DesktopWidgetsWindow? _widgets;
        private StartMenuWindow? _startMenu;
        private ResourceMonitorWindow? _resourceMonitor;
        private ResourceMonitorWindow ResourceMonitorView => _resourceMonitor ??= new ResourceMonitorWindow();
        private SettingsWindow? _settings;
        private DropdownTerminalWindow? _terminal;
        private DropdownTerminalWindow TerminalView => _terminal ??= new DropdownTerminalWindow();
        private WindowSwitcherWindow? _switcher;
        private WindowSwitcherWindow SwitcherView => _switcher ??= new WindowSwitcherWindow();
        private PowerOverlayWindow? _powerOverlay;
        private PowerOverlayWindow PowerOverlayView => _powerOverlay ??= new PowerOverlayWindow();
        private ScreenshotOverlayWindow? _screenshot;
        private ScreenshotOverlayWindow ScreenshotView => _screenshot ??= new ScreenshotOverlayWindow();
        private ColorPickerOverlayWindow? _colorPicker;
        private ColorPickerOverlayWindow ColorPickerView => _colorPicker ??= new ColorPickerOverlayWindow();
        private QuickLookWindow? _quickLook;
        private QuickLookWindow QuickLookView => _quickLook ??= new QuickLookWindow();
        private global::EmojiFolderIcon.UI.MainWindow? _emojiFolderIcon;
        private global::FlipperLogin.App.Views.MainWindow? _flipperLogin;
        private global::AniviaKM180Light.MainWindow? _aniviaLight;
        private global::HardwareInfoApp.MainWindow? _hardwareInfo;
        private BatchRenameWindow? _batchRename;
        private CommandPaletteWindow? _commandPalette;
        private RunDialogWindow? _runDialog;
        private FileManagerWindow? _fileManager;
        private readonly System.Collections.Generic.List<SecondaryBarWindow> _secondaryBars = new();
        private readonly System.Collections.Generic.List<SecondaryDockWindow> _secondaryDocks = new();
        private DispatcherTimer? _slideshowTimer;
        private DispatcherTimer? _watchdogGuardTimer;
        private int _watchdogUnavailableSamples;
        private EventHandler? _displaySettingsChangedHandler;
        private Microsoft.Win32.PowerModeChangedEventHandler? _powerModeChangedHandler;
        private DispatcherTimer? _shellSurfaceRefreshTimer;
        private string _secondaryDisplaySignature = "";
        private bool _widgetsVisibleBeforeFocus;
        private System.Diagnostics.Process? _flipperHelper;

        private static void Log(string message) => AppLog.Write(message);

        protected override void OnStartup(StartupEventArgs e)
        {
            // Capture dispatcher failures before shutdown and leave them unhandled so WPF can terminate the damaged UI process.
            // The watchdog then sees a failed process and can relaunch the app.
            DispatcherUnhandledException += (_, args) =>
            {
                StartupCrashLog.WriteCrash("App.DispatcherUnhandledException", args.Exception);
                Log($"DispatcherUnhandledException (unhandled; shutting down for watchdog recovery): {args.Exception}");
                Environment.ExitCode = -1;
                _crashed = true;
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
            if (e.Args.Any(a => a.Equals("--flipper-admin", StringComparison.OrdinalIgnoreCase)))
            {
                if (!ServiceManager.IsAdministrator()) { Shutdown(1); return; }
                _flipperHelperMarker = new System.Threading.EventWaitHandle(false,
                    System.Threading.EventResetMode.ManualReset, $@"Global\SmartDE_FlipperHelper_{Environment.ProcessId}");
                base.OnStartup(e);
                var backend = new global::FlipperLogin.Core.Services.FlipperLoginBackend();
                var window = new global::FlipperLogin.App.Views.MainWindow(backend, startInTray: false, embeddedInHost: true)
                {
                    AllowHostClose = true
                };
                window.HostNotificationRequested += (appName, title, body) =>
                    NotificationService.AddToast(appName, title, body);
                window.Closed += (_, _) => Shutdown();
                window.OpenForHost();
                return;
            }

            if (Array.Exists(e.Args, a => a.Equals("--install-wsl-connector", StringComparison.OrdinalIgnoreCase)))
            {
                ConfigService.Load();
                WslService.EnsureConnectorInstalledAndSyncedAll();
                Shutdown(0);
                return;
            }

            bool isSmoke = Array.Exists(e.Args, a => a.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase))
                        || Array.Exists(e.Args, a => a.Equals("--stress-test", StringComparison.OrdinalIgnoreCase));
            _isTestRun = isSmoke;
            if (isSmoke)
            {
                ConfigService.UseTemporaryTestSettings();
                ThemeWallpaperService.SuppressSystemChanges = true;
            }
            int openFolderIdx = Array.FindIndex(e.Args, a => a.Equals("--open-folder", StringComparison.OrdinalIgnoreCase));
            if (openFolderIdx >= 0)
            {
                base.OnStartup(e);
                AppColorEmojiService.Initialize();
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
                WindowsShellSurfaceService.RestoreExplorerDesktopIcons();
                Win32ShellService.SetWindowsTaskbarVisible(true);
                StartupCrashLog.WriteEvent("App.OnStartup: '--restore-taskbar' mode — handled and exiting by design (no UI).");
                Environment.Exit(0);
                return;
            }
            bool isReplace = Array.Exists(e.Args, a => a.Equals("--replace", StringComparison.OrdinalIgnoreCase));
            bool openTerminal = Array.Exists(e.Args, a => a.Equals("--open-terminal", StringComparison.OrdinalIgnoreCase));
            LaunchedByService = Array.Exists(e.Args, a => a.Equals("--from-service", StringComparison.OrdinalIgnoreCase));
            LaunchedInSafeRecoveryMode = Array.Exists(e.Args, a => a.Equals("--safe-recovery", StringComparison.OrdinalIgnoreCase));

            if (!isSmoke)
            {
                _singleInstanceMutex = new System.Threading.Mutex(true, @"Local\GrouvyaDesktop_SingleInstance_Mutex", out bool createdNew);
                if (!createdNew)
                {
                    bool acquired = false;
                    try { acquired = _singleInstanceMutex.WaitOne(TimeSpan.FromMilliseconds(isReplace ? 15000 : 2500)); }
                    catch (System.Threading.AbandonedMutexException) { acquired = true; }
                    catch { acquired = false; }

                    if (!acquired)
                    {
                        SignalExistingInstance();
                        StartupCrashLog.WriteEvent("SILENT EXIT: the single-instance mutex is already held — another GrouvyaDesktop instance is running (possibly without visible windows). This instance exits by design.");
                        try { _singleInstanceMutex.Dispose(); } catch { }
                        _singleInstanceMutex = null;
                        Environment.Exit(0);
                        return;
                    }
                }
            }

            _isShellSession = true;
            StartActivateExistingListener();
            base.OnStartup(e);
            AppColorEmojiService.Initialize();
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.1.0";
            Log($"Starting Smart DE v{ver}...");

            AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanupShell();
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                Environment.ExitCode = -1;
                _crashed = true;
                Log($"FATAL UnhandledException: {args.ExceptionObject}");
                // A hung cleanup would keep the dead process alive and block watchdog recovery.
                var cleanup = new System.Threading.Thread(CleanupShell) { IsBackground = true, Name = "CrashCleanup" };
                if (Dispatcher.CheckAccess())
                {
                    var guard = new System.Threading.Thread(() =>
                    {
                        System.Threading.Thread.Sleep(8000);
                        try { if (!_isTestRun) Win32ShellService.EnsureTaskbarRestored(); } catch { }
                        try { System.Diagnostics.Process.GetCurrentProcess().Kill(); } catch { }
                    }) { IsBackground = true };
                    guard.Start();
                    CleanupShell();
                }
                else
                {
                    cleanup.Start();
                    if (!cleanup.Join(8000))
                        try { if (!_isTestRun) Win32ShellService.EnsureTaskbarRestored(); } catch { }
                }
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Log($"UnobservedTaskException (observed): {args.Exception}");
                args.SetObserved();
            };

            ConfigService.Load();
            if (isSmoke)
            {
                ConfigService.Current.UseWindowsShellIntegration = false;
                ConfigService.Current.ReplaceWindowsExplorer = false;
                ConfigService.Current.BlockWinKeyMenu = false;
                ConfigService.Current.EnableWslDesktopIntegration = false;
            }
            else SmartDeDefaultWallpaperService.ApplyForFirstRun();
            if (LaunchedInSafeRecoveryMode)
            {
                // Restore Explorer's taskbar and desktop before creating any
                // replacement surfaces. Persist this choice so the next normal
                // launch cannot immediately re-enter the failing shell mode.
                ConfigService.Current.UseWindowsShellIntegration = false;
                ConfigService.Current.ReplaceWindowsExplorer = false;
                ConfigService.Current.BlockWinKeyMenu = false;
                ConfigService.Current.ShowDesktopIcons = false;
                ConfigService.Current.ShowDesktopWidgets = false;
                ConfigService.Save();
                Win32ShellService.SetWindowsTaskbarVisible(true);
                Log("Safe recovery: disabled desktop replacement and restored the native Windows taskbar.");
            }
            GlobalWindowMotionService.Start(this);
            SmartDeServiceState watchdogState = ServiceManager.GetState();
            // Right after sign-in the watchdog can still be starting; don't drop the saved setting for that.
            for (int i = 0; i < 25 && ConfigService.Current.UseWindowsShellIntegration &&
                 watchdogState is SmartDeServiceState.StartPending or SmartDeServiceState.Unknown; i++)
            {
                System.Threading.Thread.Sleep(200);
                watchdogState = ServiceManager.GetState();
            }
            if (!isSmoke && watchdogState == SmartDeServiceState.Running &&
                Win32ShellService.HasLegacyStartWithWindows())
            {
                // A prior version used a Run-key startup entry. The service
                // now owns startup, so remove the duplicate for this user.
                Win32ShellService.ClearLegacyStartWithWindows();
                ConfigService.Current.StartWithWindows = false;
                ConfigService.Save();
            }
            if (ConfigService.Current.UseWindowsShellIntegration && watchdogState != SmartDeServiceState.Running)
            {
                // Fail safe if the watchdog was stopped or removed outside
                // the app: do not hide Explorer's taskbar without crash recovery.
                Log("Taskbar or desktop replacement was configured but the watchdog is not running; restoring the Windows taskbar and disabling replacement.");
                ConfigService.Current.UseWindowsShellIntegration = false;
                ConfigService.Save();
                Win32ShellService.SetWindowsTaskbarVisible(true);
            }
            else if (IsDesktopReplacementActive())
            {
                // Reclaim the replacement surface as soon as persisted settings
                // and the watchdog have been validated. Waiting until window
                // creation below lets Explorer's taskbar flash during relaunch.
                Win32ShellService.SetWindowsTaskbarVisible(false);
            }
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
            try { if (!isSmoke) ShellCompatService.Start(); }
            catch (Exception ex) { StartupCrashLog.WriteCrash("App.OnStartup/ShellCompatService.Start", ex); }
            if (ConfigService.Current.UseWindowsShellIntegration)
                ShellCompatService.EnsureWindowsShellAvailable();
            WinKeyBlockService.SoloWindowsKeyPressed += () => Dispatcher.BeginInvoke(() =>
            {
                if (!IsShuttingDown && ConfigService.Current.UseWindowsShellIntegration)
                    _startMenu?.OpenMenu(focusSearch: true);
            });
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
            Win32ShellService.SmartDeUriRequested += (uri, args) =>
            {
                string cleanArg = (args ?? "").Trim().Trim('"');
                if (uri.Equals("smartde://emoji-folder-icon", StringComparison.OrdinalIgnoreCase))
                    OpenEmojiFolderIcon(Directory.Exists(cleanArg) ? cleanArg : null);
                else if (uri.Equals("smartde://batch-rename", StringComparison.OrdinalIgnoreCase))
                    OpenBatchRename(!string.IsNullOrWhiteSpace(cleanArg) && File.Exists(cleanArg) ? new[] { cleanArg } : null);
                else if (uri.Equals("smartde://command-palette", StringComparison.OrdinalIgnoreCase))
                    OpenCommandPalette();
                else if (uri.Equals("smartde://flipper-login", StringComparison.OrdinalIgnoreCase))
                    OpenFlipperLogin();
                else if (uri.Equals("smartde://anivia-light", StringComparison.OrdinalIgnoreCase))
                    OpenAniviaLight();
                else if (uri.Equals("smartde://hardware-info", StringComparison.OrdinalIgnoreCase))
                    OpenHardwareInfo();
                else if (uri.Equals("smartde://run-dialog", StringComparison.OrdinalIgnoreCase))
                    Dispatcher.BeginInvoke(() => RunDialogView.OpenDialog());
            };

            // Normal mode only (19.8.4): taskbar replacement was applied
            // immediately after validating the saved setting and watchdog.
            // Exit always restores the taskbar.
            StartWatchdogGuard();

            var startupClock = isSmoke ? System.Diagnostics.Stopwatch.StartNew() : null;
            _desktop = new DesktopIconsWindow();
            var desktopMs = startupClock?.ElapsedMilliseconds;
            _widgets = new DesktopWidgetsWindow();
            _topBar = new TopBarWindow();
            _dock = new DockWindow();
            _startMenu = new StartMenuWindow();
            var windowsMs = startupClock?.ElapsedMilliseconds;
            EnsureFlipperLoginInitialized();
            EnsureAniviaLightInitialized(isSmoke);
            MainWindow = _topBar;
            var modulesMs = startupClock?.ElapsedMilliseconds;

            // Wire events
            _topBar.StartMenuRequested += () => _startMenu.OpenMenu(focusSearch: false);
            _topBar.SearchRequested += () => _startMenu.OpenMenu(focusSearch: true);
            _topBar.ResourceMonitorRequested += () => ResourceMonitorView.OpenNearTopRight();
            _topBar.TerminalRequested += () => TerminalView.ToggleDropdown();
            _topBar.EmojiFolderIconRequested += () => OpenEmojiFolderIcon();
            _topBar.WorkspaceChanged += ws => { _desktop.SetWorkspace(ws); _widgets.SetWorkspace(ws); };
            _topBar.DevicesChanged += () => _desktop.RefreshIcons();
            _topBar.PowerOverlayRequested += () => { PowerOverlayView.Show(); PowerOverlayView.Activate(); };
            _topBar.ScreenshotRequested += () => ScreenshotView.BeginCapture();
            _topBar.ColorPickerRequested += () => _ = BeginColorPickAsync();
            _topBar.FocusModeToggled += isOn =>
            {
                if (isOn)
                {
                    _widgetsVisibleBeforeFocus = ConfigService.Current.ShowDesktopWidgets;
                    ConfigService.Current.ShowDesktopWidgets = true;
                    _widgets.Show();
                    _widgets.StartFocusTimerIfStopped();
                }
                else
                {
                    _widgets.StopAutoStartedFocusTimer();
                    ConfigService.Current.ShowDesktopWidgets = _widgetsVisibleBeforeFocus;
                    if (_widgetsVisibleBeforeFocus) _widgets.Show();
                    else _widgets.Hide();
                    _desktop?.RefreshIcons();
                }
            };

            _startMenu.PinToDockRequested += app => _dock.PinApp(app.Name, app.TargetPath, app.Arguments);
            _startMenu.DesktopRefreshRequested += () => _desktop.RefreshIcons();
            _startMenu.ThemesSettingsRequested += () => { SettingsView.Show(); SettingsView.Activate(); };
            _startMenu.QuickLookRequested += path => QuickLookView.PreviewPath(path);
            _startMenu.EmojiFolderIconRequested += () => OpenEmojiFolderIcon();
            _startMenu.FlipperLoginRequested += () => OpenFlipperLogin();
            _startMenu.AniviaLightRequested += () => OpenAniviaLight();
            _startMenu.HardwareInfoRequested += () => OpenHardwareInfo();
            _startMenu.BatchRenameRequested += () => OpenBatchRename();
            _startMenu.CommandPaletteRequested += () => OpenCommandPalette();
            _startMenu.RunDialogRequested += () => RunDialogView.OpenDialog();

            _desktop.PinToDockRequested += (name, target, args) => _dock.PinApp(name, target, args);
            _desktop.ThemesSettingsRequested += () => { SettingsView.Show(); SettingsView.Activate(); };
            _desktop.QuickLookRequested += path => QuickLookView.PreviewPath(path);
            _desktop.EmojiFolderIconRequested += path => OpenEmojiFolderIcon(path);
            _desktop.DesktopWallpaperChanged += ApplyAllDesktopWallpaper;
            _desktop.RunDialogRequested += () => RunDialogView.OpenDialog();

            _widgets.ReservedAreaChanged += () => _desktop.RefreshIcons();

            _slideshowTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(Math.Max(1, ConfigService.Current.SlideshowIntervalMinutes)) };
            _slideshowTimer.Tick += (_, _) => { if (ConfigService.Current.EnableWallpaperSlideshow) AdvanceWallpaperSlideshow(); };
            _slideshowTimer.Start();

            if (!LaunchedInSafeRecoveryMode)
                _desktop.Show();
            if (ConfigService.Current.UseWindowsShellIntegration)
                WindowsShellSurfaceService.Start();
            if (ConfigService.Current.ShowDesktopWidgets) _widgets.Show();
            _topBar.Show();
            _dock.Show();

            // Multi-monitor secondary top bars & docks.
            RefreshSecondaryDisplaySurfaces(force: true);
            if (startupClock != null)
                Log($"Shell startup (ms): desktop {desktopMs}, other windows {windowsMs - desktopMs}, modules {modulesMs - windowsMs}, wiring and display {startupClock.ElapsedMilliseconds - modulesMs}");

            // Coalesce rapid display changes and wait for Windows to finish
            // publishing the new monitor geometry before rebuilding surfaces.
            _shellSurfaceRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _shellSurfaceRefreshTimer.Tick += (_, _) =>
            {
                _shellSurfaceRefreshTimer.Stop();
                RefreshShellSurfacesAfterSystemChange();
            };
            _displaySettingsChangedHandler = (_, _) =>
            {
                if (IsShuttingDown) return;
                Dispatcher.BeginInvoke(ScheduleShellSurfaceRefresh);
            };
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += _displaySettingsChangedHandler;
            _powerModeChangedHandler = (_, args) =>
            {
                if (args.Mode == Microsoft.Win32.PowerModes.Resume && !IsShuttingDown)
                    Dispatcher.BeginInvoke(ScheduleShellSurfaceRefresh);
            };
            Microsoft.Win32.SystemEvents.PowerModeChanged += _powerModeChangedHandler;

            // Enforcement layer: keep other programs' windows out of the
            // Top Bar / Dock reserved strips even when they ignore the work area.
            WorkAreaGuardService.BarsProvider = () =>
            {
                var bars = new System.Collections.Generic.List<Window?>(2 + _secondaryBars.Count + _secondaryDocks.Count) { _topBar, _dock };
                bars.AddRange(_secondaryBars);
                bars.AddRange(_secondaryDocks);
                return bars.ToArray();
            };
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

            // ShellCompatService.Start() already ran early in OnStartup
            // and performed the one-time safety restore of the Winlogon
            // Shell value. The opt-in additive integration is initialized
            // earlier as well; this historical call site is a no-op.
            // Global Hotkeys, Window Rules, Window Styling, Auto-Tiling & Drag-to-Edge Snap Assist
            if (!isSmoke)
            {
                SnapAssistService.Start();
                WslgResizeAssistService.Start();
                WindowRulesService.Start();
                WindowStylingService.Start();
                WslAppHostService.Start();
                NotificationService.StartWslNotificationBridge();
            }
            ThemeEngine.ThemeChanged += () =>
            {
                if (!isSmoke) _ = System.Threading.Tasks.Task.Run(() => WslService.SyncThemeToWsl());
                Dispatcher.BeginInvoke(() =>
                {
                    SyncEmojiFolderIconTheme();
                    SyncFlipperLoginTheme();
                    SyncAniviaLightTheme();
                    SyncHardwareInfoTheme();
                    if (ConfigService.Current.SyncWindowsBackgroundWithTheme &&
                        ConfigService.Current.DesktopWallpaperType.Equals("None", StringComparison.OrdinalIgnoreCase))
                    {
                        ThemeWallpaperService.ApplyForCurrentThemeAsync();
                    }
                });
            };
            if (ConfigService.Current.SyncWindowsBackgroundWithTheme &&
                ConfigService.Current.DesktopWallpaperType.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                ThemeWallpaperService.ApplyForCurrentThemeAsync();
            }
            if (!isSmoke && ConfigService.Current.EnableWslDesktopIntegration)
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    WslService.EnsureConnectorInstalledAndSyncedAll();
                    WslService.SyncSharedEnvToWsl();
                    WslService.RunWslStartupCommands();
                });
            if (!isSmoke)
            {
                AutoTilingService.Start();
                HotkeyService.Register(_topBar);
            }
            HotkeyService.StartSearchHotkey += () => _startMenu.OpenMenu(focusSearch: true);
            HotkeyService.TerminalHotkey += () => TerminalView.ToggleDropdown();
            HotkeyService.WindowSwitcherHotkey += () => SwitcherView.OpenSwitcher();
            HotkeyService.RunDialogHotkey += () => RunDialogView.OpenDialog();
            HotkeyService.ColorPickerHotkey += () => _ = BeginColorPickAsync();
            HotkeyService.AlwaysOnTopHotkey += () => WindowRulesService.ToggleActiveAlwaysOnTop();
            HotkeyService.AutoTileHotkey += () => AutoTilingService.Toggle();
            HotkeyService.QuickSettingsHotkey += () => _topBar.Dispatcher.BeginInvoke(() =>
                _topBar.GetType().GetMethod("BtnQuickSettings_Click", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    ?.Invoke(_topBar, new object?[] { _topBar, new RoutedEventArgs() }));
            HotkeyService.ClipboardHotkey += () => _topBar.Dispatcher.BeginInvoke(() =>
                _topBar.GetType().GetMethod("BtnClipboard_Click", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    ?.Invoke(_topBar, new object?[] { _topBar, new RoutedEventArgs() }));
            Log("All shell windows shown successfully.");
            if (!isSmoke) WslPickerBridgeService.Start();
            if (!isSmoke) WslConnectorWatchService.Start();
            StartupCrashLog.WriteEvent("App.OnStartup completed — all shell windows shown.");
            if (LaunchedInSafeRecoveryMode)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    Views.EmberMessageDialog.Show(
                        "Smart DE had repeated startup failures. Windows desktop, taskbar, and Start are restored, and desktop replacement has been turned off. Review Settings and the app log before trying desktop replacement again.",
                        "Smart DE Safe Recovery",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning,
                        origin: "Startup recovery")));
            }

            // Pre-warm Start Menu app discovery in background and start live Windows + WSL install watcher
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                PowerPlanService.RefreshPowerPlans();
                AppDiscoveryService.GetAllApps();
                _ = Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    if (IsShuttingDown) return;
                    try { _startMenu?.Prewarm(); }
                    catch (Exception ex) { Log($"Start menu warm-up skipped: {ex.Message}"); }
                }));
                AppDiscoveryService.StartAutoDiscovery();
            });

            NotificationService.ToastAdded += item => Dispatcher.BeginInvoke(() => ToastBannerWindow.ShowToast(item));

            // Prepare the two heavy panels on separate idle turns after the shell
            // can handle input. Opening either earlier reuses the same instance.
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (IsShuttingDown) return;
                _ = SettingsView;
            }));
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (IsShuttingDown) return;
                ContentAwareWindowHelper.Prewarm(ResourceMonitorView);
            }));

            if (openTerminal)
            {
                TerminalView.ToggleDropdown();
            }

            if (Array.Exists(e.Args, a => a.Equals("--stress-test", StringComparison.OrdinalIgnoreCase)))
            {
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        Log("StressTest: starting...");
                        await Dispatcher.InvokeAsync(ExerciseTopBarHitTesting);
                        for (int i = 0; i < 20; i++) ConfigService.Save();
                        if (ConfigService.LastSaveError != null || !File.Exists(ConfigService.LastKnownGoodBackupPath))
                            throw new InvalidOperationException("Stress settings backup failed: " + ConfigService.LastSaveError);
                        RunRegressionChecks();
                        await ExerciseConsoleAsync();
                        for (int i = 0; i < 20; i++) _ = SystemMonitorService.Capture();
                        for (int i = 0; i < 20; i++) { _ = Win32ShellService.GetOpenWindows(); _ = Win32ShellService.GetInputLanguages(); }
                        for (int i = 0; i < 10; i++) { _ = AudioService.GetMasterVolume(); _ = AudioService.GetOutputDevices(); _ = AudioService.GetAudioSessions(); }
                        for (int i = 0; i < 10; i++) { await MediaService.RefreshSmtcAsync(); _ = MediaService.GetNowPlayingInfo(); }
                        _ = BluetoothService.GetKnownDevices();
                        var wifiAccess = await WifiWinRtService.RequestAccessAsync();
                        var adapters = await WifiWinRtService.GetAdaptersAsync();
                        var apps = AppDiscoveryService.GetAllApps();
                        for (int i = 0; i < 10; i++)
                            if (SearchActionService.EvaluateQuickAction("=2+2*10")?.CopyValue != "22" ||
                                QrCodeHelper.GenerateQr("https://example.com", 160) == null)
                                throw new InvalidOperationException("Calculator or QR generation failed.");

                        var scratch = Directory.CreateTempSubdirectory("smartde_stress_");
                        try
                        {
                            ExerciseRenameSafety(scratch.CreateSubdirectory("rename").FullName);
                            ExerciseArchiveSafety(scratch.CreateSubdirectory("archives").FullName);
                            Log("StressTest: ZIP round trip, missing source and collision passed.");
                            var preview = scratch.CreateSubdirectory("preview");
                            if (DockWindow.ReadFolderPreview(preview.FullName, default).Count != 0)
                                throw new InvalidOperationException("Empty folder preview failed.");
                            preview.CreateSubdirectory("Documents");
                            File.WriteAllText(Path.Combine(preview.FullName, "example.txt"), "preview");
                            var entries = DockWindow.ReadFolderPreview(preview.FullName, default);
                            if (entries.Count != 2 || entries[0].Folder == entries[1].Folder ||
                                entries.Exists(e => e.Icon != null && !e.Icon.IsFrozen))
                                throw new InvalidOperationException("Folder preview type or icon failed.");
                            for (int i = 0; i < 40; i++)
                                File.WriteAllText(Path.Combine(preview.FullName, $"sample{i}.txt"), "");
                            if (DockWindow.ReadFolderPreview(preview.FullName, default).Count != 36)
                                throw new InvalidOperationException("Folder preview limit failed.");
                            try
                            {
                                DockWindow.ReadFolderPreview(preview.FullName, new System.Threading.CancellationToken(true));
                                throw new InvalidOperationException("Folder preview ignored cancellation.");
                            }
                            catch (OperationCanceledException) { }
                            Log("StressTest: dock folder preview entries, limit and cancellation passed.");
                            string tmpFile = Path.Combine(scratch.FullName, "sample.txt");
                            File.WriteAllText(tmpFile, "SmartDE-StressTest-Payload");
                            string enc = FileCryptoService.EncryptFile(tmpFile, "test-pass-123");
                            string dec = FileCryptoService.DecryptFile(enc, "test-pass-123");
                            if (File.ReadAllText(dec) != "SmartDE-StressTest-Payload")
                                throw new InvalidOperationException("FileCryptoService roundtrip mismatch!");
                        }
                        finally { try { scratch.Delete(true); } catch (IOException) { } }

                        await Dispatcher.InvokeAsync(async () =>
                        {
                            await _dock.TestScanBurstAsync();
                            foreach (var tName in new[] { "Dark", "Light", "Shattered Glass", "Pastel Dream", ConfigService.Current.ThemeName })
                                ThemeEngine.SetTheme(tName, ConfigService.Current.AccentColor, ConfigService.Current.TransparencyPercent);
                            for (int i = 0; i < 6; i++)
                                ToastBannerWindow.ShowToast(new Models.NotificationItem { AppName = "StressTest", Title = $"Toast {i + 1}", Body = "Concurrent toast reflow check" });
                            var ov = new WorkspaceOverviewWindow(1);
                            ov.Show();
                            await ov.WindowRefresh.WaitAsync(TimeSpan.FromSeconds(15));
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            var overviewArea = ContentAwareWindowHelper.GetWorkAreaDip(ov);
                            if (ov.ActualWidth > overviewArea.Width + 1 || ov.ActualHeight > overviewArea.Height + 1)
                                throw new InvalidOperationException("Workspace overview exceeded the work area.");
                            ov.Close();
                            var panelTimer = System.Diagnostics.Stopwatch.StartNew();
                            void RecordPanel(string panel)
                            {
                                UiPerformanceMonitor.Record($"Stress test {panel}", panelTimer, 100);
                                panelTimer.Restart();
                            }
                            var lv = new LogViewerWindow();
                            lv.Show();
                            lv.Close();
                            RecordPanel("log viewer");
                            _startMenu.OpenMenu(focusSearch: true);
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            var menuArea = ContentAwareWindowHelper.GetWorkAreaDip(_startMenu);
                            if (menuArea.Width >= 860 && Math.Abs(_startMenu.Width - 810) > 2)
                                throw new InvalidOperationException("Start menu lost its designed width.");
                            if (_startMenu.Top + 1 < Win32ShellService.EffectiveTopBarHeightDip)
                                throw new InvalidOperationException("Start menu opened under the top bar.");
                            _startMenu.Hide();
                            RecordPanel("Start menu");
                            ResourceMonitorView.OpenNearTopRight();
                            ResourceMonitorView.Hide();
                            RecordPanel("Resources");
                            SettingsView.Show();
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            var settingsArea = ContentAwareWindowHelper.GetWorkAreaDip(SettingsView);
                            if (settingsArea.Width >= 1200 && settingsArea.Height >= 760 &&
                                (Math.Abs(SettingsView.Width - 1154) > 2 || Math.Abs(SettingsView.Height - 644) > 2))
                                throw new InvalidOperationException("Settings lost its designed size.");
                            RecordPanel("Settings");
                            await SettingsView.ExercisePagesAsync();
                            SettingsView.Hide();
                            RecordPanel("14 Settings page changes");
                            OpenFileManager(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                            RecordPanel("Files");
                            if (_fileManager == null) throw new InvalidOperationException("Files failed to open.");
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            var filesArea = ContentAwareWindowHelper.GetWorkAreaDip(_fileManager);
                            if (filesArea.Width >= 1280 && filesArea.Height >= 860 &&
                                (_fileManager.Width < 1100 || _fileManager.Height < 700))
                                throw new InvalidOperationException("Files window was clamped below its designed size.");
                            if (_fileManager.Top + 1 < Win32ShellService.EffectiveTopBarHeightDip)
                                throw new InvalidOperationException("Files window opened under the top bar.");
                            await _fileManager.RunSelfTestAsync();
                            _fileManager?.Hide();
                            await TerminalView.ExerciseShellsAsync();
                            Log("StressTest: PowerShell and CMD output checks passed.");
                            SwitcherView.OpenSwitcher();
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            var switchArea = ContentAwareWindowHelper.GetWorkAreaDip(SwitcherView);
                            if (switchArea.Width >= 1220 && Math.Abs(SwitcherView.Width - 1172) > 2)
                                throw new InvalidOperationException("Window switcher lost its designed width.");
                            SwitcherView.HideSwitcher();
                            // Verify global AppColorEmojiService detection & inline rendering across the UI
                            if (!AppColorEmojiService.ContainsColorEmoji("📁 Emoji Folder Icon") ||
                                !AppColorEmojiService.ContainsColorEmoji("☀ 21°C") ||
                                !AppColorEmojiService.ContainsColorEmoji("⚠️ Collision") ||
                                !AppColorEmojiService.ContainsColorEmoji("🏳️‍🌈 Pride") ||
                                AppColorEmojiService.ContainsColorEmoji("Settings") ||
                                AppColorEmojiService.ContainsColorEmoji("✕") ||
                                AppColorEmojiService.ContainsColorEmoji("✓") ||
                                AppColorEmojiService.ContainsColorEmoji("\uE713"))
                                throw new InvalidOperationException("AppColorEmojiService classification check failed!");

                            var probeTb = new System.Windows.Controls.TextBlock { FontSize = 17.5 };
                            AppColorEmojiService.ApplyTextToTextBlock(probeTb, "🚀 Launch Smart DE");
                            if (!probeTb.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().Any())
                                throw new InvalidOperationException("AppColorEmojiService did not inject EmojiFolderIcon color Image inline!");
                            AppColorEmojiService.ApplyTextToTextBlock(probeTb, "Plain text");
                            if (probeTb.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().Any())
                                throw new InvalidOperationException("AppColorEmojiService failed to clear emoji inline when reverted to plain text!");

                            // Verify live TextBox typing color emoji adorner on an active window
                            var probeBoxWin = new Window
                            {
                                Width = 300, Height = 80, WindowStyle = WindowStyle.None, ShowInTaskbar = false,
                                Opacity = 0.01, Content = new System.Windows.Controls.TextBox { Text = "Typing 🚀 🔥 ☀️", FontSize = 17.5 }
                            };
                            probeBoxWin.Show();
                            probeBoxWin.UpdateLayout();
                            var probeBox = (System.Windows.Controls.TextBox)probeBoxWin.Content;
                            var probeAdorner = AppColorEmojiService.EnsureTextBoxAdorner(probeBox);
                            if (probeAdorner == null)
                                throw new InvalidOperationException("AppColorEmojiService failed to attach ColorEmojiTextBoxAdorner!");
                            probeBox.Text = "Updated 🎉 🇨🇭";
                            probeBoxWin.UpdateLayout();
                            probeBoxWin.Close();

                            OpenEmojiFolderIcon();
                            OpenFlipperLogin();
                            OpenAniviaLight();
                            OpenHardwareInfo();
                            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                            var moduleArea = ContentAwareWindowHelper.GetWorkAreaDip();
                            if (_emojiFolderIcon != null && moduleArea.Width >= 1140 && moduleArea.Height >= 820 &&
                                (Math.Abs(_emojiFolderIcon.Width - 1080) > 2 || Math.Abs(_emojiFolderIcon.Height - 700) > 2))
                                throw new InvalidOperationException("Emoji window lost its designed size.");
                            if (_hardwareInfo != null && moduleArea.Width >= 1220 && moduleArea.Height >= 800 &&
                                (Math.Abs(_hardwareInfo.Width - 1160) > 2 || Math.Abs(_hardwareInfo.Height - 680) > 2))
                                throw new InvalidOperationException("Hardware Info lost its designed size.");
                            if (_topBar != null && Math.Abs(_topBar.Height - Win32ShellService.EffectiveTopBarHeightDip) > 1)
                                throw new InvalidOperationException("Top bar height drifted from the reserved height.");
                            Log("StressTest: live window sizes passed.");
                            RunDialogView.OpenDialog();
                            RunDialogView.Hide();
                            OpenBatchRename();
                            OpenCommandPalette();
                            foreach (var tName in new[] { "Dark", "Light", "Aurora", "Pastel Dream", "Pride", ConfigService.Current.ThemeName })
                                ThemeEngine.SetTheme(tName, ConfigService.Current.AccentColor, ConfigService.Current.TransparencyPercent);
                            if (_emojiFolderIcon != null)
                            {
                                _emojiFolderIcon.Width = 700;
                                _emojiFolderIcon.UpdateLayout();
                                _emojiFolderIcon.Width = 1080;
                                _emojiFolderIcon.UpdateLayout();
                            }
                            if (_flipperLogin != null)
                            {
                                _flipperLogin.Width = 540;
                                _flipperLogin.UpdateLayout();
                                _flipperLogin.Width = 740;
                                _flipperLogin.UpdateLayout();
                            }
                            if (_aniviaLight != null)
                            {
                                _aniviaLight.Width = 400;
                                _aniviaLight.UpdateLayout();
                                _aniviaLight.Width = 500;
                                _aniviaLight.UpdateLayout();
                            }
                            if (_hardwareInfo != null)
                            {
                                _hardwareInfo.Width = 680;
                                _hardwareInfo.UpdateLayout();
                                _hardwareInfo.Width = 1160;
                                _hardwareInfo.UpdateLayout();
                            }
                            _emojiFolderIcon?.Hide();
                            _flipperLogin?.Hide();
                            _aniviaLight?.Hide();
                            _hardwareInfo?.Hide();
                            _batchRename?.Hide();
                            _commandPalette?.Hide();
                        }).Task.Unwrap();

                        // Verify Quick Emoji Picker icon rendering via EmojiFolderIcon's SkiaSharp engine
                        var emojiMatches = EmojiFolderIconService.Search("rocket");
                        if (emojiMatches.Count == 0)
                            throw new InvalidOperationException("EmojiFolderIconService.Search returned no matches for 'rocket'!");
                        var emojiIcon = EmojiFolderIconService.RenderEmojiIcon(emojiMatches[0], 96);
                        if (emojiIcon == null || emojiIcon.PixelWidth <= 0)
                            throw new InvalidOperationException("EmojiFolderIconService.RenderEmojiIcon returned empty image!");

                        // Verify ThemeWallpaperService PNG generator cleanly without touching real Windows wallpaper
                        var stressPal = ThemeEngine.GetPalette();
                        string testWp = ThemeWallpaperService.EnsureWallpaperImage(
                            "stress-test-aurora", "Aurora", stressPal.Bg, stressPal.Surface, ThemeEngine.AccentHex,
                            stressPal.Success, stressPal.Border, "#0D3B3E", "#3B2A6D", false, false, 1280, 720);
                        if (!File.Exists(testWp) || new FileInfo(testWp).Length < 2048)
                            throw new InvalidOperationException("ThemeWallpaperService failed to generate themed wallpaper PNG!");
                        var decoded = DesktopIconsWindow.DecodeWallpaper(testWp);
                        if (!decoded.IsFrozen || decoded.PixelWidth <= 0 || decoded.PixelHeight <= 0)
                            throw new InvalidOperationException("Wallpaper background decode failed.");
                        using (File.Open(testWp, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                        Log("StressTest: wallpaper decode and file release passed.");
                        try { File.Delete(testWp); } catch { }

                        sw.Stop();
                        Log($"StressTest: PASSED in {sw.ElapsedMilliseconds} ms (apps={apps.Count}, wifi={wifiAccess.Status}, adapters={adapters.Count}).");
                    }
                    catch (Exception ex)
                    {
                        Environment.ExitCode = 1;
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
                ResourceMonitorView.OpenNearTopRight();
                SettingsView.Show();
                TerminalView.ToggleDropdown();
                SwitcherView.OpenSwitcher();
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
                        firstRun.PresetApplied += ApplyFirstRunShellPreferences;
                        ApplyFirstRunShellPreferences();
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
        // Exit is disabled while Smart DE replaces the Windows desktop.
        // The watchdog records deliberate exits, so its presence alone
        // does not disable the action.

        /// <summary>True while Smart DE is replacing the Windows desktop.</summary>
        public static bool IsRestoreTaskbarExitBlocked() => IsDesktopReplacementActive();

        /// <summary>The top-bar restore-and-exit action, guarded while desktop replacement is active.</summary>
        public static void RequestRestoreTaskbarShutdown()
        {
            if (IsRestoreTaskbarExitBlocked())
            {
                Log("Restore Windows Taskbar & Exit refused while Smart DE desktop replacement is active. Disable desktop replacement first.");
                return;
            }
            RequestShutdown();
        }

        public void OpenQuickLook(string path)
        {
            void Run() => QuickLookView.PreviewPath(path);
            if (Dispatcher.CheckAccess()) Run();
            else Dispatcher.BeginInvoke(Run);
        }

        public void FollowQuickLookSelection(string? path)
        {
            if (string.IsNullOrWhiteSpace(path) || _quickLook == null || !_quickLook.IsVisible) return;
            void Run() => _quickLook.PreviewPath(path);
            if (Dispatcher.CheckAccess()) Run();
            else Dispatcher.BeginInvoke(Run);
        }

        private async System.Threading.Tasks.Task BeginColorPickAsync()
        {
            if (_screenshot is { IsVisible: true })
            {
                _screenshot.CancelCapture();
                await ScreenCaptureHelper.WaitForOverlayHiddenAsync();
            }
            if (ColorPickerView.IsVisible)
            {
                ColorPickerView.CancelPick();
                return;
            }
            ColorPickerView.BeginPick();
        }

        public void OpenBatchRename(System.Collections.Generic.IEnumerable<string>? files = null)
        {
            void Run()
            {
                _batchRename ??= new BatchRenameWindow();
                if (files != null) _batchRename.OpenWindowWithFiles(files, replace: true);
                else _batchRename.OpenWindow();
            }
            if (Dispatcher.CheckAccess()) Run();
            else Dispatcher.BeginInvoke(Run);
        }

        public void OpenCommandPalette()
        {
            void Run() => (_commandPalette ??= CreateCommandPalette()).OpenPalette();
            if (Dispatcher.CheckAccess()) Run();
            else Dispatcher.BeginInvoke(Run);
        }

        private void SyncEmojiFolderIconTheme()
        {
            if (_emojiFolderIcon == null) return;
            try
            {
                _emojiFolderIcon.ApplyHostTheme(ThemeEngine.CreateEmojiHostThemeSnapshot(AttachHostWindowForEmojiDialog));
                ThemeEngine.ApplyGlassBackdrop(_emojiFolderIcon, rounded: !ThemeEngine.IsClassicRetroMode);
            }
            catch { }
        }

        private void SyncFlipperLoginTheme()
        {
            try
            {
                var snap = ThemeEngine.CreateFlipperHostThemeSnapshot(AttachHostWindowForEmojiDialog);
                global::FlipperLogin.App.FlipperThemeHost.ApplyHostTheme(snap);
                if (_flipperLogin != null)
                {
                    _flipperLogin.ApplyHostTheme(snap);
                    ThemeEngine.ApplyGlassBackdrop(_flipperLogin, rounded: !ThemeEngine.IsClassicRetroMode);
                }
            }
            catch { }
        }

        private RunDialogWindow RunDialogView => _runDialog ??= new RunDialogWindow();
        private CommandPaletteWindow CreateCommandPalette()
        {
            var palette = new CommandPaletteWindow();
            palette.RegisterCommand("Keyboard Shortcuts Cheatsheet", "Help", () => { var cs = new ShortcutCheatsheetWindow(); UiAnimationHelper.AnimatePopIn(cs, 130); cs.Show(); cs.Activate(); });
            palette.RegisterCommand("Open Window Switcher", "Windows", () => SwitcherView.OpenSwitcher());
            palette.RegisterCommand("Restore All Ghost Windows", "Windows", () => Win32ShellService.RestoreAllGhostWindows());
            palette.RegisterCommand("Ambient Noise: Brown", "Focus", () => AmbientSoundService.Play("Brown"));
            palette.RegisterCommand("Ambient Noise: Pink", "Focus", () => AmbientSoundService.Play("Pink"));
            palette.RegisterCommand("Ambient Noise: Rain", "Focus", () => AmbientSoundService.Play("Rain"));
            palette.RegisterCommand("Ambient Noise: Stop", "Focus", () => AmbientSoundService.Stop());
            return palette;
        }

        private SettingsWindow SettingsView => _settings ??= CreateSettingsWindow();

        private SettingsWindow CreateSettingsWindow()
        {
            var settings = new SettingsWindow();
            settings.DesktopIconsToggled += () => _desktop!.RefreshIcons();
            // 19.9.0 (item D): one tint setting drives menus + desktop +
            // fences — refresh both surfaces live when it changes.
            settings.IconTintChanged += () =>
            {
                _desktop!.RefreshIcons();
                if (_startMenu!.IsVisible) _startMenu!.RefreshMenuVisuals();
            };
            settings.DesktopWidgetsToggled += () =>
            {
                if (ConfigService.Current.ShowDesktopWidgets) _widgets!.Show();
                else _widgets!.Hide();
                _desktop!.RefreshIcons();
            };
            settings.TraySettingsChanged += () => _topBar!.ReloadTrayIconsFromSettings();
            settings.NextWallpaperRequested += AdvanceWallpaperSlideshow;
            settings.DesktopWallpaperChanged += ApplyAllDesktopWallpaper;

            return settings;
        }

        private void EnsureFlipperLoginInitialized()
        {
            if (_flipperLogin != null) return;
            try
            {
                var backend = new global::FlipperLogin.Core.Services.FlipperLoginBackend();
                _flipperLogin = new global::FlipperLogin.App.Views.MainWindow(backend, startInTray: true, embeddedInHost: true);
                _flipperLogin.SourceInitialized += (_, _) =>
                {
                    GpuAccelerationService.AttachWindow(_flipperLogin);
                    Win32ShellService.PinToAllWorkspaces(_flipperLogin);
                    ThemeEngine.ApplyGlassBackdrop(_flipperLogin, rounded: !ThemeEngine.IsClassicRetroMode);
                };
                _flipperLogin.HostThemeSelected += selectedTheme => Dispatcher.BeginInvoke(() =>
                {
                    if (ThemeEngine.Palettes.ContainsKey(selectedTheme))
                    {
                        ConfigService.Current.UseCustomColors = false;
                        ConfigService.Current.ClassicRetroMode = false;
                        ConfigService.Current.ThemeName = selectedTheme;
                        ConfigService.Save();
                        ThemeEngine.SetCustomColors(false);
                        ThemeEngine.SetTheme(selectedTheme);
                    }
                });
                _flipperLogin.HostNotificationRequested += (appName, title, body) =>
                    NotificationService.AddToast(appName, title, body);
                _flipperLogin.HostAdminRestartRequested += RestartAsAdministratorForFlipper;
                ContentAwareWindowHelper.Attach(_flipperLogin);
                SyncFlipperLoginTheme();
                // Create hidden HWND so USB plug/unplug notifications and Ctrl+Alt+Shift+L Quick-Lock hotkey work in background
                _ = new System.Windows.Interop.WindowInteropHelper(_flipperLogin).EnsureHandle();
            }
            catch (Exception ex)
            {
                Log($"EnsureFlipperLoginInitialized failed: {ex}");
            }
        }

        public void RestartDesktop()
        {
            if (IsShuttingDown || Environment.ProcessPath is not string exe) return;
            try
            {
                using var replacement = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe,
                    LaunchedByService ? "--replace --from-service" : "--replace") { UseShellExecute = false });
                if (replacement == null) return;

                IsShuttingDown = true;
                Shutdown();
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Smart DE", "Restart failed", ex.Message);
            }
        }

        private void RestartAsAdministratorForFlipper()
        {
            var helper = ServiceManager.StartElevatedMode("--flipper-admin");
            if (helper == null) return;
            try { _flipperHelper?.Dispose(); } catch { }
            _flipperHelper = helper;
            helper.EnableRaisingEvents = true;
            helper.Exited += (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(_flipperHelper, helper)) return;
                try { helper.Dispose(); } catch { }
                _flipperHelper = null;
                _flipperLogin?.ResumeBackgroundServicesForHost();
            });
            // The elevated helper owns USB lock monitoring until it exits.
            _flipperLogin?.PauseBackgroundServicesForHost();
        }
        public void OpenFlipperLogin()
        {
            void Run()
            {
                try
                {
                    if (_flipperHelper is { HasExited: false })
                    {
                        NotificationService.AddToast("Flipper Login", "Administrator helper is open", "Close the elevated Flipper window to return monitoring to Smart DE.");
                        return;
                    }
                    EnsureFlipperLoginInitialized();
                    SyncFlipperLoginTheme();
                    _flipperLogin?.OpenForHost();
                }
                catch (Exception ex)
                {
                    Log($"OpenFlipperLogin failed: {ex}");
                    NotificationService.AddToast("Flipper Login", "Launch Failed", ex.Message);
                }
            }
            if (Dispatcher.CheckAccess()) Run();
            else Dispatcher.BeginInvoke(Run);
        }

        private void SyncAniviaLightTheme()
        {
            try
            {
                var snap = ThemeEngine.CreateAniviaHostThemeSnapshot(AttachHostWindowForEmojiDialog);
                global::AniviaKM180Light.AniviaThemeHost.ApplyHostTheme(snap);
                if (_aniviaLight != null)
                {
                    _aniviaLight.ApplyHostTheme(snap);
                    ThemeEngine.ApplyGlassBackdrop(_aniviaLight, rounded: !ThemeEngine.IsClassicRetroMode);
                }
            }
            catch { }
        }

        private void EnsureAniviaLightInitialized(bool isSmoke = false)
        {
            if (_aniviaLight != null) return;
            try
            {
                if (!isSmoke)
                {
                    var cfg = global::AniviaKM180Light.ConfigManager.Load();
                    if (cfg.TurnOnStartup)
                    {
                        global::AniviaKM180Light.KeyboardController.SetScrollLock(true);
                        cfg.DesiredOn = true;
                        global::AniviaKM180Light.ConfigManager.Save(cfg);
                    }
                }
                _aniviaLight = new global::AniviaKM180Light.MainWindow(startMinimized: true, embeddedInHost: true);
                _aniviaLight.SourceInitialized += (_, _) =>
                {
                    GpuAccelerationService.AttachWindow(_aniviaLight);
                    Win32ShellService.PinToAllWorkspaces(_aniviaLight);
                    ThemeEngine.ApplyGlassBackdrop(_aniviaLight, rounded: !ThemeEngine.IsClassicRetroMode);
                };
                _aniviaLight.HostThemeSelected += selectedTheme => Dispatcher.BeginInvoke(() =>
                {
                    if (ThemeEngine.Palettes.ContainsKey(selectedTheme))
                    {
                        ConfigService.Current.UseCustomColors = false;
                        ConfigService.Current.ClassicRetroMode = false;
                        ConfigService.Current.ThemeName = selectedTheme;
                        ConfigService.Save();
                        ThemeEngine.SetCustomColors(false);
                        ThemeEngine.SetTheme(selectedTheme);
                    }
                });
                _aniviaLight.HostNotificationRequested += (appName, title, body) =>
                    NotificationService.AddToast(appName, title, body);
                ContentAwareWindowHelper.Attach(_aniviaLight);
                SyncAniviaLightTheme();
            }
            catch (Exception ex)
            {
                Log($"EnsureAniviaLightInitialized failed: {ex}");
            }
        }

        public void OpenAniviaLight()
        {
            void Run()
            {
                try
                {
                    EnsureAniviaLightInitialized();
                    SyncAniviaLightTheme();
                    _aniviaLight?.OpenForHost();
                }
                catch (Exception ex)
                {
                    Log($"OpenAniviaLight failed: {ex}");
                    NotificationService.AddToast("Anivia KM180 Light", "Launch Failed", ex.Message);
                }
            }
            if (Dispatcher.CheckAccess()) Run();
            else Dispatcher.BeginInvoke(Run);
        }

        private void SyncHardwareInfoTheme()
        {
            try
            {
                var snap = ThemeEngine.CreateHardwareHostThemeSnapshot(AttachHostWindowForEmojiDialog);
                global::HardwareInfoApp.HardwareThemeHost.ApplyHostTheme(snap);
                if (_hardwareInfo != null)
                {
                    _hardwareInfo.ApplyHostTheme(snap);
                    ThemeEngine.ApplyGlassBackdrop(_hardwareInfo, rounded: !ThemeEngine.IsClassicRetroMode);
                }
            }
            catch { }
        }

        private void EnsureHardwareInfoInitialized()
        {
            if (_hardwareInfo != null) return;
            try
            {
                SyncHardwareInfoTheme();
                _hardwareInfo = new global::HardwareInfoApp.MainWindow(embeddedInHost: true);
                _hardwareInfo.SourceInitialized += (_, _) =>
                {
                    GpuAccelerationService.AttachWindow(_hardwareInfo);
                    Win32ShellService.PinToAllWorkspaces(_hardwareInfo);
                    ThemeEngine.ApplyGlassBackdrop(_hardwareInfo, rounded: !ThemeEngine.IsClassicRetroMode);
                };
                _hardwareInfo.HostNotificationRequested += (appName, title, body) =>
                    NotificationService.AddToast(appName, title, body);
                ContentAwareWindowHelper.Attach(_hardwareInfo);
                SyncHardwareInfoTheme();
            }
            catch (Exception ex)
            {
                Log($"EnsureHardwareInfoInitialized failed: {ex}");
            }
        }

        public void OpenHardwareInfo()
        {
            void Run()
            {
                try
                {
                    EnsureHardwareInfoInitialized();
                    SyncHardwareInfoTheme();
                    _hardwareInfo?.OpenForHost();
                }
                catch (Exception ex)
                {
                    Log($"OpenHardwareInfo failed: {ex}");
                    NotificationService.AddToast("Hardware Info", "Launch Failed", ex.Message);
                }
            }
            if (Dispatcher.CheckAccess()) Run();
            else Dispatcher.BeginInvoke(Run);
        }

        private static void AttachHostWindowForEmojiDialog(Window dialog)
        {
            dialog.SourceInitialized += (_, _) =>
            {
                GpuAccelerationService.AttachWindow(dialog);
                Win32ShellService.PinToAllWorkspaces(dialog);
                ThemeEngine.ApplyGlassBackdrop(dialog, rounded: !ThemeEngine.IsClassicRetroMode);
            };
            ContentAwareWindowHelper.Attach(dialog);
        }

        public void OpenEmojiFolderIcon(string? folderPath = null)
        {
            void Run()
            {
                try
                {
                    if (_emojiFolderIcon == null)
                    {
                        _emojiFolderIcon = new global::EmojiFolderIcon.UI.MainWindow
                        {
                            EmbeddedInHost = true
                        };
                        _emojiFolderIcon.SourceInitialized += (_, _) =>
                        {
                            GpuAccelerationService.AttachWindow(_emojiFolderIcon);
                            Win32ShellService.PinToAllWorkspaces(_emojiFolderIcon);
                            ThemeEngine.ApplyGlassBackdrop(_emojiFolderIcon, rounded: !ThemeEngine.IsClassicRetroMode);
                        };
                        _emojiFolderIcon.HostThemeSelected += selectedTheme => Dispatcher.BeginInvoke(() =>
                        {
                            if (ThemeEngine.Palettes.ContainsKey(selectedTheme))
                            {
                                ConfigService.Current.UseCustomColors = false;
                                ConfigService.Current.ClassicRetroMode = false;
                                ConfigService.Current.ThemeName = selectedTheme;
                                ConfigService.Save();
                                ThemeEngine.SetCustomColors(false);
                                ThemeEngine.SetTheme(selectedTheme);
                            }
                        });
                        ContentAwareWindowHelper.Attach(_emojiFolderIcon);
                        _emojiFolderIcon.FolderIconChanged += () => Dispatcher.BeginInvoke(() =>
                        {
                            _desktop?.RefreshIcons();
                            _fileManager?.RefreshCurrentFolder(keepSelection: true);
                        });
                        SyncEmojiFolderIconTheme();
                    }
                    else
                    {
                        SyncEmojiFolderIconTheme();
                    }
                    _emojiFolderIcon.OpenForHost(folderPath);
                }
                catch (Exception ex)
                {
                    Log($"OpenEmojiFolderIcon failed: {ex}");
                    NotificationService.AddToast("Emoji Folder Icon", "Launch Failed", ex.Message);
                }
            }
            if (Dispatcher.CheckAccess()) Run();
            else Dispatcher.BeginInvoke(Run);
        }

        public void OpenFileManager(string? path = null)
        {
            void Run()
            {
                bool firstOpen = _fileManager == null;
                _fileManager ??= new FileManagerWindow(path, standalone: false);
                // The constructor already navigated to the requested folder.
                // Only file targets need another step to select the item.
                if (string.IsNullOrWhiteSpace(path) || (firstOpen && !File.Exists(path)))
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

        internal void FindDuplicatesIn(string path)
        {
            OpenFileManager(path);
            _fileManager?.FindDuplicates(path);
        }

        public static void RequestShutdown()
        {
            if (!_isTestRun && IsDesktopReplacementActive())
            {
                Log("Exit refused while Smart DE desktop replacement is active.");
                try { NotificationService.AddToast("Smart DE Desktop", "Exit is disabled", "Turn off Smart DE desktop mode in Settings to restore the Windows desktop and exit."); } catch { }
                return;
            }
            IsShuttingDown = true;
            Current.Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            IsShuttingDown = true;
            CleanupShell();
            base.OnExit(e);
            Environment.Exit(Environment.ExitCode != 0 ? Environment.ExitCode : e.ApplicationExitCode);
        }

        private int _slideshowIndex = 0;
        private int _slideshowInFlight;

        private void AdvanceWallpaperSlideshow()
        {
            string folder = ConfigService.Current.SlideshowFolder;
            if (string.IsNullOrWhiteSpace(folder)) return;
            if (System.Threading.Interlocked.CompareExchange(ref _slideshowInFlight, 1, 0) != 0) return;

            int indexSnapshot = _slideshowIndex;
            int blendPercent = ConfigService.Current.BackgroundImageBlendPercent;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    if (!Directory.Exists(folder)) return;
                    var imgs = Directory.GetFiles(folder)
                        .Where(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                                    f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                                    f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                    f.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(f => f)
                        .ToList();
                    if (imgs.Count == 0) return;

                    string next = imgs[indexSnapshot % imgs.Count];
                    int nextIdx = (indexSnapshot + 1) % imgs.Count;
                    string? accent = ThemeEngine.ExtractDominantAccentHex(next);
                    ThemeEngine.SetWindowsWallpaper(next);

                    Dispatcher.BeginInvoke(() =>
                    {
                        if (IsShuttingDown) return;
                        try
                        {
                            _slideshowIndex = nextIdx;
                            ConfigService.Current.BackgroundImagePath = next;
                            if (accent != null) ConfigService.Current.AccentColor = accent;
                            ConfigService.Save();

                            ThemeEngine.SetBackgroundPicture(next, blendPercent);
                            if (accent != null) ThemeEngine.SetTheme(ThemeEngine.CurrentTheme, accent);
                        }
                        catch { }
                    });
                }
                catch { }
                finally
                {
                    System.Threading.Interlocked.Exchange(ref _slideshowInFlight, 0);
                }
            });
        }

        private void ApplyAllDesktopWallpaper()
        {
            _desktop?.ApplyDesktopWallpaper();
        }

        private void ScheduleShellSurfaceRefresh()
        {
            if (IsShuttingDown || _shellSurfaceRefreshTimer == null) return;
            _shellSurfaceRefreshTimer.Stop();
            _shellSurfaceRefreshTimer.Start();
        }

        private void RefreshShellSurfacesAfterSystemChange()
        {
            if (IsShuttingDown) return;
            try
            {
                ShellCompatService.EnsureWindowsShellAvailable();
                GpuAccelerationService.RefreshMonitorRefreshRate();
                _topBar?.ApplyCompactMode();
                _dock?.ApplyDockAppBar();
                _desktop?.PositionToWorkArea();
                RefreshSecondaryDisplaySurfaces();
                ToastBannerWindow.ReflowVisible();
                if (ConfigService.Current.UseWindowsShellIntegration)
                {
                    Win32ShellService.SetWindowsTaskbarVisible(false);
                    WindowsShellSurfaceService.Start();
                }
                else
                {
                    Win32ShellService.EnsureTaskbarRestored();
                }
            }
            catch (Exception ex) { Log($"System display/resume recovery failed: {ex}"); }
        }

        private void RefreshSecondaryDisplaySurfaces(bool force = false)
        {
            var screens = System.Windows.Forms.Screen.AllScreens.Where(screen => !screen.Primary).ToArray();
            string signature = string.Join("|", screens.Select(screen =>
                $"{screen.DeviceName}:{screen.Bounds.Left},{screen.Bounds.Top},{screen.Bounds.Width},{screen.Bounds.Height}@{MonitorPlacement.GetScale(screen.Bounds)}"));
            if (!force && signature.Equals(_secondaryDisplaySignature, StringComparison.OrdinalIgnoreCase)) return;
            _secondaryDisplaySignature = signature;

            foreach (var bar in _secondaryBars)
            {
                try { bar.CloseForDisplayChange(); } catch { }
            }
            foreach (var dock in _secondaryDocks)
            {
                try { dock.CloseForDisplayChange(); } catch { }
            }
            _secondaryBars.Clear();
            _secondaryDocks.Clear();

            int monitorNumber = 2;
            foreach (var screen in screens)
            {
                var bar = new SecondaryBarWindow(screen, monitorNumber++);
                _secondaryBars.Add(bar);
                bar.Show();
                var dock = new SecondaryDockWindow(screen);
                _secondaryDocks.Add(dock);
                dock.Show();
            }
        }

        private void CleanupShell()
        {
            IsShuttingDown = true;
            if (!_isShellSession) return;
            if (System.Threading.Interlocked.Exchange(ref _cleanedUp, 1) != 0) return;
            try { _watchdogGuardTimer?.Stop(); } catch { }

            try
            {
                void RunCleanupStep(string name, Action action)
                {
                    try { action(); }
                    catch (Exception ex) { Log($"Exit cleanup step '{name}' failed: {ex}"); }
                }

                RunCleanupStep("finish screen recording", ScreenshotOverlayWindow.StopActiveRecording);
                RunCleanupStep("stop ambient audio", AmbientSoundService.Stop);
                RunCleanupStep("restore game mode power plan", () => { if (PowerPlanService.IsGameModeActive) PowerPlanService.SetGameMode(false); });
                RunCleanupStep("release keep awake", () => { if (PowerPlanService.IsKeepAwakeActive) PowerPlanService.ToggleKeepAwake(); });
                RunCleanupStep("stop app discovery", AppDiscoveryService.StopAutoDiscovery);
                RunCleanupStep("stop wallpaper slideshow", () => _slideshowTimer?.Stop());
                if (_displaySettingsChangedHandler != null)
                {
                    try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= _displaySettingsChangedHandler; } catch { }
                    _displaySettingsChangedHandler = null;
                }
                if (_powerModeChangedHandler != null)
                {
                    try { Microsoft.Win32.SystemEvents.PowerModeChanged -= _powerModeChangedHandler; } catch { }
                    _powerModeChangedHandler = null;
                }
                try { _shellSurfaceRefreshTimer?.Stop(); } catch { }

                void RunBoundedUiCleanup(Action uiAction, Action fallbackAction)
                {
                    try
                    {
                        if (Dispatcher.CheckAccess())
                        {
                            uiAction();
                        }
                        else if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                        {
                            Dispatcher.Invoke(uiAction, DispatcherPriority.Send, System.Threading.CancellationToken.None, TimeSpan.FromMilliseconds(750));
                        }
                        else
                        {
                            fallbackAction();
                        }
                    }
                    catch
                    {
                        try { fallbackAction(); } catch { }
                    }
                }

                if (_emojiFolderIcon != null)
                {
                    _emojiFolderIcon.AllowHostClose = true;
                    RunBoundedUiCleanup(() => _emojiFolderIcon.Close(), () => { });
                }
                if (_flipperLogin != null)
                {
                    _flipperLogin.AllowHostClose = true;
                    RunBoundedUiCleanup(() => _flipperLogin.CloseForHost(), () => _flipperLogin.StopBackgroundServicesForHost());
                }
                if (_aniviaLight != null)
                {
                    _aniviaLight.AllowHostClose = true;
                    RunBoundedUiCleanup(() => _aniviaLight.CloseForHost(), () => _aniviaLight.StopBackgroundServicesForHost());
                }
                if (_hardwareInfo != null)
                {
                    _hardwareInfo.AllowHostClose = true;
                    RunBoundedUiCleanup(() => _hardwareInfo.CloseForHost(), () => _hardwareInfo.StopBackgroundServicesForHost());
                }
                RunCleanupStep("restore ghost windows", Win32ShellService.RestoreAllGhostWindows);
                RunCleanupStep("save last session", () =>
                {
                    // Never write settings from a crashed process.
                    if (_crashed) return;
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
                });

                RunCleanupStep("stop snap assist", SnapAssistService.Stop);
                RunCleanupStep("stop auto tiling", AutoTilingService.Stop);
                RunCleanupStep("stop window rules", WindowRulesService.Stop);
                RunCleanupStep("stop window styling", WindowStylingService.Stop);
                RunCleanupStep("stop focus timer", FocusTimerService.Stop);
                RunCleanupStep("restore ducked audio", AudioService.StopDucking);
                RunCleanupStep("stop window motion", GlobalWindowMotionService.Stop);
                RunCleanupStep("shutdown motion settings", MotionSettings.Shutdown);
                RunCleanupStep("shutdown bluetooth sessions", BluetoothWinRtService.Shutdown);
                RunCleanupStep("stop notifications", NotificationService.Stop);
                RunCleanupStep("detach clipboard", ClipboardService.Detach);
                RunCleanupStep("stop WSL picker bridge", WslPickerBridgeService.Stop);
                RunCleanupStep("stop WSL connector watch", WslConnectorWatchService.Stop);
                RunCleanupStep("stop work area guard", WorkAreaGuardService.Stop);
                RunCleanupStep("stop shell compatibility", ShellCompatService.Stop);
                RunCleanupStep("stop Windows key hook", WinKeyBlockService.Stop);
                RunCleanupStep("shutdown hotkeys", HotkeyService.Shutdown);
                if (_topBar != null) RunCleanupStep("unregister top bar", () => Win32ShellService.UnregisterAppBar(_topBar));
                if (_dock != null)
                {
                    RunCleanupStep("unregister dock app bar", () => Win32ShellService.UnregisterAppBar(_dock));
                    RunCleanupStep("unregister auto-hide dock", () => Win32ShellService.UnregisterAutoHideAppBar(_dock, Win32ShellService.ABE_BOTTOM));
                }
                if (!_isTestRun && !ConfigService.Current.RunAsWindowsShellService)
                    RunCleanupStep("restore native window styles", WindowStylingService.ResetAllWindowsToDefault);
                RunCleanupStep("stop WSL resize assist", WslgResizeAssistService.Stop);
                RunCleanupStep("detach WSL app hosts", WslAppHostService.DetachAll);
            }
            catch (Exception ex)
            {
                try { Log($"Exit cleanup encountered an unexpected failure: {ex}"); } catch { }
            }
            finally
            {
                try { WindowsShellSurfaceService.Stop(); } catch { }
                // While desktop replacement is active, the watchdog owns recovery
                // after a process exit. Restoring Explorer's taskbar here creates
                // a visible flash during a desktop restart before the new UI
                // instance can reclaim the desktop.
                bool restoreTaskbar = true;
                try
                {
                    restoreTaskbar = !IsDesktopReplacementActive() ||
                        ServiceManager.GetState() != SmartDeServiceState.Running ||
                        !ServiceManager.WatchesThisExecutable();
                }
                catch { /* Without verified recovery, leave Explorer visible. */ }
                if (!_isTestRun && restoreTaskbar)
                    try { Win32ShellService.EnsureTaskbarRestored(); } catch { }
                try { Log(_isTestRun ? "Test cleanup: native taskbar recovery skipped." :
                    restoreTaskbar ? "Exit cleanup: requested taskbar recovery." : "Exit cleanup: watchdog owns taskbar recovery."); } catch { }
                try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
                try { _singleInstanceMutex?.Dispose(); } catch { }
                _singleInstanceMutex = null;
                try { _activateExisting?.Dispose(); } catch { }
                _activateExisting = null;
            }
        }

        private void StartWatchdogGuard()
        {
            _watchdogGuardTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _watchdogGuardTimer.Tick += (_, _) => CheckDesktopWatchdog();
            _watchdogGuardTimer.Start();
        }

        private void CheckDesktopWatchdog()
        {
            if (!IsDesktopReplacementActive())
            {
                _watchdogUnavailableSamples = 0;
                return;
            }

            // Windows stops services during shutdown; that must not erase the saved desktop setting.
            if (IsShuttingDown || IsWindowsShuttingDown) return;

            SmartDeServiceState state = ServiceManager.GetState();
            if (state == SmartDeServiceState.Running)
            {
                _watchdogUnavailableSamples = 0;
                return;
            }
            // Pending is transient. A stalled start must not bypass recovery forever.
            // A stop can also be the first sign of Windows shutting down, so confirm it once more.
            int allowed = state is SmartDeServiceState.StartPending or SmartDeServiceState.Unknown ? 3 : 2;
            if (state != SmartDeServiceState.NotInstalled && ++_watchdogUnavailableSamples < allowed) return;

            Log($"Watchdog became unavailable ({state}) while taskbar replacement was active; restoring Windows shell surfaces.");
            RestoreDesktopAfterFailure();
            _settings?.RefreshDesktopReplacementState();
            NotificationService.AddToast("Smart DE Desktop", "Windows taskbar restored", "Smart DE could not verify crash recovery, so desktop replacement was turned off.");
            // Keep _watchdogGuardTimer alive so re-enabling desktop replacement later in the same session stays protected.
            _watchdogUnavailableSamples = 0;
        }

        internal static void RestoreDesktopAfterFailure()
        {
            ConfigService.Current.UseWindowsShellIntegration = false;
            Win32ShellService.SetWindowsTaskbarVisible(true);
            try { WindowsShellSurfaceService.Stop(); } catch (Exception ex) { Log(ex.Message); }
            try { WinKeyBlockService.ApplyFromConfig(); } catch (Exception ex) { Log(ex.Message); }
            try { ConfigService.Save(); } catch (Exception ex) { Log(ex.Message); }
            try { HotkeyService.RebindAll(); } catch (Exception ex) { Log(ex.Message); }
        }

        private void ApplyFirstRunShellPreferences()
        {
            try
            {
                if (_widgets != null)
                {
                    if (ConfigService.Current.ShowDesktopWidgets) _widgets.Show();
                    else _widgets.Hide();
                }
                _dock?.ApplyDockPreferences();
                foreach (var dock in _secondaryDocks) dock.ApplyDockPreferences();
                _desktop?.RefreshIcons();
            }
            catch (Exception ex) { Log($"First-run shell preferences failed: {ex.Message}"); }
        }

        private static void SignalExistingInstance()
        {
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    using var ev = System.Threading.EventWaitHandle.OpenExisting(@"Local\GrouvyaDesktop_ActivateExisting");
                    ev.Set();
                    return;
                }
                catch { System.Threading.Thread.Sleep(50); }
            }
        }

        private void StartActivateExistingListener()
        {
            try
            {
                _activateExisting = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, @"Local\GrouvyaDesktop_ActivateExisting");
            }
            catch { return; }
            var thread = new System.Threading.Thread(() =>
            {
                while (!IsShuttingDown)
                {
                    try
                    {
                        if (_activateExisting.WaitOne(400) && !IsShuttingDown)
                            Dispatcher.BeginInvoke(ActivateExistingInstance);
                    }
                    catch { break; }
                }
            })
            { IsBackground = true, Name = "ActivateExisting" };
            thread.Start();
        }

        private void ActivateExistingInstance()
        {
            try
            {
                if (_desktop != null && !_desktop.IsVisible) _desktop.Show();
                if (_topBar != null) { _topBar.Show(); _topBar.Activate(); }
                if (_dock != null && !_dock.IsVisible) _dock.Show();
            }
            catch (Exception ex) { Log($"Activate existing instance failed: {ex.Message}"); }
        }
    }
}
