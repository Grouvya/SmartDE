using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AniviaKM180Light;

public sealed record KeyboardDeviceInfo(
    string InstanceId,
    string DisplayName,
    string UsbVid,
    string UsbPid,
    string Transport,
    bool IsScrollLockOn)
{
    public string UsbId =>
        !string.IsNullOrEmpty(UsbVid) && !string.IsNullOrEmpty(UsbPid)
            ? $"{UsbVid}:{UsbPid}".ToLowerInvariant()
            : "local";
}

public static partial class KeyboardController
{
    private const ushort VK_SCROLL = 0x91;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_ALLCLASSES = 0x00000004;
    private const int MAX_DEVICE_ID_LEN = 200;

    private static readonly DEVPROPKEY DEVPKEY_Device_BusReportedDeviceDesc = new(
        new Guid("540b947e-8b40-45bc-a8a2-6a0b894cbda2"), 4);

    private static readonly DEVPROPKEY DEVPKEY_Device_Manufacturer = new(
        new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 13);

    private static readonly Dictionary<string, string> KnownDevices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["c0f4:07c0"] = "Anivia KM180 Gaming Keyboard"
    };

    [GeneratedRegex(@"VID_([0-9A-Fa-f]{4})&PID_([0-9A-Fa-f]{4})", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex VidPidRegex();

    public static bool IsScrollLockOn()
    {
        // GetKeyState follows the calling thread's queue, so read it on the UI thread.
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
            return dispatcher.Invoke(ReadScrollLock);
        return ReadScrollLock();
    }

    private static bool ReadScrollLock() => (GetKeyState(VK_SCROLL) & 0x0001) != 0;

    // Scroll Lock is a toggle, so two overlapping requests would cancel each other out.
    private static readonly SemaphoreSlim ToggleGate = new(1, 1);
    private const string BlockedDetail = "Blocked by elevated foreground window (UIPI)";

    public static (bool Ok, string Detail) SetScrollLock(bool on)
    {
        ToggleGate.Wait();
        try { return SetScrollLockInternal(on, sleepAfterSend: true); }
        finally { ToggleGate.Release(); }
    }

    public static async Task<(bool Ok, string Detail)> SetScrollLockAsync(bool on)
    {
        await ToggleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var result = await Task.Run(() => SetScrollLockInternal(on, sleepAfterSend: false)).ConfigureAwait(false);
            if (result.Ok && result.Detail == "SendInput")
            {
                for (int i = 0; i < 20; i++)
                {
                    await Task.Delay(i == 0 ? 25 : 15).ConfigureAwait(false);
                    if (IsScrollLockOn() == on) return result;
                }
                return (false, BlockedDetail);
            }
            return result;
        }
        finally { ToggleGate.Release(); }
    }

    private static (bool Ok, string Detail) SetScrollLockInternal(bool on, bool sleepAfterSend)
    {
        bool current = IsScrollLockOn();
        if (current == on)
        {
            return (true, "already-" + (on ? "on" : "off"));
        }

        INPUT[] inputs =
        [
            new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = VK_SCROLL,
                        wScan = 0x46,
                        dwFlags = KEYEVENTF_EXTENDEDKEY,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            },
            new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = VK_SCROLL,
                        wScan = 0x46,
                        dwFlags = KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP,
                        time = 0,
                        dwExtraInfo = IntPtr.Zero
                    }
                }
            }
        ];

        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
        {
            int err = Marshal.GetLastWin32Error();
            return (false, $"SendInput failed (Win32 error {err})");
        }

        if (sleepAfterSend)
        {
            for (int i = 0; i < 10; i++)
            {
                Thread.Sleep(25);
                if (IsScrollLockOn() == on) return (true, "SendInput");
            }
            return (false, BlockedDetail);
        }
        return (true, "SendInput");
    }

    public static List<KeyboardDeviceInfo> DiscoverKeyboards()
    {
        bool scrollOn = IsScrollLockOn();
        var results = new List<KeyboardDeviceInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ReadServiceEnum(@"SYSTEM\CurrentControlSet\Services\kbdhid\Enum", "USB HID", scrollOn, results, seen);
        ReadServiceEnum(@"SYSTEM\CurrentControlSet\Services\i8042prt\Enum", "PS/2", scrollOn, results, seen);

        return results;
    }

    private static void ReadServiceEnum(
        string regPath,
        string transport,
        bool scrollOn,
        List<KeyboardDeviceInfo> results,
        HashSet<string> seen)
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(regPath, writable: false);
            if (key is null) return;

            int count = key.GetValue("Count") is int c ? c : 0;
            for (int i = 0; i < count; i++)
            {
                if (key.GetValue(i.ToString()) is not string instId || string.IsNullOrWhiteSpace(instId))
                    continue;

                // i8042prt drives PS/2 mice and touchpads as well as keyboards.
                if (transport == "PS/2" && !IsKeyboardClass(instId))
                    continue;

                string vid = "";
                string pid = "";
                Match match = VidPidRegex().Match(instId);
                if (match.Success)
                {
                    vid = match.Groups[1].Value.ToLowerInvariant();
                    pid = match.Groups[2].Value.ToLowerInvariant();
                }

                string dedupKey = !string.IsNullOrEmpty(vid) ? $"{vid}:{pid}" : instId;
                if (!seen.Add(dedupKey))
                    continue;

                string displayName = ResolveFriendlyName(instId, vid, pid, transport);
                results.Add(new KeyboardDeviceInfo(
                    InstanceId: instId,
                    DisplayName: displayName,
                    UsbVid: vid,
                    UsbPid: pid,
                    Transport: transport,
                    IsScrollLockOn: scrollOn));
            }
        }
        catch
        {
            // Ignore inaccessible registry entries.
        }
    }

    private static bool IsKeyboardClass(string instId)
    {
        try
        {
            using RegistryKey? devKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instId}");
            return devKey?.GetValue("ClassGUID") is not string guid ||
                   guid.Equals("{4d36e96b-e325-11ce-bfc1-08002be10318}", StringComparison.OrdinalIgnoreCase);
        }
        catch { return true; }
    }

    private static string ResolveFriendlyName(string instId, string vid, string pid, string transport)
    {
        string vidPid = !string.IsNullOrEmpty(vid) && !string.IsNullOrEmpty(pid) ? $"{vid}:{pid}" : "";
        if (!string.IsNullOrEmpty(vidPid) && KnownDevices.TryGetValue(vidPid, out string? knownName))
        {
            return knownName;
        }

        // Try querying the parent USB device's BusReportedDeviceDesc (actual USB product string)
        string? busName = transport == "PS/2" ? null : GetUsbParentProperty(instId, DEVPKEY_Device_BusReportedDeviceDesc);
        string? mfg = string.IsNullOrWhiteSpace(busName) ? null : GetUsbParentProperty(instId, DEVPKEY_Device_Manufacturer);

        if (!string.IsNullOrWhiteSpace(busName) &&
            !busName.Equals("USB Composite Device", StringComparison.OrdinalIgnoreCase) &&
            !busName.Equals("HID Keyboard Device", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(mfg) &&
                !mfg.StartsWith("(", StringComparison.Ordinal) &&
                !busName.StartsWith(mfg, StringComparison.OrdinalIgnoreCase))
            {
                return $"{mfg} {busName}".Trim();
            }
            return busName.Trim();
        }

        // Fallback to Registry FriendlyName / DeviceDesc
        try
        {
            using RegistryKey? devKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instId}");
            if (devKey is not null)
            {
                if (devKey.GetValue("FriendlyName") is string friendly && !string.IsNullOrWhiteSpace(friendly))
                    return (friendly.StartsWith('@') ? friendly[(friendly.LastIndexOf(';') + 1)..] : friendly).Trim();

                if (devKey.GetValue("DeviceDesc") is string desc && !string.IsNullOrWhiteSpace(desc))
                {
                    int semi = desc.LastIndexOf(';');
                    return (semi >= 0 ? desc[(semi + 1)..] : desc).Trim();
                }
            }
        }
        catch
        {
            // Ignore
        }

        return $"{transport} Keyboard";
    }

    private static string? GetUsbParentProperty(string instanceId, DEVPROPKEY propKey)
    {
        try
        {
            if (CM_Locate_DevNodeW(out uint devInst, instanceId, 0) != 0)
                return null;

            // Walk up to parent (e.g. USB Composite Device) to read USB product string
            uint targetNode = devInst;
            if (CM_Get_Parent(out uint parentNode, devInst, 0) == 0)
            {
                targetNode = parentNode;
            }

            string? val = ReadDevNodeStringProperty(targetNode, propKey);
            if (!string.IsNullOrWhiteSpace(val))
                return val;

            return ReadDevNodeStringProperty(devInst, propKey);
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadDevNodeStringProperty(uint devInst, DEVPROPKEY propKey)
    {
        uint bufSize = 0;
        uint propType = 0;
        CM_Get_DevNode_PropertyW(devInst, ref propKey, out propType, null, ref bufSize, 0);
        if (bufSize == 0 || bufSize > 4096)
            return null;

        byte[] buffer = new byte[bufSize];
        int rc = CM_Get_DevNode_PropertyW(devInst, ref propKey, out propType, buffer, ref bufSize, 0);
        if (rc != 0)
            return null;

        return System.Text.Encoding.Unicode.GetString(buffer).TrimEnd('\0').Trim();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;

        public DEVPROPKEY(Guid fmtid, uint pid)
        {
            this.fmtid = fmtid;
            this.pid = pid;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;
        [FieldOffset(0)]
        public KEYBDINPUT ki;
        [FieldOffset(0)]
        public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [MarshalAs(UnmanagedType.LPArray), In] INPUT[] pInputs, int cbSize);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        byte[]? propertyBuffer,
        ref uint propertyBufferSize,
        uint ulFlags);
}
