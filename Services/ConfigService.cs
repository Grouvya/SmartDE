using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    public static class ConfigService
    {
        private static readonly string ConfigDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GrouvyaDesktop");

        private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");

        public static DesktopConfig Current { get; private set; } = new();

        public static void Load()
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                if (File.Exists(ConfigPath))
                {
                    var json = File.ReadAllText(ConfigPath);
                    var loaded = JsonSerializer.Deserialize<DesktopConfig>(json);
                    if (loaded != null)
                    {
                        Current = NormalizeConfig(loaded);
                        return;
                    }
                }
            }
            catch { }

            Current = CreateDefaultConfig();
            Save();
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(ConfigDir);
                var json = JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(ConfigPath, json);
            }
            catch { }
        }

        public static void ExportToFile(string path)
        {
            var json = JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
        }

        public static bool ImportFromFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                var json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<DesktopConfig>(json);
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
            cfg.TextSnippets ??= new() { [";date"] = "{date}", [";uuid"] = "{uuid}", [";sig"] = "Best regards, {user}" };
            cfg.FavoriteApps ??= new();
            return cfg;
        }

        private static DesktopConfig CreateDefaultConfig()
        {
            var cfg = new DesktopConfig
            {
                ThemeName = "Dark",
                AccentColor = "#6200ea",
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
