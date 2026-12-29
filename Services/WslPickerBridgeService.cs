using System;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Watches %APPDATA%\GrouvyaDesktop\wsl_picker\ for file/folder picker requests
    /// sent by smartde-wsl-connector (pick-file / pick-folder), opens a native Windows
    /// dialog on the UI thread, and writes the translated Linux path back as *.resp.json.
    /// </summary>
    public static class WslPickerBridgeService
    {
        private static readonly Regex SafeIdRegex = new(@"^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
        private static readonly SemaphoreSlim HandlerLock = new(1, 1);
        private static FileSystemWatcher? _watcher;

        private static string PickerDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GrouvyaDesktop", "wsl_picker");

        public static void Start()
        {
            if (_watcher != null) return;
            try
            {
                Directory.CreateDirectory(PickerDir);
                _watcher = new FileSystemWatcher(PickerDir, "*.req.json")
                {
                    EnableRaisingEvents = true,
                    IncludeSubdirectories = false
                };
                _watcher.Created += (_, e) => _ = Task.Run(() => HandleRequestFileAsync(e.FullPath));
                _watcher.Renamed += (_, e) => _ = Task.Run(() => HandleRequestFileAsync(e.FullPath));
            }
            catch (Exception ex)
            {
                AppLog.Write($"WslPickerBridge start failed: {ex.Message}");
            }
        }

        public static void Stop()
        {
            if (_watcher == null) return;
            try
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
            }
            catch { }
            _watcher = null;
        }

        private static string ToLinuxPath(string winPath, string distro)
        {
            if (string.IsNullOrWhiteSpace(winPath)) return "";
            if (winPath.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase) ||
                winPath.StartsWith(@"\\wsl$\", StringComparison.OrdinalIgnoreCase))
            {
                int prefixLen = winPath.StartsWith(@"\\wsl.localhost\", StringComparison.OrdinalIgnoreCase) ? 16 : 7;
                string rest = winPath.Substring(prefixLen);
                int slash = rest.IndexOf('\\');
                return slash >= 0 ? rest.Substring(slash).Replace('\\', '/') : "/";
            }
            if (winPath.Length >= 2 && char.IsLetter(winPath[0]) && winPath[1] == ':')
            {
                char drv = char.ToLowerInvariant(winPath[0]);
                string rest = winPath.Substring(2).Replace('\\', '/');
                return $"/mnt/{drv}{(rest.StartsWith("/") ? rest : "/" + rest)}";
            }
            return winPath.Replace('\\', '/');
        }

        private static void WriteResponseAtomic(string id, string linuxPath)
        {
            if (!SafeIdRegex.IsMatch(id)) return;
            string tmpPath = Path.Combine(PickerDir, $"{id}.resp.tmp");
            string respPath = Path.Combine(PickerDir, $"{id}.resp.json");
            File.WriteAllText(tmpPath, JsonSerializer.Serialize(new { id, path = linuxPath }));
            File.Move(tmpPath, respPath, overwrite: true);
        }

        private static async Task HandleRequestFileAsync(string reqPath)
        {
            await HandlerLock.WaitAsync().ConfigureAwait(false);
            string id = "";
            try
            {
                string? json = null;
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    if (!File.Exists(reqPath)) return;
                    try
                    {
                        json = File.ReadAllText(reqPath);
                        if (!string.IsNullOrWhiteSpace(json)) break;
                    }
                    catch (IOException) { }
                    await Task.Delay(40).ConfigureAwait(false);
                }
                if (string.IsNullOrWhiteSpace(json)) return;
                try { File.Delete(reqPath); } catch { }

                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                string kind = root.TryGetProperty("kind", out var kEl) ? kEl.GetString() ?? "file" : "file";
                string title = root.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "";
                string distro = root.TryGetProperty("distro", out var dEl) ? dEl.GetString() ?? "" : "";
                if (!SafeIdRegex.IsMatch(id))
                {
                    AppLog.Write($"WslPickerBridge rejected invalid request id.");
                    return;
                }

                string selected = "";
                var app = Application.Current;
                if (app != null)
                {
                    app.Dispatcher.Invoke(() =>
                    {
                        if (string.Equals(kind, "folder", StringComparison.OrdinalIgnoreCase))
                        {
                            var dlg = new OpenFolderDialog
                            {
                                Title = string.IsNullOrWhiteSpace(title) ? "Select Folder (WSL)" : title
                            };
                            if (dlg.ShowDialog() == true)
                                selected = dlg.FolderName;
                        }
                        else
                        {
                            var dlg = new OpenFileDialog
                            {
                                Title = string.IsNullOrWhiteSpace(title) ? "Select File (WSL)" : title
                            };
                            if (dlg.ShowDialog() == true)
                                selected = dlg.FileName;
                        }
                    });
                }

                string linuxPath = ToLinuxPath(selected, distro);
                WriteResponseAtomic(id, linuxPath);
            }
            catch (Exception ex)
            {
                AppLog.Write($"WslPickerBridge request failed: {ex.Message}");
                if (!string.IsNullOrWhiteSpace(id))
                {
                    try { WriteResponseAtomic(id, ""); } catch { }
                }
            }
            finally
            {
                HandlerLock.Release();
            }
        }
    }
}
