using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace GrouvyaDesktop.Services
{
    public static class UpdateCheckerService
    {
        private static readonly HttpClient ApiHttp = CreateClient(TimeSpan.FromSeconds(8));
        private static readonly HttpClient DownloadHttp = CreateClient(TimeSpan.FromMinutes(3));

        private static HttpClient CreateClient(TimeSpan timeout)
        {
            var c = new HttpClient { Timeout = timeout };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("SmartDE-Updater/1.0");
            return c;
        }

        public static string? LatestSetupDownloadUrl { get; private set; }

        public static async Task<(bool UpdateAvailable, string LatestTag, string ReleaseUrl, string? Error)> CheckForUpdateAsync()
        {
            try
            {
                // Include alpha/pre-releases by querying the newest release entry
                string json = await ApiHttp.GetStringAsync("https://api.github.com/repos/Grouvya/SmartDE/releases?per_page=1");
                using var doc = JsonDocument.Parse(json);
                JsonElement rel = doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0
                    ? doc.RootElement[0]
                    : doc.RootElement;

                string tag = rel.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
                string url = rel.TryGetProperty("html_url", out var u) ? (u.GetString() ?? "https://github.com/Grouvya/SmartDE/releases") : "https://github.com/Grouvya/SmartDE/releases";

                LatestSetupDownloadUrl = null;
                if (rel.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var an) ? (an.GetString() ?? "") : "";
                        if (name.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase) &&
                            asset.TryGetProperty("browser_download_url", out var dl))
                        {
                            LatestSetupDownloadUrl = dl.GetString();
                            break;
                        }
                    }
                }

                var currentVer = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
                string cleanTag = tag.TrimStart('v', 'V');
                int dashIdx = cleanTag.IndexOf('-');
                if (dashIdx >= 0) cleanTag = cleanTag[..dashIdx];
                if (Version.TryParse(cleanTag, out var latestVer))
                {
                    var cur3 = new Version(currentVer.Major, currentVer.Minor, Math.Max(0, currentVer.Build));
                    return (latestVer > cur3, tag, url, null);
                }
                return (false, tag, url, null);
            }
            catch (Exception ex)
            {
                return (false, "", "https://github.com/Grouvya/SmartDE/releases", ex.Message);
            }
        }

        public static async Task<bool> DownloadAndLaunchInstallerAsync(string assetUrl)
        {
            try
            {
                byte[] bytes = await DownloadHttp.GetByteArrayAsync(assetUrl);
                string dest = Path.Combine(Path.GetTempPath(), $"SmartDE-Update-{DateTime.Now:yyyyMMddHHmmss}-Setup.exe");
                await File.WriteAllBytesAsync(dest, bytes);
                using var _ = Process.Start(new ProcessStartInfo(dest) { UseShellExecute = true });
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
