using System;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace GrouvyaDesktop.Services
{
    public static class UpdateCheckerService
    {
        public static async Task<(bool UpdateAvailable, string LatestTag, string ReleaseUrl, string? Error)> CheckForUpdateAsync()
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("SmartDE-Updater/1.0");
                string json = await http.GetStringAsync("https://api.github.com/repos/Grouvya/SmartDE/releases/latest");
                using var doc = JsonDocument.Parse(json);
                string tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
                string url = doc.RootElement.TryGetProperty("html_url", out var u) ? (u.GetString() ?? "https://github.com/Grouvya/SmartDE/releases") : "https://github.com/Grouvya/SmartDE/releases";

                var currentVer = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
                string cleanTag = tag.TrimStart('v', 'V');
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
    }
}
