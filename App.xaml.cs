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
        /// True while the watchdog Windows service is in charge of Smart DE:
        /// either this instance was launched by the service, or the service is
        /// installed and currently running. In service mode the Windows taskbar
        /// stays hidden and "Exit &amp; Restore Windows Taskbar" is disabled;
        /// stopping/uninstalling the service (Settings → Windows Service)
        /// returns Smart DE to normal mode, where exit restores the taskbar.
        /// </summary>
        public static bool IsServiceModeActive()
        {
            try { return LaunchedByService || ServiceManager.GetState() == SmartDeServiceState.Running; }
            catch { return LaunchedByService; }
        }
        private static System.Threading.Mutex? _singleInstanceMutex;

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
        private readonly System.Collections.Generic.List<SecondaryBarWindow> _secondaryBars = new();
        private readonly System.Collections.Generic.List<SecondaryDockWindow> _secondaryDocks = new();

        private static void Log(string message)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "app.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            bool isSmoke = Array.Exists(e.Args, a => a.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase));
            bool restoreOnly = Array.Exists(e.Args, a => a.Equals("--restore-taskbar", StringComparison.OrdinalIgnoreCase));
            if (restoreOnly)
            {
                ConfigService.Load();
                if (!ConfigService.Current.RunAsWindowsShellService)
                    Win32ShellService.SetWindowsTaskbarVisible(true);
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
                    Environment.Exit(0);
                    return;
                }
            }

            base.OnStartup(e);
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.1.0";
            Log($"Starting Smart DE v{ver}...");

            AppDomain.CurrentDomain.ProcessExit += (_, _) => CleanupShell();
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                Log($"FATAL UnhandledException: {args.ExceptionObject}");
                CleanupShell();
            };
            DispatcherUnhandledException += (_, args) =>
            {
                Log($"DispatcherUnhandledException (handled): {args.Exception}");
                args.Handled = true;
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                Log($"UnobservedTaskException (observed): {args.Exception}");
                args.SetObserved();
            };

            ConfigService.Load();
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

            // Service mode: when the watchdog service launched this UI, Smart DE
            // acts as the shell, so the Windows taskbar is hidden with the same
            // mechanism as the other shell modes (restored again on Exit).
            if (ConfigService.Current.ReplaceWindowsTaskbar || ConfigService.Current.RunAsWindowsShellService || LaunchedByService)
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

            _dock.StartMenuRequested += () => _startMenu.OpenMenu(focusSearch: false);
            _dock.SearchRequested += () => _startMenu.OpenMenu(focusSearch: true);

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
                        _dock?.ApplyDockAppBar();
                    }
                    catch { }
                });
            };

            // Shell Compatibility layer: in shell-replacement mode explorer
            // never runs, so Smart DE itself starts the Windows experience
            // hosts (Settings / Store-app activation, WiFi flyouts), keeps
            // an Explorer companion resident and processes the startup
            // items. Runs on a background task; a no-op in normal mode.
            ShellCompatService.Start();

            // Global Hotkeys, Window Rules, Window Styling, Auto-Tiling & Drag-to-Edge Snap Assist
            SnapAssistService.Start();
            WindowRulesService.Start();
            WindowStylingService.Start();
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

            // Pre-warm Start Menu app discovery in background so Menu/Search opens instantly
            _ = System.Threading.Tasks.Task.Run(() => AppDiscoveryService.GetAllApps());

            if (openTerminal)
            {
                _terminal.ToggleDropdown();
            }

            if (Array.Exists(e.Args, a => a.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase)))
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
            else if (!ConfigService.Current.HasCompletedFirstRunPrompt)
            {
                var firstRun = new FirstRunSetupWindow();
                firstRun.Show();
                firstRun.Activate();
            }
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
                // the next logon/unlock). The Windows taskbar is deliberately
                // NOT restored here — in service mode Smart DE is the shell,
                // so there is no exit-to-Windows-taskbar (the restore-exit
                // actions are disabled in this mode; CleanupShell below also
                // skips its taskbar restore while service mode is active).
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
            try
            {
                AmbientSoundService.Stop();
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
                HotkeyService.UnregisterAll();
                // (taskbar restore happens at the end of CleanupShell,
                //  skipped while service mode is active)
                if (_topBar != null) Win32ShellService.UnregisterAppBar(_topBar);
                if (_dock != null)
                {
                    Win32ShellService.UnregisterAppBar(_dock);
                    Win32ShellService.UnregisterAutoHideAppBar(_dock, Win32ShellService.ABE_BOTTOM);
                }
                if (!ConfigService.Current.RunAsWindowsShellService)
                    WindowStylingService.ResetAllWindowsToDefault();
            }
            catch { }
            // Normal mode: exiting Smart DE restores the Windows taskbar.
            // Service mode: the taskbar stays hidden — while the watchdog
            // service is in charge there is no exit-to-Windows-taskbar.
            if (!IsServiceModeActive())
                Win32ShellService.EnsureTaskbarRestored();
        }
    }
}
