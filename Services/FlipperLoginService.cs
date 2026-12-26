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
        private const uint SPDRP_DEVICEDESC = 0x00000000;
        private const uint SPDRP_HARDWAREID = 0x00000001;
        private const uint SPDRP_FRIENDLYNAME = 0x0000000C;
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

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(IntPtr ClassGuid, string? Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, uint MemberIndex, ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceRegistryProperty(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData,
            uint Property, out uint PropertyRegDataType, byte[] PropertyBuffer, uint PropertyBufferSize, out uint RequiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        private static bool _wasConnected;
        private static DateTime? _disconnectedSinceUtc;
        private static bool _lockedForDisconnect;

        public static FlipperDeviceStatus DetectDevice()
        {
            var devInfo = SetupDiGetClassDevs(IntPtr.Zero, "USB", IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (devInfo == INVALID_HANDLE_VALUE || devInfo == IntPtr.Zero)
                return new FlipperDeviceStatus();

            try
            {
                var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                for (uint i = 0; SetupDiEnumDeviceInfo(devInfo, i, ref data); i++)
                {
                    string hwid = GetProp(devInfo, ref data, SPDRP_HARDWAREID);
                    string desc = GetProp(devInfo, ref data, SPDRP_DEVICEDESC);
                    string friendly = GetProp(devInfo, ref data, SPDRP_FRIENDLYNAME);
                    string combined = $"{hwid} {desc} {friendly}";

                    bool isFlipper = combined.Contains("VID_0483", StringComparison.OrdinalIgnoreCase) &&
                                     (combined.Contains("PID_5740", StringComparison.OrdinalIgnoreCase) ||
                                      combined.Contains("PID_DF11", StringComparison.OrdinalIgnoreCase) ||
                                      combined.Contains("Flipper", StringComparison.OrdinalIgnoreCase));
                    bool isU2f = combined.Contains("FIDO", StringComparison.OrdinalIgnoreCase) ||
                                 combined.Contains("U2F", StringComparison.OrdinalIgnoreCase);

                    if (!isFlipper && !isU2f) continue;

                    var m = VidPidRx.Match(hwid);
                    string vidPid = m.Success ? $"{m.Groups[1].Value}:{m.Groups[2].Value}" : "";
                    var cm = ComRx.Match(friendly);
                    string com = cm.Success ? cm.Groups[1].Value : "";

                    string mode = isU2f ? "FIDO U2F Ready" : (combined.Contains("DF11", StringComparison.OrdinalIgnoreCase) ? "DFU Mode" : "USB Connected");
                    string prod = !string.IsNullOrWhiteSpace(friendly) ? friendly : (!string.IsNullOrWhiteSpace(desc) ? desc : "Flipper Zero");
                    return new FlipperDeviceStatus
                    {
                        IsConnected = true,
                        Mode = mode,
                        Product = prod,
                        VidPid = vidPid,
                        ComPort = com
                    };
                }
            }
            catch { }
            finally
            {
                SetupDiDestroyDeviceInfoList(devInfo);
            }

            return new FlipperDeviceStatus();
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
            byte[] buf = new byte[512];
            if (SetupDiGetDeviceRegistryProperty(devInfo, ref data, prop, out _, buf, (uint)buf.Length, out uint req))
            {
                int len = Math.Min((int)req, buf.Length);
                return System.Text.Encoding.Unicode.GetString(buf, 0, len).TrimEnd('\0').Replace('\0', ' ');
            }
            return "";
        }
    }
}
