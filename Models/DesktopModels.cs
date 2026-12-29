using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace GrouvyaDesktop.Models
{
    public class DesktopConfig
    {
        // Increment when persisted settings require a one-time migration.
        public int ConfigSchemaVersion { get; set; } = 0;
        public string ThemeName { get; set; } = "Ember";
        public string AccentColor { get; set; } = "#FFAD75";
        public int TransparencyPercent { get; set; } = 15; // 15% transparent = 85% opaque
        public bool UseCustomColors { get; set; } = false;
        public string CustomBgHex { get; set; } = "#1e1e2d";
        public string CustomSurfaceHex { get; set; } = "#2d2d3d";
        public string CustomTextHex { get; set; } = "#ffffff";
        public string CustomBorderHex { get; set; } = "#3d3d3d";
        public string BackgroundImagePath { get; set; } = "";
        public int BackgroundImageBlendPercent { get; set; } = 35;
        public string DesktopWallpaperType { get; set; } = "None"; // None, Picture, Video, Webpage
        public string DesktopWallpaperSource { get; set; } = "";
        public bool DefaultSmartDEWallpaperInitialized { get; set; } = false;
        public bool DesktopWallpaperMuted { get; set; } = true;
        public bool AutoAccentFromPicture { get; set; } = false;
        public bool EnableWallpaperSlideshow { get; set; } = false;
        public string SlideshowFolder { get; set; } = "";
        public int SlideshowIntervalMinutes { get; set; } = 15;
        public bool UseWindowsShellIntegration { get; set; } = false;
        public bool RunAsWindowsShellService { get; set; } = false;
        public bool ShellReplacementEnabled { get; set; } = false; // LEGACY (pre-19.8.4): was written by the shell-replacement toggle when it registered Smart DE as the Winlogon shell. Nothing sets it anymore — the 19.8.4 safety restore only READS it (as corroboration) and CLEARS it. Kept so old config files load cleanly.
        public bool BlockWinKeyMenu { get; set; } = false; // swallow a solo Windows-key press so it can't open the Windows Start menu (WinKeyBlockService); Win+key combos still pass through
        public bool AutostartPromptDone { get; set; } = false; // the first-run "Start Smart DE with Windows?" (service autostart) question has been answered (or the service was already installed) — never ask again
        public bool StyleWindowsWithTheme { get; set; } = true;
        public bool SyncWindowsBackgroundWithTheme { get; set; } = true;
        public string PreviousWindowsWallpaperPath { get; set; } = "";
        public string WindowLayoutStyle { get; set; } = "Floating (Themed)"; // Floating (Themed), Master-Stack, 2-Column Split, Grid Layout, Centered Cascade
        public string WindowBackdropStyle { get; set; } = "Auto (By Theme)"; // Auto (By Theme), Acrylic Glass, Mica, Tabbed Mica, Solid Theme
        public bool ClassicRetroMode { get; set; } = false;
        public bool ClassicRetroDark { get; set; } = false;
        public bool ReplaceWindowsExplorer { get; set; } = false;
        public List<string> FileManagerBookmarks { get; set; } = new();
        public List<string> FileManagerSessionTabs { get; set; } = new();
        public string FileManagerViewMode { get; set; } = "Details";
        public string FileManagerSortMode { get; set; } = "NameAsc";
        public int FileManagerGridIconSize { get; set; } = 48;
        public Dictionary<string, string> FileManagerTags { get; set; } = new();
        public List<string> FileManagerNetworkPaths { get; set; } = new();
        public Dictionary<string, List<string>> FileManagerTabWorkspaces { get; set; } = new();
        public Dictionary<string, string> FileManagerSmartSearches { get; set; } = new();
        public Dictionary<string, string> FileManagerFolderEmojis { get; set; } = new();
        public bool EnableWslDesktopIntegration { get; set; } = true;
        public bool EnableWslSmartDeWindowChrome { get; set; } = true;
        public string WslDefaultDistro { get; set; } = "";
        public string WslTerminalShell { get; set; } = "Auto";
        public List<string> WslStartupCommands { get; set; } = new();
        public Dictionary<string, string> WslSharedEnvVars { get; set; } = new();
        public bool EnableAiAbstractBg { get; set; } = false;
        public string AiAbstractBgPrompt { get; set; } = "neon aurora ocean";
        public string AiAbstractBgStyle { get; set; } = "Auto"; // Auto, Ember Mesh, Ember Sparks, Aurora, Bokeh, Constellation, Topo Lines, Liquid Silk, Iridescent Glass, Light Streaks, Geometric, Calm Waves
        public string AiAbstractBgOverlayStyle { get; set; } = "None"; // None, Ember Sparks, Constellation, Bokeh, Topo Lines, Light Streaks, Calm Waves
        public double AiAbstractBgOverlayMix { get; set; } = 0.35; // 0.1–0.9
        public double AiAbstractBgSpeed { get; set; } = 1.0; // 0.25–2.0
        public double AiAbstractBgDensity { get; set; } = 1.0; // 0.4–1.8
        public double AiAbstractBgIntensity { get; set; } = 0.85; // 0.2–1.0
        public double AiAbstractBgSoftness { get; set; } = 0.0; // 0.0–1.0
        public int AiAbstractBgSeed { get; set; } = 42;
        public bool AiAbstractBgMatchTheme { get; set; } = false;
        public bool AiAbstractBgGrain { get; set; } = true;
        public bool AiAbstractBgTimeOfDay { get; set; } = false;
        public bool AiAbstractBgPauseFullscreen { get; set; } = true;
        public bool AiAbstractBgGlobalParallax { get; set; } = true;
        public bool AiAbstractBgReactiveCpu { get; set; } = false;
        public int AiAbstractBgFpsCap { get; set; } = 0; // 0 = Auto, 60, 30, 15
        public int AiAbstractBgAutoCycleMinutes { get; set; } = 0; // 0 = Off, 5, 15, 30, 60
        public List<string> AiAbstractBgCustomColors { get; set; } = new();
        public List<AiBgFavorite> AiAbstractBgFavorites { get; set; } = new();
        public bool UseMonochromeIcons { get; set; } = false;
        public string IconTintColor { get; set; } = "#7C3AED"; // 19.9.0 (item D): icon tint colour for Smart DE's menus + desktop icons (incl. inside fences)
        public int IconTintStrength { get; set; } = 0; // 19.9.0 (item D): 0–100; 0 = off, icons untouched. One shared setting drives menus, desktop and fences.
        public List<DesktopFence> DesktopFences { get; set; } = new(); // 19.9.0 (item E): desktop fence containers; membership lives here (icon paths per fence) — the single source of truth
        public bool FencesLocked { get; set; } = false; // 19.9.0 (item E): global fence lock — no move/resize/rename/create/delete, no icon drag in/out
        public bool EnableSnapAssist { get; set; } = true;
        public bool EnableWindowAnimations { get; set; } = true;
        public bool EnableGpuAcceleration { get; set; } = true;
        public bool EnableGpuSurfaceCaching { get; set; } = true;
        public bool EnableHighRefreshRateUi { get; set; } = true;
        public string GpuAdapterPreference { get; set; } = "Auto"; // Auto, HighPerformance, PowerSaving
        public bool EnableWslGpuAcceleration { get; set; } = true;
        public bool StartWithWindows { get; set; } = false; // LEGACY: startup is managed by the watchdog service.
        public bool ServiceKeepRunning { get; set; } = true; // LEGACY: the installed watchdog always restarts Smart DE after a crash.
        public bool KeepExplorerForCompatibility { get; set; } = true; // LEGACY (pre-19.8.4 shell mode): kept the Explorer companion resident. Unused since 19.8.4 — Explorer is the shell again and is never auto-started. Kept so old config files load cleanly.
        public bool ProcessStartupItems { get; set; } = true; // LEGACY (pre-19.8.4 shell mode): Smart DE processed Run/RunOnce keys + Startup folders at sign-in. Unused since 19.8.4 — Explorer does this itself again. Kept so old config files load cleanly.
        public bool ShowDesktopIcons { get; set; } = true;
        public bool ShowStoreApps { get; set; } = true;
        public List<string> RunHistory { get; set; } = new();
        public bool ShowDesktopWidgets { get; set; } = false;
        public bool WidgetsPanelPinned { get; set; } = false; // 19.9.0: the desktop widgets panel is pinned in place (drag disabled) — the panel is the one desktop widget surface, so the pin is stored for it
        public double WidgetsPanelLeft { get; set; } = double.NaN; // 19.9.0: last widgets-panel position (NaN = never moved, use the default spot); saved so a pinned panel is still where she left it after a restart
        public double WidgetsPanelTop { get; set; } = double.NaN;
        public string WidgetsPanelDockSide { get; set; } = "None";
        public double WidgetsPanelWidth { get; set; } = 365;
        public double WidgetsPanelHeight { get; set; } = 680;
        public bool WidgetsCompactMode { get; set; }
        public bool WidgetsIconPhobic { get; set; } = true;
        public Dictionary<string, bool> WidgetVisibility { get; set; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Focus"] = true, ["Media"] = false, ["Stats"] = false, ["Weather"] = true,
            ["Hardware"] = false, ["Storage"] = false, ["Battery"] = false,
            ["Workspace"] = false, ["Today"] = true, ["Notes"] = true, ["Custom"] = false
        };
        public List<string> WidgetOrder { get; set; } = new()
        {
            "Weather", "Focus", "Today", "Notes", "Media", "Stats", "Hardware", "Storage", "Battery", "Workspace", "Custom"
        };
        public Dictionary<string, WidgetLayoutPreset> WidgetLayoutPresets { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public string WidgetPingTarget { get; set; } = "1.1.1.1";
        public int WidgetPingIntervalSeconds { get; set; } = 30;
        public string StickyNoteText { get; set; } = "Welcome to Smart DE!\n• Drag icons between Desktop, Menu & Dock\n• Alt+Space: Search   Ctrl+`: Terminal   Alt+Q: Quick Settings";
        public Dictionary<int, string> WorkspaceNames { get; set; } = new()
        {
            [1] = "WS 1",
            [2] = "WS 2",
            [3] = "WS 3"
        };
        public Dictionary<int, string> WorkspaceThemes { get; set; } = new();
        public Dictionary<int, string> WorkspaceWallpapers { get; set; } = new();
        public List<string> RecentFolderEmojis { get; set; } = new();
        public bool SnapDesktopToGrid { get; set; } = true;
        public bool UseSmartDesktopCategories { get; set; } = false;
        public string DesktopSortBy { get; set; } = "Name";
        public bool ShowConnectedDrivesOnDesktop { get; set; } = false;
        public bool ShowNetworkDrivesOnDesktop { get; set; } = false;
        public bool ShowNetworkSharesOnDesktop { get; set; } = false;
        public string TerminalFontFamily { get; set; } = "IBM Plex Mono";
        public double TerminalFontSize { get; set; } = 15;
        public string TerminalTextColor { get; set; } = "#FAF7EF";
        public string TerminalPromptColor { get; set; } = "#FFAD75";
        public string TerminalErrorColor { get; set; } = "#FF938F";
        public string TerminalSchemeName { get; set; } = "Grouvya Dark"; // 19.9.0: named terminal colour scheme (Services/TerminalColorSchemes.cs) — drives the console background + the 16-colour ANSI palette; picking a scheme also writes its text/prompt/error colours into the three fields above
        public int TerminalOpacityPercent { get; set; } = 100; // 19.9.0: terminal background translucency (55–100); 100 = fully opaque
        public Dictionary<string, string> TerminalKeyBindings { get; set; } = new(StringComparer.OrdinalIgnoreCase)
        {
            ["RunCommand"] = "Enter", ["FocusCommand"] = "F6", ["History"] = "Ctrl+R", ["FindOutput"] = "Ctrl+F",
            ["CloseTab"] = "Ctrl+W", ["ReopenTab"] = "Ctrl+Shift+T", ["CopyCommand"] = "Ctrl+Shift+X",
            ["CopyOutput"] = "Ctrl+Shift+C", ["InterruptCommand"] = "Ctrl+C", ["ToggleRawInput"] = "F7"
        };
        public List<string> TrayIconOrder { get; set; } = new();
        public List<string> HiddenTrayIcons { get; set; } = new();
        public List<AppSnapRule> AppSnapRules { get; set; } = new();
        public List<WindowRule> WindowRules { get; set; } = new();
        public List<QuickScriptItem> QuickScripts { get; set; } = new();
        public HotkeyBindingsConfig Hotkeys { get; set; } = new();
        public List<ReminderItem> Reminders { get; set; } = new();
        public bool SyncDndWithPomodoro { get; set; } = true;
        public bool EnableAutoTiling { get; set; } = false;
        public int AutoTileGapPx { get; set; } = 8;
        public List<string> PinnedClipboardItems { get; set; } = new();
        public List<CustomWidgetConfig> CustomWidgets { get; set; } = new();
        public bool InterceptWinKey { get; set; } = false;
        public List<PinnedApp> PinnedApps { get; set; } = new();
        public Dictionary<string, DesktopIconPos> DesktopIconPositions { get; set; } = new();
        public List<WorkspaceSnapshot> WorkspaceSnapshots { get; set; } = new();
        public List<string> TerminalSnippets { get; set; } = new() { "git status", "ipconfig", "wsl --status", "Get-Process | Sort-Object CPU -Desc | Select -First 10" };
        public string ScratchpadNotes { get; set; } = "";
        public List<ScratchpadTodoItem> ScratchpadTodos { get; set; } = new();
        public Dictionary<string, int> DeviceVolumes { get; set; } = new();
        public Dictionary<int, Dictionary<string, DesktopIconPos>> WorkspaceIconPositions { get; set; } = new();
        public List<string> RecentApps { get; set; } = new();
        public bool EnableHotCorners { get; set; } = true;
        public string HotCornerTopLeft { get; set; } = "StartMenu";
        public string HotCornerTopRight { get; set; } = "Notifications";
        public string HotCornerBottomLeft { get; set; } = "None";
        public string HotCornerBottomRight { get; set; } = "None";
        public int NightLightPercent { get; set; } = 0;
        public List<PinnedApp> TopBarQuickApps { get; set; } = new();
        public bool DefaultQuickAppsSeeded { get; set; } = false;
        public bool FlipperLockOnUnplug { get; set; } = false;
        public bool HasCompletedFirstRunPrompt { get; set; } = false;
        public bool ShowTopBarCpu { get; set; } = true;
        public bool ShowTopBarRam { get; set; } = true;
        public bool ShowTopBarNetSpeed { get; set; } = false;
        public bool EnableAutoAudioDucking { get; set; } = true;
        public List<string> StickyNotes { get; set; } = new() { "", "", "" };
        public int ActiveStickyNoteIndex { get; set; } = 0;
        public string StickyNoteColorHex { get; set; } = "#F1DDAF";
        public bool EnableAutoThemeSchedule { get; set; } = false;
        public string DayThemeName { get; set; } = "Light";
        public string NightThemeName { get; set; } = "Dark";
        public int DayStartHour { get; set; } = 8;
        public int NightStartHour { get; set; } = 19;
        public int WallpaperMonitorIndex { get; set; } = 0;
        public bool MinimizeOthersOnFocus { get; set; } = false;
        public bool AutoGameModeOnFullscreen { get; set; } = false;
        public List<SavedWorkspaceLayout> SavedLayouts { get; set; } = new();
        public List<ScheduledTaskItem> ScheduledTasks { get; set; } = new();
        public List<string> LastSessionApps { get; set; } = new();
        public Dictionary<string, string> TextSnippets { get; set; } = new()
        {
            [";date"] = "{date}",
            [";uuid"] = "{uuid}",
            [";sig"] = "Best regards, {user}"
        };
        public List<string> FavoriteApps { get; set; } = new();
        public bool CompactTopBar { get; set; } = false;
        public bool CompactSettingsLayout { get; set; } = false;
        public int DockIconSize { get; set; } = 50;
        public bool AutoHideDock { get; set; } = true;
        public bool WeatherUseFahrenheit { get; set; } = false;
        public string WeatherCity { get; set; } = "";
        public double StickyNoteFontSize { get; set; } = 12.5;
    }

    /// <summary>
    /// A desktop fence (19.9.0, item E): a titled, translucent container on
    /// the desktop holding a subset of the desktop icons. Membership is
    /// stored HERE as the icons' full paths — the single source of truth
    /// (desktop rendering, drag in/out and search all read it from here).
    /// Geometry is in DIPs relative to the desktop canvas, already offset
    /// for the Top Bar reserved area the same way free icon positions are.
    /// </summary>
    public class DesktopFence
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = "New Fence";
        public double X { get; set; }
        public double Y { get; set; }
        public double Width { get; set; } = 340;
        public double Height { get; set; } = 230;
        public bool IsCollapsed { get; set; } = false;
        public List<string> IconPaths { get; set; } = new();
    }

    public class ScheduledTaskItem
    {
        public string TimeHHmm { get; set; } = "09:00";
        public string Command { get; set; } = "";
        public string LastRunDate { get; set; } = "";
        public bool RequiresApproval { get; set; }
    }

    public class ScratchpadTodoItem
    {
        public string Text { get; set; } = "";
        public bool Done { get; set; }
    }

    public class WorkspaceSnapshot
    {
        public string Name { get; set; } = "Layout";
        public List<SnapshotWindowEntry> Windows { get; set; } = new();
    }

    public class SnapshotWindowEntry
    {
        public string ProcessName { get; set; } = "";
        public string ExecutablePath { get; set; } = "";
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    public class AppSnapRule
    {
        public string ProcessName { get; set; } = "";
        public string SnapZone { get; set; } = "Left";
    }

    public class PinnedApp
    {
        public string Name { get; set; } = "";
        public string ExecutablePath { get; set; } = "";
        public string Arguments { get; set; } = "";
        public string IconPath { get; set; } = "";
    }

    public class DesktopIconPos
    {
        public double X { get; set; }
        public double Y { get; set; }
    }

    public class AppEntry
    {
        public string Name { get; set; } = "";
        public string TargetPath { get; set; } = "";
        public string Arguments { get; set; } = "";
        public string Category { get; set; } = "App";
        /// <summary>19.9.0 (item F): for search results that live inside a
        /// desktop grouping — "in Fence: Games", "in Stack: Utilities",
        /// "on Desktop". Empty for ordinary app results.</summary>
        public string MembershipLabel { get; set; } = "";
        public ImageSource? Icon { get; set; }
        public bool IsSystemItem { get; set; }
        public bool IsNew { get; set; }
    }

    public class RunningWindowInfo
    {
        public IntPtr Hwnd { get; set; }
        public string Title { get; set; } = "";
        public string ProcessName { get; set; } = "";
        public string ExecutablePath { get; set; } = "";
        public uint ProcessId { get; set; }
        public bool IsMinimized { get; set; }
        public bool IsMaximized { get; set; }
        public bool IsActive { get; set; }
        public ImageSource? Icon { get; set; }
    }

    public class DockItemViewModel
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string ExecutablePath { get; set; } = "";
        public string Arguments { get; set; } = "";
        public bool IsPinned { get; set; }
        public bool IsRunning => Windows.Count > 0;
        public bool IsActive { get; set; }
        public ImageSource? Icon { get; set; }
        public List<RunningWindowInfo> Windows { get; set; } = new();
    }

    public class DesktopIconItem
    {
        public string Name { get; set; } = "";
        public string FullPath { get; set; } = "";
        public string TargetPath { get; set; } = "";
        /// <summary>Arguments of the item's shortcut (19.8.3 — previously
        /// dropped when a .lnk was resolved, which broke Squirrel-style
        /// apps pinned from the desktop: their Update.exe needs its
        /// --processStart argument).</summary>
        public string Arguments { get; set; } = "";
        public string Extension { get; set; } = "";
        public string Category { get; set; } = "Apps & Shortcuts";
        public long SizeBytes { get; set; }
        public DateTime LastUsed { get; set; }
        public DateTime CreationDate { get; set; }
        public bool IsDirectory { get; set; }
        public bool IsDriveOrShare { get; set; }
        public string DriveTypeTag { get; set; } = "";
        public double X { get; set; }
        public double Y { get; set; }
        public ImageSource? Icon { get; set; }
    }

    public class RemovableDriveInfo
    {
        public string DriveLetter { get; set; } = "";
        public string Label { get; set; } = "";
        public string SizeText { get; set; } = "";
        public double UsedPercent { get; set; }
        public string DriveTypeLabel { get; set; } = "USB Drive";
    }

    public class PluggedDeviceInfo
    {
        public string Name { get; set; } = "";
        public string Category { get; set; } = "USB Device";
        public string InstanceId { get; set; } = "";
        public uint DevInst { get; set; }
        public bool IsRemovable { get; set; }
    }

    public class InputLanguageInfo
    {
        public IntPtr Hkl { get; set; }
        public string ShortCode { get; set; } = "ENG";
        public string DisplayName { get; set; } = "English";
        public bool IsCurrent { get; set; }
    }

    public class SystemStatsSnapshot
    {
        public double CpuPercent { get; set; }
        public string CpuName { get; set; } = "CPU";
        public double RamUsedGb { get; set; }
        public double RamTotalGb { get; set; }
        public double RamPercent { get; set; }
        public double GpuPercent { get; set; }
        public string GpuName { get; set; } = "GPU";
        public double NetworkDownMbps { get; set; }
        public double NetworkUpMbps { get; set; }
        public string NetworkAdapterName { get; set; } = "Network";
        public List<DiskStatInfo> Disks { get; set; } = new();
    }

    public class DiskStatInfo
    {
        public string Name { get; set; } = "";
        public string Label { get; set; } = "";
        public double UsedGb { get; set; }
        public double TotalGb { get; set; }
        public double UsedPercent { get; set; }
        public double ActivityPercent { get; set; }
    }

    public class TrayAppItem
    {
        public string Name { get; set; } = "";
        public string Tooltip { get; set; } = "";
        public string ProcessName { get; set; } = "";
        public string ExecutablePath { get; set; } = "";
        public string RegistryId { get; set; } = "";
        public bool IsPromoted { get; set; }
        public int ProcessId { get; set; }
        public long ProcessStartTimeUtcTicks { get; set; }
        public IntPtr Hwnd { get; set; }
        public ImageSource? Icon { get; set; }
    }

    public class NotificationItem
    {
        public string AppName { get; set; } = "Windows";
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public string? ActionLabel { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public Action? ActionCallback { get; set; }
    }

    public class SavedLayoutWindow
    {
        public string ProcessName { get; set; } = "";
        public string ExecutablePath { get; set; } = "";
        public double NormX { get; set; }
        public double NormY { get; set; }
        public double NormW { get; set; } = 0.5;
        public double NormH { get; set; } = 1.0;
    }

    public class SavedWorkspaceLayout
    {
        public string Name { get; set; } = "Layout";
        public List<SavedLayoutWindow> Windows { get; set; } = new();
    }

    public class ReminderItem
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = "";
        public string Date { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
        public bool Done { get; set; }
    }

    public class WindowRule
    {
        public string ProcessName { get; set; } = "";
        public int TargetWorkspace { get; set; } = 0; // 0 = no change, 1..N = workspace
        public bool AlwaysOnTop { get; set; } = false;
        public int OpacityPercent { get; set; } = 100; // 30..100
        public string SnapZone { get; set; } = "None"; // None, Left, Right, Maximize
    }

    public class QuickScriptItem
    {
        public string Name { get; set; } = "";
        public string Shell { get; set; } = "PowerShell"; // PowerShell, CMD, WSL
        public string Command { get; set; } = "";
    }

    public class HotkeyBindingsConfig
    {
        public string StartSearch { get; set; } = "Alt+Space";
        public string Terminal { get; set; } = "Ctrl+`";
        public string QuickSettings { get; set; } = "Alt+Q";
        public string WindowSwitcher { get; set; } = "Alt+W";
        public string Clipboard { get; set; } = "Ctrl+Shift+V";
        public string ColorPicker { get; set; } = "Ctrl+Shift+C";
        public string AlwaysOnTop { get; set; } = "Ctrl+Shift+T";
        public string AutoTile { get; set; } = "Alt+T";
        public string RunDialog { get; set; } = "Win+R";
    }

    public class CustomWidgetConfig
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; } = "System Info";
        public string Shell { get; set; } = "PowerShell";
        public string Command { get; set; } = "";
        public int RefreshSeconds { get; set; } = 10;
        public bool RequiresApproval { get; set; }
    }

    public class WidgetLayoutPreset
    {
        public List<string> Order { get; set; } = new();
        public Dictionary<string, bool> Visibility { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Compact { get; set; }
    }

    public class AiBgFavorite
    {
        public string Name { get; set; } = "";
        public string Prompt { get; set; } = "ember";
        public string Style { get; set; } = "Auto";
        public int Seed { get; set; } = 42;
    }
}
