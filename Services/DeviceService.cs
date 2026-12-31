using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    public static class DeviceService
    {
        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_ALLCLASSES = 0x00000004;
        private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
        private const uint SPDRP_DEVICEDESC = 0x00000000;
        private const uint SPDRP_CLASS = 0x00000007;
        private const uint SPDRP_FRIENDLYNAME = 0x0000000C;
        private const uint SPDRP_CAPABILITIES = 0x0000000F;
        private const uint CM_DEVCAP_REMOVABLE = 0x00000004;
        private const uint DN_REMOVABLE = 0x00004000;

        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;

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
            public uint cbSize;
            public Guid InterfaceClassGuid;
            public uint Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct STORAGE_PROPERTY_QUERY
        {
            public uint PropertyId;
            public uint QueryType;
            public byte AdditionalParameters;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct STORAGE_DEVICE_DESCRIPTOR
        {
            public uint Version;
            public uint Size;
            public byte DeviceType;
            public byte DeviceTypeModifier;
            [MarshalAs(UnmanagedType.U1)]
            public bool RemovableMedia;
            [MarshalAs(UnmanagedType.U1)]
            public bool CommandQueueing;
            public uint VendorIdOffset;
            public uint ProductIdOffset;
            public uint ProductRevisionOffset;
            public uint SerialNumberOffset;
            public uint BusType; // 7 = USB, 14 = SD, 15 = MMC, 17 = NVMe, 11 = SATA
            public uint RawPropertiesLength;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct STORAGE_DEVICE_NUMBER
        {
            public uint DeviceType;
            public uint DeviceNumber;
            public uint PartitionNumber;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFile(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            IntPtr hDevice, uint dwIoControlCode,
            ref STORAGE_PROPERTY_QUERY lpInBuffer, int nInBufferSize,
            byte[] lpOutBuffer, int nOutBufferSize, out int lpBytesReturned, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            IntPtr hDevice, uint dwIoControlCode,
            IntPtr lpInBuffer, int nInBufferSize,
            out STORAGE_DEVICE_NUMBER lpOutBuffer, int nOutBufferSize, out int lpBytesReturned, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr SetupDiGetClassDevs(IntPtr ClassGuid, string? Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, string? Enumerator, IntPtr hwndParent, uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, uint MemberIndex, ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(
            IntPtr DeviceInfoSet, IntPtr DeviceInfoData, ref Guid InterfaceClassGuid,
            uint MemberIndex, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInterfaceDetail(
            IntPtr DeviceInfoSet, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData,
            IntPtr DeviceInterfaceDetailData, uint DeviceInterfaceDetailDataSize,
            out uint RequiredSize, ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceRegistryProperty(
            IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, uint Property,
            out uint PropertyRegDataType, byte[] PropertyBuffer, uint PropertyBufferSize, out uint RequiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInstanceId(
            IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData,
            StringBuilder DeviceInstanceId, int DeviceInstanceIdSize, out int RequiredSize);

        [DllImport("cfgmgr32.dll")]
        private static extern uint CM_Get_DevNode_Status(out uint pulStatus, out uint pulProblemNumber, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll")]
        private static extern uint CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Request_Device_Eject(uint dnDevInst, out int pVetoType, StringBuilder pszVetoName, int ulNameLength, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNodeW(out uint pdnDevInst, string pDeviceID, uint ulFlags);

        public static List<RemovableDriveInfo> GetRemovableDrives()
        {
            var list = new List<RemovableDriveInfo>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    string letter = d.Name.TrimEnd('\\');
                    var (busType, removableMedia, productName, _) = QueryVolumeStorageInfo(letter);

                    bool isUsbOrExternal = busType == 7 /* USB */ || busType == 14 /* SD */ || busType == 15 /* MMC */;
                    bool isRemovable = d.DriveType == DriveType.Removable || d.DriveType == DriveType.CDRom ||
                                       removableMedia || isUsbOrExternal;

                    if (!isRemovable) continue;

                    string typeLabel = d.DriveType == DriveType.CDRom ? "Optical"
                        : (isUsbOrExternal ? "USB / External Drive" : "Removable Drive");

                    if (d.IsReady)
                    {
                        double totalGb = d.TotalSize / (1024.0 * 1024 * 1024);
                        double freeGb = d.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                        double usedGb = totalGb - freeGb;
                        string label = !string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.VolumeLabel
                            : (!string.IsNullOrWhiteSpace(productName) ? productName : "Removable Drive");
                        list.Add(new RemovableDriveInfo
                        {
                            DriveLetter = letter,
                            Label = label,
                            SizeText = $"{freeGb:F1} GB free of {totalGb:F1} GB",
                            UsedPercent = totalGb > 0 ? (usedGb / totalGb) * 100.0 : 0,
                            DriveTypeLabel = typeLabel
                        });
                    }
                    else
                    {
                        list.Add(new RemovableDriveInfo
                        {
                            DriveLetter = letter,
                            Label = string.IsNullOrWhiteSpace(productName) ? "Removable Drive" : productName,
                            SizeText = "No media / Not ready",
                            UsedPercent = 0,
                            DriveTypeLabel = typeLabel
                        });
                    }
                }
            }
            catch { }
            return list;
        }

        private static (uint BusType, bool RemovableMedia, string ProductName, uint DeviceNumber) QueryVolumeStorageInfo(string driveLetter)
        {
            uint busType = 0;
            bool removable = false;
            string product = "";
            uint devNum = uint.MaxValue;

            IntPtr h = CreateFile($@"\\.\{driveLetter}", 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == IntPtr.Zero || h.ToInt64() == -1) return (0, false, "", uint.MaxValue);

            try
            {
                var query = new STORAGE_PROPERTY_QUERY { PropertyId = 0, QueryType = 0 };
                byte[] outBuf = new byte[1024];
                if (DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, ref query, Marshal.SizeOf<STORAGE_PROPERTY_QUERY>(),
                    outBuf, outBuf.Length, out int bytesRet, IntPtr.Zero) && bytesRet >= Marshal.SizeOf<STORAGE_DEVICE_DESCRIPTOR>())
                {
                    GCHandle handle = GCHandle.Alloc(outBuf, GCHandleType.Pinned);
                    try
                    {
                        var desc = Marshal.PtrToStructure<STORAGE_DEVICE_DESCRIPTOR>(handle.AddrOfPinnedObject());
                        busType = desc.BusType;
                        removable = desc.RemovableMedia;
                        if (desc.ProductIdOffset > 0 && desc.ProductIdOffset < bytesRet)
                        {
                            int end = Array.IndexOf<byte>(outBuf, 0, (int)desc.ProductIdOffset);
                            if (end < 0) end = bytesRet;
                            product = Encoding.ASCII.GetString(outBuf, (int)desc.ProductIdOffset, end - (int)desc.ProductIdOffset).Trim();
                        }
                    }
                    finally { handle.Free(); }
                }

                if (DeviceIoControl(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0,
                    out var num, Marshal.SizeOf<STORAGE_DEVICE_NUMBER>(), out _, IntPtr.Zero))
                {
                    devNum = num.DeviceNumber;
                }
            }
            catch { }
            finally
            {
                CloseHandle(h);
            }

            return (busType, removable, product, devNum);
        }

        public static (bool Success, string Message) SafelyRemoveDrive(string driveLetter)
        {
            var (_, _, _, targetDevNum) = QueryVolumeStorageInfo(driveLetter);
            if (targetDevNum != uint.MaxValue)
            {
                uint diskDevInst = FindDiskDevInstByNumber(targetDevNum);
                if (diskDevInst != 0)
                {
                    // Eject parent USB device node (works for both flash drives & external USB/UASP SSDs)
                    if (CM_Get_Parent(out uint parentInst, diskDevInst, 0) == 0 && parentInst != 0)
                    {
                        var (ok, msg) = SafelyEjectHardware(parentInst);
                        if (ok) return (true, $"{driveLetter} is safe to remove.");
                    }
                    var (okDisk, msgDisk) = SafelyEjectHardware(diskDevInst);
                    if (okDisk) return (true, $"{driveLetter} is safe to remove.");
                }
            }

            bool shellOk = Win32ShellService.EjectDrive(driveLetter);
            if (!shellOk) return (false, $"Could not eject {driveLetter} (it may be in use).");
            for (int i = 0; i < 12; i++)
            {
                System.Threading.Thread.Sleep(200);
                if (!DriveStillPresent(driveLetter))
                    return (true, $"{driveLetter} is safe to remove.");
            }
            return (false, $"{driveLetter} is still connected. Close files using it and try again.");
        }

        private static bool DriveStillPresent(string driveLetter)
        {
            try
            {
                string root = driveLetter.TrimEnd('\\') + "\\";
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (!drive.Name.Equals(root, StringComparison.OrdinalIgnoreCase)) continue;
                    try { return drive.IsReady || Directory.Exists(root); }
                    catch { return Directory.Exists(root); }
                }
                return false;
            }
            catch { return true; }
        }

        private static uint FindDiskDevInstByNumber(uint targetDeviceNumber)
        {
            Guid guidDisk = new("53f56307-b6bf-11d0-94f2-00a0c91efb8b"); // GUID_DEVINTERFACE_DISK
            IntPtr devInfo = SetupDiGetClassDevs(ref guidDisk, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (devInfo == IntPtr.Zero || devInfo.ToInt64() == -1) return 0;

            try
            {
                var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                uint idx = 0;
                while (SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref guidDisk, idx++, ref ifData))
                {
                    var devData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                    SetupDiGetDeviceInterfaceDetail(devInfo, ref ifData, IntPtr.Zero, 0, out uint reqSize, ref devData);
                    if (reqSize == 0) continue;

                    IntPtr detailBuf = Marshal.AllocHGlobal((int)reqSize);
                    try
                    {
                        Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(devInfo, ref ifData, detailBuf, reqSize, out _, ref devData))
                        {
                            string devPath = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4)) ?? "";
                            IntPtr hDisk = CreateFile(devPath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                            if (hDisk != IntPtr.Zero && hDisk.ToInt64() != -1)
                            {
                                try
                                {
                                    if (DeviceIoControl(hDisk, IOCTL_STORAGE_GET_DEVICE_NUMBER, IntPtr.Zero, 0,
                                        out var num, Marshal.SizeOf<STORAGE_DEVICE_NUMBER>(), out _, IntPtr.Zero) &&
                                        num.DeviceNumber == targetDeviceNumber)
                                    {
                                        return devData.DevInst;
                                    }
                                }
                                finally { CloseHandle(hDisk); }
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(detailBuf); }
                }
            }
            catch { }
            finally { SetupDiDestroyDeviceInfoList(devInfo); }

            return 0;
        }

        public static List<PluggedDeviceInfo> GetPluggedUsbDevices()
        {
            var list = new List<PluggedDeviceInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            IntPtr devInfo = SetupDiGetClassDevs(IntPtr.Zero, "USB", IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (devInfo == IntPtr.Zero || devInfo.ToInt64() == -1) return list;

            try
            {
                var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
                uint idx = 0;
                while (SetupDiEnumDeviceInfo(devInfo, idx++, ref data))
                {
                    string name = GetStringProp(devInfo, ref data, SPDRP_FRIENDLYNAME);
                    if (string.IsNullOrWhiteSpace(name))
                        name = GetStringProp(devInfo, ref data, SPDRP_DEVICEDESC);
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    if (name.Contains("Root Hub", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Composite Device", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Host Controller", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string cls = GetStringProp(devInfo, ref data, SPDRP_CLASS);
                    var idSb = new StringBuilder(512);
                    SetupDiGetDeviceInstanceId(devInfo, ref data, idSb, idSb.Capacity, out _);
                    string instanceId = idSb.ToString();

                    bool removable = false;
                    if (CM_Get_DevNode_Status(out uint status, out _, data.DevInst, 0) == 0)
                        removable = (status & DN_REMOVABLE) != 0;

                    if (!removable)
                    {
                        uint caps = GetDwordProp(devInfo, ref data, SPDRP_CAPABILITIES);
                        removable = (caps & CM_DEVCAP_REMOVABLE) != 0;
                    }

                    string dedupeKey = !string.IsNullOrWhiteSpace(instanceId)
                        ? instanceId
                        : $"{name}|{cls}|{data.DevInst}";
                    if (!seen.Add(dedupeKey)) continue;

                    list.Add(new PluggedDeviceInfo
                    {
                        Name = name,
                        Category = string.IsNullOrWhiteSpace(cls) ? "USB Device" : cls,
                        InstanceId = instanceId,
                        DevInst = data.DevInst,
                        IsRemovable = removable
                    });
                }
            }
            catch { }
            finally
            {
                SetupDiDestroyDeviceInfoList(devInfo);
            }

            return list
                .OrderByDescending(d => d.IsRemovable)
                .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>Looks the device up again so a stale device node is not ejected after a replug.</summary>
        public static (bool Success, string Message) SafelyEjectByInstanceId(string? instanceId)
        {
            if (string.IsNullOrWhiteSpace(instanceId))
                return (false, "The device is no longer connected.");
            if (CM_Locate_DevNodeW(out uint devInst, instanceId, 0) != 0 || devInst == 0)
                return (false, "The device is no longer connected.");
            return SafelyEjectHardware(devInst);
        }

        public static (bool Success, string Message) SafelyEjectHardware(uint devInst)
        {
            try
            {
                var veto = new StringBuilder(260);
                uint res = CM_Request_Device_Eject(devInst, out int vetoType, veto, veto.Capacity, 0);
                if (res == 0 && vetoType == 0)
                    return (true, "Safe to remove hardware.");
                return (false, veto.Length > 0 ? $"In use: {veto}" : "Device is currently in use.");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        public static void OpenDriveContent(string driveLetter)
        {
            Win32ShellService.OpenFolder(driveLetter.TrimEnd('\\') + "\\");
        }

        private static string GetStringProp(IntPtr devInfo, ref SP_DEVINFO_DATA data, uint prop)
        {
            byte[] buf = new byte[512];
            if (SetupDiGetDeviceRegistryProperty(devInfo, ref data, prop, out _, buf, (uint)buf.Length, out uint req) && req > 2)
            {
                return Encoding.Unicode.GetString(buf, 0, (int)req).TrimEnd('\0').Trim();
            }
            return "";
        }

        private static uint GetDwordProp(IntPtr devInfo, ref SP_DEVINFO_DATA data, uint prop)
        {
            byte[] buf = new byte[4];
            if (SetupDiGetDeviceRegistryProperty(devInfo, ref data, prop, out _, buf, 4, out _))
            {
                return BitConverter.ToUInt32(buf, 0);
            }
            return 0;
        }
    }
}
