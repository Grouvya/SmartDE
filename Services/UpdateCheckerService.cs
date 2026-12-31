using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GrouvyaDesktop.Services
{
    public static class UpdateCheckerService
    {
        private static readonly HttpClient ApiHttp = CreateClient(TimeSpan.FromSeconds(15));
        private const long MaximumInstallerBytes = 512L * 1024 * 1024;
        private const int MaximumReleaseMetadataBytes = 2 * 1024 * 1024;
        private const int MaximumChecksumBytes = 1024 * 1024;
        private const string ReleasesPage = "https://github.com/Grouvya/SmartDE/releases";
        private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
        private static readonly HttpClient DownloadHttp = CreateDownloadClient();
        private static int _downloadActive;

        // Accepts "SmartDE-v1.2.3-Setup.exe" and edition names such as "SmartDE-v1.2.3-Setup-Ember.exe".
        private static readonly Regex InstallerName = new(@"^[A-Za-z0-9._-]*Setup(?:[-_][A-Za-z0-9._-]+)?\.exe$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal sealed record ReleaseInfo(string Tag, string Url, Version Version, bool Prerelease,
            string? SetupUrl, string? SetupSha256, string? ChecksumUrl);

        private static volatile ReleaseInfo? _latest;

        private static HttpClient CreateClient(TimeSpan timeout)
        {
            var c = new HttpClient { Timeout = timeout };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("SmartDE-Updater/1.0");
            return c;
        }

        private static HttpClient CreateDownloadClient()
        {
            var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromMinutes(3)
            };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("SmartDE-Updater/1.0");
            return c;
        }

        public static string? LatestSetupDownloadUrl => _latest?.SetupUrl;
        public static string? LatestSha256SumsUrl => _latest?.ChecksumUrl;
        /// <summary>Why the last download or launch failed.</summary>
        public static string? LastError { get; private set; }
        /// <summary>True when the user declined the Windows elevation prompt.</summary>
        public static bool LastLaunchCancelled { get; private set; }

        internal static bool IsInstallerName(string name) => InstallerName.IsMatch(name);

        private static bool IsChecksumName(string name) =>
            name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase);

        public static async Task<(bool UpdateAvailable, string LatestTag, string ReleaseUrl, string? Error)> CheckForUpdateAsync()
        {
            try
            {
                _latest = null;
                // Include alpha/pre-releases; several entries are read so the highest version wins.
                using var response = await ApiHttp.GetAsync(
                    "https://api.github.com/repos/Grouvya/SmartDE/releases?per_page=10",
                    HttpCompletionOption.ResponseHeadersRead);
                if ((int)response.StatusCode is 403 or 429)
                    return (false, "", ReleasesPage, "GitHub is limiting requests right now. Try again later.");
                response.EnsureSuccessStatusCode();
                string json = await ReadBoundedTextAsync(response.Content, MaximumReleaseMetadataBytes, "GitHub release metadata");
                var rel = ParseLatestRelease(json);
                if (rel == null) return (false, "", ReleasesPage, "No usable release was found on GitHub.");

                var currentVer = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0, 0);
                bool newer = IsNewer(rel, currentVer, IsCurrentPrerelease());
                if (newer) _latest = rel;
                return (newer, rel.Tag, rel.Url, null);
            }
            catch (Exception ex)
            {
                AppLog.Write($"UpdateChecker: check failed ({ex.GetType().Name}: {ex.Message}).");
                string msg = ex switch
                {
                    OperationCanceledException => "GitHub took too long to respond.",
                    HttpRequestException { StatusCode: null } => "Could not reach GitHub. Check your connection.",
                    _ => ex.Message
                };
                return (false, "", ReleasesPage, msg);
            }
        }

        // Normalize BOTH to 4 components so 4-part tags (e.g. 19.9.114.0) don't loop as > 3-part versions.
        private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

        internal static bool IsNewer(ReleaseInfo rel, Version current, bool currentIsPrerelease)
        {
            int cmp = rel.Version.CompareTo(Normalize(current));
            return cmp > 0 || (cmp == 0 && !rel.Prerelease && currentIsPrerelease);
        }

        internal static ReleaseInfo? ParseLatestRelease(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var items = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : new List<JsonElement> { doc.RootElement };

            ReleaseInfo? best = null;
            foreach (var rel in items)
            {
                if (rel.ValueKind != JsonValueKind.Object || Flag(rel, "draft")) continue;
                string tag = Str(rel, "tag_name");
                string cleanTag = tag.Trim().TrimStart('v', 'V');
                int plus = cleanTag.IndexOf('+');
                if (plus >= 0) cleanTag = cleanTag[..plus];
                int dash = cleanTag.IndexOf('-');
                bool pre = dash >= 0 || Flag(rel, "prerelease");
                if (dash >= 0) cleanTag = cleanTag[..dash];
                if (!Version.TryParse(cleanTag, out var parsed)) continue;
                var ver = Normalize(parsed);
                if (best != null && (ver < best.Version || (ver == best.Version && (pre || !best.Prerelease)))) continue;

                string url = Str(rel, "html_url");
                if (url.Length == 0) url = ReleasesPage;
                if (!IsTrustedReleasePage(url)) continue;

                var assets = new List<(string Name, string Url, string Digest)>();
                if (rel.TryGetProperty("assets", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var a in arr.EnumerateArray())
                    {
                        if (a.ValueKind != JsonValueKind.Object) continue;
                        string state = Str(a, "state");
                        if (state.Length > 0 && state != "uploaded") continue;
                        assets.Add((Str(a, "name"), Str(a, "browser_download_url"), Str(a, "digest")));
                    }

                var setup = assets.FirstOrDefault(a => IsInstallerName(a.Name) && IsAsset(a.Url, true));
                string? sha = null, sums = null;
                if (setup.Url != null)
                {
                    if (setup.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) && IsHex64(setup.Digest[7..]))
                        sha = setup.Digest[7..];
                    sums = assets.FirstOrDefault(a => a.Name.Equals(setup.Name + ".sha256", StringComparison.OrdinalIgnoreCase) && IsAsset(a.Url, false)).Url
                        ?? assets.FirstOrDefault(a => IsChecksumName(a.Name) && !a.Name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase) && IsAsset(a.Url, false)).Url;
                }
                best = new ReleaseInfo(tag, url, ver, pre, setup.Url, sha, sums);
            }
            return best;
        }

        private static string Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        private static bool Flag(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        private static bool IsHex64(string s) => s.Length == 64 && s.All(Uri.IsHexDigit);
        private static bool IsAsset(string url, bool setup) =>
            Uri.TryCreate(url, UriKind.Absolute, out var u) && IsGitHubReleaseAsset(u, setup);

        private static bool IsCurrentPrerelease()
        {
            var info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return !string.IsNullOrEmpty(info) && info.Split('+')[0].Contains('-');
        }

        public static async Task<bool> DownloadAndLaunchInstallerAsync(string assetUrl, IProgress<int>? progress = null)
        {
            if (Interlocked.Exchange(ref _downloadActive, 1) == 1) return false;
            string? dest = null;
            bool launched = false;
            LastError = null;
            LastLaunchCancelled = false;
            try
            {
                if (!Uri.TryCreate(assetUrl, UriKind.Absolute, out var current) || !IsGitHubReleaseAsset(current, requireSetupExe: true))
                    return Fail("The download link is not a Smart DE release.");
                var rel = _latest;
                if (rel == null || rel.SetupUrl != assetUrl)
                    return Fail("Check for updates again before downloading.");

                CleanupOldInstallers();
                using HttpResponseMessage? response = await GetReleaseAssetAsync(current, requireSetupExe: true);
                if (response == null || !response.IsSuccessStatusCode)
                    return Fail("GitHub did not provide the installer.");
                long? expected = response.Content.Headers.ContentLength;
                if (expected is long length && (length <= 0 || length > MaximumInstallerBytes))
                    return Fail("The installer has an unexpected size.");

                dest = Path.Combine(Path.GetTempPath(), $"SmartDE-Update-{Guid.NewGuid():N}-Setup.exe");
                string actualHex;
                await using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 81920, useAsync: true))
                await using (var input = await response.Content.ReadAsStreamAsync())
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                using (var stall = new CancellationTokenSource())
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    int lastPct = -1;
                    var magic = new byte[2];
                    while (true)
                    {
                        stall.CancelAfter(StallTimeout);
                        int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), stall.Token);
                        if (read == 0) break;
                        for (int i = 0; i < read && total + i < 2; i++) magic[total + i] = buffer[i];
                        if (total + read >= 2 && (magic[0] != (byte)'M' || magic[1] != (byte)'Z'))
                            return Fail("The download is not a Windows program.");
                        total += read;
                        if (total > MaximumInstallerBytes) return Fail("The installer is larger than allowed.");
                        sha.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read));
                        if (expected is > 0 && progress != null)
                        {
                            int pct = (int)Math.Min(100, total * 100 / expected.Value);
                            if (pct != lastPct) { lastPct = pct; progress.Report(pct); }
                        }
                    }
                    if (total < 1024 || (expected is long exp && total != exp))
                        return Fail("The download was incomplete.");
                    actualHex = Convert.ToHexString(sha.GetHashAndReset());
                }

                if (rel.SetupSha256 != null && !rel.SetupSha256.Equals(actualHex, StringComparison.OrdinalIgnoreCase))
                    return Fail("The installer failed its SHA-256 check.");
                string expectedAssetName = Path.GetFileName(Uri.UnescapeDataString(current.AbsolutePath));
                if (rel.ChecksumUrl != null &&
                    !await VerifyInstallerSha256Async(new Uri(rel.ChecksumUrl), expectedAssetName, actualHex))
                    return Fail("The installer failed its SHA-256 check.");

                // Reject installers with a broken/tampered/distrusted Authenticode signature.
                string path = dest;
                if (!await Task.Run(() => VerifyAuthenticodeIfSigned(path)))
                    return Fail("The installer's signature is not valid.");

                // The elevation prompt blocks until answered, so keep it off the UI thread.
                using var process = await Task.Run(() => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }));
                if (process == null) return Fail("Windows did not start the installer.");
                launched = true;
                return true;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                LastLaunchCancelled = true;
                return Fail("Installation was cancelled.");
            }
            catch (OperationCanceledException) { return Fail("The download stalled."); }
            catch (HttpRequestException) { return Fail("The connection to GitHub was lost."); }
            catch (Exception ex)
            {
                AppLog.Write($"UpdateChecker: {ex.GetType().Name}: {ex.Message}");
                return Fail(ex.Message);
            }
            finally
            {
                if (!launched && dest != null)
                {
                    try { File.Delete(dest); } catch { }
                }
                Interlocked.Exchange(ref _downloadActive, 0);
            }
        }

        private static bool Fail(string reason)
        {
            LastError = reason;
            AppLog.Write($"UpdateChecker: {reason}");
            return false;
        }

        private static void CleanupOldInstallers()
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(Path.GetTempPath(), "SmartDE-Update-*-Setup.exe"))
                    try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-6)) File.Delete(f); } catch { }
            }
            catch { }
        }

        private static async Task<bool> VerifyInstallerSha256Async(Uri shaUri, string expectedFileName, string actualHex)
        {
            try
            {
                using var resp = await GetReleaseAssetAsync(shaUri, requireSetupExe: false);
                if (resp == null || !resp.IsSuccessStatusCode) return false;
                string text = await ReadBoundedTextAsync(resp.Content, MaximumChecksumBytes, "SHA-256 checksum file");
                bool perFile = shaUri.AbsolutePath.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase);
                return ChecksumMatches(text, expectedFileName, actualHex, perFile);
            }
            catch
            {
                return false;
            }
        }

        internal static bool ChecksumMatches(string text, string expectedFileName, string actualHex, bool allowBareHash)
        {
            foreach (var rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim().TrimStart('\uFEFF');
                if (line.Length < 64) continue;
                var parts = line.Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2)
                {
                    string file = parts[1].Trim().TrimStart('*');
                    if (file.StartsWith("./", StringComparison.Ordinal)) file = file[2..];
                    if (file.Equals(expectedFileName, StringComparison.OrdinalIgnoreCase))
                        return parts[0].Equals(actualHex, StringComparison.OrdinalIgnoreCase);
                }
                else if (parts.Length == 1 && (allowBareHash || text.Trim().Length <= 65) && IsHex64(parts[0]))
                {
                    return parts[0].Equals(actualHex, StringComparison.OrdinalIgnoreCase);
                }
            }
            return false;
        }

        private static async Task<string> ReadBoundedTextAsync(HttpContent content, int maxBytes, string description)
        {
            if (content.Headers.ContentLength is long length && (length < 0 || length > maxBytes))
                throw new InvalidDataException($"{description} exceeded the {maxBytes / (1024 * 1024)} MiB limit.");

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await using var input = await content.ReadAsStreamAsync(timeout.Token);
            using var output = new MemoryStream(Math.Min(maxBytes, 64 * 1024));
            byte[] buffer = new byte[8192];
            int total = 0;
            while (true)
            {
                int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), timeout.Token);
                if (read == 0) break;
                total += read;
                if (total > maxBytes)
                    throw new InvalidDataException($"{description} exceeded the {maxBytes / (1024 * 1024)} MiB limit.");
                output.Write(buffer, 0, read);
            }
            return System.Text.Encoding.UTF8.GetString(output.ToArray());
        }

        private static bool IsTrustedReleasePage(string value) =>
            Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            uri.IsDefaultPort &&
            uri.UserInfo.Length == 0 &&
            uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
            (uri.AbsolutePath.Equals("/Grouvya/SmartDE/releases", StringComparison.OrdinalIgnoreCase) ||
             uri.AbsolutePath.StartsWith("/Grouvya/SmartDE/releases/", StringComparison.OrdinalIgnoreCase));

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            public IntPtr pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
        private static extern uint WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionID, IntPtr pWVTData);

        internal static bool VerifyAuthenticodeIfSigned(string filePath)
        {
            IntPtr pathPtr = IntPtr.Zero;
            IntPtr fileInfoPtr = IntPtr.Zero;
            IntPtr dataPtr = IntPtr.Zero;
            try
            {
                Guid actionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
                pathPtr = Marshal.StringToCoTaskMemUni(filePath);
                var fileInfo = new WINTRUST_FILE_INFO
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                    pcwszFilePath = pathPtr
                };
                fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
                Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);

                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    dwUIChoice = 2, // WTD_UI_NONE
                    fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                    dwUnionChoice = 1, // WTD_CHOICE_FILE
                    pFile = fileInfoPtr,
                    dwStateAction = 1 // WTD_STATEACTION_VERIFY
                };
                dataPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_DATA>());
                Marshal.StructureToPtr(data, dataPtr, false);

                uint status = WinVerifyTrust(IntPtr.Zero, actionGenericVerifyV2, dataPtr);

                // Close verification state handle
                data = Marshal.PtrToStructure<WINTRUST_DATA>(dataPtr);
                data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
                Marshal.StructureToPtr(data, dataPtr, false);
                WinVerifyTrust(IntPtr.Zero, actionGenericVerifyV2, dataPtr);

                const uint TRUST_E_NOSIGNATURE = 0x800B0100;
                // Allow validly signed binaries or unsigned community builds,
                // but strictly reject tampered, expired, or explicitly distrusted signatures.
                return status == 0 || status == TRUST_E_NOSIGNATURE;
            }
            catch (Exception ex)
            {
                AppLog.Write($"UpdateChecker: Authenticode verification could not complete for '{filePath}' ({ex.GetType().Name}: {ex.Message}); rejecting installer.");
                return false;
            }
            finally
            {
                if (dataPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(dataPtr);
                if (fileInfoPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fileInfoPtr);
                if (pathPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(pathPtr);
            }
        }

        private static async Task<HttpResponseMessage?> GetReleaseAssetAsync(Uri initialUri, bool requireSetupExe)
        {
            Uri current = initialUri;
            for (int redirects = 0; redirects <= 5; redirects++)
            {
                var response = await DownloadHttp.GetAsync(current, HttpCompletionOption.ResponseHeadersRead);
                int status = (int)response.StatusCode;
                if (status is not (301 or 302 or 303 or 307 or 308)) return response;

                Uri? location = response.Headers.Location;
                response.Dispose();
                if (location == null || redirects == 5) return null;
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                if (!IsTrustedDownloadRedirect(current, requireSetupExe)) return null;
            }
            return null;
        }

        private static bool IsGitHubReleaseAsset(Uri uri, bool requireSetupExe)
        {
            if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                !uri.IsDefaultPort || uri.UserInfo.Length > 0 ||
                !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) return false;

            string rawPath = uri.AbsolutePath;
            if (rawPath.Contains("..", StringComparison.Ordinal) ||
                rawPath.Contains("%2e", StringComparison.OrdinalIgnoreCase) ||
                rawPath.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
                rawPath.Contains("%5c", StringComparison.OrdinalIgnoreCase) ||
                rawPath.Contains('\\'))
                return false;

            string path = Uri.UnescapeDataString(rawPath);
            if (path.Contains("..", StringComparison.Ordinal) || path.Contains('\\'))
                return false;

            // Strict canonical form: /Grouvya/SmartDE/releases/download/<tag>/<filename>
            var segs = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segs.Length != 6) return false;
            if (!segs[0].Equals("Grouvya", StringComparison.OrdinalIgnoreCase) ||
                !segs[1].Equals("SmartDE", StringComparison.OrdinalIgnoreCase) ||
                !segs[2].Equals("releases", StringComparison.OrdinalIgnoreCase) ||
                !segs[3].Equals("download", StringComparison.OrdinalIgnoreCase))
                return false;

            string fileName = segs[5];
            if (string.IsNullOrWhiteSpace(segs[4]) || string.IsNullOrWhiteSpace(fileName)) return false;
            if (requireSetupExe)
                return IsInstallerName(fileName);
            return IsChecksumName(fileName);
        }

        private static bool IsTrustedDownloadRedirect(Uri uri, bool requireSetupExe)
        {
            if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort) return false;
            if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) return IsGitHubReleaseAsset(uri, requireSetupExe);
            return uri.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                   uri.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                   uri.Host.Equals("github-releases.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }
    }
}
