using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace GrouvyaDesktop.Services
{
    public static class UpdateCheckerService
    {
        private static readonly HttpClient ApiHttp = CreateClient(TimeSpan.FromSeconds(8));
        private const long MaximumInstallerBytes = 512L * 1024 * 1024;
        private const int MaximumReleaseMetadataBytes = 2 * 1024 * 1024;
        private const int MaximumChecksumBytes = 1024 * 1024;
        private static readonly HttpClient DownloadHttp = CreateDownloadClient();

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

        public static string? LatestSetupDownloadUrl { get; private set; }
        public static string? LatestSha256SumsUrl { get; private set; }

        public static async Task<(bool UpdateAvailable, string LatestTag, string ReleaseUrl, string? Error)> CheckForUpdateAsync()
        {
            try
            {
                LatestSetupDownloadUrl = null;
                LatestSha256SumsUrl = null;
                // Include alpha/pre-releases by querying the newest release entry
                using var response = await ApiHttp.GetAsync(
                    "https://api.github.com/repos/Grouvya/SmartDE/releases?per_page=1",
                    HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();
                string json = await ReadBoundedTextAsync(response.Content, MaximumReleaseMetadataBytes, "GitHub release metadata");
                using var doc = JsonDocument.Parse(json);
                JsonElement rel = doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0
                    ? doc.RootElement[0]
                    : doc.RootElement;

                string tag = rel.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
                string url = rel.TryGetProperty("html_url", out var u) ? (u.GetString() ?? "https://github.com/Grouvya/SmartDE/releases") : "https://github.com/Grouvya/SmartDE/releases";
                if (!IsTrustedReleasePage(url))
                    throw new InvalidDataException("GitHub returned an unexpected release page URL.");

                if (rel.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var an) ? (an.GetString() ?? "") : "";
                        if (LatestSetupDownloadUrl == null &&
                            name.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase) &&
                            asset.TryGetProperty("browser_download_url", out var dl))
                        {
                            LatestSetupDownloadUrl = dl.GetString();
                        }
                        else if (LatestSha256SumsUrl == null &&
                            (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
                             name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase) ||
                             name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase)) &&
                            asset.TryGetProperty("browser_download_url", out var shaDl))
                        {
                            LatestSha256SumsUrl = shaDl.GetString();
                        }
                    }
                }

                var currentVer = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0, 0);
                string cleanTag = tag.TrimStart('v', 'V');
                int dashIdx = cleanTag.IndexOf('-');
                bool remoteIsPrerelease = dashIdx >= 0;
                if (dashIdx >= 0) cleanTag = cleanTag[..dashIdx];
                if (Version.TryParse(cleanTag, out var latestVer))
                {
                    // Normalize BOTH to 4 components so 4-part tags (e.g. 19.9.114.0) don't loop as > 3-part versions.
                    var normCur = new Version(currentVer.Major, currentVer.Minor, Math.Max(0, currentVer.Build), Math.Max(0, currentVer.Revision));
                    var normLatest = new Version(latestVer.Major, latestVer.Minor, Math.Max(0, latestVer.Build), Math.Max(0, latestVer.Revision));
                    int cmp = normLatest.CompareTo(normCur);
                    bool newer = cmp > 0 || (cmp == 0 && !remoteIsPrerelease && IsCurrentPrerelease());
                    return (newer, tag, url, null);
                }
                return (false, tag, url, null);
            }
            catch (Exception ex)
            {
                return (false, "", "https://github.com/Grouvya/SmartDE/releases", ex.Message);
            }
        }

        private static bool IsCurrentPrerelease()
        {
            var info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return !string.IsNullOrEmpty(info) && info.Contains('-');
        }

        public static async Task<bool> DownloadAndLaunchInstallerAsync(string assetUrl)
        {
            string? dest = null;
            bool launched = false;
            try
            {
                if (!Uri.TryCreate(assetUrl, UriKind.Absolute, out var current) || !IsGitHubReleaseAsset(current, requireSetupExe: true))
                    return false;

                using HttpResponseMessage? response = await GetReleaseAssetAsync(current, requireSetupExe: true);
                if (response == null || !response.IsSuccessStatusCode ||
                    (response.Content.Headers.ContentLength is long length && (length <= 0 || length > MaximumInstallerBytes)))
                    return false;

                dest = Path.Combine(Path.GetTempPath(), $"SmartDE-Update-{Guid.NewGuid():N}-Setup.exe");
                byte[] actualHash;
                await using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    bufferSize: 81920, useAsync: true))
                await using (var input = await response.Content.ReadAsStreamAsync())
                using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    bool checkedMz = false;
                    while (true)
                    {
                        int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length));
                        if (read == 0) break;
                        if (!checkedMz)
                        {
                            if (read < 2 || buffer[0] != (byte)'M' || buffer[1] != (byte)'Z')
                                return false;
                            checkedMz = true;
                        }
                        total += read;
                        if (total > MaximumInstallerBytes) return false;
                        sha.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read));
                    }
                    if (total < 1024) return false;
                    actualHash = sha.GetHashAndReset();
                }

                // Verify against release SHA256SUMS asset when published alongside the installer.
                string expectedAssetName = Path.GetFileName(Uri.UnescapeDataString(current.AbsolutePath));
                if (!string.IsNullOrWhiteSpace(LatestSha256SumsUrl) &&
                    Uri.TryCreate(LatestSha256SumsUrl, UriKind.Absolute, out var shaUri) &&
                    IsGitHubReleaseAsset(shaUri, requireSetupExe: false))
                {
                    if (!await VerifyInstallerSha256Async(shaUri, expectedAssetName, Convert.ToHexString(actualHash)))
                    {
                        AppLog.Write("UpdateChecker: SHA-256 verification failed for downloaded installer; aborting launch.");
                        return false;
                    }
                }

                // Reject installers with a broken/tampered/distrusted Authenticode signature.
                if (!VerifyAuthenticodeIfSigned(dest))
                {
                    AppLog.Write("UpdateChecker: Authenticode verification failed or could not complete; aborting installer launch.");
                    return false;
                }

                using var process = Process.Start(new ProcessStartInfo(dest) { UseShellExecute = true });
                if (process == null) return false;
                launched = true;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (!launched && dest != null)
                {
                    try { File.Delete(dest); } catch { }
                }
            }
        }

        private static async Task<bool> VerifyInstallerSha256Async(Uri shaUri, string expectedFileName, string actualHex)
        {
            try
            {
                using var resp = await GetReleaseAssetAsync(shaUri, requireSetupExe: false);
                if (resp == null || !resp.IsSuccessStatusCode) return false;
                string text = await ReadBoundedTextAsync(resp.Content, MaximumChecksumBytes, "SHA-256 checksum file");
                foreach (var rawLine in text.Split('\n'))
                {
                    string line = rawLine.Trim();
                    if (line.Length < 64) continue;
                    var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2)
                    {
                        string hash = parts[0].Trim();
                        string file = parts[1].Trim().TrimStart('*');
                        if (file.Equals(expectedFileName, StringComparison.OrdinalIgnoreCase))
                            return hash.Equals(actualHex, StringComparison.OrdinalIgnoreCase);
                    }
                    else if (parts.Length == 1 && parts[0].Length == 64)
                    {
                        return parts[0].Equals(actualHex, StringComparison.OrdinalIgnoreCase);
                    }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static async Task<string> ReadBoundedTextAsync(HttpContent content, int maxBytes, string description)
        {
            if (content.Headers.ContentLength is long length && (length < 0 || length > maxBytes))
                throw new InvalidDataException($"{description} exceeded the {maxBytes / (1024 * 1024)} MiB limit.");

            await using var input = await content.ReadAsStreamAsync();
            using var output = new MemoryStream(Math.Min(maxBytes, 64 * 1024));
            byte[] buffer = new byte[8192];
            int total = 0;
            while (true)
            {
                int read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length));
                if (read == 0) break;
                total += read;
                if (total > maxBytes)
                    throw new InvalidDataException($"{description} exceeded the {maxBytes / (1024 * 1024)} MiB limit.");
                await output.WriteAsync(buffer.AsMemory(0, read));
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

        private static bool VerifyAuthenticodeIfSigned(string filePath)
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
                return fileName.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase);
            return fileName.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
                   fileName.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase) ||
                   fileName.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsTrustedDownloadRedirect(Uri uri, bool requireSetupExe)
        {
            if (!uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
            if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) return IsGitHubReleaseAsset(uri, requireSetupExe);
            return uri.Host.Equals("release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                   uri.Host.Equals("objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                   uri.Host.Equals("github-releases.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }
    }
}
