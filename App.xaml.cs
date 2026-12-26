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

            if (ConfigService.Current.ReplaceWindowsTaskbar || ConfigService.Current.RunAsWindowsShellService)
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

            _desktop.PinToDockRequested += (name, target, args) => _dock.PinApp(name, target, args);
            _desktop.ThemesSettingsRequested += () => { _settings.Show(); _settings.Activate(); };
            _desktop.QuickLookRequested += path => _quickLook.PreviewPath(path);
            _desktop.EmojiFolderIconRequested += path => _emojiFolderIcon.OpenForFolder(path);
            _desktop.DesktopWallpaperChanged += ApplyAllDesktopWallpaper;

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

            // Global Hotkeys, Window Rules, Window Styling, Auto-Tiling & Drag-to-Edge Snap Assist
            SnapAssistService.Start();
            WindowRulesService.Start();
            WindowStylingService.Start();
            AutoTilingService.Start();
            HotkeyService.Register(_topBar);
            HotkeyService.StartSearchHotkey += () => _startMenu.OpenMenu(focusSearch: true);
            HotkeyService.TerminalHotkey += () => _terminal.ToggleDropdown();
            HotkeyService.WindowSwitcherHotkey += () => _switcher.OpenSwitcher();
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
                HotkeyService.UnregisterAll();
                if (_topBar != null) Win32ShellService.UnregisterAppBar(_topBar);
                if (_dock != null) Win32ShellService.UnregisterAppBar(_dock);
                if (!ConfigService.Current.RunAsWindowsShellService)
                    WindowStylingService.ResetAllWindowsToDefault();
            }
            catch { }
            Win32ShellService.EnsureTaskbarRestored();
        }
    }
}
