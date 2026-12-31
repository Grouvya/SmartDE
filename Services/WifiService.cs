using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace GrouvyaDesktop.Services
{
    public class WifiNetworkInfo
    {
        public string Ssid { get; set; } = "";
        public int SignalQuality { get; set; } // 0..100
        public bool SecurityEnabled { get; set; }
        public string AuthLabel { get; set; } = "Open";
        /// <summary>DOT11_AUTH_ALGORITHM of the network as reported by
        /// WlanGetAvailableNetworkList (19.8.3: the connect profile is built
        /// from THIS, not from the display label).</summary>
        public int AuthAlgorithm { get; set; }
        /// <summary>DOT11_CIPHER_ALGORITHM of the network (CCMP/TKIP/…).</summary>
        public int CipherAlgorithm { get; set; }
        public string ProfileName { get; set; } = ""; // saved profile name, "" when not saved
        public bool HasProfile => !string.IsNullOrEmpty(ProfileName);
        public bool IsConnected { get; set; }
    }

    public class WifiConnectionInfo
    {
        public string Ssid { get; set; } = "";
        public int SignalQuality { get; set; }
        public string ProfileName { get; set; } = "";
    }

    /// <summary>
    /// Wi-Fi via the Windows Native WiFi API (wlanapi.dll P/Invoke) — the TFM
    /// (net11.0-windows, no version suffix) has no WinRT WiFi projection, so
    /// this uses the same API the classic `netsh wlan` tooling is built on.
    /// Supports: current connection, available-network scan/list, connect
    /// (open networks directly; secured networks via a generated WPA2/WPA3
    /// profile XML), disconnect, forget (delete profile) and the software
    /// radio on/off switch.
    /// </summary>
    public static class WifiService
    {
        // ---------------------------------------------------------------
        // Public API
        // ---------------------------------------------------------------

        public static bool TryOpen(out IntPtr handle, out Guid iface)
            => TryOpenEx(out handle, out iface, out _);

        /// <summary>TryOpen with the Win32 error surfaced (19.8.3):
        /// ERROR_SERVICE_NOT_ACTIVE (1062) means the WLAN AutoConfig
        /// service (WlanSvc) is not running — the panel says so instead of
        /// the misleading "no Wi-Fi adapter found".</summary>
        public static bool TryOpenEx(out IntPtr handle, out Guid iface, out uint error)
        {
            handle = IntPtr.Zero;
            iface = Guid.Empty;
            error = WlanOpenHandle(2, IntPtr.Zero, out _, out handle);
            if (error != 0) { handle = IntPtr.Zero; return false; }
            var list = GetInterfaceList(handle);
            if (list.Count == 0) { WlanCloseHandle(handle, IntPtr.Zero); handle = IntPtr.Zero; return false; }
            iface = list[0];
            return true;
        }

        public const uint ErrorServiceNotActive = 1062; // ERROR_SERVICE_NOT_ACTIVE
        public const uint ErrorAccessDenied = 5;        // ERROR_ACCESS_DENIED

        public static void Close(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;
            lock (_notifLock) { _notificationHandles.Remove(handle); }
            try { WlanCloseHandle(handle, IntPtr.Zero); } catch { }
        }

        public static bool ForgetOnAnyInterface(string ssid, Guid? preferredIface = null)
        {
            if (string.IsNullOrWhiteSpace(ssid)) return false;
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out IntPtr handle) != 0 || handle == IntPtr.Zero)
                return false;
            try
            {
                var ifaces = GetInterfaceList(handle);
                if (preferredIface.HasValue && preferredIface.Value != Guid.Empty && ifaces.Contains(preferredIface.Value))
                {
                    ifaces.Remove(preferredIface.Value);
                    ifaces.Insert(0, preferredIface.Value);
                }
                foreach (var iface in ifaces)
                {
                    var guid = iface;
                    if (WlanDeleteProfile(handle, ref guid, ssid, IntPtr.Zero) == 0)
                        return true;
                }
                return false;
            }
            catch { return false; }
            finally { Close(handle); }
        }

        public static WifiConnectionInfo? GetCurrentConnection(IntPtr handle, Guid iface)
        {
            if (WlanQueryInterface(handle, ref iface, WLAN_INTF_OPCODE_CURRENT_CONNECTION,
                    IntPtr.Zero, out _, out IntPtr data, IntPtr.Zero) != 0 || data == IntPtr.Zero)
                return null;
            try
            {
                var attrs = Marshal.PtrToStructure<WLAN_CONNECTION_ATTRIBUTES>(data);
                if (attrs.isState != WLAN_INTERFACE_STATE_CONNECTED) return null;
                return new WifiConnectionInfo
                {
                    Ssid = SsidToString(attrs.wlanAssociationAttributes.dot11Ssid),
                    SignalQuality = (int)attrs.wlanAssociationAttributes.wlanSignalQuality,
                    ProfileName = attrs.strProfileName ?? ""
                };
            }
            catch { return null; }
            finally { WlanFreeMemory(data); }
        }

        public static List<WifiNetworkInfo> GetAvailableNetworks(IntPtr handle, Guid iface)
        {
            var result = new List<WifiNetworkInfo>();
            if (WlanGetAvailableNetworkList(handle, ref iface, 0, IntPtr.Zero, out IntPtr data) != 0 || data == IntPtr.Zero)
                return result;
            try
            {
                var header = Marshal.PtrToStructure<WLAN_AVAILABLE_NETWORK_LIST_HEAD>(data);
                int size = Marshal.SizeOf<WLAN_AVAILABLE_NETWORK>();
                long offset = Marshal.SizeOf<WLAN_AVAILABLE_NETWORK_LIST_HEAD>();
                var current = GetCurrentConnection(handle, iface);
                var best = new Dictionary<string, WifiNetworkInfo>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < (int)header.dwNumberOfItems; i++)
                {
                    var net = Marshal.PtrToStructure<WLAN_AVAILABLE_NETWORK>(data + (int)(offset + (long)i * size));
                    string ssid = SsidToString(net.dot11Ssid);
                    if (string.IsNullOrWhiteSpace(ssid)) continue; // hidden SSID
                    var info = new WifiNetworkInfo
                    {
                        Ssid = ssid,
                        SignalQuality = (int)net.wlanSignalQuality,
                        SecurityEnabled = net.bSecurityEnabled,
                        AuthLabel = AuthLabelFor(net.dot11DefaultAuthAlgorithm, net.bSecurityEnabled),
                        AuthAlgorithm = net.dot11DefaultAuthAlgorithm,
                        CipherAlgorithm = net.dot11DefaultCipherAlgorithm,
                        ProfileName = net.strProfileName ?? "",
                        IsConnected = (net.dwFlags & WLAN_AVAILABLE_NETWORK_CONNECTED) != 0
                    };
                    if (!best.TryGetValue(ssid, out var existing) || info.SignalQuality > existing.SignalQuality)
                        best[ssid] = info;
                }
                result = best.Values
                    .OrderByDescending(n => n.IsConnected)
                    .ThenByDescending(n => n.SignalQuality)
                    .ToList();
                if (current != null)
                    foreach (var n in result) if (n.Ssid == current.Ssid) n.IsConnected = true;
                return result;
            }
            catch { return result; }
            finally { WlanFreeMemory(data); }
        }

        public static void Scan(IntPtr handle, Guid iface)
        {
            try { WlanScan(handle, ref iface, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); } catch { }
        }

        // ---------------------------------------------------------------
        // Radio state — 19.8.3 rewrite. Two bugs made the toggle dead:
        //  1. The opcode constants were WRONG: the code used 4 and 6, but
        //     WLAN_INTF_OPCODE values are wlan_intf_opcode_radio_state =
        //     0x10000004 and wlan_intf_opcode_current_connection =
        //     0x10000007. Every radio query/set therefore failed with
        //     ERROR_INVALID_PARAMETER (87), GetRadioOn returned null and
        //     SetRadio returned false — and the panel ignored the false,
        //     so the toggle looked alive but did nothing.
        //  2. WLAN_RADIO_STATE is a VARIABLE-length struct (a DWORD count
        //     followed by that many DOT11_RADIO_STATE entries — the C
        //     header declares the array with size 1). Marshalling it as a
        //     fixed 64-entry managed array reads/writes far past the
        //     buffer WlanSvc allocated. The state is now parsed and built
        //     byte-by-byte at the documented offsets.
        // ---------------------------------------------------------------

        private const int RadioStateEntrySize = 12; // DWORD phyIndex + DOT11_RADIO_STATE sw + hw

        private static List<(uint PhyIndex, int Software, int Hardware)>? ReadRadioStates(IntPtr handle, Guid iface, out uint error)
        {
            error = WlanQueryInterface(handle, ref iface, WLAN_INTF_OPCODE_RADIO_STATE,
                IntPtr.Zero, out _, out IntPtr data, IntPtr.Zero);
            if (error != 0 || data == IntPtr.Zero) return null;
            try
            {
                uint count = (uint)Marshal.ReadInt32(data, 0);
                if (count == 0 || count > 64) return null;
                var list = new List<(uint, int, int)>();
                for (int i = 0; i < count; i++)
                {
                    int off = 4 + i * RadioStateEntrySize;
                    uint phy = (uint)Marshal.ReadInt32(data, off);
                    int sw = Marshal.ReadInt32(data, off + 4);
                    int hw = Marshal.ReadInt32(data, off + 8);
                    list.Add((phy, sw, hw));
                }
                return list;
            }
            catch { return null; }
            finally { WlanFreeMemory(data); }
        }

        public static bool? GetRadioOn(IntPtr handle, Guid iface)
        {
            var states = ReadRadioStates(handle, iface, out _);
            if (states == null || states.Count == 0) return null;
            if (states.Any(phy => phy.Hardware == DOT11_RADIO_STATE_OFF)) return false;
            return states.All(phy => phy.Software != DOT11_RADIO_STATE_OFF);
        }

        /// <summary>Sets the software radio state on every PHY of the
        /// interface. Returns (Ok, Win32Error): ERROR_ACCESS_DENIED (5) is
        /// common when the radio is governed by a hardware switch / group
        /// policy — the caller surfaces it and offers the Windows Wi-Fi
        /// Settings page as the fallback instead of failing silently.</summary>
        public static (bool Ok, uint Error) SetRadio(IntPtr handle, Guid iface, bool on)
        {
            var states = ReadRadioStates(handle, iface, out uint readError);
            if (states == null || states.Count == 0)
            {
                LogWifi($"SetRadio(on={on}): could not read current radio state (query error {readError}); cannot build a valid set buffer.");
                return (false, readError != 0 ? readError : 87);
            }
            try
            {
                string desc = string.Join(", ", states.ConvertAll(s => $"phy {s.PhyIndex} (sw={s.Software}, hw={s.Hardware})"));
                LogWifi($"SetRadio(on={on}): adapter reports {states.Count} PHY(s): {desc}.");

                // Per Win32 WlanSetInterface(wlan_intf_opcode_radio_state), SET takes a single
                // 12-byte WLAN_PHY_RADIO_STATE struct per call (dwPhyIndex, software, hardware)
                // with NO leading count DWORD.
                bool anyFailed = false;
                uint lastError = 0;
                foreach (var phy in states)
                {
                    uint rc = SetSinglePhyRadio(handle, iface, phy.PhyIndex, on, hardwareState: 0, label: $"phy {phy.PhyIndex} (hw=unknown)");
                    if (rc == 87)
                    {
                        rc = SetSinglePhyRadio(handle, iface, phy.PhyIndex, on, hardwareState: phy.Hardware, label: $"phy {phy.PhyIndex} (hw=as-read)");
                    }
                    if (rc != 0)
                    {
                        anyFailed = true;
                        lastError = rc;
                        if (rc != 87) break;
                    }
                }
                return (!anyFailed, anyFailed ? lastError : 0);
            }
            catch (Exception ex) { LogWifi($"SetRadio exception: {ex.Message}"); return (false, (uint)ex.HResult); }
        }

        private static uint SetSinglePhyRadio(IntPtr handle, Guid iface, uint phyIndex, bool on, int hardwareState, string label)
        {
            const int size = RadioStateEntrySize; // 12 bytes: WLAN_PHY_RADIO_STATE
            IntPtr setPtr = Marshal.AllocHGlobal(size);
            try
            {
                int swState = on ? DOT11_RADIO_STATE_ON : DOT11_RADIO_STATE_OFF;
                Marshal.WriteInt32(setPtr, 0, (int)phyIndex);
                Marshal.WriteInt32(setPtr, 4, swState);
                Marshal.WriteInt32(setPtr, 8, hardwareState);
                uint rc = WlanSetInterface(handle, ref iface, WLAN_INTF_OPCODE_RADIO_STATE, (uint)size, setPtr, IntPtr.Zero);
                LogWifi($"SetRadio [{label}]: phy={phyIndex}, sw={swState}, hw={hardwareState}, size={size} -> result {rc}.");
                return rc;
            }
            finally { Marshal.FreeHGlobal(setPtr); }
        }

        private static void LogWifi(string message)
        {
            try
            {
                string dir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "app.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] WiFi: {message}{Environment.NewLine}");
            }
            catch { }
        }

        /// <summary>DOT11_AUTH_ALGO values that need 802.1X credentials —
        /// a password box can never satisfy them.</summary>
        private static bool IsEnterpriseAuth(int auth) =>
            auth == DOT11_AUTH_ALGO_WPA || auth == DOT11_AUTH_ALGO_RSNA ||
            auth == DOT11_AUTH_ALGO_WPA3 || auth == DOT11_AUTH_ALGO_WPA3_ENT;

        /// <summary>
        /// Connects to a network. For a secured network without a saved profile,
        /// pass the password: a WLAN profile XML built from the network's
        /// ACTUAL auth/cipher (read from WLAN_AVAILABLE_NETWORK — 19.8.3;
        /// before, the auth was guessed from the display label and the SSID
        /// hex was missing, so WlanSetProfile / the association failed for
        /// many real networks) is created first via WlanSetProfile, then
        /// WlanConnect runs in profile mode. WlanConnect only STARTS the
        /// attempt — the real outcome arrives asynchronously through the
        /// WLAN notification subscription (see ConnectionCompleted).
        /// Returns (ok, errorMessage) for the synchronous part.
        /// </summary>
        public static (bool Ok, string Error) Connect(IntPtr handle, Guid iface, WifiNetworkInfo network, string? password)
        {
            try
            {
                if (network.SecurityEnabled && !network.HasProfile && (IsEnterpriseAuth(network.AuthAlgorithm) ||
                    network.AuthLabel.Contains("Enterprise", StringComparison.OrdinalIgnoreCase)))
                    return (false, $"'{network.Ssid}' uses enterprise security (802.1X) — it needs a username/certificate, " +
                                   "not just a password. Connect to it once from Windows Wi-Fi Settings; Smart DE can use the saved profile afterwards.");

                string profileName = network.HasProfile ? network.ProfileName : network.Ssid;
                if (!network.HasProfile)
                {
                    string xml = BuildProfileXml(network, password);
                    uint rc = WlanSetProfile(handle, ref iface, 0, xml, null, true, IntPtr.Zero, out uint reason);
                    if (rc != 0)
                    {
                        LogWifi($"Connect('{network.Ssid}'): WlanSetProfile failed error {rc}, reason {reason} ({ReasonCodeToString(reason)}).");
                        return (false, $"Could not create the Wi-Fi profile for '{network.Ssid}' (error {rc}: {ReasonCodeToString(reason)}). " +
                                       "The password may be wrong, or the network's security type is not supported here — use Windows Wi-Fi Settings for it.");
                    }
                }
                var pars = new WLAN_CONNECTION_PARAMETERS
                {
                    wlanConnectionMode = WLAN_CONNECTION_MODE_PROFILE,
                    strProfileName = profileName,
                    pDot11Ssid = IntPtr.Zero,
                    pDesiredBssidList = IntPtr.Zero,
                    dot11BssType = DOT11_BSS_TYPE_INFRASTRUCTURE,
                    dwFlags = 0
                };
                uint result = WlanConnect(handle, ref iface, ref pars, IntPtr.Zero);
                if (result != 0) LogWifi($"Connect('{network.Ssid}'): WlanConnect failed error {result}.");
                return result == 0 ? (true, "") : (false, $"WlanConnect failed (error {result}).");
            }
            catch (Exception ex) { LogWifi($"Connect exception: {ex.Message}"); return (false, ex.Message); }
        }

        public static bool Disconnect(IntPtr handle, Guid iface)
        {
            try { return WlanDisconnect(handle, ref iface, IntPtr.Zero) == 0; }
            catch { return false; }
        }

        public static bool Forget(IntPtr handle, Guid iface, WifiNetworkInfo network)
        {
            try
            {
                string profile = network.HasProfile ? network.ProfileName : network.Ssid;
                return WlanDeleteProfile(handle, ref iface, profile, IntPtr.Zero) == 0;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------
        // Connection-result notifications (19.8.3)
        //
        // WlanConnect is asynchronous: a 0 return only means the attempt
        // STARTED. Before this pass the panel toasted "Connecting…" and
        // re-rendered 2 s later whether the association had succeeded,
        // failed with a wrong password, or never happened — silent
        // failure. The panel now subscribes here: WlanRegisterNotification
        // (source ACM) delivers wlan_notification_acm_connection_complete
        // (15) and wlan_notification_acm_connection_attempt_fail (16)
        // with a WLAN_CONNECTION_NOTIFICATION_DATA whose wlanReasonCode
        // says exactly why (0 = success). The reason code is translated
        // with WlanReasonCodeToString and raised on ConnectionCompleted;
        // the panel shows the real outcome.
        // ---------------------------------------------------------------

        /// <summary>(profileName, success, reasonCode, reasonText) —
        /// raised on a wlanapi callback thread; subscribers must marshal
        /// to their UI thread.</summary>
        public static event Action<string, bool, uint, string>? ConnectionCompleted;

        private static WLAN_NOTIFICATION_CALLBACK? _notificationCallback; // keep the delegate alive
        private static readonly object _notifLock = new();
        private static readonly HashSet<IntPtr> _notificationHandles = new();

        public static void RegisterNotifications(IntPtr handle)
        {
            try
            {
                if (handle == IntPtr.Zero) return;
                lock (_notifLock)
                {
                    if (_notificationHandles.Contains(handle)) return;
                    _notificationCallback ??= OnWlanNotification;
                    uint rc = WlanRegisterNotification(handle, WLAN_NOTIFICATION_SOURCE_ACM, false,
                        _notificationCallback, IntPtr.Zero, IntPtr.Zero, out _);
                    if (rc == 0) _notificationHandles.Add(handle);
                    else LogWifi($"WlanRegisterNotification failed: error {rc}.");
                }
            }
            catch (Exception ex) { LogWifi($"RegisterNotifications exception: {ex.Message}"); }
        }

        private static void OnWlanNotification(ref WLAN_NOTIFICATION_DATA data, IntPtr context)
        {
            try
            {
                if (data.NotificationSource != WLAN_NOTIFICATION_SOURCE_ACM) return;
                if (data.NotificationCode != WLAN_NOTIFICATION_ACM_CONNECTION_COMPLETE &&
                    data.NotificationCode != WLAN_NOTIFICATION_ACM_CONNECTION_ATTEMPT_FAIL) return;
                if (data.pData == IntPtr.Zero || data.dwDataSize < (uint)Marshal.SizeOf<WLAN_CONNECTION_NOTIFICATION_DATA>()) return;
                var conn = Marshal.PtrToStructure<WLAN_CONNECTION_NOTIFICATION_DATA>(data.pData);
                bool success = data.NotificationCode == WLAN_NOTIFICATION_ACM_CONNECTION_COMPLETE &&
                               conn.wlanReasonCode == WLAN_REASON_CODE_SUCCESS;
                string profile = conn.strProfileName ?? "";
                string ssid = SsidToString(conn.dot11Ssid);
                string label = !string.IsNullOrEmpty(ssid) ? ssid : profile;
                string reasonText = success ? "" : ReasonCodeToString(conn.wlanReasonCode);
                LogWifi($"Connection result for '{label}': {(success ? "connected" : $"failed, reason {conn.wlanReasonCode} ({reasonText})")}.");
                ConnectionCompleted?.Invoke(label, success, conn.wlanReasonCode, reasonText);
            }
            catch { }
        }

        /// <summary>Human-readable text for a WLAN reason code, via the
        /// API's own translator (WlanReasonCodeToString).</summary>
        public static string ReasonCodeToString(uint reasonCode)
        {
            try
            {
                var sb = new StringBuilder(512);
                if (WlanReasonCodeToString(reasonCode, (uint)sb.Capacity, sb, IntPtr.Zero) == 0 && sb.Length > 0)
                    return sb.ToString().Trim();
            }
            catch { }
            return $"reason {reasonCode}";
        }

        // ---------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------

        private static List<Guid> GetInterfaceList(IntPtr handle)
        {
            var guids = new List<Guid>();
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out IntPtr data) != 0 || data == IntPtr.Zero) return guids;
            try
            {
                var header = Marshal.PtrToStructure<WLAN_INTERFACE_INFO_LIST_HEAD>(data);
                int size = Marshal.SizeOf<WLAN_INTERFACE_INFO>();
                long offset = Marshal.SizeOf<WLAN_INTERFACE_INFO_LIST_HEAD>();
                for (int i = 0; i < (int)header.dwNumberOfItems; i++)
                {
                    var info = Marshal.PtrToStructure<WLAN_INTERFACE_INFO>(data + (int)(offset + (long)i * size));
                    guids.Add(info.InterfaceGuid);
                }
            }
            catch { }
            finally { WlanFreeMemory(data); }
            return guids;
        }

        private static string SsidToString(DOT11_SSID ssid)
        {
            if (ssid.ucSSID == null || ssid.uSSIDLength == 0) return "";
            int len = Math.Min((int)ssid.uSSIDLength, ssid.ucSSID.Length);
            return Encoding.UTF8.GetString(ssid.ucSSID, 0, len);
        }

        private static string AuthLabelFor(int auth, bool securityEnabled)
        {
            if (!securityEnabled) return "Open";
            return auth switch
            {
                DOT11_AUTH_ALGO_WPA_PSK => "WPA-Personal",
                DOT11_AUTH_ALGO_RSNA_PSK => "WPA2-Personal",
                DOT11_AUTH_ALGO_WPA3_SAE => "WPA3-Personal",
                DOT11_AUTH_ALGO_OWE => "Open (OWE)",
                DOT11_AUTH_ALGO_WPA => "WPA-Enterprise",
                DOT11_AUTH_ALGO_RSNA => "WPA2-Enterprise",
                DOT11_AUTH_ALGO_WPA3 => "WPA3-Enterprise (192-bit)",
                DOT11_AUTH_ALGO_WPA3_ENT => "WPA3-Enterprise",
                DOT11_AUTH_ALGO_80211_SHARED_KEY => "WEP",
                DOT11_AUTH_ALGO_80211_OPEN => "Open",
                _ => "Secured"
            };
        }

        private static string XmlEscape(string s) => s
            .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
            .Replace("\"", "&quot;").Replace("'", "&apos;");

        private static string CipherLabelFor(int cipher) => cipher switch
        {
            DOT11_CIPHER_ALGO_CCMP => "AES",
            DOT11_CIPHER_ALGO_TKIP => "TKIP",
            DOT11_CIPHER_ALGO_GCMP or DOT11_CIPHER_ALGO_GCMP_256 => "GCMP",
            DOT11_CIPHER_ALGO_WEP40 => "WEP",
            DOT11_CIPHER_ALGO_WEP104 => "WEP",
            DOT11_CIPHER_ALGO_WEP => "WEP",
            _ => "AES"
        };

        /// <summary>Builds the WLAN profile XML (schema
        /// http://www.microsoft.com/networking/WLAN/profile/v1) from the
        /// network's ACTUAL auth/cipher algorithms, with the SSID carried
        /// as both &lt;hex&gt; (the exact UTF-8 bytes — required for
        /// non-ASCII SSIDs and for reliable profile matching) and
        /// &lt;name&gt;.</summary>
        private static string BuildProfileXml(WifiNetworkInfo network, string? password)
        {
            string name = XmlEscape(network.Ssid);
            string hex = Convert.ToHexString(Encoding.UTF8.GetBytes(network.Ssid));
            string ssidConfig = $"<SSIDConfig><SSID><hex>{hex}</hex><name>{name}</name></SSID></SSIDConfig>";
            if (!network.SecurityEnabled || network.AuthAlgorithm == DOT11_AUTH_ALGO_80211_OPEN ||
                network.AuthAlgorithm == DOT11_AUTH_ALGO_OWE)
            {
                string authXml = network.AuthAlgorithm == DOT11_AUTH_ALGO_OWE ? "OWE" : "open";
                string encXml = network.AuthAlgorithm == DOT11_AUTH_ALGO_OWE ? "AES" : "none";
                return $@"<?xml version=""1.0""?>
<WLANProfile xmlns=""http://www.microsoft.com/networking/WLAN/profile/v1"">
  <name>{name}</name>
  {ssidConfig}
  <connectionType>ESS</connectionType>
  <connectionMode>auto</connectionMode>
  <MSM><security>
    <authEncryption><authentication>{authXml}</authentication><encryption>{encXml}</encryption><useOneX>false</useOneX></authEncryption>
  </security></MSM>
</WLANProfile>";
            }
            string key = XmlEscape(password ?? "");
            if (network.AuthAlgorithm == DOT11_AUTH_ALGO_80211_SHARED_KEY)
            {
                // Legacy WEP with shared-key authentication.
                return $@"<?xml version=""1.0""?>
<WLANProfile xmlns=""http://www.microsoft.com/networking/WLAN/profile/v1"">
  <name>{name}</name>
  {ssidConfig}
  <connectionType>ESS</connectionType>
  <connectionMode>auto</connectionMode>
  <MSM><security>
    <authEncryption><authentication>shared</authentication><encryption>WEP</encryption><useOneX>false</useOneX></authEncryption>
    <sharedKey><keyType>networkKey</keyType><protected>false</protected><keyMaterial>{key}</keyMaterial></sharedKey>
  </security></MSM>
</WLANProfile>";
            }
            // Personal PSK family — auth + cipher from the network itself:
            // WPA3-SAE (8), WPA2-PSK/RSNA_PSK (7), WPA-PSK (4). Cipher from
            // DOT11_CIPHER_ALGORITHM (CCMP→AES, TKIP→TKIP, GCMP…).
            string auth = network.AuthAlgorithm switch
            {
                DOT11_AUTH_ALGO_WPA3_SAE => "WPA3SAE",
                DOT11_AUTH_ALGO_WPA_PSK => "WPAPSK",
                _ => "WPA2PSK"
            };
            string cipher = CipherLabelFor(network.CipherAlgorithm) switch
            {
                "TKIP" => "TKIP",
                "WEP" => "WEP",
                _ => "AES"
            };
            return $@"<?xml version=""1.0""?>
<WLANProfile xmlns=""http://www.microsoft.com/networking/WLAN/profile/v1"">
  <name>{name}</name>
  {ssidConfig}
  <connectionType>ESS</connectionType>
  <connectionMode>auto</connectionMode>
  <MSM><security>
    <authEncryption><authentication>{auth}</authentication><encryption>{cipher}</encryption><useOneX>false</useOneX></authEncryption>
    <sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>{key}</keyMaterial></sharedKey>
  </security></MSM>
</WLANProfile>";
        }

        // ---------------------------------------------------------------
        // wlanapi types & P/Invoke
        // ---------------------------------------------------------------

        // WLAN_INTF_OPCODE values from Windows SDK um\wlanapi.h (wlan_intf_opcode_autoconf_start = 0)
        private const int WLAN_INTF_OPCODE_RADIO_STATE = 4;        // wlan_intf_opcode_radio_state
        private const int WLAN_INTF_OPCODE_CURRENT_CONNECTION = 7; // wlan_intf_opcode_current_connection
        private const int WLAN_AVAILABLE_NETWORK_CONNECTED = 0x00000001;
        private const int WLAN_CONNECTION_MODE_PROFILE = 0;
        private const int DOT11_BSS_TYPE_INFRASTRUCTURE = 1;
        private const int WLAN_INTERFACE_STATE_CONNECTED = 1;

        private const int DOT11_RADIO_STATE_ON = 1;
        private const int DOT11_RADIO_STATE_OFF = 2;

        // DOT11_AUTH_ALGORITHM values from Windows SDK shared\wlantypes.h
        private const int DOT11_AUTH_ALGO_80211_OPEN = 1;
        private const int DOT11_AUTH_ALGO_80211_SHARED_KEY = 2;
        private const int DOT11_AUTH_ALGO_WPA = 3;
        private const int DOT11_AUTH_ALGO_WPA_PSK = 4;
        private const int DOT11_AUTH_ALGO_RSNA = 6;
        private const int DOT11_AUTH_ALGO_RSNA_PSK = 7;
        private const int DOT11_AUTH_ALGO_WPA3 = 8;      // WPA3-Enterprise 192-bit
        private const int DOT11_AUTH_ALGO_WPA3_SAE = 9;  // WPA3-Personal
        private const int DOT11_AUTH_ALGO_OWE = 10;      // Opportunistic Wireless Encryption (Enhanced Open)
        private const int DOT11_AUTH_ALGO_WPA3_ENT = 11; // WPA3-Enterprise

        private const int DOT11_CIPHER_ALGO_NONE = 0;
        private const int DOT11_CIPHER_ALGO_WEP40 = 1;
        private const int DOT11_CIPHER_ALGO_TKIP = 2;
        private const int DOT11_CIPHER_ALGO_CCMP = 4;
        private const int DOT11_CIPHER_ALGO_WEP104 = 5;
        private const int DOT11_CIPHER_ALGO_GCMP = 8;
        private const int DOT11_CIPHER_ALGO_GCMP_256 = 9;
        private const int DOT11_CIPHER_ALGO_WEP = 0x101;

        // WLAN_NOTIFICATION_ACM values from Windows SDK um\wlanapi.h (L2_NOTIFICATION_CODE_PUBLIC_BEGIN = 0)
        private const uint WLAN_NOTIFICATION_SOURCE_ACM = 0x00000008;
        private const uint WLAN_NOTIFICATION_ACM_CONNECTION_COMPLETE = 10;
        private const uint WLAN_NOTIFICATION_ACM_CONNECTION_ATTEMPT_FAIL = 11;
        private const uint WLAN_REASON_CODE_SUCCESS = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct DOT11_SSID
        {
            public uint uSSIDLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public byte[] ucSSID;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_INTERFACE_INFO
        {
            public Guid InterfaceGuid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strInterfaceDescription;
            public int isState;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WLAN_INTERFACE_INFO_LIST_HEAD
        {
            public uint dwNumberOfItems;
            public uint dwIndex;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_AVAILABLE_NETWORK
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strProfileName;
            public DOT11_SSID dot11Ssid;
            public int dot11BssType;
            public uint uNumberOfBssids;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bNetworkConnectable;
            public uint wlanNotConnectableReason;
            public uint uNumberOfPhyTypes;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
            public int[] dot11PhyTypes;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bMorePhyTypes;
            public uint wlanSignalQuality;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bSecurityEnabled;
            public int dot11DefaultAuthAlgorithm;
            public int dot11DefaultCipherAlgorithm;
            public uint dwFlags;
            public uint dwReserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WLAN_AVAILABLE_NETWORK_LIST_HEAD
        {
            public uint dwNumberOfItems;
            public uint dwIndex;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WLAN_ASSOCIATION_ATTRIBUTES
        {
            public DOT11_SSID dot11Ssid;
            public int dot11BssType;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
            public byte[] dot11Bssid;
            public int dot11PhyType;
            public uint uDot11PhyIndex;
            public uint wlanSignalQuality;
            public uint ulRxRate;
            public uint ulTxRate;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WLAN_SECURITY_ATTRIBUTES
        {
            [MarshalAs(UnmanagedType.Bool)]
            public bool bSecurityEnabled;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bOneXEnabled;
            public int dot11AuthAlgorithm;
            public int dot11CipherAlgorithm;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_CONNECTION_ATTRIBUTES
        {
            public int isState;
            public int wlanConnectionMode;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strProfileName;
            public WLAN_ASSOCIATION_ATTRIBUTES wlanAssociationAttributes;
            public WLAN_SECURITY_ATTRIBUTES wlanSecurityAttributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DOT11_RADIO_STATE_INFO
        {
            public uint dot11PhyIndex;
            public int dot11SoftwareRadioState;
            public int dot11HardwareRadioState;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WLAN_RADIO_STATE
        {
            public uint dwNumberOfPhysRadio;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)]
            public DOT11_RADIO_STATE_INFO[] PhyRadioState;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_CONNECTION_PARAMETERS
        {
            public int wlanConnectionMode;
            public string? strProfileName;
            public IntPtr pDot11Ssid;
            public IntPtr pDesiredBssidList;
            public int dot11BssType;
            public uint dwFlags;
        }

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanGetAvailableNetworkList(IntPtr hClientHandle, ref Guid pInterfaceGuid, uint dwFlags, IntPtr pReserved, out IntPtr ppAvailableNetworkList);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanQueryInterface(IntPtr hClientHandle, ref Guid pInterfaceGuid, int OpCode, IntPtr pReserved, out uint pdwDataSize, out IntPtr ppData, IntPtr pWlanOpcodeValueType);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanSetInterface(IntPtr hClientHandle, ref Guid pInterfaceGuid, int OpCode, uint dwDataSize, IntPtr pData, IntPtr pReserved);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanScan(IntPtr hClientHandle, ref Guid pInterfaceGuid, IntPtr pDot11Ssid, IntPtr pIeData, IntPtr pReserved);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanConnect(IntPtr hClientHandle, ref Guid pInterfaceGuid, ref WLAN_CONNECTION_PARAMETERS pConnectionParameters, IntPtr pReserved);

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanDisconnect(IntPtr hClientHandle, ref Guid pInterfaceGuid, IntPtr pReserved);

        [DllImport("wlanapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint WlanSetProfile(IntPtr hClientHandle, ref Guid pInterfaceGuid, uint dwFlags, string strProfileXml, string? strAllUserProfileSecurity, [MarshalAs(UnmanagedType.Bool)] bool bOverwrite, IntPtr pReserved, out uint pdwReasonCode);

        [DllImport("wlanapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint WlanDeleteProfile(IntPtr hClientHandle, ref Guid pInterfaceGuid, string strProfileName, IntPtr pReserved);

        [DllImport("wlanapi.dll")]
        private static extern void WlanFreeMemory(IntPtr pMemory);

        private delegate void WLAN_NOTIFICATION_CALLBACK(ref WLAN_NOTIFICATION_DATA pNotifData, IntPtr pContext);

        [StructLayout(LayoutKind.Sequential)]
        private struct WLAN_NOTIFICATION_DATA
        {
            public uint NotificationSource;
            public uint NotificationCode;
            public Guid InterfaceGuid;
            public uint dwDataSize;
            public IntPtr pData;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WLAN_CONNECTION_NOTIFICATION_DATA
        {
            public int wlanConnectionMode;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string strProfileName;
            public DOT11_SSID dot11Ssid;
            public int dot11BssType;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bSecurityEnabled;
            public uint wlanReasonCode;
            public uint dwFlags;
            // (followed in the native struct by a variable-length profile
            // XML string — not read here)
        }

        [DllImport("wlanapi.dll", SetLastError = true)]
        private static extern uint WlanRegisterNotification(IntPtr hClientHandle, uint dwNotifSource,
            [MarshalAs(UnmanagedType.Bool)] bool bIgnorePrevState, WLAN_NOTIFICATION_CALLBACK funcCallback,
            IntPtr pCallbackContext, IntPtr pReserved, out uint pdwPrevNotifSource);

        [DllImport("wlanapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint WlanReasonCodeToString(uint dwReasonCode, uint dwBufferSize,
            StringBuilder pStringBuffer, IntPtr pReserved);
    }
}
