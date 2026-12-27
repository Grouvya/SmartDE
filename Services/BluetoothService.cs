using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace GrouvyaDesktop.Services
{
    public class BluetoothDeviceInfo
    {
        public string Name { get; set; } = "";
        public ulong Address { get; set; }
        public string AddressText { get; set; } = "";
        public bool Connected { get; set; }
        public bool Remembered { get; set; }   // paired at some point
        public bool Authenticated { get; set; } // currently paired (bonded)
    }

    /// <summary>
    /// Bluetooth via the classic Win32 Bluetooth APIs (bluetoothapis.dll).
    ///
    /// What this API family can do (and what the panel uses):
    ///   • enumerate radios and read the local radio name,
    ///   • list paired / remembered / connected devices,
    ///   • run a device inquiry (nearby device discovery, takes several seconds),
    ///   • remove (unpair) a device via BluetoothRemoveDevice.
    ///
    /// What it honestly CANNOT do:
    ///   • switch the radio on/off or complete a new pairing — those live
    ///     in the WinRT APIs. Since 19.8.4 the app targets
    ///     net11.0-windows10.0.22621.0 and the Bluetooth panel is backed by
    ///     BluetoothWinRtService (Radio.SetStateAsync + DeviceInformation
    ///     pairing + watchers). This classic service is kept as a fallback
    ///     for fast enumeration/removal and is no longer the panel's path.
    /// </summary>
    public static class BluetoothService
    {
        public static bool TryGetRadioInfo(out string radioName)
        {
            radioName = "";
            var findParams = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
            IntPtr find = BluetoothFindFirstRadio(ref findParams, out IntPtr hRadio);
            if (find == IntPtr.Zero) return false;
            try
            {
                var info = new BLUETOOTH_RADIO_INFO { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_RADIO_INFO>() };
                if (BluetoothGetRadioInfo(hRadio, ref info) == 0)
                    radioName = info.szName ?? "";
                return true;
            }
            finally
            {
                BluetoothFindRadioClose(find);
                if (hRadio != IntPtr.Zero) CloseHandle(hRadio);
            }
        }

        /// <summary>Paired / remembered / connected devices (no inquiry — fast).</summary>
        public static List<BluetoothDeviceInfo> GetKnownDevices()
        {
            return Search(new BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                fReturnAuthenticated = true,
                fReturnRemembered = true,
                fReturnUnknown = false,
                fReturnConnected = true,
                fIssueInquiry = false,
                cTimeoutMultiplier = 0,
                hRadio = IntPtr.Zero
            });
        }

        /// <summary>
        /// Nearby-device discovery. BLOCKS for roughly
        /// timeoutMultiplier × 1.28 s while the radio inquires — call off the
        /// UI thread.
        /// </summary>
        public static List<BluetoothDeviceInfo> ScanNearby(byte timeoutMultiplier = 4)
        {
            return Search(new BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                fReturnAuthenticated = true,
                fReturnRemembered = true,
                fReturnUnknown = true,
                fReturnConnected = true,
                fIssueInquiry = true,
                cTimeoutMultiplier = timeoutMultiplier,
                hRadio = IntPtr.Zero
            });
        }

        private static List<BluetoothDeviceInfo> Search(BLUETOOTH_DEVICE_SEARCH_PARAMS searchParams)
        {
            var results = new List<BluetoothDeviceInfo>();
            var deviceInfo = new BLUETOOTH_DEVICE_INFO { dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>() };
            IntPtr find = BluetoothFindFirstDevice(ref searchParams, ref deviceInfo);
            if (find == IntPtr.Zero) return results;
            try
            {
                while (true)
                {
                    results.Add(ToModel(deviceInfo));
                    deviceInfo.dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>();
                    if (!BluetoothFindNextDevice(find, ref deviceInfo)) break;
                }
            }
            finally { BluetoothFindDeviceClose(find); }
            return results;
        }

        /// <summary>Unpairs/removes a device. Returns true on success.</summary>
        public static bool RemoveDevice(ulong address)
        {
            try { return BluetoothRemoveDevice(ref address) == 0; }
            catch { return false; }
        }

        private static readonly Guid AudioSinkServiceUuid = new("0000110b-0000-1000-8000-00805f9b34fb");
        private static readonly Guid HandsFreeServiceUuid = new("0000111e-0000-1000-8000-00805f9b34fb");
        private static readonly Guid HeadsetServiceUuid = new("00001108-0000-1000-8000-00805f9b34fb");
        private static readonly Guid HidServiceUuid = new("00001124-0000-1000-8000-00805f9b34fb");

        /// <summary>
        /// Enables or disables Bluetooth Classic services (A2DP Audio Sink,
        /// Hands-Free, Headset, HID, plus any installed services) via
        /// BluetoothSetServiceState. This is the Win32 mechanism Windows
        /// uses to connect/disconnect paired audio &amp; peripheral devices.
        /// </summary>
        public static bool SetDeviceServicesEnabled(ulong address, bool enable)
        {
            if (address == 0) return false;
            try
            {
                var devInfo = new BLUETOOTH_DEVICE_INFO
                {
                    dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>(),
                    Address = address
                };
                uint flags = enable ? 0x01u /* BLUETOOTH_SERVICE_ENABLE */ : 0x00u /* BLUETOOTH_SERVICE_DISABLE */;
                bool anySucceeded = false;

                var targets = new HashSet<Guid>
                {
                    AudioSinkServiceUuid,
                    HandsFreeServiceUuid,
                    HeadsetServiceUuid,
                    HidServiceUuid
                };

                try
                {
                    uint count = 32;
                    var installed = new Guid[count];
                    if (BluetoothEnumerateInstalledServices(IntPtr.Zero, ref devInfo, ref count, installed) == 0)
                    {
                        for (int i = 0; i < count && i < installed.Length; i++)
                            targets.Add(installed[i]);
                    }
                }
                catch { }

                foreach (var svc in targets)
                {
                    Guid g = svc;
                    uint rc = BluetoothSetServiceState(IntPtr.Zero, ref devInfo, ref g, flags);
                    if (rc == 0) anySucceeded = true;
                }
                return anySucceeded;
            }
            catch { return false; }
        }

        public static string FormatAddress(ulong address)
        {
            var bytes = new StringBuilder();
            for (int i = 5; i >= 0; i--)
            {
                if (bytes.Length > 0) bytes.Append(':');
                bytes.Append(((address >> (i * 8)) & 0xFF).ToString("X2"));
            }
            return bytes.ToString();
        }

        private static BluetoothDeviceInfo ToModel(BLUETOOTH_DEVICE_INFO info) => new()
        {
            Name = string.IsNullOrWhiteSpace(info.szName) ? "(unnamed device)" : info.szName,
            Address = info.Address,
            AddressText = FormatAddress(info.Address),
            Connected = info.fConnected,
            Remembered = info.fRemembered,
            Authenticated = info.fAuthenticated
        };

        // ---------------------------------------------------------------
        // bluetoothapis types & P/Invoke
        // ---------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEMTIME
        {
            public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_DEVICE_INFO
        {
            public uint dwSize;
            public ulong Address;
            public uint ulClassofDevice;
            [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
            public SYSTEMTIME stLastSeen;
            public SYSTEMTIME stLastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string szName;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            public uint dwSize;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
            [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
            [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_FIND_RADIO_PARAMS
        {
            public uint dwSize;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_RADIO_INFO
        {
            public uint dwSize;
            public ulong address;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string szName;
            public uint ulClassofDevice;
            public ushort lmpSubversion;
            public ushort manufacturer;
        }

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp, ref BLUETOOTH_DEVICE_INFO pbtdi);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO pbtdi);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS pbtfrp, out IntPtr phRadio);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern bool BluetoothFindRadioClose(IntPtr hFind);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern uint BluetoothGetRadioInfo(IntPtr hRadio, ref BLUETOOTH_RADIO_INFO pRadioInfo);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern uint BluetoothRemoveDevice(ref ulong pAddress);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern uint BluetoothEnumerateInstalledServices(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdi, ref uint pcServiceInout, [Out] Guid[] pGuidServices);

        [DllImport("bluetoothapis.dll", SetLastError = true)]
        private static extern uint BluetoothSetServiceState(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdi, ref Guid pGuidService, uint dwServiceFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
    }
}
