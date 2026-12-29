using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace EmojiFolderIcon.Core
{
    public enum OnlineIconSource
    {
        All,
        ProgramsAndApps,
        SocialAndBrands,
        Iconify,
        DashboardIcons,
        SelfhstIcons,
        GilbarbaraLogos,
        Svgl,
        Devicon,
        SimpleIcons,
        OpenMoji,
        BootstrapIcons,
        Lucide,
        WikimediaCommons
    }

    public sealed record OnlineIconResult(
        string Id,
        string Prefix,
        string Name,
        string SourceName = "Iconify",
        string? DirectSvgUrl = null);

    /// <summary>
    /// Searches and downloads SVG icons across multiple public icon databases
    /// (Iconify 150+ sets, Devicon, OpenMoji, and Wikimedia Commons) with local caching
    /// and rate-limit retry handling.
    /// </summary>
    public sealed class OnlineIconService
    {
        private const int MaximumRemoteIconResponseBytes = 16 * 1024 * 1024;
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("EmojiFolderIcon/2.6 (https://github.com/Grouvya/EmojiFolderIcon)");
            return client;
        }

        private readonly string _cacheDirectory;

        public OnlineIconService()
            : this(Path.Combine(
                GetOriginalLocalAppData(),
                "EmojiFolderIcon",
                "online-cache"))
        {
        }

        private static string GetOriginalLocalAppData()
        {
            string? original = Environment.GetEnvironmentVariable("SMARTDE_ORIGINAL_LOCAL_APPDATA");
            return !string.IsNullOrWhiteSpace(original) && Directory.Exists(original)
                ? original
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }

        public OnlineIconService(string cacheDirectory)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
            _cacheDirectory = cacheDirectory;
        }

        public Task<IReadOnlyList<OnlineIconResult>> SearchAsync(
            string query, int limit = 48, CancellationToken cancellationToken = default)
            => SearchAsync(query, OnlineIconSource.All, limit, cancellationToken);

        public async Task<IReadOnlyList<OnlineIconResult>> SearchAsync(
            string query, OnlineIconSource source, int limit = 240, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query))
                return Array.Empty<OnlineIconResult>();

            limit = Math.Clamp(limit, 1, 500);
            string normalized = query.Trim();
            Directory.CreateDirectory(_cacheDirectory);

            var tasks = new List<Task<IReadOnlyList<OnlineIconResult>>>();
            switch (source)
            {
                case OnlineIconSource.ProgramsAndApps:
                    tasks.Add(SearchDashboardIconsAsync(normalized, Math.Min(150, limit), cancellationToken));
                    tasks.Add(SearchSelfhstIconsAsync(normalized, Math.Min(150, limit), cancellationToken));
                    tasks.Add(SearchIconifyAsync(normalized, "arcticons,vscode-icons,skill-icons", Math.Min(150, limit), cancellationToken));
                    break;
                case OnlineIconSource.SocialAndBrands:
                    tasks.Add(SearchIconifyAsync(normalized, "logos,fa6-brands,cib,bxl,simple-icons,skill-icons", Math.Min(150, limit), cancellationToken));
                    tasks.Add(SearchGilbarbaraLogosAsync(normalized, Math.Min(120, limit), cancellationToken));
                    tasks.Add(SearchSimpleIconsAsync(normalized, Math.Min(120, limit), cancellationToken));
                    tasks.Add(SearchSvglAsync(normalized, Math.Min(60, limit), cancellationToken));
                    break;
                case OnlineIconSource.Iconify:
                    tasks.Add(SearchIconifyAsync(normalized, null, Math.Min(250, limit), cancellationToken));
                    break;
                case OnlineIconSource.DashboardIcons:
                    tasks.Add(SearchDashboardIconsAsync(normalized, limit, cancellationToken));
                    break;
                case OnlineIconSource.SelfhstIcons:
                    tasks.Add(SearchSelfhstIconsAsync(normalized, limit, cancellationToken));
                    break;
                case OnlineIconSource.GilbarbaraLogos:
                    tasks.Add(SearchGilbarbaraLogosAsync(normalized, limit, cancellationToken));
                    break;
                case OnlineIconSource.Svgl:
                    tasks.Add(SearchSvglAsync(normalized, limit, cancellationToken));
                    break;
                case OnlineIconSource.Devicon:
                    tasks.Add(SearchDeviconAsync(normalized, limit, cancellationToken));
                    break;
                case OnlineIconSource.SimpleIcons:
                    tasks.Add(SearchSimpleIconsAsync(normalized, limit, cancellationToken));
                    break;
                case OnlineIconSource.OpenMoji:
                    tasks.Add(SearchOpenMojiAsync(normalized, limit, cancellationToken));
                    break;
                case OnlineIconSource.BootstrapIcons:
                    tasks.Add(SearchBootstrapAsync(normalized, limit, cancellationToken));
                    break;
                case OnlineIconSource.Lucide:
                    tasks.Add(SearchLucideAsync(normalized, limit, cancellationToken));
                    break;
                case OnlineIconSource.WikimediaCommons:
                    tasks.Add(SearchWikimediaAsync(normalized, Math.Min(50, limit), cancellationToken));
                    break;
                default: // All
                    tasks.Add(SearchDashboardIconsAsync(normalized, 60, cancellationToken));
                    tasks.Add(SearchSelfhstIconsAsync(normalized, 50, cancellationToken));
                    tasks.Add(SearchGilbarbaraLogosAsync(normalized, 50, cancellationToken));
                    tasks.Add(SearchIconifyAsync(normalized, null, 120, cancellationToken));
                    tasks.Add(SearchSvglAsync(normalized, 30, cancellationToken));
                    tasks.Add(SearchSimpleIconsAsync(normalized, 50, cancellationToken));
                    tasks.Add(SearchDeviconAsync(normalized, 50, cancellationToken));
                    tasks.Add(SearchOpenMojiAsync(normalized, 50, cancellationToken));
                    tasks.Add(SearchBootstrapAsync(normalized, 50, cancellationToken));
                    tasks.Add(SearchLucideAsync(normalized, 50, cancellationToken));
                    tasks.Add(SearchWikimediaAsync(normalized, 25, cancellationToken));
                    break;
            }

            var buckets = new List<IReadOnlyList<OnlineIconResult>>();
            Exception? lastError = null;
            int succeeded = 0;

            foreach (var task in tasks)
            {
                try
                {
                    var part = await task.ConfigureAwait(false);
                    succeeded++;
                    if (part.Count > 0)
                        buckets.Add(part);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { lastError = ex; }
            }

            if (succeeded == 0 && lastError != null)
                throw lastError;

            // Interleave round-robin across buckets so every page includes diverse databases.
            var merged = new List<OnlineIconResult>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int maxLen = buckets.Count == 0 ? 0 : buckets.Max(b => b.Count);
            for (int i = 0; i < maxLen && merged.Count < limit; i++)
            {
                foreach (var bucket in buckets)
                {
                    if (i < bucket.Count && seenIds.Add(bucket[i].Id))
                    {
                        merged.Add(bucket[i]);
                        if (merged.Count >= limit) break;
                    }
                }
            }

            return merged;
        }

        private async Task<IReadOnlyList<OnlineIconResult>> SearchDashboardIconsAsync(string query, int limit, CancellationToken ct)
        {
            const string indexUrl = "https://cdn.jsdelivr.net/gh/homarr-labs/dashboard-icons@main/metadata.json";
            byte[] jsonBytes = await GetCachedIndexAsync("index_dashboard_icons.json", indexUrl, TimeSpan.FromDays(1), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return Array.Empty<OnlineIconResult>();

            string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var results = new List<OnlineIconResult>();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                string key = prop.Name;
                var terms = new List<string> { key };
                if (prop.Value.TryGetProperty("aliases", out var aProp) && aProp.ValueKind == JsonValueKind.Array)
                    foreach (var a in aProp.EnumerateArray())
                        if (a.GetString() is { } s) terms.Add(s);
                if (prop.Value.TryGetProperty("categories", out var cProp) && cProp.ValueKind == JsonValueKind.Array)
                    foreach (var c in cProp.EnumerateArray())
                        if (c.GetString() is { } s) terms.Add(s);

                if (!words.All(w => terms.Any(t => t.Contains(w, StringComparison.OrdinalIgnoreCase))))
                    continue;

                string baseExt = prop.Value.TryGetProperty("base", out var bProp) ? bProp.GetString() ?? "svg" : "svg";
                string ext = string.Equals(baseExt, "png", StringComparison.OrdinalIgnoreCase) ? "png" : "svg";
                string url = $"https://cdn.jsdelivr.net/gh/homarr-labs/dashboard-icons@main/{ext}/{Uri.EscapeDataString(key)}.{ext}";
                results.Add(new OnlineIconResult($"dash:{key}", "dash", key, "Dashboard Icons", url));
                if (results.Count >= limit) break;
            }
            return results;
        }

        private async Task<IReadOnlyList<OnlineIconResult>> SearchSelfhstIconsAsync(string query, int limit, CancellationToken ct)
        {
            const string indexUrl = "https://cdn.jsdelivr.net/gh/selfhst/icons@main/index.json";
            byte[] jsonBytes = await GetCachedIndexAsync("index_selfhst_icons.json", indexUrl, TimeSpan.FromDays(1), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return Array.Empty<OnlineIconResult>();

            string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var results = new List<OnlineIconResult>();
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                string? name = entry.TryGetProperty("Name", out var nProp) ? nProp.GetString() : null;
                string? reference = entry.TryGetProperty("Reference", out var rProp) ? rProp.GetString() : null;
                string? hasSvg = entry.TryGetProperty("SVG", out var sProp) ? sProp.GetString() : null;
                string? category = entry.TryGetProperty("Category", out var cProp) ? cProp.GetString() : null;
                string? tags = entry.TryGetProperty("Tags", out var tProp) ? tProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(reference) || !string.Equals(hasSvg, "Yes", StringComparison.OrdinalIgnoreCase))
                    continue;

                bool match = words.All(w =>
                    (name?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    reference.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    (category?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (tags?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false));
                if (!match) continue;

                string url = $"https://cdn.jsdelivr.net/gh/selfhst/icons@main/svg/{Uri.EscapeDataString(reference)}.svg";
                results.Add(new OnlineIconResult($"selfhst:{reference} ({name ?? reference})", "selfhst", reference, "selfh.st Icons", url));
                if (results.Count >= limit) break;
            }
            return results;
        }

        private async Task<IReadOnlyList<OnlineIconResult>> SearchGilbarbaraLogosAsync(string query, int limit, CancellationToken ct)
        {
            const string indexUrl = "https://cdn.jsdelivr.net/gh/gilbarbara/logos@main/logos.json";
            byte[] jsonBytes = await GetCachedIndexAsync("index_gilbarbara_logos.json", indexUrl, TimeSpan.FromDays(1), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return Array.Empty<OnlineIconResult>();

            string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var results = new List<OnlineIconResult>();
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                string? name = entry.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
                string? shortname = entry.TryGetProperty("shortname", out var sProp) ? sProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;

                bool match = words.All(w =>
                    name.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    (shortname?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false));
                if (!match) continue;

                if (!entry.TryGetProperty("files", out var fProp) || fProp.ValueKind != JsonValueKind.Array || fProp.GetArrayLength() == 0)
                    continue;
                string? file = fProp[0].GetString();
                if (string.IsNullOrWhiteSpace(file)) continue;

                string url = $"https://cdn.jsdelivr.net/gh/gilbarbara/logos@main/logos/{Uri.EscapeDataString(file)}";
                results.Add(new OnlineIconResult($"gilbarbara:{shortname ?? name}", "gilbarbara", name, "Gilbarbara Logos", url));
                if (results.Count >= limit) break;
            }
            return results;
        }

        private async Task<IReadOnlyList<OnlineIconResult>> SearchIconifyAsync(
            string query, string? prefixes, int limit, CancellationToken ct)
        {
            string cacheKey = HashKey($"iconify|{prefixes ?? "*"}|{query.ToLowerInvariant()}|{limit}");
            string url = $"https://api.iconify.design/search?query={Uri.EscapeDataString(query)}&limit={limit}";
            if (!string.IsNullOrEmpty(prefixes))
                url += $"&prefixes={Uri.EscapeDataString(prefixes)}";

            byte[] jsonBytes = await GetCachedIndexAsync($"search_{cacheKey}.json", url, TimeSpan.FromHours(12), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(jsonBytes);

            var results = new List<OnlineIconResult>();
            if (doc.RootElement.TryGetProperty("icons", out var icons) && icons.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in icons.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.String) continue;
                    string? id = element.GetString();
                    if (string.IsNullOrWhiteSpace(id)) continue;
                    int colon = id.IndexOf(':');
                    if (colon <= 0 || colon >= id.Length - 1) continue;
                    results.Add(new OnlineIconResult(id, id[..colon], id[(colon + 1)..], "Iconify"));
                }
            }
            return results;
        }

        private async Task<IReadOnlyList<OnlineIconResult>> SearchDeviconAsync(string query, int limit, CancellationToken ct)
        {
            const string indexUrl = "https://cdn.jsdelivr.net/gh/devicons/devicon@latest/devicon.json";
            byte[] jsonBytes = await GetCachedIndexAsync("index_devicon.json", indexUrl, TimeSpan.FromDays(1), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return Array.Empty<OnlineIconResult>();

            string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var results = new List<OnlineIconResult>();

            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                string? name = entry.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;

                var tags = new List<string> { name };
                if (entry.TryGetProperty("tags", out var tProp) && tProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var t in tProp.EnumerateArray())
                        if (t.GetString() is { } ts) tags.Add(ts);
                }

                if (!words.All(w => tags.Any(tag => tag.Contains(w, StringComparison.OrdinalIgnoreCase))))
                    continue;

                string variant = "original";
                if (entry.TryGetProperty("versions", out var vProp) &&
                    vProp.TryGetProperty("svg", out var svgArr) &&
                    svgArr.ValueKind == JsonValueKind.Array)
                {
                    var variants = svgArr.EnumerateArray().Select(x => x.GetString()).Where(x => !string.IsNullOrEmpty(x)).ToList();
                    if (!variants.Contains("original"))
                        variant = variants.FirstOrDefault() ?? "original";
                }

                string svgUrl = $"https://cdn.jsdelivr.net/gh/devicons/devicon@latest/icons/{Uri.EscapeDataString(name)}/{Uri.EscapeDataString(name)}-{Uri.EscapeDataString(variant)}.svg";
                results.Add(new OnlineIconResult($"devicon:{name}", "devicon", name, "Devicon", svgUrl));
                if (results.Count >= limit) break;
            }
            return results;
        }

        private async Task<IReadOnlyList<OnlineIconResult>> SearchOpenMojiAsync(string query, int limit, CancellationToken ct)
        {
            const string indexUrl = "https://cdn.jsdelivr.net/npm/openmoji@latest/data/openmoji.json";
            byte[] jsonBytes = await GetCachedIndexAsync("index_openmoji.json", indexUrl, TimeSpan.FromDays(1), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return Array.Empty<OnlineIconResult>();

            string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var results = new List<OnlineIconResult>();

            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                string? hex = entry.TryGetProperty("hexcode", out var hProp) ? hProp.GetString() : null;
                string? annotation = entry.TryGetProperty("annotation", out var aProp) ? aProp.GetString() : null;
                string? tags = entry.TryGetProperty("tags", out var tProp) ? tProp.GetString() : null;
                string? group = entry.TryGetProperty("group", out var gProp) ? gProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(hex) || string.IsNullOrWhiteSpace(annotation))
                    continue;

                bool match = words.All(w =>
                    annotation.Contains(w, StringComparison.OrdinalIgnoreCase) ||
                    (tags?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (group?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false));
                if (!match) continue;

                string svgUrl = $"https://cdn.jsdelivr.net/npm/openmoji@latest/color/svg/{Uri.EscapeDataString(hex)}.svg";
                results.Add(new OnlineIconResult($"openmoji:{hex} ({annotation})", "openmoji", hex, "OpenMoji", svgUrl));
                if (results.Count >= limit) break;
            }
            return results;
        }

        private async Task<IReadOnlyList<OnlineIconResult>> SearchSvglAsync(string query, int limit, CancellationToken ct)
        {
            string cacheKey = HashKey($"svgl|{query.ToLowerInvariant()}|{limit}");
            string url = $"https://api.svgl.app?search={Uri.EscapeDataString(query)}";
            byte[] jsonBytes = await GetCachedIndexAsync($"search_{cacheKey}.json", url, TimeSpan.FromHours(12), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return Array.Empty<OnlineIconResult>();

            var results = new List<OnlineIconResult>();
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                string? title = entry.TryGetProperty("title", out var tProp) ? tProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(title)) continue;

                string? route = null;
                if (entry.TryGetProperty("route", out var rProp))
                {
                    if (rProp.ValueKind == JsonValueKind.String)
                        route = rProp.GetString();
                    else if (rProp.ValueKind == JsonValueKind.Object)
                        route = (rProp.TryGetProperty("light", out var lProp) ? lProp.GetString() : null)
                             ?? (rProp.TryGetProperty("dark", out var dProp) ? dProp.GetString() : null);
                }
                if (string.IsNullOrWhiteSpace(route)) continue;

                results.Add(new OnlineIconResult($"svgl:{title}", "svgl", title, "SVGL", route));
                if (results.Count >= limit) break;
            }
            return results;
        }

        private async Task<IReadOnlyList<OnlineIconResult>> SearchBootstrapAsync(string query, int limit, CancellationToken ct)
        {
            const string indexUrl = "https://cdn.jsdelivr.net/npm/bootstrap-icons@latest/font/bootstrap-icons.json";
            byte[] jsonBytes = await GetCachedIndexAsync("index_bootstrap.json", indexUrl, TimeSpan.FromDays(1), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return Array.Empty<OnlineIconResult>();

            string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var results = new List<OnlineIconResult>();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                string name = prop.Name;
                if (!words.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase)))
                    continue;
                string url = $"https://cdn.jsdelivr.net/npm/bootstrap-icons@latest/icons/{Uri.EscapeDataString(name)}.svg";
                results.Add(new OnlineIconResult($"bi:{name}", "bi", name, "Bootstrap Icons", url));
                if (results.Count >= limit) break;
            }
            return results;
        }

        private async Task<IReadOnlyList<OnlineIconResult>> SearchLucideAsync(string query, int limit, CancellationToken ct)
        {
            const string indexUrl = "https://cdn.jsdelivr.net/npm/lucide-static@latest/tags.json";
            byte[] jsonBytes = await GetCachedIndexAsync("index_lucide.json", indexUrl, TimeSpan.FromDays(1), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return Array.Empty<OnlineIconResult>();

            string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var results = new List<OnlineIconResult>();
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                string name = prop.Name;
                var tags = new List<string> { name };
                if (prop.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var t in prop.Value.EnumerateArray())
                        if (t.GetString() is { } ts) tags.Add(ts);
                }
                if (!words.All(w => tags.Any(tag => tag.Contains(w, StringComparison.OrdinalIgnoreCase))))
                    continue;

                string url = $"https://cdn.jsdelivr.net/npm/lucide-static@latest/icons/{Uri.EscapeDataString(name)}.svg";
                results.Add(new OnlineIconResult($"lucide:{name}", "lucide", name, "Lucide", url));
                if (results.Count >= limit) break;
            }
            return results;
        }

        private async Task<IReadOnlyList<OnlineIconResult>> SearchSimpleIconsAsync(string query, int limit, CancellationToken ct)
        {
            const string indexUrl = "https://cdn.jsdelivr.net/npm/simple-icons@latest/_data/simple-icons.json";
            byte[] jsonBytes = await GetCachedIndexAsync("index_simple_icons.json", indexUrl, TimeSpan.FromDays(1), ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(jsonBytes);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return Array.Empty<OnlineIconResult>();

            string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var results = new List<OnlineIconResult>();
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                string? title = entry.TryGetProperty("title", out var tProp) ? tProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(title)) continue;
                if (!words.All(w => title.Contains(w, StringComparison.OrdinalIgnoreCase)))
                    continue;

                string? slug = entry.TryGetProperty("slug", out var sProp) ? sProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(slug))
                    slug = ToSimpleIconsSlug(title);
                if (string.IsNullOrWhiteSpace(slug)) continue;

                string url = $"https://cdn.jsdelivr.net/npm/simple-icons@latest/icons/{Uri.EscapeDataString(slug)}.svg";
                results.Add(new OnlineIconResult($"si:{slug} ({title})", "si", slug, "Simple Icons", url));
                if (results.Count >= limit) break;
            }
            return results;
        }

        private static string ToSimpleIconsSlug(string title)
        {
            var sb = new StringBuilder(title.Length);
            string s = title.ToLowerInvariant()
                .Replace("+", "plus")
                .Replace(".", "dot")
                .Replace("&", "and")
                .Replace("đ", "d")
                .Replace("ħ", "h")
                .Replace("ı", "i")
                .Replace("ĸ", "k")
                .Replace("ŀ", "l")
                .Replace("ł", "l")
                .Replace("ø", "o")
                .Replace("ß", "ss")
                .Replace("ŧ", "t");
            foreach (char ch in s.Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark &&
                    ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9')))
                    sb.Append(ch);
            }
            return sb.ToString();
        }

        private async Task<IReadOnlyList<OnlineIconResult>> SearchWikimediaAsync(string query, int limit, CancellationToken ct)
        {
            string cacheKey = HashKey($"wikimedia|{query.ToLowerInvariant()}|{limit}");
            string cachePath = Path.Combine(_cacheDirectory, $"search_{cacheKey}.json");
            byte[] jsonBytes;
            if (File.Exists(cachePath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath) < TimeSpan.FromHours(12))
            {
                jsonBytes = await File.ReadAllBytesAsync(cachePath, ct).ConfigureAwait(false);
            }
            else
            {
                string searchUrl = $"https://commons.wikimedia.org/w/api.php?action=query&generator=search&gsrnamespace=6&gsrsearch={Uri.EscapeDataString(query + " svg")}&gsrlimit={limit}&prop=imageinfo&iiprop=url&format=json";
                jsonBytes = await GetBytesWithRetryAsync(searchUrl, ct).ConfigureAwait(false);
                using var checkDoc = JsonDocument.Parse(jsonBytes);
                if (!checkDoc.RootElement.TryGetProperty("error", out _))
                    await WriteAtomicAsync(cachePath, jsonBytes, ct).ConfigureAwait(false);
            }
            using var doc = JsonDocument.Parse(jsonBytes);

            var results = new List<OnlineIconResult>();
            if (doc.RootElement.TryGetProperty("query", out var qObj) &&
                qObj.TryGetProperty("pages", out var pages) &&
                pages.ValueKind == JsonValueKind.Object)
            {
                foreach (var page in pages.EnumerateObject())
                {
                    string? title = page.Value.TryGetProperty("title", out var tProp) ? tProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(title)) continue;
                    if (!page.Value.TryGetProperty("imageinfo", out var infoArr) || infoArr.ValueKind != JsonValueKind.Array || infoArr.GetArrayLength() == 0)
                        continue;
                    string? url = infoArr[0].TryGetProperty("url", out var uProp) ? uProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(url) || !url.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string cleanTitle = title.StartsWith("File:", StringComparison.OrdinalIgnoreCase) ? title[5..] : title;
                    results.Add(new OnlineIconResult($"commons:{cleanTitle}", "commons", cleanTitle, "Wikimedia", url));
                    if (results.Count >= limit) break;
                }
            }
            return results;
        }

        /// <summary>
        /// Downloads multiple icons efficiently: Iconify icons use the per-prefix batch JSON endpoint,
        /// while direct-URL databases (Devicon, OpenMoji, Wikimedia) are fetched and cached concurrently.
        /// </summary>
        public async Task<IReadOnlyDictionary<string, string>> DownloadSvgsBatchAsync(
            IReadOnlyList<OnlineIconResult> icons, string? colorHex = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(icons);
            Directory.CreateDirectory(_cacheDirectory);

            var resultPaths = new Dictionary<string, string>(StringComparer.Ordinal);
            var uncachedIconifyByPrefix = new Dictionary<string, List<OnlineIconResult>>(StringComparer.Ordinal);
            var uncachedDirect = new List<OnlineIconResult>();

            foreach (var icon in icons)
            {
                string path = GetCachedSvgPath(icon, colorHex);
                if (File.Exists(path) && new FileInfo(path).Length > 0)
                {
                    resultPaths[icon.Id] = path;
                }
                else if (!string.IsNullOrEmpty(icon.DirectSvgUrl))
                {
                    uncachedDirect.Add(icon);
                }
                else
                {
                    if (!uncachedIconifyByPrefix.TryGetValue(icon.Prefix, out var list))
                        uncachedIconifyByPrefix[icon.Prefix] = list = new List<OnlineIconResult>();
                    list.Add(icon);
                }
            }

            foreach (var (prefix, group) in uncachedIconifyByPrefix)
            {
                foreach (var chunk in group.Chunk(50))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        string names = string.Join(",", chunk.Select(g => Uri.EscapeDataString(g.Name)));
                        string url = $"https://api.iconify.design/{Uri.EscapeDataString(prefix)}.json?icons={names}";
                        byte[] jsonBytes = await GetBytesWithRetryAsync(url, cancellationToken).ConfigureAwait(false);
                        using var doc = JsonDocument.Parse(jsonBytes);
                        var root = doc.RootElement;

                        double defaultWidth = root.TryGetProperty("width", out var wProp) && wProp.TryGetDouble(out double dw) ? dw : 24;
                        double defaultHeight = root.TryGetProperty("height", out var hProp) && hProp.TryGetDouble(out double dh) ? dh : 24;
                        double defaultLeft = root.TryGetProperty("left", out var lProp) && lProp.TryGetDouble(out double dl) ? dl : 0;
                        double defaultTop = root.TryGetProperty("top", out var tProp) && tProp.TryGetDouble(out double dt) ? dt : 0;

                        if (root.TryGetProperty("icons", out var iconsObj) && iconsObj.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var icon in chunk)
                            {
                                if (!iconsObj.TryGetProperty(icon.Name, out var entry) ||
                                    !entry.TryGetProperty("body", out var bodyProp) ||
                                    bodyProp.ValueKind != JsonValueKind.String)
                                    continue;

                                string body = bodyProp.GetString() ?? "";
                                if (string.IsNullOrWhiteSpace(body))
                                    continue;

                                double w = entry.TryGetProperty("width", out var ew) && ew.TryGetDouble(out double evw) ? evw : defaultWidth;
                                double h = entry.TryGetProperty("height", out var eh) && eh.TryGetDouble(out double evh) ? evh : defaultHeight;
                                double l = entry.TryGetProperty("left", out var el) && el.TryGetDouble(out double evl) ? evl : defaultLeft;
                                double t = entry.TryGetProperty("top", out var et) && et.TryGetDouble(out double evt) ? evt : defaultTop;

                                if (!string.IsNullOrWhiteSpace(colorHex))
                                    body = body.Replace("currentColor", colorHex, StringComparison.OrdinalIgnoreCase);

                                string svg = string.Format(
                                    CultureInfo.InvariantCulture,
                                    "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{0} {1} {2} {3}\">{4}</svg>",
                                    l, t, w, h, body);

                                string targetPath = GetCachedSvgPath(icon, colorHex);
                                await WriteAtomicAsync(targetPath, Encoding.UTF8.GetBytes(svg), cancellationToken).ConfigureAwait(false);
                                resultPaths[icon.Id] = targetPath;
                            }
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }

                foreach (var icon in group)
                {
                    if (resultPaths.ContainsKey(icon.Id)) continue;
                    try
                    {
                        string path = await DownloadSvgAsync(icon, colorHex, cancellationToken).ConfigureAwait(false);
                        resultPaths[icon.Id] = path;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }
            }

            if (uncachedDirect.Count > 0)
            {
                using var gate = new SemaphoreSlim(6);
                var directTasks = uncachedDirect.Select(async icon =>
                {
                    await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        string path = await DownloadSvgAsync(icon, colorHex, cancellationToken).ConfigureAwait(false);
                        lock (resultPaths)
                            resultPaths[icon.Id] = path;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                    finally { gate.Release(); }
                }).ToArray();
                await Task.WhenAll(directTasks).ConfigureAwait(false);
            }

            return resultPaths;
        }

        public async Task<string> DownloadSvgAsync(
            OnlineIconResult icon, string? colorHex = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(icon);
            Directory.CreateDirectory(_cacheDirectory);

            string targetPath = GetCachedSvgPath(icon, colorHex);
            if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
                return targetPath;

            string url = !string.IsNullOrEmpty(icon.DirectSvgUrl)
                ? icon.DirectSvgUrl
                : $"https://api.iconify.design/{Uri.EscapeDataString(icon.Prefix)}/{Uri.EscapeDataString(icon.Name)}.svg" +
                  (!string.IsNullOrWhiteSpace(colorHex) ? $"?color={Uri.EscapeDataString(colorHex)}" : "");

            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? parsedUri) ||
                !string.Equals(parsedUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Only HTTPS icon URLs are allowed.");
            }

            byte[] svgBytes = await GetBytesWithRetryAsync(url, cancellationToken).ConfigureAwait(false);
            if (svgBytes.Length == 0)
                throw new InvalidDataException($"Downloaded empty SVG for {icon.Id}.");

            if (!string.IsNullOrEmpty(icon.DirectSvgUrl) &&
                !icon.DirectSvgUrl.EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(colorHex))
            {
                string svgText = Encoding.UTF8.GetString(svgBytes);
                if (svgText.Contains("currentColor", StringComparison.OrdinalIgnoreCase))
                {
                    svgText = svgText.Replace("currentColor", colorHex, StringComparison.OrdinalIgnoreCase);
                    svgBytes = Encoding.UTF8.GetBytes(svgText);
                }
                else if (icon.SourceName == "Simple Icons" && !svgText.Contains("fill=", StringComparison.OrdinalIgnoreCase))
                {
                    svgText = svgText.Replace("<svg ", $"<svg fill=\"{colorHex}\" ", StringComparison.OrdinalIgnoreCase);
                    svgBytes = Encoding.UTF8.GetBytes(svgText);
                }
            }

            await WriteAtomicAsync(targetPath, svgBytes, cancellationToken).ConfigureAwait(false);
            return targetPath;
        }

        private async Task<byte[]> GetCachedIndexAsync(string fileName, string url, TimeSpan maxAge, CancellationToken ct)
        {
            string path = Path.Combine(_cacheDirectory, fileName);
            if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < maxAge)
                return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);

            byte[] bytes = await GetBytesWithRetryAsync(url, ct).ConfigureAwait(false);
            await WriteAtomicAsync(path, bytes, ct).ConfigureAwait(false);
            return bytes;
        }

        private string GetCachedSvgPath(OnlineIconResult icon, string? colorHex)
        {
            string ext = !string.IsNullOrEmpty(icon.DirectSvgUrl) &&
                         icon.DirectSvgUrl.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                ? ".png"
                : ".svg";
            string key = HashKey($"{icon.SourceName}|{icon.Prefix}|{icon.Name}|{colorHex ?? "default"}");
            return Path.Combine(_cacheDirectory, $"svg_{key}{ext}");
        }

        private static string HashKey(string value)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24].ToLowerInvariant();

        private static async Task<byte[]> GetBytesWithRetryAsync(string url, CancellationToken cancellationToken)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode == (HttpStatusCode)429 || response.StatusCode == HttpStatusCode.ServiceUnavailable)
                {
                    if (attempt == 0)
                    {
                        TimeSpan delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1.5);
                        if (delay > TimeSpan.FromSeconds(4)) delay = TimeSpan.FromSeconds(4);
                        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                }
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is long contentLength && contentLength > MaximumRemoteIconResponseBytes)
                    throw new InvalidDataException($"Online icon response exceeded the {MaximumRemoteIconResponseBytes / (1024 * 1024)} MiB limit.");

                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var output = new MemoryStream(response.Content.Headers.ContentLength is long knownLength
                    ? (int)Math.Min(knownLength, MaximumRemoteIconResponseBytes)
                    : 81920);
                byte[] buffer = new byte[81920];
                int total = 0;
                while (true)
                {
                    int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;
                    total += read;
                    if (total > MaximumRemoteIconResponseBytes)
                        throw new InvalidDataException($"Online icon response exceeded the {MaximumRemoteIconResponseBytes / (1024 * 1024)} MiB limit.");
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
                return output.ToArray();
            }
            throw new HttpRequestException("Online icon request failed after retry.");
        }

        private static async Task WriteAtomicAsync(string targetPath, byte[] bytes, CancellationToken cancellationToken)
        {
            string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(tempPath, bytes, cancellationToken).ConfigureAwait(false);
                try
                {
                    File.Move(tempPath, targetPath, overwrite: true);
                }
                catch (IOException) when (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
                {
                    // Another concurrent download finished writing the same cache entry.
                }
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch { }
            }
        }
    }
}
