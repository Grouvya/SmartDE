using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    public static class QuickSettingsService
    {
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private const byte VK_LWIN = 0x5B;
        private const byte VK_CONTROL = 0x11;
        private const byte VK_P = 0x50;
        private const byte VK_K = 0x4B;
        private const byte VK_L = 0x4C;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        private const string NightLightKey =
            @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

        public static bool IsNightLightEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(NightLightKey);
                if (key?.GetValue("Data") is byte[] data && data.Length >= 25)
                {
                    // Standard CloudStore Night Light ON state has marker 0x15 at [18] and 0x10 0x00 at [23..24].
                    if (data[18] == 0x15 && data[23] == 0x10 && data[24] == 0x00) return true;
                    if (data[18] == 0x13) return false;
                    // Scheduled CloudStore blobs can place the 0x10 0x00 marker later in the payload.
                    for (int i = 20; i < data.Length - 2; i++)
                        if (data[i] == 0xCF && data[i + 1] == 0x28 && data[i + 2] == 0x01) return true;
                }
            }
            catch { }
            return false;
        }

        public static bool ToggleNightLight()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(NightLightKey, writable: true);
                if (key?.GetValue("Data") is byte[] data && data.Length >= 25)
                {
                    // Only mutate known, unscheduled CloudStore blob layouts; when Night Light
                    // scheduling is enabled, header offsets shift and blind byte-splicing corrupts it.
                    bool isKnownOn = data[18] == 0x15 && data[23] == 0x10 && data[24] == 0x00;
                    bool isKnownOff = data[18] == 0x13 && !(data[23] == 0x10 && data[24] == 0x00);
                    if (isKnownOn || isKnownOff)
                    {
                        bool currentlyOn = isKnownOn;
                        byte[] next = new byte[currentlyOn ? data.Length - 2 : data.Length + 2];
                        if (currentlyOn)
                        {
                            // Turn OFF: byte[18] = 0x13, remove bytes 23..24 (0x10, 0x00)
                            Array.Copy(data, 0, next, 0, 23);
                            Array.Copy(data, 25, next, 23, data.Length - 25);
                            next[18] = 0x13;
                        }
                        else
                        {
                            // Turn ON: byte[18] = 0x15, insert (0x10, 0x00) at 23
                            Array.Copy(data, 0, next, 0, 23);
                            next[18] = 0x15;
                            next[23] = 0x10;
                            next[24] = 0x00;
                            Array.Copy(data, 23, next, 25, data.Length - 23);
                        }
                        for (int i = 10; i < 15; i++)
                        {
                            if (next[i] != 0xFF) { next[i]++; break; }
                        }
                        key.SetValue("Data", next, RegistryValueKind.Binary);
                        return !currentlyOn;
                    }
                }
            }
            catch { }

            Win32ShellService.OpenWindowsSettings("ms-settings:nightlight");
            return IsNightLightEnabled();
        }

        public static bool IsNearbySharingEnabled()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\CDP");
                if (key?.GetValue("NearShareChannelUserAuthzPolicy") is int val)
                    return val > 0;
            }
            catch { }
            return false;
        }

        public static bool ToggleNearbySharing()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\CDP", writable: true);
                if (key != null)
                {
                    bool on = IsNearbySharingEnabled();
                    int next = on ? 0 : 2;
                    key.SetValue("NearShareChannelUserAuthzPolicy", next, RegistryValueKind.DWord);
                    key.SetValue("CdpSessionUserAuthzPolicy", next, RegistryValueKind.DWord);
                    return !on;
                }
            }
            catch { }
            Win32ShellService.OpenWindowsSettings("ms-settings:crossdevice");
            return false;
        }

        public static void OpenMobileHotspot() => Win32ShellService.OpenWindowsSettings("ms-settings:network-mobilehotspot");
        public static void OpenSharedAudio() => Win32ShellService.OpenWindowsSettings("ms-settings:sound");

        public static void OpenProjectPanel()
        {
            Win32ShellService.Launch("DisplaySwitch.exe");
        }

        public static void OpenWiredDisplayCast()
        {
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            keybd_event(VK_K, 0, 0, UIntPtr.Zero);
            keybd_event(VK_K, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        public static void OpenProjectShortcut()
        {
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            keybd_event(VK_P, 0, 0, UIntPtr.Zero);
            keybd_event(VK_P, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        public static void OpenWifiSettings() => Win32ShellService.OpenWindowsSettings("ms-settings:network-wifi");
        public static void OpenBluetoothSettings() => Win32ShellService.OpenWindowsSettings("ms-settings:bluetooth");
        public static void OpenFlightModeSettings() => Win32ShellService.OpenWindowsSettings("ms-settings:network-airplanemode");
        public static void OpenAccessibilitySettings() => Win32ShellService.OpenWindowsSettings("ms-settings:easeofaccess");
        public static void OpenPowerSettings() => Win32ShellService.OpenWindowsSettings("ms-settings:powersleep");

        public static bool IsFlightModeEnabled()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\RadioManagement\SystemRadioState");
                if (key?.GetValue("") is int v) return v == 1;
            }
            catch { }
            return false;
        }

        public static string GetBluetoothLabel()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices");
                if (key != null)
                {
                    foreach (var subName in key.GetSubKeyNames())
                    {
                        using var dev = key.OpenSubKey(subName);
                        if (dev?.GetValue("Name") is byte[] bytes && bytes.Length > 0)
                        {
                            string n = System.Text.Encoding.UTF8.GetString(bytes).TrimEnd('\0').Trim();
                            if (!string.IsNullOrWhiteSpace(n)) return n;
                        }
                    }
                }
            }
            catch { }
            return "Bluetooth";
        }

        public static void ToggleLiveCaptions()
        {
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
            keybd_event(VK_L, 0, 0, UIntPtr.Zero);
            keybd_event(VK_L, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }
    }
}
