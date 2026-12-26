using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    public class FlipperDeviceStatus
    {
        public bool IsConnected { get; set; }
        public string Mode { get; set; } = "Disconnected";
        public string Product { get; set; } = "No Flipper Zero / FIDO Key detected";
        public string VidPid { get; set; } = "";
        public string ComPort { get; set; } = "";
    }

    public static class FlipperLoginService
    {
        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_ALLCLASSES = 0x00000004;
        private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
        private const uint SPDRP_DEVICEDESC = 0x00000000;
        private const uint SPDRP_HARDWAREID = 0x00000001;
        private const uint SPDRP_MFG = 0x0000000B;
        private const uint SPDRP_FRIENDLYNAME = 0x0000000C;

        private const ushort FlipperVid = 0x0483;
        private const ushort FlipperCdcPid = 0x5740;
        private const ushort FlipperU2fPid = 0x5741;
        private const ushort FlipperDfuPid = 0xDF11;

        private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);
        private static readonly Regex VidPidRx = new(@"VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex ComRx = new(@"\((COM\d+)\)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(IntPtr ClassGuid, string? Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, string? Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, uint MemberIndex, ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr DeviceInfoSet, IntPtr DeviceInfoData, ref Guid InterfaceClassGuid, uint MemberIndex, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr DeviceInfoSet, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData,
            IntPtr DeviceInterfaceDetailData, int DeviceInterfaceDetailDataSize, out int RequiredSize, IntPtr DeviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceRegistryProperty(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData,
            uint Property, out uint PropertyRegDataType, byte[]? PropertyBuffer, uint PropertyBufferSize, out uint RequiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern void HidD_GetHidGuid(out Guid HidGuid);

        private static bool _wasConnected;
        private static DateTime? _disconnectedSinceUtc;
        private static bool _lockedForDisconnect;

        public static FlipperDeviceStatus DetectDevice()
        {
            // 1. Scan all present PnP devices (USB, HID, Ports) for Flipper Zero VID/PIDs & names
            var devInfo = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            FlipperDeviceStatus? usbMatch = null;
            if (devInfo != INVALID_HANDLE_VALUE && devInfo != IntPtr.Zero)
            {
                try
                {
                    var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    for (uint i = 0; SetupDiEnumDeviceInfo(devInfo, i, ref data); i++)
                    {
                        string hwid = GetProp(devInfo, ref data, SPDRP_HARDWAREID);
                        string desc = GetProp(devInfo, ref data, SPDRP_DEVICEDESC);
                        string mfg = GetProp(devInfo, ref data, SPDRP_MFG);
                        string friendly = GetProp(devInfo, ref data, SPDRP_FRIENDLYNAME);

                        var m = VidPidRx.Match(hwid);
                        ushort vid = 0, pid = 0;
                        if (m.Success)
                        {
                            vid = Convert.ToUInt16(m.Groups[1].Value, 16);
                            pid = Convert.ToUInt16(m.Groups[2].Value, 16);
                        }

                        bool isFlipperVid = vid == FlipperVid && (pid == FlipperCdcPid || pid == FlipperU2fPid || pid == FlipperDfuPid);
                        bool hasFlipperName = $"{mfg} {desc} {friendly}".Contains("Flipper", StringComparison.OrdinalIgnoreCase);

                        if (!isFlipperVid && !hasFlipperName) continue;

                        string vidPid = m.Success ? $"{m.Groups[1].Value.ToUpperInvariant()}:{m.Groups[2].Value.ToUpperInvariant()}" : "0483";
                        var cm = ComRx.Match(friendly);
                        string com = cm.Success ? cm.Groups[1].Value.ToUpperInvariant() : "";

                        string mode = pid == FlipperU2fPid ? "FIDO U2F Ready"
                            : (pid == FlipperDfuPid ? "DFU Mode" : "USB Connected");
                        string prod = !string.IsNullOrWhiteSpace(friendly) ? friendly
                            : (!string.IsNullOrWhiteSpace(desc) ? desc : "Flipper Zero");

                        var st = new FlipperDeviceStatus
                        {
                            IsConnected = true,
                            Mode = mode,
                            Product = prod,
                            VidPid = vidPid,
                            ComPort = com
                        };

                        if (pid == FlipperU2fPid) return st;
                        usbMatch ??= st;
                    }
                }
                catch { }
                finally
                {
                    SetupDiDestroyDeviceInfoList(devInfo);
                }
            }

            if (usbMatch != null) return usbMatch;

            // 2. Fallback: scan HID device interface paths for Flipper U2F (VID_0483&PID_5741) or FIDO keys
            var hidMatch = ScanHidInterfaces();
            return hidMatch ?? new FlipperDeviceStatus();
        }

        private static FlipperDeviceStatus? ScanHidInterfaces()
        {
            try
            {
                HidD_GetHidGuid(out Guid hidGuid);
                IntPtr devInfo = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
                if (devInfo == INVALID_HANDLE_VALUE || devInfo == IntPtr.Zero) return null;

                try
                {
                    var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                    for (uint i = 0; SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, i, ref ifData); i++)
                    {
                        string path = GetInterfacePath(devInfo, ref ifData);
                        if (string.IsNullOrEmpty(path)) continue;
                        var m = VidPidRx.Match(path);
                        if (!m.Success) continue;

                        ushort vid = Convert.ToUInt16(m.Groups[1].Value, 16);
                        ushort pid = Convert.ToUInt16(m.Groups[2].Value, 16);
                        if (vid == FlipperVid && pid == FlipperU2fPid)
                        {
                            return new FlipperDeviceStatus
                            {
                                IsConnected = true,
                                Mode = "FIDO U2F Ready",
                                Product = "Flipper Zero U2F",
                                VidPid = "0483:5741"
                            };
                        }
                    }
                }
                finally
                {
                    SetupDiDestroyDeviceInfoList(devInfo);
                }
            }
            catch { }
            return null;
        }

        private static string GetInterfacePath(IntPtr devInfo, ref SP_DEVICE_INTERFACE_DATA ifData)
        {
            SetupDiGetDeviceInterfaceDetail(devInfo, ref ifData, IntPtr.Zero, 0, out int reqSize, IntPtr.Zero);
            if (reqSize <= 4) return "";
            IntPtr buf = Marshal.AllocHGlobal(reqSize);
            try
            {
                Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                if (SetupDiGetDeviceInterfaceDetail(devInfo, ref ifData, buf, reqSize, out _, IntPtr.Zero))
                    return Marshal.PtrToStringUni(buf + 4) ?? "";
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
            return "";
        }

        public static bool IsCredentialProviderInstalled()
        {
            try
            {
                string dll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "FlipperCredentialProvider.dll");
                if (File.Exists(dll)) return true;
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers");
                if (key == null) return false;
                foreach (var sub in key.GetSubKeyNames())
                {
                    using var sk = key.OpenSubKey(sub);
                    string? val = sk?.GetValue("")?.ToString();
                    if (val != null && val.Contains("Flipper", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            return false;
        }

        public static string? FindFullFlipperLoginExe()
        {
            string[] candidates =
            {
                @"d:\Development\FlipperLogin\windows\dist\app\FlipperLogin.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FlipperLogin", "FlipperLogin.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "FlipperLogin", "FlipperLogin.exe")
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        public static bool TickLockOnUnplug(bool enabled)
        {
            var status = DetectDevice();
            if (!enabled)
            {
                _wasConnected = status.IsConnected;
                _disconnectedSinceUtc = null;
                _lockedForDisconnect = false;
                return false;
            }

            if (status.IsConnected)
            {
                _wasConnected = true;
                _disconnectedSinceUtc = null;
                _lockedForDisconnect = false;
                return false;
            }

            if (_wasConnected && !_lockedForDisconnect)
            {
                _disconnectedSinceUtc ??= DateTime.UtcNow;
                if ((DateTime.UtcNow - _disconnectedSinceUtc.Value).TotalMilliseconds >= 2500)
                {
                    _lockedForDisconnect = true;
                    _wasConnected = false;
                    Win32ShellService.LockScreen();
                    return true;
                }
            }
            return false;
        }

        private static string GetProp(IntPtr devInfo, ref SP_DEVINFO_DATA data, uint prop)
        {
            SetupDiGetDeviceRegistryProperty(devInfo, ref data, prop, out _, null, 0, out uint req);
            if (req == 0) return "";
            byte[] buf = new byte[req];
            if (SetupDiGetDeviceRegistryProperty(devInfo, ref data, prop, out _, buf, req, out _))
                return System.Text.Encoding.Unicode.GetString(buf).TrimEnd('\0').Replace('\0', ' ');
            return "";
        }
    }
}
