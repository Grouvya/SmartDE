using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GrouvyaDesktop.Services
{
    /// <summary>Watches running distros for low disk, high memory, and an old backup. Stopped distros are left asleep.</summary>
    public static class WslConnectorWatchService
    {
        private static Timer? _timer;
        private static int _busy;
        private static readonly Dictionary<string, DateTime> LastNotice = new(StringComparer.OrdinalIgnoreCase);

        public static void Start()
        {
            if (_timer != null) return;
            _timer = new Timer(_ => Tick(), null, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10));
        }

        public static void Stop()
        {
            try { _timer?.Dispose(); } catch { }
            _timer = null;
        }

        private static void Tick()
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) return;
            _ = Task.Run(() =>
            {
                try
                {
                    if (!ConfigService.Current.EnableWslDesktopIntegration) return;
                    var stamps = WslService.ReadBackupStamps();
                    foreach (var distro in WslService.GetRunningDistros())
                    {
                        if (distro.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)) continue;
                        CheckDistro(distro, stamps);
                    }
                }
                catch (Exception ex) { AppLog.Write($"WSL watch failed: {ex.GetType().Name}"); }
                finally { Interlocked.Exchange(ref _busy, 0); }
            });
        }

        private static void CheckDistro(string distro, Dictionary<string, DateTime> stamps)
        {
            var metrics = WslService.QueryConnectorFast(distro, "metrics");
            if (metrics.Ok)
            {
                try
                {
                    using var doc = JsonDocument.Parse(metrics.Json);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("disk", out var disk) &&
                        disk.TryGetProperty("free_gb", out var free) &&
                        free.TryGetDouble(out double freeGb) && freeGb >= 0 && freeGb < 2)
                        Notice(distro + ":disk", "WSL", $"{distro} is low on disk", $"{freeGb:0.0} GB free.");
                    if (root.TryGetProperty("memory", out var mem) &&
                        mem.TryGetProperty("used_percent", out var usedEl) &&
                        usedEl.TryGetDouble(out double used) && used >= 90)
                        Notice(distro + ":mem", "WSL", $"{distro} memory is high", $"{used:0}% used.");
                }
                catch { }
            }

            bool missing = !stamps.TryGetValue(distro, out var when);
            if (missing || DateTime.UtcNow - when > TimeSpan.FromDays(14))
            {
                string age = missing ? "No Smart DE export is recorded yet." : $"Last export was {when:yyyy-MM-dd}.";
                Notice(distro + ":backup", "WSL", $"Back up {distro}", age);
            }
        }

        private static void Notice(string key, string app, string title, string body)
        {
            lock (LastNotice)
            {
                if (LastNotice.TryGetValue(key, out var last) && DateTime.UtcNow - last < TimeSpan.FromHours(12))
                    return;
                LastNotice[key] = DateTime.UtcNow;
            }
            NotificationService.AddToast(app, title, body);
        }
    }
}
