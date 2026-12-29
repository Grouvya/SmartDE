using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace AniviaKM180Light;

public sealed class AppConfig
{
    [JsonPropertyName("desired_on")]
    public bool DesiredOn { get; set; } = true;

    [JsonPropertyName("keep_on")]
    public bool KeepOn { get; set; } = false;

    [JsonPropertyName("minimize_to_tray")]
    public bool MinimizeToTray { get; set; } = true;

    [JsonPropertyName("turn_on_startup")]
    public bool TurnOnStartup { get; set; } = false;

    [JsonPropertyName("poll_interval_ms")]
    public int PollIntervalMs { get; set; } = 500;

    [JsonPropertyName("updated_at")]
    public double UpdatedAt { get; set; }
}

public static class ConfigManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "AniviaKM180Light";

    public static string ConfigDir { get; } = Path.Combine(
        GetOriginalRoamingAppData(),
        "AniviaKM180Light");

    private static string GetOriginalRoamingAppData()
    {
        string? original = Environment.GetEnvironmentVariable("SMARTDE_ORIGINAL_ROAMING_APPDATA");
        return !string.IsNullOrWhiteSpace(original) && Directory.Exists(original)
            ? original
            : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    }

    public static string ConfigFilePath { get; } = Path.Combine(ConfigDir, "config.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigFilePath))
            {
                string raw = File.ReadAllText(ConfigFilePath);
                AppConfig? cfg = JsonSerializer.Deserialize<AppConfig>(raw, JsonOptions);
                if (cfg is not null)
                {
                    cfg.PollIntervalMs = Math.Clamp(cfg.PollIntervalMs, 200, 5000);
                    return cfg;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupt or locked config.
        }

        return new AppConfig();
    }

    public static void Save(AppConfig config)
    {
        config.PollIntervalMs = Math.Clamp(config.PollIntervalMs, 200, 5000);
        config.UpdatedAt = Math.Round(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0, 3);

        try
        {
            Directory.CreateDirectory(ConfigDir);
            string raw = JsonSerializer.Serialize(config, JsonOptions) + Environment.NewLine;
            string tempPath = Path.Combine(ConfigDir, $".config-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(tempPath, raw);
                File.Move(tempPath, ConfigFilePath, overwrite: true);
            }
            catch
            {
                try { File.Delete(tempPath); } catch { /* ignore */ }
                try { File.WriteAllText(ConfigFilePath, raw); } catch { /* ignore locked/inaccessible config */ }
            }
        }
        catch
        {
            // Never crash host process if config directory or file is temporarily locked/read-only.
        }
    }

    public static bool IsAutostartEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            object? val = key?.GetValue(RunValueName);
            return val is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    public static (bool Ok, string Message) SetAutostart(bool enabled)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                return (false, "Could not open Windows Startup registry key.");
            }

            if (!enabled)
            {
                if (key.GetValue(RunValueName) is not null)
                {
                    key.DeleteValue(RunValueName, throwOnMissingValue: false);
                }
                return (true, "Startup entry removed.");
            }

            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return (false, "Could not determine application executable path.");
            }

            key.SetValue(RunValueName, $"\"{exePath}\" --startup", RegistryValueKind.String);
            return (true, "Enabled automatic startup at Windows login.");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to update startup setting: {ex.Message}");
        }
    }
}
