using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    public static class ConfigService
    {
        private const int CurrentConfigSchemaVersion = 4;
        private const int MaximumImportBytes = 8 * 1024 * 1024;
        private const int MaximumConfigFileBytes = 16 * 1024 * 1024;
        private static string ConfigDir = Path.Combine(
            UserDataPaths.RoamingAppData,
            "GrouvyaDesktop");

        private static string ConfigPath => Path.Combine(ConfigDir, "config.json");
        internal static string SettingsDirectory => ConfigDir;
        internal static bool IsTemporaryTest { get; private set; }
        private static string FileManagerStatePath => Path.Combine(ConfigDir, "filemanager_state.json");

        internal static void UseTemporaryTestSettings()
        {
            ConfigDir = Directory.CreateTempSubdirectory("SmartDE-test-").FullName;
            IsTemporaryTest = true;
        }
        private static DateTime _lastFmStateWriteUtc = DateTime.MinValue;
        public static string LastKnownGoodBackupPath => ConfigPath + ".bak";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
        };

        public static DesktopConfig Current { get; private set; } = new();
        public static string? LastSaveError { get; private set; }
        public static bool IsReadOnlyDueToNewerVersion { get; private set; }

        public static void Load()
        {
            if (File.Exists(ConfigPath))
            {
                try
                {
                    string json = ReadBoundedConfigFile(ConfigPath);
                    var loaded = DeserializeConfig(json, out bool requiresRewrite);
                    Current = NormalizeConfig(loaded);
                    IsReadOnlyDueToNewerVersion = false;
                    if (requiresRewrite)
                        Save();
                    SyncFileManagerStateOnLoad();
                    return;
                }
                catch (Exception ex)
                {
                    if (ex is InvalidDataException && ex.Message.Contains("newer than this app supports", StringComparison.OrdinalIgnoreCase))
                    {
                        IsReadOnlyDueToNewerVersion = true;
                        LastSaveError = "Settings were created by a newer version; this version will not overwrite them.";
                        AppLog.Write($"Config: {LastSaveError}");
                        Current = CreateDefaultConfig();
                        return;
                    }
                    string backupPath = LastKnownGoodBackupPath;
                    try
                    {
                        if (new FileInfo(ConfigPath).Length <= MaximumConfigFileBytes)
                            File.Copy(ConfigPath, ConfigPath + ".bad", overwrite: true);
                    }
                    catch { }
                    try
                    {
                        if (File.Exists(backupPath))
                        {
                            var recovered = DeserializeConfig(ReadBoundedConfigFile(backupPath), out _);
                            Current = NormalizeConfig(recovered);
                            _skipBackupOnNextSave = true;
                            Save();
                            AppLog.Write($"Config: recovered settings from the last-known-good backup after primary load failed ({ex.GetType().Name}).");
                            return;
                        }
                    }
                    catch (Exception backupEx)
                    {
                        AppLog.Write($"Config: backup recovery also failed ({backupEx.GetType().Name}: {backupEx.Message}).");
                    }
                    AppLog.Write($"Config: LOAD FAILED ({ex.GetType().Name}: {ex.Message}) — using defaults for this session; the original config was preserved.");
                    _skipBackupOnNextSave = true;
                    IsReadOnlyDueToNewerVersion = true;
                    LastSaveError = "Settings failed to load; original config.json was preserved (use Reset or Import to overwrite).";
                    Current = NormalizeConfig(CreateDefaultConfig());
                    SyncFileManagerStateOnLoad();
                    return;
                }
            }

            IsReadOnlyDueToNewerVersion = false;
            Current = NormalizeConfig(CreateDefaultConfig());
            Save();
        }
        private static readonly object _saveLock = new();
        private static bool _skipBackupOnNextSave;

        private static string ReadBoundedConfigFile(string path)
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length > MaximumConfigFileBytes)
                throw new InvalidDataException($"Settings file exceeds the {MaximumConfigFileBytes / (1024 * 1024)} MiB limit.");

            using var boundedCopy = new MemoryStream((int)Math.Min(input.Length, MaximumConfigFileBytes));
            byte[] buffer = new byte[81920];
            int total = 0;
            while (true)
            {
                int read = input.Read(buffer, 0, buffer.Length);
                if (read == 0) break;
                total += read;
                if (total > MaximumConfigFileBytes)
                    throw new InvalidDataException($"Settings file exceeds the {MaximumConfigFileBytes / (1024 * 1024)} MiB limit.");
                boundedCopy.Write(buffer, 0, read);
            }
            boundedCopy.Position = 0;
            using var reader = new StreamReader(boundedCopy, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        public static void Save()
        {
            lock (_saveLock)
            {
                if (IsReadOnlyDueToNewerVersion) return;
                try
                {
                    Directory.CreateDirectory(ConfigDir);
                    Current.ConfigSchemaVersion = CurrentConfigSchemaVersion;
                    // Never clobber File Manager tags/presets/pins saved by another process.
                    MergeLatestFileManagerStateIfChangedLocked();
                    var json = JsonSerializer.Serialize(Current, JsonOptions);
                    // Atomic swap (19.8.7 sweep): write to a temp file, then move it
                    // over config.json. Save() runs on every settings change, and a
                    // process kill mid-write previously truncated config.json —
                    // the next Load() then fell back to factory defaults and every
                    // setting, pin and layout was lost.
                    string tmpPath = $"{ConfigPath}.{Guid.NewGuid():N}.tmp";
                    string backupTmpPath = $"{ConfigPath}.bak.{Guid.NewGuid():N}.tmp";
                    try
                    {
                        if (!_skipBackupOnNextSave && File.Exists(ConfigPath))
                        {
                            File.Copy(ConfigPath, backupTmpPath, overwrite: true);
                            File.Move(backupTmpPath, LastKnownGoodBackupPath, overwrite: true);
                        }
                        File.WriteAllText(tmpPath, json);
                        File.Move(tmpPath, ConfigPath, overwrite: true);
                        _skipBackupOnNextSave = false;
                        LastSaveError = null;
                    }
                    finally
                    {
                        try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                        try { if (File.Exists(backupTmpPath)) File.Delete(backupTmpPath); } catch { }
                    }
                }
                catch (Exception ex)
                {
                    // 19.9.2: a failed save (disk full, AV lock) used to be
                    // invisible — the setting appeared to change and was
                    // gone after restart. Log it (AppLog can never throw,
                    // so this adds no new failure path).
                    LastSaveError = ex.Message;
                    AppLog.Write($"Config: SAVE FAILED ({ex.GetType().Name}: {ex.Message}).");
                }
            }
        }

        public static void ExportToFile(string path)
        {
            System.Text.Json.Nodes.JsonObject profile;
            lock (_saveLock)
                profile = JsonSerializer.SerializeToNode(Current, JsonOptions)!.AsObject();
            profile.Remove(nameof(DesktopConfig.WslSharedEnvVars));
            profile.Remove(nameof(DesktopConfig.WslStartupCommands));
            profile.Remove(nameof(DesktopConfig.RunHistory));
            File.WriteAllText(path, profile.ToJsonString(JsonOptions));
        }

        public static void ResetToDefaults()
        {
            lock (_saveLock)
            {
                IsReadOnlyDueToNewerVersion = false;
                _skipBackupOnNextSave = true;
                Current = NormalizeConfig(CreateDefaultConfig());
                Save();
                if (LastSaveError == null) WriteFileManagerStateLocked();
            }
        }

        public static bool ImportFromFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (input.Length > MaximumImportBytes) return false;
                using var boundedCopy = new MemoryStream((int)Math.Min(input.Length, MaximumImportBytes));
                byte[] buffer = new byte[81920];
                int total = 0;
                while (true)
                {
                    int read = input.Read(buffer, 0, buffer.Length);
                    if (read == 0) break;
                    total += read;
                    if (total > MaximumImportBytes) return false;
                    boundedCopy.Write(buffer, 0, read);
                }
                boundedCopy.Position = 0;
                using var reader = new StreamReader(boundedCopy, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
                    detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
                var json = reader.ReadToEnd();
                using (var document = JsonDocument.Parse(json))
                {
                    if (document.RootElement.ValueKind != JsonValueKind.Object ||
                        (!document.RootElement.TryGetProperty("ConfigSchemaVersion", out _) &&
                         !document.RootElement.TryGetProperty("PinnedApps", out _)))
                        return false;
                }
                var loaded = DeserializeConfig(json, out _);
                var imported = NormalizeConfig(loaded);
                if (imported.CustomWidgets.Count > 8)
                    imported.CustomWidgets.RemoveRange(8, imported.CustomWidgets.Count - 8);
                if (imported.ScheduledTasks.Count > 32)
                    imported.ScheduledTasks.RemoveRange(32, imported.ScheduledTasks.Count - 32);
                foreach (var widget in imported.CustomWidgets)
                    widget.RequiresApproval = true;
                foreach (var task in imported.ScheduledTasks)
                {
                    task.RequiresApproval = true;
                    task.LastRunDate = "";
                }
                lock (_saveLock)
                {
                    // Startup commands and shared environment values are local trust decisions.
                    imported.WslStartupCommands = Current.WslStartupCommands;
                    imported.RunHistory = Current.RunHistory;
                    imported.WslSharedEnvVars = Current.WslSharedEnvVars;
                    imported.EnableWslDesktopIntegration = Current.EnableWslDesktopIntegration;
                    var previous = Current;
                    bool readOnly = IsReadOnlyDueToNewerVersion;
                    bool skipBackup = _skipBackupOnNextSave;
                    IsReadOnlyDueToNewerVersion = false;
                    Current = imported;
                    Save();
                    if (LastSaveError == null)
                    {
                        WriteFileManagerStateLocked();
                        return true;
                    }
                    Current = previous;
                    IsReadOnlyDueToNewerVersion = readOnly;
                    _skipBackupOnNextSave = skipBackup;
                    return false;
                }
            }
            catch { return false; }
        }

        private static DesktopConfig DeserializeConfig(string json, out bool requiresRewrite)
        {
            var loaded = JsonSerializer.Deserialize<DesktopConfig>(json, JsonOptions);
            if (loaded == null)
                throw new InvalidDataException("The settings file did not contain a configuration object.");
            if (loaded.ConfigSchemaVersion > CurrentConfigSchemaVersion)
                throw new InvalidDataException($"Settings schema {loaded.ConfigSchemaVersion} is newer than this app supports ({CurrentConfigSchemaVersion}); the file was left untouched.");

            requiresRewrite = loaded.ConfigSchemaVersion < CurrentConfigSchemaVersion;
            if (loaded.ConfigSchemaVersion < 2)
            {
                // Existing profiles may have been imported before executable
                // commands had an approval gate. Pause those commands once on
                // upgrade so migration cannot trigger an old imported payload.
                if (loaded.CustomWidgets != null)
                    foreach (var widget in loaded.CustomWidgets)
                        if (widget != null) widget.RequiresApproval = true;
                if (loaded.ScheduledTasks != null)
                    foreach (var task in loaded.ScheduledTasks)
                    {
                        if (task == null) continue;
                        task.RequiresApproval = true;
                        task.LastRunDate = "";
                    }
            }
            if (loaded.ConfigSchemaVersion < 3 &&
                string.Equals(loaded.ThemeName, "Slate Bento", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(loaded.AccentColor, "#7B74D4", StringComparison.OrdinalIgnoreCase))
            {
                // Slate Bento was the previous factory default. Move that untouched
                // default profile to the Ember design while retaining named user themes.
                loaded.ThemeName = "Ember";
                loaded.AccentColor = "#FFAD75";
                requiresRewrite = true;
            }
            if (loaded.ConfigSchemaVersion < 4 && IsLegacyDefaultWidgetLayout(loaded))
            {
                // Move only the untouched factory dashboard to the Ember layout.
                // Any customized ordering or visibility remains intact.
                loaded.WidgetOrder = new List<string>
                {
                    "Weather", "Focus", "Today", "Notes", "Media", "Stats",
                    "Hardware", "Storage", "Battery", "Workspace", "Custom"
                };
                loaded.WidgetVisibility = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Focus"] = true, ["Media"] = false, ["Stats"] = false, ["Weather"] = true,
                    ["Hardware"] = false, ["Storage"] = false, ["Battery"] = false,
                    ["Workspace"] = false, ["Today"] = true, ["Notes"] = true, ["Custom"] = false
                };
                if (string.IsNullOrWhiteSpace(loaded.StickyNoteColorHex))
                    loaded.StickyNoteColorHex = "#F1DDAF";
                if (loaded.WidgetsPanelWidth == 360) loaded.WidgetsPanelWidth = 365;
                if (loaded.WidgetsPanelHeight == 640) loaded.WidgetsPanelHeight = 680;
                requiresRewrite = true;
            }
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("ReplaceWindowsTaskbar", out var legacyTaskbar))
            {
                requiresRewrite = true;
                if (legacyTaskbar.ValueKind == JsonValueKind.True)
                    loaded.UseWindowsShellIntegration = true;
            }

            return loaded;
        }

        private static bool IsLegacyDefaultWidgetLayout(DesktopConfig cfg)
        {
            string[] legacyOrder = { "Focus", "Media", "Stats", "Weather", "Hardware", "Storage", "Battery", "Workspace", "Today", "Notes", "Custom" };
            var legacyVisibility = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                ["Focus"] = true, ["Media"] = true, ["Stats"] = true, ["Weather"] = false,
                ["Hardware"] = false, ["Storage"] = false, ["Battery"] = false,
                ["Workspace"] = false, ["Today"] = true, ["Notes"] = true, ["Custom"] = true
            };
            return cfg.WidgetOrder != null && cfg.WidgetOrder.SequenceEqual(legacyOrder, StringComparer.OrdinalIgnoreCase) &&
                   cfg.WidgetVisibility != null && cfg.WidgetVisibility.Count == legacyVisibility.Count &&
                   legacyVisibility.All(pair => cfg.WidgetVisibility.TryGetValue(pair.Key, out bool visible) && visible == pair.Value);
        }

        private static DesktopConfig NormalizeConfig(DesktopConfig cfg)
        {
            cfg.ConfigSchemaVersion = CurrentConfigSchemaVersion;
            cfg.ThemeName = string.IsNullOrWhiteSpace(cfg.ThemeName) ? "Ember" : cfg.ThemeName.Trim();
            cfg.AccentColor = string.IsNullOrWhiteSpace(cfg.AccentColor) ? "#FFAD75" : cfg.AccentColor;
            cfg.BackgroundImagePath ??= "";
            cfg.DesktopWallpaperType = string.IsNullOrWhiteSpace(cfg.DesktopWallpaperType) ? "None" : cfg.DesktopWallpaperType;
            cfg.DesktopWallpaperSource ??= "";
            cfg.WorkspaceNames ??= new() { [1] = "WS 1", [2] = "WS 2", [3] = "WS 3" };
            cfg.WorkspaceThemes ??= new();
            cfg.WorkspaceWallpapers ??= new();
            cfg.RecentFolderEmojis ??= new();
            cfg.TrayIconOrder ??= new();
            cfg.HiddenTrayIcons ??= new();
            cfg.AppSnapRules ??= new();
            cfg.WindowRules ??= new();
            cfg.QuickScripts ??= new();
            cfg.Hotkeys ??= new();
            cfg.Reminders ??= new();
            cfg.PinnedClipboardItems ??= new();
            cfg.CustomWidgets ??= new();
            cfg.WidgetVisibility = cfg.WidgetVisibility == null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, bool>(cfg.WidgetVisibility, StringComparer.OrdinalIgnoreCase);
            cfg.WidgetOrder ??= new();
            cfg.WidgetLayoutPresets = cfg.WidgetLayoutPresets == null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, WidgetLayoutPreset>(cfg.WidgetLayoutPresets, StringComparer.OrdinalIgnoreCase);
            cfg.PinnedApps ??= new();
            cfg.DesktopIconPositions ??= new();
            cfg.WorkspaceSnapshots ??= new();
            cfg.TerminalSnippets ??= new();
            cfg.ScratchpadTodos ??= new();
            cfg.DeviceVolumes ??= new();
            cfg.WorkspaceIconPositions ??= new();
            cfg.RecentApps ??= new();
            cfg.RunHistory ??= new();
            cfg.TopBarQuickApps ??= new();
            // JSON can explicitly contain null list entries or null string
            // fields even when model properties have non-null defaults. Keep
            // malformed entries from crashing timers, docks, or settings pages.
            cfg.PinnedApps.RemoveAll(a => a is null || string.IsNullOrWhiteSpace(a.ExecutablePath));
            foreach (var app in cfg.PinnedApps)
            {
                app.Name ??= Path.GetFileNameWithoutExtension(app.ExecutablePath);
                app.Arguments ??= "";
                app.IconPath ??= "";
            }
            cfg.TopBarQuickApps.RemoveAll(a => a is null || string.IsNullOrWhiteSpace(a.ExecutablePath));
            foreach (var app in cfg.TopBarQuickApps)
            {
                app.Name ??= Path.GetFileNameWithoutExtension(app.ExecutablePath);
                app.Arguments ??= "";
                app.IconPath ??= "";
            }
            if (!cfg.DefaultQuickAppsSeeded)
            {
                cfg.DefaultQuickAppsSeeded = true;
            }
            // These built-in apps now have one home in the Start Menu. Remove
            // their former automatically seeded top-bar shortcuts; keep every
            // user-pinned app and all unrelated quick launches.
            cfg.TopBarQuickApps.RemoveAll(a =>
                a.ExecutablePath.Equals("smartde://emoji-folder-icon", StringComparison.OrdinalIgnoreCase) ||
                a.ExecutablePath.Equals("smartde://batch-rename", StringComparison.OrdinalIgnoreCase) ||
                a.ExecutablePath.Equals("smartde://command-palette", StringComparison.OrdinalIgnoreCase));
            cfg.ScheduledTasks ??= new();
            cfg.LastSessionApps ??= new();
            cfg.SavedLayouts ??= new();
            cfg.TextSnippets ??= new() { [";date"] = "{date}", [";uuid"] = "{uuid}", [";sig"] = "Best regards, {user}" };
            cfg.FavoriteApps ??= new();
            cfg.DesktopFences ??= new();
            cfg.DesktopFences.RemoveAll(fence => fence is null);

            cfg.AppSnapRules.RemoveAll(rule => rule is null || string.IsNullOrWhiteSpace(rule.ProcessName));
            foreach (var rule in cfg.AppSnapRules)
                rule.SnapZone = string.IsNullOrWhiteSpace(rule.SnapZone) ? "Left" : rule.SnapZone;

            cfg.WindowRules.RemoveAll(rule => rule is null || string.IsNullOrWhiteSpace(rule.ProcessName));
            foreach (var rule in cfg.WindowRules)
            {
                rule.SnapZone = string.IsNullOrWhiteSpace(rule.SnapZone) ? "None" : rule.SnapZone;
                rule.TargetWorkspace = Math.Max(0, rule.TargetWorkspace);
                if (rule.OpacityPercent <= 0) rule.OpacityPercent = 100;
                else rule.OpacityPercent = Math.Clamp(rule.OpacityPercent, 25, 100);
            }

            cfg.QuickScripts.RemoveAll(script => script is null || string.IsNullOrWhiteSpace(script.Command));
            foreach (var script in cfg.QuickScripts)
            {
                script.Name ??= "Quick Script";
                script.Shell = string.IsNullOrWhiteSpace(script.Shell) ? "PowerShell" : script.Shell;
            }

            cfg.Reminders.RemoveAll(reminder => reminder is null);
            foreach (var reminder in cfg.Reminders)
            {
                reminder.Id = string.IsNullOrWhiteSpace(reminder.Id) ? Guid.NewGuid().ToString("N") : reminder.Id;
                reminder.Title ??= "Reminder";
                reminder.Date = string.IsNullOrWhiteSpace(reminder.Date) ? DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : reminder.Date;
            }

            cfg.CustomWidgets.RemoveAll(widget => widget is null);
            if (cfg.CustomWidgets.Count > 8)
                cfg.CustomWidgets.RemoveRange(8, cfg.CustomWidgets.Count - 8);
            foreach (var widget in cfg.CustomWidgets)
            {
                widget.Id = string.IsNullOrWhiteSpace(widget.Id) ? Guid.NewGuid().ToString("N") : widget.Id;
                widget.Title ??= "Widget";
                widget.Shell = string.Equals(widget.Shell, "Command Prompt", StringComparison.OrdinalIgnoreCase) ? "Command Prompt" : "PowerShell";
                widget.Command ??= "";
                widget.RefreshSeconds = Math.Clamp(widget.RefreshSeconds, 5, 3600);
            }

            cfg.WidgetsPanelDockSide = string.Equals(cfg.WidgetsPanelDockSide, "Left", StringComparison.OrdinalIgnoreCase) ? "Left"
                : string.Equals(cfg.WidgetsPanelDockSide, "Right", StringComparison.OrdinalIgnoreCase) ? "Right" : "None";
            cfg.WidgetsPanelWidth = double.IsFinite(cfg.WidgetsPanelWidth) ? Math.Clamp(cfg.WidgetsPanelWidth, 280, 520) : 365;
            cfg.WidgetsPanelHeight = double.IsFinite(cfg.WidgetsPanelHeight) ? Math.Clamp(cfg.WidgetsPanelHeight, 360, 1400) : 680;
            cfg.WidgetPingTarget = string.IsNullOrWhiteSpace(cfg.WidgetPingTarget) ? "1.1.1.1" : cfg.WidgetPingTarget.Trim();
            cfg.WidgetPingIntervalSeconds = Math.Clamp(cfg.WidgetPingIntervalSeconds, 10, 300);

            string[] widgetKeys = { "Weather", "Focus", "Today", "Notes", "Media", "Stats", "Hardware", "Storage", "Battery", "Workspace", "Custom" };
            var defaultVisibility = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                ["Focus"] = true, ["Media"] = false, ["Stats"] = false, ["Weather"] = true,
                ["Hardware"] = false, ["Storage"] = false, ["Battery"] = false,
                ["Workspace"] = false, ["Today"] = true, ["Notes"] = true, ["Custom"] = false
            };
            foreach (string key in widgetKeys)
                if (!cfg.WidgetVisibility.ContainsKey(key)) cfg.WidgetVisibility[key] = defaultVisibility[key];
            cfg.WidgetOrder = cfg.WidgetOrder.Where(key => widgetKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (string key in widgetKeys)
                if (!cfg.WidgetOrder.Contains(key, StringComparer.OrdinalIgnoreCase)) cfg.WidgetOrder.Add(key);
            foreach (string name in cfg.WidgetLayoutPresets.Keys.ToList())
            {
                var preset = cfg.WidgetLayoutPresets[name];
                if (string.IsNullOrWhiteSpace(name) || preset is null)
                {
                    cfg.WidgetLayoutPresets.Remove(name);
                    continue;
                }
                preset.Order ??= new();
                preset.Visibility ??= new(StringComparer.OrdinalIgnoreCase);
                preset.Order = preset.Order.Where(key => widgetKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (string key in widgetKeys)
                    if (!preset.Order.Contains(key, StringComparer.OrdinalIgnoreCase)) preset.Order.Add(key);
                foreach (string key in widgetKeys)
                    if (!preset.Visibility.ContainsKey(key)) preset.Visibility[key] = cfg.WidgetVisibility[key];
            }

            cfg.WorkspaceSnapshots.RemoveAll(snapshot => snapshot is null);
            foreach (var snapshot in cfg.WorkspaceSnapshots)
            {
                snapshot.Name = string.IsNullOrWhiteSpace(snapshot.Name) ? "Layout" : snapshot.Name;
                snapshot.Windows ??= new();
                snapshot.Windows.RemoveAll(window => window is null);
                foreach (var window in snapshot.Windows)
                {
                    window.ProcessName ??= "";
                    window.ExecutablePath ??= "";
                }
            }

            cfg.SavedLayouts.RemoveAll(layout => layout is null);
            foreach (var layout in cfg.SavedLayouts)
            {
                layout.Name = string.IsNullOrWhiteSpace(layout.Name) ? "Layout" : layout.Name;
                layout.Windows ??= new();
                layout.Windows.RemoveAll(window => window is null);
                foreach (var window in layout.Windows)
                {
                    window.ProcessName ??= "";
                    window.ExecutablePath ??= "";
                }
            }

            cfg.ScheduledTasks.RemoveAll(task => task is null);
            if (cfg.ScheduledTasks.Count > 32)
                cfg.ScheduledTasks.RemoveRange(32, cfg.ScheduledTasks.Count - 32);
            foreach (var task in cfg.ScheduledTasks)
            {
                task.TimeHHmm = NormalizeScheduledTime(task.TimeHHmm);
                task.Command ??= "";
                task.LastRunDate ??= "";
            }

            cfg.ScratchpadTodos.RemoveAll(todo => todo is null);
            foreach (var todo in cfg.ScratchpadTodos)
                todo.Text ??= "";

            cfg.Hotkeys ??= new();
            cfg.Hotkeys.StartSearch ??= "Alt+Space";
            cfg.Hotkeys.Terminal ??= "Ctrl+`";
            cfg.Hotkeys.QuickSettings ??= "Alt+Q";
            cfg.Hotkeys.WindowSwitcher ??= "Alt+W";
            cfg.Hotkeys.Clipboard ??= "Ctrl+Shift+V";
            cfg.Hotkeys.ColorPicker ??= "Ctrl+Shift+C";
            cfg.Hotkeys.AlwaysOnTop ??= "Ctrl+Shift+T";
            cfg.Hotkeys.AutoTile ??= "Alt+T";
            cfg.Hotkeys.RunDialog ??= "Win+R";

            foreach (string path in cfg.DesktopIconPositions.Where(pair => pair.Value is null).Select(pair => pair.Key).ToList())
                cfg.DesktopIconPositions.Remove(path);
            foreach (int workspace in cfg.WorkspaceIconPositions.Keys.ToList())
            {
                var positions = cfg.WorkspaceIconPositions[workspace];
                if (positions is null)
                {
                    cfg.WorkspaceIconPositions[workspace] = new();
                    continue;
                }
                foreach (string path in positions.Where(pair => pair.Value is null).Select(pair => pair.Key).ToList())
                    positions.Remove(path);
            }

            cfg.FileManagerBookmarks ??= new();
            cfg.FileManagerBookmarks.RemoveAll(string.IsNullOrWhiteSpace);
            cfg.FileManagerSessionTabs ??= new();
            cfg.FileManagerSessionTabs.RemoveAll(string.IsNullOrWhiteSpace);
            cfg.FileManagerTags = cfg.FileManagerTags == null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(cfg.FileManagerTags, StringComparer.OrdinalIgnoreCase);
            cfg.FileManagerNetworkPaths ??= new();
            cfg.FileManagerTabWorkspaces = cfg.FileManagerTabWorkspaces == null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, List<string>>(cfg.FileManagerTabWorkspaces, StringComparer.OrdinalIgnoreCase);
            cfg.FileManagerSmartSearches = cfg.FileManagerSmartSearches == null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(cfg.FileManagerSmartSearches, StringComparer.OrdinalIgnoreCase);
            if (cfg.FileManagerSmartSearches.Count == 0)
            {
                cfg.FileManagerSmartSearches["Large Files (>100 MB)"] = "size>100mb";
                cfg.FileManagerSmartSearches["Recent (7 days)"] = "days<=7";
                cfg.FileManagerSmartSearches["Images"] = "ext:png,jpg,jpeg,webp,gif,bmp";
                cfg.FileManagerSmartSearches["Videos"] = "ext:mp4,mkv,avi,mov,webm";
                cfg.FileManagerSmartSearches["Docs & PDFs"] = "ext:pdf,doc,docx,txt,md";
            }
            cfg.FileManagerFolderEmojis = cfg.FileManagerFolderEmojis == null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(cfg.FileManagerFolderEmojis, StringComparer.OrdinalIgnoreCase);
            cfg.TerminalFontSize = double.IsFinite(cfg.TerminalFontSize) ? Math.Clamp(cfg.TerminalFontSize, 8, 36) : 13;
            cfg.StickyNoteFontSize = double.IsFinite(cfg.StickyNoteFontSize) ? Math.Clamp(cfg.StickyNoteFontSize, 8, 36) : 12.5;
            foreach (var fence in cfg.DesktopFences)
            {
                fence.IconPaths ??= new();
                if (string.IsNullOrWhiteSpace(fence.Id)) fence.Id = Guid.NewGuid().ToString("N");
                if (string.IsNullOrWhiteSpace(fence.Title)) fence.Title = "Fence";
                if (!double.IsFinite(fence.X)) fence.X = 120;
                if (!double.IsFinite(fence.Y)) fence.Y = 120;
                if (!double.IsFinite(fence.Width) || fence.Width < 120) fence.Width = 340;
                if (!double.IsFinite(fence.Height) || fence.Height < 90) fence.Height = 230;
            }
            return cfg;
        }

        internal static string NormalizeScheduledTime(string? time)
        {
            if (TimeOnly.TryParseExact(time?.Trim(), "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed) ||
                TimeOnly.TryParseExact(time?.Trim(), "H:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out parsed))
                return parsed.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            return "09:00";
        }

        private sealed class FileManagerStateSnapshot
        {
            public List<string>? Bookmarks { get; set; }
            public Dictionary<string, string>? Tags { get; set; }
            public Dictionary<string, List<string>>? TabWorkspaces { get; set; }
            public Dictionary<string, string>? SmartSearches { get; set; }
            public Dictionary<string, string>? FolderEmojis { get; set; }
            public List<string>? NetworkPaths { get; set; }
            public List<string>? SessionTabs { get; set; }
        }

        private static void SyncFileManagerStateOnLoad()
        {
            lock (_saveLock)
            {
                if (File.Exists(FileManagerStatePath))
                    MergeLatestFileManagerStateIfChangedLocked(force: true);
                else
                    WriteFileManagerStateLocked();
            }
        }

        /// <summary>Reloads filemanager_state.json if another Smart DE process updated it.</summary>
        public static bool ReloadFileManagerStateIfChanged()
        {
            lock (_saveLock)
            {
                return MergeLatestFileManagerStateIfChangedLocked(force: false);
            }
        }

        private static bool MergeLatestFileManagerStateIfChangedLocked(bool force = false)
        {
            try
            {
                if (!File.Exists(FileManagerStatePath)) return false;
                var writeUtc = File.GetLastWriteTimeUtc(FileManagerStatePath);
                if (!force && writeUtc <= _lastFmStateWriteUtc) return false;
                string json = File.ReadAllText(FileManagerStatePath);
                var snap = JsonSerializer.Deserialize<FileManagerStateSnapshot>(json, JsonOptions);
                if (snap == null) return false;

                if (snap.Bookmarks != null)
                {
                    Current.FileManagerBookmarks = snap.Bookmarks;
                    Current.FileManagerBookmarks.RemoveAll(string.IsNullOrWhiteSpace);
                }
                if (snap.Tags != null) Current.FileManagerTags = new Dictionary<string, string>(snap.Tags, StringComparer.OrdinalIgnoreCase);
                if (snap.TabWorkspaces != null) Current.FileManagerTabWorkspaces = new Dictionary<string, List<string>>(snap.TabWorkspaces, StringComparer.OrdinalIgnoreCase);
                if (snap.SmartSearches != null && snap.SmartSearches.Count > 0)
                    Current.FileManagerSmartSearches = new Dictionary<string, string>(snap.SmartSearches, StringComparer.OrdinalIgnoreCase);
                if (snap.FolderEmojis != null) Current.FileManagerFolderEmojis = new Dictionary<string, string>(snap.FolderEmojis, StringComparer.OrdinalIgnoreCase);
                if (snap.NetworkPaths != null) Current.FileManagerNetworkPaths = snap.NetworkPaths;
                if (snap.SessionTabs != null) Current.FileManagerSessionTabs = snap.SessionTabs;
                _lastFmStateWriteUtc = writeUtc;
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Write($"Config: FileManager state reload failed ({ex.GetType().Name}: {ex.Message}).");
                return false;
            }
        }

        private static bool WriteFileManagerStateLocked()
        {
            string tmpPath = $"{FileManagerStatePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(ConfigDir);
                var snap = new FileManagerStateSnapshot
                {
                    Bookmarks = Current.FileManagerBookmarks,
                    Tags = Current.FileManagerTags,
                    TabWorkspaces = Current.FileManagerTabWorkspaces,
                    SmartSearches = Current.FileManagerSmartSearches,
                    FolderEmojis = Current.FileManagerFolderEmojis,
                    NetworkPaths = Current.FileManagerNetworkPaths,
                    SessionTabs = Current.FileManagerSessionTabs
                };
                string json = JsonSerializer.Serialize(snap, JsonOptions);
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, FileManagerStatePath, overwrite: true);
                _lastFmStateWriteUtc = File.GetLastWriteTimeUtc(FileManagerStatePath);
                LastSaveError = null;
                return true;
            }
            catch (Exception ex)
            {
                LastSaveError = ex.Message;
                AppLog.Write($"Config: FileManager state save failed ({ex.GetType().Name}: {ex.Message}).");
                return false;
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }

        /// <summary>Atomically persists File Manager tags, presets, bookmarks, emojis, and smart searches
        /// to a dedicated file so standalone File Manager and shell processes never overwrite each other.</summary>
        public static bool SaveFileManagerState()
        {
            lock (_saveLock)
            {
                bool fmOk = WriteFileManagerStateLocked();
                // Mirror into config.json when writable so legacy readers/exports stay in sync.
                if (!IsReadOnlyDueToNewerVersion)
                    Save();
                return fmOk;
            }
        }

        private static DesktopConfig CreateDefaultConfig()
        {
            var cfg = new DesktopConfig
            {
                ThemeName = "Ember",
                AccentColor = "#FFAD75",
                TransparencyPercent = 15,
                ShowDesktopIcons = true,
                PinnedApps = new List<PinnedApp>
                {
                    new() { Name = "File Explorer", ExecutablePath = "explorer.exe" },
                    new() { Name = "Microsoft Edge", ExecutablePath = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe" },
                    new() { Name = "Windows Terminal", ExecutablePath = "wt.exe" },
                    new() { Name = "Notepad", ExecutablePath = "notepad.exe" },
                    new() { Name = "Settings", ExecutablePath = "ms-settings:" }
                }
            };
            return cfg;
        }
    }
}
