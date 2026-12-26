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
        {
            handle = IntPtr.Zero;
            iface = Guid.Empty;
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out handle) != 0) return false;
            var list = GetInterfaceList(handle);
            if (list.Count == 0) { WlanCloseHandle(handle, IntPtr.Zero); handle = IntPtr.Zero; return false; }
            iface = list[0];
            return true;
        }

        public static void Close(IntPtr handle)
        {
            if (handle != IntPtr.Zero) WlanCloseHandle(handle, IntPtr.Zero);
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

        public static bool? GetRadioOn(IntPtr handle, Guid iface)
        {
            if (WlanQueryInterface(handle, ref iface, WLAN_INTF_OPCODE_RADIO_STATE,
                    IntPtr.Zero, out _, out IntPtr data, IntPtr.Zero) != 0 || data == IntPtr.Zero)
                return null;
            try
            {
                var state = Marshal.PtrToStructure<WLAN_RADIO_STATE>(data);
                if (state.dwNumberOfPhysRadio == 0 || state.PhyRadioState == null || state.PhyRadioState.Length == 0)
                    return null;
                var phy = state.PhyRadioState[0];
                if (phy.dot11HardwareRadioState == DOT11_RADIO_STATE_OFF) return false;
                return phy.dot11SoftwareRadioState != DOT11_RADIO_STATE_OFF;
            }
            catch { return null; }
            finally { WlanFreeMemory(data); }
        }

        public static bool SetRadio(IntPtr handle, Guid iface, bool on)
        {
            // Read the current radio state so we keep the PHY index list intact.
            if (WlanQueryInterface(handle, ref iface, WLAN_INTF_OPCODE_RADIO_STATE,
                    IntPtr.Zero, out _, out IntPtr data, IntPtr.Zero) != 0 || data == IntPtr.Zero)
                return false;
            IntPtr setPtr = IntPtr.Zero;
            try
            {
                var state = Marshal.PtrToStructure<WLAN_RADIO_STATE>(data);
                if (state.PhyRadioState == null) return false;
                int phys = Math.Min((int)state.dwNumberOfPhysRadio, state.PhyRadioState.Length);
                if (phys == 0) return false;
                for (int i = 0; i < phys; i++)
                    state.PhyRadioState[i].dot11SoftwareRadioState = on ? DOT11_RADIO_STATE_ON : DOT11_RADIO_STATE_OFF;
                setPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WLAN_RADIO_STATE>());
                Marshal.StructureToPtr(state, setPtr, false);
                return WlanSetInterface(handle, ref iface, WLAN_INTF_OPCODE_RADIO_STATE, (uint)Marshal.SizeOf<WLAN_RADIO_STATE>(), setPtr, IntPtr.Zero) == 0;
            }
            catch { return false; }
            finally
            {
                WlanFreeMemory(data);
                if (setPtr != IntPtr.Zero) Marshal.FreeHGlobal(setPtr);
            }
        }

        /// <summary>
        /// Connects to a network. For a secured network without a saved profile,
        /// pass the password: a temporary WLAN profile XML (WPA2PSK/AES, or
        /// WPA3SAE when the network advertises it) is created first.
        /// Returns (ok, errorMessage).
        /// </summary>
        public static (bool Ok, string Error) Connect(IntPtr handle, Guid iface, WifiNetworkInfo network, string? password)
        {
            try
            {
                string profileName = network.HasProfile ? network.ProfileName : network.Ssid;
                if (!network.HasProfile)
                {
                    string xml = BuildProfileXml(network, password);
                    uint rc = WlanSetProfile(handle, ref iface, 0, xml, null, true, IntPtr.Zero, out uint reason);
                    if (rc != 0)
                        return (false, $"Could not create the Wi-Fi profile (error {rc}, reason {reason}). " +
                                       "The password may be wrong, or the network uses an enterprise security type — use Windows Wi-Fi Settings for it.");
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
                return result == 0 ? (true, "") : (false, $"WlanConnect failed (error {result}).");
            }
            catch (Exception ex) { return (false, ex.Message); }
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
                DOT11_AUTH_ALGO_WPA => "WPA-Enterprise",
                DOT11_AUTH_ALGO_RSNA => "WPA2-Enterprise",
                DOT11_AUTH_ALGO_80211_SHARED_KEY => "WEP",
                DOT11_AUTH_ALGO_80211_OPEN => "Open",
                _ => "Secured"
            };
        }

        private static string XmlEscape(string s) => s
            .Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
            .Replace("\"", "&quot;").Replace("'", "&apos;");

        private static string BuildProfileXml(WifiNetworkInfo network, string? password)
        {
            string name = XmlEscape(network.Ssid);
            if (!network.SecurityEnabled)
            {
                return $@"<?xml version=""1.0""?>
<WLANProfile xmlns=""http://www.microsoft.com/networking/WLAN/profile/v1"">
  <name>{name}</name>
  <SSIDConfig><SSID><name>{name}</name></SSID></SSIDConfig>
  <connectionType>ESS</connectionType>
  <connectionMode>auto</connectionMode>
  <MSM><security>
    <authEncryption><authentication>open</authentication><encryption>none</encryption><useOneX>false</useOneX></authEncryption>
  </security></MSM>
</WLANProfile>";
            }
            // WPA3-SAE when advertised, otherwise WPA2-PSK (transition-mode APs accept WPA2PSK too).
            string auth = network.AuthLabel.StartsWith("WPA3", StringComparison.OrdinalIgnoreCase) ? "WPA3SAE" : "WPA2PSK";
            string key = XmlEscape(password ?? "");
            return $@"<?xml version=""1.0""?>
<WLANProfile xmlns=""http://www.microsoft.com/networking/WLAN/profile/v1"">
  <name>{name}</name>
  <SSIDConfig><SSID><name>{name}</name></SSID></SSIDConfig>
  <connectionType>ESS</connectionType>
  <connectionMode>auto</connectionMode>
  <MSM><security>
    <authEncryption><authentication>{auth}</authentication><encryption>AES</encryption><useOneX>false</useOneX></authEncryption>
    <sharedKey><keyType>passPhrase</keyType><protected>false</protected><keyMaterial>{key}</keyMaterial></sharedKey>
  </security></MSM>
</WLANProfile>";
        }

        // ---------------------------------------------------------------
        // wlanapi types & P/Invoke
        // ---------------------------------------------------------------

        private const int WLAN_INTF_OPCODE_RADIO_STATE = 4;
        private const int WLAN_INTF_OPCODE_CURRENT_CONNECTION = 6;
        private const int WLAN_AVAILABLE_NETWORK_CONNECTED = 0x00000001;
        private const int WLAN_CONNECTION_MODE_PROFILE = 0;
        private const int DOT11_BSS_TYPE_INFRASTRUCTURE = 1;
        private const int WLAN_INTERFACE_STATE_CONNECTED = 1;

        private const int DOT11_RADIO_STATE_ON = 1;
        private const int DOT11_RADIO_STATE_OFF = 2;

        private const int DOT11_AUTH_ALGO_80211_OPEN = 1;
        private const int DOT11_AUTH_ALGO_80211_SHARED_KEY = 2;
        private const int DOT11_AUTH_ALGO_WPA = 3;
        private const int DOT11_AUTH_ALGO_WPA_PSK = 4;
        private const int DOT11_AUTH_ALGO_RSNA = 6;
        private const int DOT11_AUTH_ALGO_RSNA_PSK = 7;
        private const int DOT11_AUTH_ALGO_WPA3_SAE = 8;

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
    }
}
