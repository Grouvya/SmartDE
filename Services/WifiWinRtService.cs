using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Windows.Devices.Radios;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace GrouvyaDesktop.Services
{
    /// <summary>One Wi-Fi network as the panel shows it (WinRT engine).
    /// Wraps the live WiFiAvailableNetwork + its adapter so Connect acts
    /// on the real objects.</summary>
    public sealed class WifiNetInfo
    {
        public string Ssid { get; set; } = "";
        /// <summary>WinRT signal strength: 0..5 bars.</summary>
        public int SignalBars { get; set; }
        /// <summary>Percentage for display parity with the native engine
        /// (which reports wlanSignalQuality 0..100): bars × 20.</summary>
        public int SignalQuality => SignalBars * 20;
        public bool SecurityEnabled { get; set; }
        public string AuthLabel { get; set; } = "Open";
        public bool IsEnterprise { get; set; }
        public bool IsConnected { get; set; }
        public WiFiAvailableNetwork Network { get; set; } = null!;
        public WiFiAdapter Adapter { get; set; } = null!;
    }

    /// <summary>
    /// Wi-Fi via the WinRT APIs (19.8.6) — the same move that fixed
    /// Bluetooth in 19.8.4. The native wlanapi engine (WifiService) kept
    /// failing on Nia's machine even after the opcode fix (19.8.3) and
    /// the error-87 retry ladder (19.8.4): the radio switch and connects
    /// went through WlanSvc/driver paths her setup refuses, while the
    /// WinRT radio path (Windows.Devices.Radios) demonstrably works on
    /// the same machine — the Bluetooth panel's toggle has used it since
    /// 19.8.4. So the panel's primary engine is now:
    ///   • Access: WiFiAdapter.RequestAccessAsync (its result is
    ///     surfaced honestly — on Windows 11, DeniedBySystem usually
    ///     means Location permission for desktop apps is off, which
    ///     gates Wi-Fi scanning).
    ///   • Radio on/off: Radio.SetStateAsync (Kind = WiFi).
    ///   • Scan/list: WiFiAdapter.ScanAsync + NetworkReport.
    ///   • Connect: WiFiAdapter.ConnectAsync, awaiting the real
    ///     WiFiConnectionResult (Success / InvalidCredential / …).
    ///   • Disconnect: WiFiAdapter.Disconnect().
    ///   • Forget: WinRT has NO profile-delete API for apps — that one
    ///     operation falls back to the native WlanDeleteProfile
    ///     (ForgetViaNativeApi), documented there and in CHANGES.md.
    /// The native WifiService remains the panel's fallback engine, used
    /// only when WinRT access is denied / no adapter answers (the panel
    /// logs which engine served it). All operations are async
    /// end-to-end, try/caught and logged to app.log.
    /// </summary>
    public static class WifiWinRtService
    {
        private static void LogWifiRt(string message)
        {
            try
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "app.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] WiFi (WinRT): {message}{Environment.NewLine}");
            }
            catch { }
        }

        /// <summary>Lets the panel record which engine served it (and
        /// why) in the same app.log, under the WiFi prefix.</summary>
        public static void LogPanel(string message) => LogWifiRt(message);

        // ---------------------------------------------------------------
        // Access
        // ---------------------------------------------------------------

        /// <summary>Asks Windows for Wi-Fi access. Returns the raw
        /// status plus an honest, user-readable note ("" when Allowed).
        /// The remedies differ per status, so they are spelled out:
        /// DeniedBySystem on Windows 11 is usually the Location master
        /// switch / desktop-app location permission (Wi-Fi scanning is
        /// location-gated); DeniedByUser means the user (or a prompt
        /// answer) refused.</summary>
        public static async Task<(WiFiAccessStatus Status, string Note)> RequestAccessAsync()
        {
            try
            {
                var status = await WiFiAdapter.RequestAccessAsync();
                LogWifiRt($"RequestAccessAsync -> {status}.");
                string note = status switch
                {
                    WiFiAccessStatus.Allowed => "",
                    WiFiAccessStatus.DeniedByUser =>
                        "Windows says Wi-Fi access was denied by the user, so this panel is using the classic engine. " +
                        "To use the modern engine, allow Wi-Fi access when Windows asks.",
                    WiFiAccessStatus.DeniedBySystem =>
                        "Windows denied Wi-Fi access at the system level, so this panel is using the classic engine. " +
                        "On Windows 11, Wi-Fi scanning needs Location permission: Settings → Privacy & security → Location → " +
                        "turn on Location services and 'Let desktop apps access your location'.",
                    _ =>
                        "Windows could not grant Wi-Fi access (unspecified failure), so this panel is using the classic engine. " +
                        "On Windows 11, Wi-Fi scanning needs Location permission: Settings → Privacy & security → Location → " +
                        "turn on Location services and 'Let desktop apps access your location'.",
                };
                return (status, note);
            }
            catch (Exception ex)
            {
                LogWifiRt($"RequestAccessAsync exception: {ex.Message}");
                return (WiFiAccessStatus.Unspecified,
                    $"The modern Wi-Fi API could not start ({ex.Message}), so this panel is using the classic engine.");
            }
        }

        public static async Task<List<WiFiAdapter>> GetAdaptersAsync()
        {
            var list = new List<WiFiAdapter>();
            try
            {
                var adapters = await WiFiAdapter.FindAllAdaptersAsync();
                if (adapters != null) list.AddRange(adapters);
            }
            catch (Exception ex) { LogWifiRt($"FindAllAdaptersAsync exception: {ex.Message}"); }
            LogWifiRt($"FindAllAdaptersAsync -> {list.Count} adapter(s).");
            return list;
        }

        // ---------------------------------------------------------------
        // Radio (same mechanism as the Bluetooth panel's working toggle)
        // ---------------------------------------------------------------

        public static async Task<Radio?> GetWifiRadioAsync()
        {
            try
            {
                var radios = await Radio.GetRadiosAsync();
                foreach (var radio in radios)
                    if (radio.Kind == RadioKind.WiFi) return radio;
            }
            catch (Exception ex) { LogWifiRt($"GetWifiRadio failed: {ex.Message}"); }
            return null;
        }

        /// <summary>Returns "ok" on success, otherwise what Windows
        /// answered, in user-readable form.</summary>
        public static async Task<string> SetWifiRadioAsync(bool on)
        {
            try
            {
                var access = await Radio.RequestAccessAsync();
                if (access != RadioAccessStatus.Allowed)
                {
                    LogWifiRt($"SetWifiRadio(on={on}): Radio.RequestAccess -> {access}.");
                    return $"Windows did not grant radio access ({access}). Use Windows Wi-Fi Settings instead:";
                }
                var radio = await GetWifiRadioAsync();
                if (radio == null) return "No Wi-Fi radio found on this PC.";
                var result = await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
                LogWifiRt($"SetWifiRadio(on={on}): SetStateAsync -> {result} (state now {radio.State}).");
                return result == RadioAccessStatus.Allowed
                    ? "ok"
                    : $"Windows refused the radio change ({result}). The radio may be controlled by a hardware switch, a driver or group policy — use Windows Wi-Fi Settings instead:";
            }
            catch (Exception ex)
            {
                LogWifiRt($"SetWifiRadio(on={on}) exception: {ex.Message}");
                return $"The radio change failed: {ex.Message}";
            }
        }

        // ---------------------------------------------------------------
        // Scan / list / connection state
        // ---------------------------------------------------------------

        public static async Task<bool> ScanAsync(WiFiAdapter adapter)
        {
            try
            {
                await adapter.ScanAsync();
                return true;
            }
            catch (Exception ex)
            {
                LogWifiRt($"ScanAsync exception: {ex.Message}");
                return false;
            }
        }

        /// <summary>The SSID of the network this adapter is currently
        /// connected to ("" when not connected / unknown).</summary>
        public static string ConnectedSsid(WiFiAdapter adapter)
        {
            try
            {
                var adapterId = adapter.NetworkAdapter?.NetworkAdapterId;
                foreach (var p in NetworkInformation.GetConnectionProfiles())
                {
                    if (p == null || !p.IsWlanConnectionProfile) continue;
                    if (p.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.None) continue;
                    if (adapterId != null && p.NetworkAdapter?.NetworkAdapterId != adapterId) continue;
                    string? ssid = p.WlanConnectionProfileDetails?.GetConnectedSsid();
                    if (!string.IsNullOrWhiteSpace(ssid)) return ssid;
                }

                var profile = NetworkInformation.GetInternetConnectionProfile();
                var details = profile?.WlanConnectionProfileDetails;
                if (profile == null || details == null) return "";
                var profileAdapterId = profile.NetworkAdapter?.NetworkAdapterId;
                if (profileAdapterId != null && adapterId != null && profileAdapterId != adapterId) return "";
                return details.GetConnectedSsid() ?? "";
            }
            catch { return ""; }
        }

        /// <summary>Builds the panel's network list from the adapter's
        /// latest scan report: hidden SSIDs skipped, duplicates merged
        /// keeping the strongest signal, connected network first, then
        /// strongest first — the same shape the native engine produced.</summary>
        public static List<WifiNetInfo> BuildNetworkList(WiFiAdapter adapter)
        {
            var result = new List<WifiNetInfo>();
            try
            {
                var report = adapter.NetworkReport;
                if (report == null) return result;
                string connected = ConnectedSsid(adapter);
                var best = new Dictionary<string, WifiNetInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var n in report.AvailableNetworks)
                {
                    string ssid = n.Ssid ?? "";
                    if (string.IsNullOrWhiteSpace(ssid)) continue; // hidden SSID
                    var sec = n.SecuritySettings;
                    var auth = sec?.NetworkAuthenticationType ?? NetworkAuthenticationType.Unknown;
                    var info = new WifiNetInfo
                    {
                        Ssid = ssid,
                        SignalBars = n.SignalBars,
                        SecurityEnabled = auth != NetworkAuthenticationType.Open80211 &&
                                          auth != NetworkAuthenticationType.None,
                        AuthLabel = AuthLabelFor(auth),
                        IsEnterprise = IsEnterpriseAuth(auth),
                        IsConnected = connected.Length > 0 &&
                                      string.Equals(ssid, connected, StringComparison.OrdinalIgnoreCase),
                        Network = n,
                        Adapter = adapter
                    };
                    if (!best.TryGetValue(ssid, out var existing) || info.SignalBars > existing.SignalBars)
                        best[ssid] = info;
                }
                result = new List<WifiNetInfo>(best.Values);
                result.Sort((a, b) =>
                {
                    if (a.IsConnected != b.IsConnected) return a.IsConnected ? -1 : 1;
                    return b.SignalBars.CompareTo(a.SignalBars);
                });
            }
            catch (Exception ex) { LogWifiRt($"BuildNetworkList exception: {ex.Message}"); }
            return result;
        }

        // ---------------------------------------------------------------
        // Connect / disconnect / forget
        // ---------------------------------------------------------------

        /// <summary>Connects and AWAITS the real outcome — unlike
        /// WlanConnect (which only starts the attempt), ConnectAsync's
        /// WiFiConnectionResult says whether it actually worked, and
        /// why not. Pass a password for a secured network without a
        /// saved profile; pass null to use the saved profile / open
        /// network (a secured network with no usable profile answers
        /// InvalidCredential, which the panel turns into the password
        /// prompt).</summary>
        public static async Task<(WiFiConnectionStatus Status, string Friendly)> ConnectAsync(WifiNetInfo net, string? password)
        {
            try
            {
                WiFiConnectionResult result;
                if (password != null)
                {
                    var credential = new PasswordCredential { Password = password };
                    result = await net.Adapter.ConnectAsync(net.Network, WiFiReconnectionKind.Automatic, credential);
                }
                else
                {
                    result = await net.Adapter.ConnectAsync(net.Network, WiFiReconnectionKind.Automatic);
                }
                LogWifiRt($"ConnectAsync('{net.Ssid}', credential={(password != null)}) -> {result.ConnectionStatus}.");
                return (result.ConnectionStatus, FriendlyStatus(result.ConnectionStatus, net.Ssid));
            }
            catch (Exception ex)
            {
                LogWifiRt($"ConnectAsync('{net.Ssid}') exception: {ex.Message}");
                return (WiFiConnectionStatus.UnspecifiedFailure, $"The connection attempt failed: {ex.Message}");
            }
        }

        public static void Disconnect(WiFiAdapter adapter)
        {
            try { adapter.Disconnect(); }
            catch (Exception ex) { LogWifiRt($"Disconnect exception: {ex.Message}"); }
        }

        /// <summary>Forget (delete the saved profile). WinRT offers
        /// apps NO profile-delete API, so this one operation uses the
        /// native engine's WlanDeleteProfile through a short-lived
        /// wlanapi handle. Windows names Wi-Fi profiles after the SSID
        /// (the native engine's own profiles included), so the SSID is
        /// the profile name; a profile renamed by hand in Windows would
        /// not be found — the caller says so when this returns
        /// false.</summary>
        public static bool ForgetViaNativeApi(string ssid)
        {
            try
            {
                if (!WifiService.TryOpen(out IntPtr handle, out Guid iface)) return false;
                try
                {
                    var info = new WifiNetworkInfo { Ssid = ssid, ProfileName = ssid };
                    bool ok = WifiService.Forget(handle, iface, info);
                    LogWifiRt($"ForgetViaNativeApi('{ssid}') -> {ok} (WlanDeleteProfile fallback — WinRT has no forget API).");
                    return ok;
                }
                finally { WifiService.Close(handle); }
            }
            catch (Exception ex)
            {
                LogWifiRt($"ForgetViaNativeApi('{ssid}') exception: {ex.Message}");
                return false;
            }
        }

        // ---------------------------------------------------------------
        // Labels
        // ---------------------------------------------------------------

        public static bool IsEnterpriseAuth(NetworkAuthenticationType auth) =>
            auth == NetworkAuthenticationType.Wpa ||
            auth == NetworkAuthenticationType.Rsna ||
            auth == NetworkAuthenticationType.Wpa3Enterprise ||
            auth == NetworkAuthenticationType.Wpa3Enterprise192Bits;

        public static string AuthLabelFor(NetworkAuthenticationType auth) => auth switch
        {
            NetworkAuthenticationType.Open80211 => "Open",
            NetworkAuthenticationType.SharedKey80211 => "WEP",
            NetworkAuthenticationType.Wpa => "WPA-Enterprise",
            NetworkAuthenticationType.WpaPsk => "WPA-Personal",
            NetworkAuthenticationType.WpaNone => "WPA (ad hoc)",
            NetworkAuthenticationType.Rsna => "WPA2-Enterprise",
            NetworkAuthenticationType.RsnaPsk => "WPA2-Personal",
            NetworkAuthenticationType.Wpa3 => "WPA3",
            NetworkAuthenticationType.Wpa3Sae => "WPA3-Personal",
            NetworkAuthenticationType.Wpa3Enterprise => "WPA3-Enterprise (802.1X)",
            NetworkAuthenticationType.Owe => "Open (OWE)",
            _ => "Secured"
        };

        /// <summary>User-readable outcome for a WiFiConnectionStatus —
        /// the panel shows this verbatim instead of failing silently.</summary>
        public static string FriendlyStatus(WiFiConnectionStatus status, string ssid) => status switch
        {
            WiFiConnectionStatus.Success => $"Connected to {ssid}.",
            WiFiConnectionStatus.InvalidCredential =>
                $"Windows rejected the password for '{ssid}' — check it and try again.",
            WiFiConnectionStatus.NetworkNotAvailable =>
                $"'{ssid}' is not available right now — it may have gone out of range. Rescan and try again.",
            WiFiConnectionStatus.AccessRevoked =>
                $"Windows revoked access to '{ssid}' mid-connection. Try again, or use Windows Wi-Fi Settings for it.",
            WiFiConnectionStatus.Timeout =>
                $"Connecting to '{ssid}' took too long and timed out.",
            WiFiConnectionStatus.UnsupportedAuthenticationProtocol =>
                $"'{ssid}' uses a security mode this app cannot join directly — connect once in Windows Wi-Fi Settings.",
            _ => $"Windows could not connect to '{ssid}' ({status}). Try Windows Wi-Fi Settings if it keeps failing."
        };
    }
}
