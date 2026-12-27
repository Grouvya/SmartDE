using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    public static class ConfigService
    {
        private static readonly string ConfigDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GrouvyaDesktop");

        private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
        };

        public static DesktopConfig Current { get; private set; } = new();

        public static void Load()
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                if (File.Exists(ConfigPath))
                {
                    var json = File.ReadAllText(ConfigPath);
                    var loaded = JsonSerializer.Deserialize<DesktopConfig>(json, JsonOptions);
                    if (loaded != null)
                    {
                        Current = NormalizeConfig(loaded);
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                // 19.9.2: a corrupt config used to fall back to factory
                // defaults SILENTLY, and the Save() below then overwrote
                // the file — every setting, pin, fence and layout gone
                // with no trace of why. Now the failure is logged and
                // the bad file is preserved as config.json.bad so the
                // settings are recoverable by hand.
                AppLog.Write($"Config: LOAD FAILED ({ex.GetType().Name}: {ex.Message}) — falling back to defaults; original preserved as config.json.bad.");
                try { if (File.Exists(ConfigPath)) File.Copy(ConfigPath, ConfigPath + ".bad", overwrite: true); } catch { }
            }

            Current = CreateDefaultConfig();
            Save();
        }

        private static readonly object _saveLock = new();

        public static void Save()
        {
            lock (_saveLock)
            {
                try
                {
                    Directory.CreateDirectory(ConfigDir);
                    var json = JsonSerializer.Serialize(Current, JsonOptions);
                    // Atomic swap (19.8.7 sweep): write to a temp file, then move it
                    // over config.json. Save() runs on every settings change, and a
                    // process kill mid-write previously truncated config.json —
                    // the next Load() then fell back to factory defaults and every
                    // setting, pin and layout was lost.
                    string tmpPath = ConfigPath + ".tmp";
                    File.WriteAllText(tmpPath, json);
                    File.Move(tmpPath, ConfigPath, overwrite: true);
                }
                catch (Exception ex)
                {
                    // 19.9.2: a failed save (disk full, AV lock) used to be
                    // invisible — the setting appeared to change and was
                    // gone after restart. Log it (AppLog can never throw,
                    // so this adds no new failure path).
                    AppLog.Write($"Config: SAVE FAILED ({ex.GetType().Name}: {ex.Message}).");
                }
            }
        }

        public static void ExportToFile(string path)
        {
            var json = JsonSerializer.Serialize(Current, JsonOptions);
            File.WriteAllText(path, json);
        }

        public static void ResetToDefaults()
        {
            Current = NormalizeConfig(CreateDefaultConfig());
            Save();
        }

        public static bool ImportFromFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<DesktopConfig>(json, JsonOptions);
                if (loaded == null) return false;
                Current = NormalizeConfig(loaded);
                Save();
                return true;
            }
            catch { return false; }
        }

        private static DesktopConfig NormalizeConfig(DesktopConfig cfg)
        {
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
            cfg.ScheduledTasks ??= new();
            cfg.LastSessionApps ??= new();
            cfg.SavedLayouts ??= new();
            cfg.TextSnippets ??= new() { [";date"] = "{date}", [";uuid"] = "{uuid}", [";sig"] = "Best regards, {user}" };
            cfg.FavoriteApps ??= new();
            cfg.DesktopFences ??= new();
            cfg.FileManagerBookmarks ??= new();
            cfg.FileManagerSessionTabs ??= new();
            cfg.FileManagerTags ??= new();
            cfg.FileManagerNetworkPaths ??= new();
            cfg.FileManagerTabWorkspaces ??= new();
            cfg.FileManagerSmartSearches ??= new();
            if (cfg.FileManagerSmartSearches.Count == 0)
            {
                cfg.FileManagerSmartSearches["Large Files (>100 MB)"] = "size>100mb";
                cfg.FileManagerSmartSearches["Recent (7 days)"] = "days<=7";
                cfg.FileManagerSmartSearches["Images"] = "ext:png,jpg,jpeg,webp,gif,bmp";
                cfg.FileManagerSmartSearches["Videos"] = "ext:mp4,mkv,avi,mov,webm";
                cfg.FileManagerSmartSearches["Docs & PDFs"] = "ext:pdf,doc,docx,txt,md";
            }
            cfg.FileManagerFolderEmojis ??= new();
            foreach (var fence in cfg.DesktopFences)
            {
                fence.IconPaths ??= new();
                if (string.IsNullOrWhiteSpace(fence.Id)) fence.Id = Guid.NewGuid().ToString("N");
                if (string.IsNullOrWhiteSpace(fence.Title)) fence.Title = "Fence";
                if (fence.Width < 120) fence.Width = 340;
                if (fence.Height < 90) fence.Height = 230;
            }
            return cfg;
        }

        private static DesktopConfig CreateDefaultConfig()
        {
            var cfg = new DesktopConfig
            {
                ThemeName = "Slate Bento",
                AccentColor = "#7B74D4",
                TransparencyPercent = 15,
                ReplaceWindowsTaskbar = true,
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
