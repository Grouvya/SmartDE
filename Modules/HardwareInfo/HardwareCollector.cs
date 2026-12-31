using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace HardwareInfoApp
{
    public static class HardwareCollector
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;

            public MEMORYSTATUSEX()
            {
                this.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        [StructLayout(LayoutKind.Sequential)]
        private struct TPM_DEVICE_INFO
        {
            public uint structVersion;
            public uint tpmVersion;
            public uint tpmInterfaceType;
            public uint tpmImpRevision;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

        private const uint EDD_GET_DEVICE_INTERFACE_NAME = 0x00000001;
        private const uint TBS_E_TPM_NOT_FOUND = 0x8028400F;

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern ulong GetTickCount64();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        [DllImport("tbs.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint Tbsi_GetDeviceInfo(uint Size, ref TPM_DEVICE_INFO Info);

        [DllImport("powrprof.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

        [DllImport("powrprof.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr subgroup, IntPtr setting, byte[] buffer, ref uint size);

        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr LocalFree(IntPtr mem);

        public static string ReadActivePowerPlan()
        {
            try
            {
                IntPtr ptr;
                if (PowerGetActiveScheme(IntPtr.Zero, out ptr) != 0 || ptr == IntPtr.Zero) return null;
                Guid scheme;
                try { scheme = Marshal.PtrToStructure<Guid>(ptr); }
                finally { LocalFree(ptr); }
                uint size = 0;
                PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size);
                if (size == 0 || size > 8192) return null;
                byte[] buffer = new byte[size];
                if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buffer, ref size) != 0) return null;
                return CleanString(Encoding.Unicode.GetString(buffer).TrimEnd('\0'), null);
            }
            catch { return null; }
        }

        public static HardwareSnapshot CollectAll()
        {
            HardwareSnapshot snap = new HardwareSnapshot();
            snap.CollectedAt = DateTime.Now;
            snap.Cpu = CollectCpu();
            snap.Gpus = CollectGpus();
            snap.Memory = CollectMemory();
            snap.PhysicalDisks = CollectPhysicalDisks();
            snap.Volumes = CollectLogicalVolumes();
            snap.Motherboard = CollectMotherboard();
            snap.NetworkAdapters = CollectNetworkAdapters();
            snap.Displays = CollectDisplays();
            snap.AudioDevices = CollectAudioDevices();
            snap.UsbDevices = CollectUsbAndBluetooth();
            snap.TopProcesses = CollectTopProcesses();
            snap.StartupApps = CollectStartupApps();
            snap.Os = CollectOs();
            snap.Battery = CollectBattery();
            snap.Health = CollectHealthReadiness(snap);
            return snap;
        }

        private static CpuInfo CollectCpu()
        {
            CpuInfo info = new CpuInfo();
            info.Name = "Unknown Processor";
            info.Manufacturer = "N/A";
            info.Description = "N/A";
            info.Architecture = "N/A";
            info.Socket = "N/A";
            info.Virtualization = "N/A";
            info.ProcessorId = "N/A";

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Name, Manufacturer, Description, Architecture, SocketDesignation, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, CurrentClockSpeed, L2CacheSize, L3CacheSize, LoadPercentage, VirtualizationFirmwareEnabled, ProcessorId FROM Win32_Processor"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    int socketCount = 0;
                    int totalLoad = 0;
                    int loadSamples = 0;
                    List<string> names = new List<string>();
                    List<string> sockets = new List<string>();

                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            socketCount++;
                            string name = CleanString(obj["Name"], "Unknown Processor");
                            if (!names.Contains(name)) names.Add(name);

                            string sock = CleanString(obj["SocketDesignation"], "");
                            if (sock.Length > 0 && !sockets.Contains(sock)) sockets.Add(sock);

                            if (socketCount == 1)
                            {
                                info.Manufacturer = CleanString(obj["Manufacturer"], "N/A");
                                info.Description = CleanString(obj["Description"], "N/A");
                                info.Architecture = MapCpuArchitecture(ToInt(obj["Architecture"], -1));
                                info.ProcessorId = CleanString(obj["ProcessorId"], "N/A");
                            }

                            info.PhysicalCores += ToInt(obj["NumberOfCores"], 0);
                            info.LogicalProcessors += ToInt(obj["NumberOfLogicalProcessors"], 0);
                            info.MaxClockMhz = Math.Max(info.MaxClockMhz, ToUInt(obj["MaxClockSpeed"], 0));
                            info.CurrentClockMhz = Math.Max(info.CurrentClockMhz, ToUInt(obj["CurrentClockSpeed"], 0));
                            info.L2CacheKb += ToUInt(obj["L2CacheSize"], 0);
                            info.L3CacheKb += ToUInt(obj["L3CacheSize"], 0);

                            if (obj["LoadPercentage"] != null)
                            {
                                totalLoad += ToInt(obj["LoadPercentage"], 0);
                                loadSamples++;
                            }

                            object virt = obj["VirtualizationFirmwareEnabled"];
                            if (virt is bool)
                            {
                                if ((bool)virt) info.Virtualization = "Enabled";
                                else if (info.Virtualization == "N/A") info.Virtualization = "Disabled";
                            }
                        }
                    }

                    if (socketCount > 0)
                    {
                        info.Name = names.Count == 1
                            ? (socketCount > 1 ? (socketCount + "x " + names[0]) : names[0])
                            : string.Join(" + ", names.ToArray());
                        if (sockets.Count > 0) info.Socket = string.Join(", ", sockets.ToArray());
                        if (info.LogicalProcessors <= 0) info.LogicalProcessors = Environment.ProcessorCount;
                        if (loadSamples > 0) info.LoadPercentage = totalLoad / loadSamples;
                    }
                    else
                    {
                        info.LogicalProcessors = Environment.ProcessorCount;
                    }
                }
            }
            catch
            {
                info.LogicalProcessors = Environment.ProcessorCount;
            }

            // Windows reports the firmware flag as off whenever a hypervisor (Hyper-V, VBS, WSL 2) is running.
            if (info.Virtualization != "Enabled")
            {
                try
                {
                    using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT HypervisorPresent FROM Win32_ComputerSystem"))
                    using (ManagementObjectCollection results = searcher.Get())
                    {
                        foreach (ManagementObject obj in results)
                        {
                            using (obj)
                            {
                                if (obj["HypervisorPresent"] is bool present && present) info.Virtualization = "Enabled";
                                break;
                            }
                        }
                    }
                }
                catch { }
            }

            return info;
        }

        private static List<GpuInfo> CollectGpus()
        {
            List<GpuInfo> list = new List<GpuInfo>();
            Dictionary<string, ulong> registryVramMap = ReadGpuVramFromRegistry();

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Name, AdapterCompatibility, VideoProcessor, AdapterRAM, DriverVersion, DriverDate, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate, Status FROM Win32_VideoController"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            GpuInfo gpu = new GpuInfo();
                            gpu.Name = CleanString(obj["Name"], "Unknown GPU");
                            gpu.Manufacturer = CleanString(obj["AdapterCompatibility"], "N/A");
                            gpu.VideoProcessor = CleanString(obj["VideoProcessor"], "N/A");

                            ulong wmiVram = ToULong(obj["AdapterRAM"], 0);
                            ulong regVram;
                            if (registryVramMap.TryGetValue(gpu.Name.ToLowerInvariant(), out regVram) && regVram > 0)
                            {
                                gpu.VramBytes = regVram;
                            }
                            else
                            {
                                gpu.VramBytes = wmiVram;
                            }

                            gpu.DriverVersion = CleanString(obj["DriverVersion"], "N/A");
                            gpu.DriverDate = FormatWmiDate(CleanString(obj["DriverDate"], ""));

                            int width = ToInt(obj["CurrentHorizontalResolution"], 0);
                            int height = ToInt(obj["CurrentVerticalResolution"], 0);
                            gpu.Resolution = (width > 0 && height > 0) ? (width + " x " + height) : "Not active / N/A";

                            int refresh = ToInt(obj["CurrentRefreshRate"], 0);
                            gpu.RefreshRate = (refresh > 0) ? (refresh + " Hz") : "N/A";
                            gpu.Status = CleanString(obj["Status"], "OK");

                            list.Add(gpu);
                        }
                    }
                }
            }
            catch
            {
            }

            return list;
        }

        private static Dictionary<string, ulong> ReadGpuVramFromRegistry()
        {
            Dictionary<string, ulong> map = new Dictionary<string, ulong>();
            const string displayClassPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

            try
            {
                using (RegistryKey classKey = Registry.LocalMachine.OpenSubKey(displayClassPath))
                {
                    if (classKey == null) return map;

                    foreach (string subName in classKey.GetSubKeyNames())
                    {
                        if (subName.Length != 4) continue;
                        try
                        {
                            using (RegistryKey subKey = classKey.OpenSubKey(subName))
                            {
                                if (subKey == null) continue;
                                object descObj = subKey.GetValue("DriverDesc");
                                if (descObj == null) continue;
                                string desc = descObj.ToString().Trim().ToLowerInvariant();
                                if (desc.Length == 0) continue;

                                object qwMem = subKey.GetValue("HardwareInformation.qwMemorySize");
                                ulong bytes = 0;
                                if (qwMem is long)
                                {
                                    bytes = unchecked((ulong)(long)qwMem);
                                }
                                else if (qwMem is ulong)
                                {
                                    bytes = (ulong)qwMem;
                                }
                                else if (qwMem is byte[])
                                {
                                    byte[] raw = (byte[])qwMem;
                                    if (raw.Length >= 8) bytes = BitConverter.ToUInt64(raw, 0);
                                    else if (raw.Length >= 4) bytes = BitConverter.ToUInt32(raw, 0);
                                }

                                if (bytes > 0 && !map.ContainsKey(desc))
                                {
                                    map[desc] = bytes;
                                }
                            }
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }

            return map;
        }

        private static MemoryInfo CollectMemory()
        {
            MemoryInfo mem = new MemoryInfo();

            try
            {
                MEMORYSTATUSEX status = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(status))
                {
                    mem.TotalBytes = status.ullTotalPhys;
                    mem.AvailableBytes = status.ullAvailPhys;
                    mem.UsedBytes = (status.ullTotalPhys >= status.ullAvailPhys)
                        ? (status.ullTotalPhys - status.ullAvailPhys)
                        : 0;
                    mem.UsagePercent = (int)status.dwMemoryLoad;
                }
            }
            catch
            {
            }

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT DeviceLocator, BankLabel, Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType, MemoryType, FormFactor, Manufacturer, PartNumber FROM Win32_PhysicalMemory"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            MemoryModuleInfo mod = new MemoryModuleInfo();
                            string locator = CleanString(obj["DeviceLocator"], "");
                            string bank = CleanString(obj["BankLabel"], "");
                            if (locator.Length > 0 && bank.Length > 0 && !string.Equals(locator, bank, StringComparison.OrdinalIgnoreCase))
                            {
                                mod.Slot = locator + " (" + bank + ")";
                            }
                            else
                            {
                                mod.Slot = locator.Length > 0 ? locator : (bank.Length > 0 ? bank : "DIMM");
                            }

                            mod.CapacityBytes = ToULong(obj["Capacity"], 0);
                            uint configuredSpeed = ToUInt(obj["ConfiguredClockSpeed"], 0);
                            uint speed = ToUInt(obj["Speed"], 0);
                            mod.SpeedMhz = configuredSpeed > 0 ? configuredSpeed : speed;

                            int smbiosType = ToInt(obj["SMBIOSMemoryType"], 0);
                            int legacyType = ToInt(obj["MemoryType"], 0);
                            int memTypeCode = (smbiosType > 0 && smbiosType != 2)
                                ? smbiosType
                                : ((legacyType > 0 && legacyType != 2) ? legacyType : 0);
                            mod.MemoryType = MapMemoryType(memTypeCode);
                            mod.FormFactor = MapFormFactor(ToInt(obj["FormFactor"], 0));
                            mod.Manufacturer = CleanString(obj["Manufacturer"], "Unknown");
                            mod.PartNumber = CleanString(obj["PartNumber"], "N/A");

                            mem.Modules.Add(mod);
                        }
                    }
                }
            }
            catch
            {
            }

            return mem;
        }

        private static List<PhysicalDiskInfo> CollectPhysicalDisks()
        {
            List<PhysicalDiskInfo> list = new List<PhysicalDiskInfo>();
            Dictionary<string, string[]> storageHealthMap = ReadStorageHealthMap();

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Index, Model, InterfaceType, MediaType, Size, Partitions, SerialNumber, Status FROM Win32_DiskDrive"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            PhysicalDiskInfo disk = new PhysicalDiskInfo();
                            disk.Model = CleanString(obj["Model"], "Unknown Drive");
                            disk.InterfaceType = CleanString(obj["InterfaceType"], "N/A");
                            disk.MediaType = CleanString(obj["MediaType"], "Fixed Drive");
                            disk.SizeBytes = ToULong(obj["Size"], 0);
                            disk.Partitions = ToInt(obj["Partitions"], 0);
                            disk.SerialNumber = CleanString(obj["SerialNumber"], "N/A");
                            disk.Status = CleanString(obj["Status"], "OK");
                            disk.DriveKind = "Fixed Drive";
                            disk.BusType = disk.InterfaceType;
                            disk.HealthStatus = disk.Status.Equals("OK", StringComparison.OrdinalIgnoreCase) ? "Healthy" : disk.Status;

                            string[] meta;
                            // Match by disk number first so identical drives keep their own health.
                            if (storageHealthMap.TryGetValue("#" + ToInt(obj["Index"], -1), out meta) ||
                                storageHealthMap.TryGetValue(disk.Model.ToLowerInvariant(), out meta))
                            {
                                disk.DriveKind = meta[0];
                                disk.BusType = meta[1];
                                if (meta[2] != "Unknown") disk.HealthStatus = meta[2];
                            }
                            else if (disk.InterfaceType.IndexOf("USB", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                disk.DriveKind = "USB Drive";
                                disk.BusType = "USB";
                            }

                            list.Add(disk);
                        }
                    }
                }
            }
            catch
            {
            }

            return list;
        }

        private static Dictionary<string, string[]> ReadStorageHealthMap()
        {
            Dictionary<string, string[]> map = new Dictionary<string, string[]>();
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    @"root\Microsoft\Windows\Storage",
                    "SELECT DeviceId, FriendlyName, Model, MediaType, BusType, HealthStatus FROM MSFT_PhysicalDisk"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            string fname = CleanString(obj["FriendlyName"], "");
                            string model = CleanString(obj["Model"], "");
                            int media = ToInt(obj["MediaType"], 0);
                            int bus = ToInt(obj["BusType"], 0);
                            int health = ToInt(obj["HealthStatus"], 5);

                            string busStr = MapBusType(bus);
                            string mediaStr = MapStorageMediaType(media, busStr);
                            string healthStr = MapHealthStatus(health);
                            string[] val = new string[] { mediaStr, busStr, healthStr };
                            int deviceId;
                            if (int.TryParse(CleanString(obj["DeviceId"], ""), out deviceId)) map["#" + deviceId] = val;

                            if (fname.Length > 0 && !map.ContainsKey(fname.ToLowerInvariant())) map[fname.ToLowerInvariant()] = val;
                            if (model.Length > 0 && !map.ContainsKey(model.ToLowerInvariant())) map[model.ToLowerInvariant()] = val;
                        }
                    }
                }
            }
            catch { }
            return map;
        }

        private static bool TryMatchStorageHealth(Dictionary<string, string[]> map, string model, out string[] meta)
        {
            meta = null;
            if (string.IsNullOrEmpty(model)) return false;
            string low = model.ToLowerInvariant();
            if (map.TryGetValue(low, out meta)) return true;
            string bestKey = null;
            foreach (KeyValuePair<string, string[]> kv in map)
            {
                if (kv.Key.StartsWith("#") || kv.Key.Length < 4) continue;
                if (!(low.Contains(kv.Key) || kv.Key.Contains(low))) continue;
                if (bestKey == null || kv.Key.Length > bestKey.Length) bestKey = kv.Key;
            }
            if (bestKey != null)
            {
                meta = map[bestKey];
                return true;
            }
            return false;
        }

        private static string MapBusType(int code)
        {
            switch (code)
            {
                case 1: return "SCSI";
                case 3: return "ATA";
                case 7: return "USB";
                case 8: return "RAID";
                case 9: return "iSCSI";
                case 10: return "SAS";
                case 11: return "SATA";
                case 12: return "SD";
                case 13: return "MMC";
                case 15: return "Virtual";
                case 16: return "Storage Spaces";
                case 17: return "NVMe";
                case 19: return "UFS";
                default: return "Standard";
            }
        }

        private static string MapStorageMediaType(int code, string bus)
        {
            if (code == 4) return bus == "NVMe" ? "NVMe SSD" : (bus == "USB" ? "USB SSD" : "SSD");
            if (code == 3) return bus == "USB" ? "USB HDD" : "HDD";
            if (bus == "NVMe") return "NVMe SSD";
            if (bus == "USB") return "USB Drive";
            return "Fixed Drive";
        }

        private static string MapHealthStatus(int code)
        {
            switch (code)
            {
                case 0: return "Healthy";
                case 1: return "Warning";
                case 2: return "Unhealthy";
                default: return "Unknown";
            }
        }

        private static List<LogicalVolumeInfo> CollectLogicalVolumes()
        {
            List<LogicalVolumeInfo> list = new List<LogicalVolumeInfo>();
            try
            {
                foreach (DriveInfo drive in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!drive.IsReady) continue;
                        LogicalVolumeInfo vol = new LogicalVolumeInfo();
                        vol.DriveLetter = drive.Name.TrimEnd('\\');
                        vol.VolumeLabel = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? "Local Disk" : drive.VolumeLabel.Trim();
                        vol.FileSystem = drive.DriveFormat;
                        vol.TotalBytes = (ulong)Math.Max(0, drive.TotalSize);
                        vol.FreeBytes = (ulong)Math.Max(0, drive.AvailableFreeSpace);
                        vol.UsedBytes = vol.TotalBytes >= vol.FreeBytes ? (vol.TotalBytes - vol.FreeBytes) : 0;
                        vol.UsagePercent = vol.TotalBytes > 0
                            ? (int)Math.Round((double)vol.UsedBytes * 100.0 / (double)vol.TotalBytes)
                            : 0;
                        list.Add(vol);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }

            return list;
        }

        private static MotherboardInfo CollectMotherboard()
        {
            MotherboardInfo mb = new MotherboardInfo();
            mb.BoardManufacturer = "N/A";
            mb.BoardProduct = "N/A";
            mb.BoardVersion = "N/A";
            mb.BoardSerial = "N/A";
            mb.SystemManufacturer = "N/A";
            mb.SystemModel = "N/A";
            mb.BiosManufacturer = "N/A";
            mb.BiosVersion = "N/A";
            mb.BiosReleaseDate = "N/A";
            mb.SmbiosVersion = "N/A";
            mb.FirmwareType = "N/A";
            mb.SecureBoot = "N/A";

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Manufacturer, Product, Version, SerialNumber FROM Win32_BaseBoard"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            mb.BoardManufacturer = CleanString(obj["Manufacturer"], "N/A");
                            mb.BoardProduct = CleanString(obj["Product"], "N/A");
                            mb.BoardVersion = CleanString(obj["Version"], "N/A");
                            mb.BoardSerial = CleanString(obj["SerialNumber"], "N/A");
                            break;
                        }
                    }
                }
            }
            catch { }

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Manufacturer, Model FROM Win32_ComputerSystem"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            mb.SystemManufacturer = CleanString(obj["Manufacturer"], "N/A");
                            mb.SystemModel = CleanString(obj["Model"], "N/A");
                            break;
                        }
                    }
                }
            }
            catch { }

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate, SMBIOSMajorVersion, SMBIOSMinorVersion FROM Win32_BIOS"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            mb.BiosManufacturer = CleanString(obj["Manufacturer"], "N/A");
                            mb.BiosVersion = CleanString(obj["SMBIOSBIOSVersion"], "N/A");
                            mb.BiosReleaseDate = FormatWmiDate(CleanString(obj["ReleaseDate"], ""));
                            int maj = ToInt(obj["SMBIOSMajorVersion"], 0);
                            int min = ToInt(obj["SMBIOSMinorVersion"], 0);
                            if (maj > 0) mb.SmbiosVersion = maj + "." + min;
                            break;
                        }
                    }
                }
            }
            catch { }

            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("UEFISecureBootEnabled");
                        if (val is int)
                        {
                            mb.FirmwareType = "UEFI";
                            mb.SecureBoot = ((int)val == 1) ? "Enabled" : "Disabled";
                        }
                    }
                    else
                    {
                        mb.FirmwareType = "Legacy BIOS / Unknown";
                        mb.SecureBoot = "Not Available";
                    }
                }
            }
            catch { }

            return mb;
        }

        private static List<NetworkAdapterInfo> CollectNetworkAdapters()
        {
            List<NetworkAdapterInfo> list = new List<NetworkAdapterInfo>();
            try
            {
                NetworkInterface[] interfaces = NetworkInterface.GetAllNetworkInterfaces();
                IEnumerable<NetworkInterface> ordered = interfaces
                    .Where(ni => ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                 ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    .OrderByDescending(ni => ni.OperationalStatus == OperationalStatus.Up)
                    .ThenBy(ni => ni.Name);

                foreach (NetworkInterface ni in ordered)
                {
                    NetworkAdapterInfo adapter = new NetworkAdapterInfo();
                    adapter.Name = ni.Name;
                    adapter.Description = ni.Description;
                    adapter.AdapterType = ni.NetworkInterfaceType.ToString();
                    adapter.Status = ni.OperationalStatus.ToString();
                    try
                    {
                        adapter.Speed = ni.OperationalStatus == OperationalStatus.Up ? FormatLinkSpeed(ni.Speed) : "N/A";
                        adapter.MacAddress = FormatMac(ni.GetPhysicalAddress());
                    }
                    catch
                    {
                        adapter.Speed = adapter.Speed ?? "N/A";
                        adapter.MacAddress = "N/A";
                    }

                    try
                    {
                        IPInterfaceProperties props = ni.GetIPProperties();
                        List<string> ipv4 = new List<string>();
                        List<string> ipv6 = new List<string>();

                        foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                        {
                            if (uni.Address.AddressFamily == AddressFamily.InterNetwork)
                            {
                                ipv4.Add(uni.Address.ToString());
                            }
                            else if (uni.Address.AddressFamily == AddressFamily.InterNetworkV6 && !uni.Address.IsIPv6LinkLocal)
                            {
                                ipv6.Add(uni.Address.ToString());
                            }
                        }

                        adapter.IPv4Addresses = ipv4.Count > 0 ? string.Join(", ", ipv4.ToArray()) : "None";
                        adapter.IPv6Addresses = ipv6.Count > 0 ? string.Join(", ", ipv6.ToArray()) : "None";

                        List<string> gws = props.GatewayAddresses
                            .Select(g => g.Address.ToString())
                            .Distinct()
                            .ToList();
                        adapter.Gateways = gws.Count > 0 ? string.Join(", ", gws.ToArray()) : "None";

                        List<string> dns = props.DnsAddresses
                            .Select(d => d.ToString())
                            .Distinct()
                            .ToList();
                        adapter.DnsServers = dns.Count > 0 ? string.Join(", ", dns.ToArray()) : "None";
                    }
                    catch
                    {
                        adapter.IPv4Addresses = "N/A";
                        adapter.IPv6Addresses = "N/A";
                        adapter.Gateways = "N/A";
                        adapter.DnsServers = "N/A";
                    }

                    list.Add(adapter);
                }
            }
            catch
            {
            }

            return list;
        }

        private static OsInfo CollectOs()
        {
            OsInfo os = new OsInfo();
            os.Caption = "Windows";
            os.DisplayVersion = "N/A";
            os.BuildNumber = Environment.OSVersion.Version.Build.ToString();
            os.Architecture = Environment.Is64BitOperatingSystem ? "64-bit (x64)" : "32-bit (x86)";
            os.ComputerName = Environment.MachineName;
            os.UserName = Environment.UserName;
            os.InstallDate = "N/A";
            os.PowerPlan = "N/A";

            TimeSpan uptime = TimeSpan.FromMilliseconds((double)GetTickCount64());
            os.Uptime = string.Format("{0}d {1}h {2}m", (int)uptime.TotalDays, uptime.Hours, uptime.Minutes);

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Caption, Version, BuildNumber, OSArchitecture, InstallDate FROM Win32_OperatingSystem"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            os.Caption = CleanString(obj["Caption"], os.Caption);
                            os.BuildNumber = CleanString(obj["BuildNumber"], os.BuildNumber);
                            os.Architecture = CleanString(obj["OSArchitecture"], os.Architecture);
                            os.InstallDate = FormatWmiDate(CleanString(obj["InstallDate"], ""));
                            break;
                        }
                    }
                }
            }
            catch { }

            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        object dv = key.GetValue("DisplayVersion");
                        if (dv != null && dv.ToString().Trim().Length > 0)
                        {
                            os.DisplayVersion = dv.ToString().Trim();
                        }
                        object ubr = key.GetValue("UBR");
                        if (ubr != null)
                        {
                            os.BuildNumber = os.BuildNumber + "." + ubr.ToString();
                        }
                    }
                }
            }
            catch { }

            // The WMI power provider is often empty for standard users.
            string plan = ReadActivePowerPlan();
            if (plan != null)
            {
                os.PowerPlan = plan;
                return os;
            }

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    @"root\cimv2\power", "SELECT ElementName FROM Win32_PowerPlan WHERE IsActive = TRUE"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            os.PowerPlan = CleanString(obj["ElementName"], "N/A");
                            break;
                        }
                    }
                }
            }
            catch { }

            return os;
        }

        private static BatteryInfo CollectBattery()
        {
            BatteryInfo bat = new BatteryInfo();
            bat.HasBattery = false;
            bat.Name = "Desktop / No Battery Detected";
            bat.Status = "AC Power";
            bat.EstimatedRuntime = "N/A";

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Name, EstimatedChargeRemaining, BatteryStatus, EstimatedRunTime FROM Win32_Battery"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            bat.HasBattery = true;
                            bat.Name = CleanString(obj["Name"], "System Battery");
                            bat.ChargePercent = ToInt(obj["EstimatedChargeRemaining"], 0);
                            bat.Status = MapBatteryStatus(ToInt(obj["BatteryStatus"], 0));

                            int runtimeMin = ToInt(obj["EstimatedRunTime"], 0);
                            if (runtimeMin > 0 && runtimeMin < 100000)
                            {
                                bat.EstimatedRuntime = string.Format("{0}h {1}m", runtimeMin / 60, runtimeMin % 60);
                            }
                            else
                            {
                                bat.EstimatedRuntime = "Plugged in / Calculating";
                            }
                            break;
                        }
                    }
                }
            }
            catch { }

            return bat;
        }

        private static List<DisplayInfo> CollectDisplays()
        {
            List<DisplayInfo> list = new List<DisplayInfo>();
            List<KeyValuePair<string, string>> edidMonitors = new List<KeyValuePair<string, string>>();

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    @"root\wmi", "SELECT InstanceName, UserFriendlyName FROM WmiMonitorID"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            ushort[] chars = obj["UserFriendlyName"] as ushort[];
                            if (chars != null)
                            {
                                StringBuilder sb = new StringBuilder();
                                foreach (ushort u in chars)
                                {
                                    if (u == 0) break;
                                    if (u >= 32 && u < 127) sb.Append((char)u);
                                }
                                string name = sb.ToString().Trim();
                                if (name.Length > 0)
                                {
                                    string inst = CleanString(obj["InstanceName"], "");
                                    edidMonitors.Add(new KeyValuePair<string, string>(inst, name));
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            try
            {
                System.Windows.Forms.Screen[] screens = System.Windows.Forms.Screen.AllScreens;
                bool[] usedEdid = new bool[edidMonitors.Count];

                for (int i = 0; i < screens.Length; i++)
                {
                    System.Windows.Forms.Screen sc = screens[i];
                    DisplayInfo d = new DisplayInfo();
                    d.DeviceName = CleanString(sc.DeviceName, "Display #" + (i + 1));

                    string matchedName = null;
                    string fallbackDeviceString = null;
                    try
                    {
                        DISPLAY_DEVICE monIf = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
                        string interfaceId = "";
                        if (EnumDisplayDevices(sc.DeviceName, 0, ref monIf, EDD_GET_DEVICE_INTERFACE_NAME))
                        {
                            interfaceId = monIf.DeviceID ?? "";
                            if (!string.IsNullOrWhiteSpace(monIf.DeviceString))
                                fallbackDeviceString = monIf.DeviceString.Trim();
                        }

                        DISPLAY_DEVICE monDev = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
                        string legacyId = "";
                        if (EnumDisplayDevices(sc.DeviceName, 0, ref monDev, 0))
                        {
                            legacyId = monDev.DeviceID ?? "";
                            if (string.IsNullOrEmpty(fallbackDeviceString) && !string.IsNullOrWhiteSpace(monDev.DeviceString))
                                fallbackDeviceString = monDev.DeviceString.Trim();
                        }

                        // Normalize both forms (e.g. \\?\DISPLAY#DELA123#5&...#{...} -> DISPLAY\DELA123\5&...)
                        string normIf = interfaceId.Replace('#', '\\').ToUpperInvariant();
                        string hwCode = "";
                        string[] parts = legacyId.Split('\\');
                        if (parts.Length >= 2) hwCode = parts[1].ToUpperInvariant();

                        // 1. Exact instance match against normalized device interface path
                        for (int e = 0; e < edidMonitors.Count; e++)
                        {
                            if (usedEdid[e]) continue;
                            string inst = edidMonitors[e].Key.ToUpperInvariant();
                            int underscore = inst.LastIndexOf('_');
                            string instTrim = underscore > 0 ? inst.Substring(0, underscore) : inst;
                            if (instTrim.Length > 0 && normIf.Contains(instTrim))
                            {
                                matchedName = edidMonitors[e].Value;
                                usedEdid[e] = true;
                                break;
                            }
                        }

                        // 2. Fallback: match monitor PnP hardware ID (e.g. DELA123)
                        if (matchedName == null && hwCode.Length >= 4)
                        {
                            string token = "\\" + hwCode + "\\";
                            for (int e = 0; e < edidMonitors.Count; e++)
                            {
                                if (usedEdid[e]) continue;
                                if (edidMonitors[e].Key.ToUpperInvariant().Contains(token))
                                {
                                    matchedName = edidMonitors[e].Value;
                                    usedEdid[e] = true;
                                    break;
                                }
                            }
                        }
                    }
                    catch { }

                    if (matchedName != null)
                    {
                        d.Name = matchedName;
                    }
                    else if (edidMonitors.Count == 1 && screens.Length == 1 && !usedEdid[0])
                    {
                        d.Name = edidMonitors[0].Value;
                        usedEdid[0] = true;
                    }
                    else if (!string.IsNullOrWhiteSpace(fallbackDeviceString) &&
                             !fallbackDeviceString.Equals("Generic PnP Monitor", StringComparison.OrdinalIgnoreCase) &&
                             !fallbackDeviceString.Equals("Generic Non-PnP Monitor", StringComparison.OrdinalIgnoreCase))
                    {
                        d.Name = fallbackDeviceString;
                    }
                    else
                    {
                        d.Name = "Monitor #" + (i + 1);
                    }

                    d.Resolution = sc.Bounds.Width + " x " + sc.Bounds.Height;
                    d.WorkingArea = sc.WorkingArea.Width + " x " + sc.WorkingArea.Height;
                    d.BitsPerPixel = sc.BitsPerPixel;
                    d.IsPrimary = sc.Primary;
                    list.Add(d);
                }
            }
            catch { }

            return list;
        }

        private static List<AudioDeviceInfo> CollectAudioDevices()
        {
            List<AudioDeviceInfo> list = new List<AudioDeviceInfo>();
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Name, Manufacturer, Status FROM Win32_SoundDevice"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            AudioDeviceInfo a = new AudioDeviceInfo();
                            a.Name = CleanString(obj["Name"], "Audio Device");
                            a.Manufacturer = CleanString(obj["Manufacturer"], "N/A");
                            a.Status = CleanString(obj["Status"], "OK");
                            list.Add(a);
                        }
                    }
                }
            }
            catch { }

            return list;
        }

        private static List<UsbDeviceInfo> CollectUsbAndBluetooth()
        {
            List<UsbDeviceInfo> list = new List<UsbDeviceInfo>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT Name, PNPClass, Manufacturer FROM Win32_PnPEntity WHERE Status='OK' AND (PNPClass='USB' OR PNPClass='Bluetooth' OR PNPClass='Camera' OR PNPClass='Keyboard' OR PNPClass='Mouse')"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        using (obj)
                        {
                            string name = CleanString(obj["Name"], "");
                            if (name.Length == 0) continue;
                            string low = name.ToLowerInvariant();
                            if (low.Contains("root hub") || low.Contains("host controller") || low.Contains("composite device") ||
                                low.Contains("generic usb hub") || low.Contains("enumerator") || low.Contains("protocol"))
                            {
                                continue;
                            }
                            if (!seen.Add(name)) continue;

                            UsbDeviceInfo u = new UsbDeviceInfo();
                            u.Name = name;
                            u.Category = CleanString(obj["PNPClass"], "USB");
                            u.Manufacturer = CleanString(obj["Manufacturer"], "Standard");
                            list.Add(u);
                            if (list.Count >= 20) break;
                        }
                    }
                }
            }
            catch { }

            return list;
        }

        public static List<ProcessSummaryInfo> CollectTopProcesses()
        {
            List<ProcessSummaryInfo> list = new List<ProcessSummaryInfo>();
            try
            {
                Process[] procs = Process.GetProcesses();
                foreach (Process p in procs)
                {
                    try
                    {
                        ProcessSummaryInfo info = new ProcessSummaryInfo();
                        info.Name = p.ProcessName;
                        info.Pid = p.Id;
                        info.MemoryMb = p.WorkingSet64 / (1024.0 * 1024.0);
                        list.Add(info);
                    }
                    catch { }
                    finally
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
            }
            catch { }

            return list.OrderByDescending(p => p.MemoryMb).Take(12).ToList();
        }

        private static List<StartupAppInfo> CollectStartupApps()
        {
            List<StartupAppInfo> list = new List<StartupAppInfo>();
            ReadRunKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "Current User", list);
            ReadRunKey(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "All Users", list);
            if (Environment.Is64BitProcess)
                ReadRunKey(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "All Users", list);
            return list;
        }

        private static void ReadRunKey(RegistryKey hive, string path, string scope, List<StartupAppInfo> target)
        {
            try
            {
                using (RegistryKey key = hive.OpenSubKey(path, false))
                {
                    if (key == null) return;
                    foreach (string name in key.GetValueNames())
                    {
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        StartupAppInfo app = new StartupAppInfo();
                        app.Name = CleanString(name, "Startup Item");
                        app.Scope = scope;
                        app.Command = CleanString(key.GetValue(name), "N/A");
                        target.Add(app);
                    }
                }
            }
            catch { }
        }

        private static HealthReadinessInfo CollectHealthReadiness(HardwareSnapshot snap)
        {
            HealthReadinessInfo h = new HealthReadinessInfo();
            h.TpmStatus = "Not Detected";
            h.SecureBootStatus = (snap.Motherboard != null && !string.IsNullOrEmpty(snap.Motherboard.SecureBoot)) ? snap.Motherboard.SecureBoot : "Unknown";
            h.HvciStatus = "Disabled";
            h.HagsStatus = "Disabled";
            h.GameModeStatus = "Enabled (Default)";
            h.RamSpeedHint = "Normal";
            h.RamSpeedOptimal = true;

            // TPM check via TBS API (works without admin and accurately reports absent vs 1.2 vs 2.0)
            bool tbsDefinitiveAbsent = false;
            try
            {
                TPM_DEVICE_INFO tpmInfo = new TPM_DEVICE_INFO { structVersion = 1 };
                uint tbsRes = Tbsi_GetDeviceInfo((uint)Marshal.SizeOf(typeof(TPM_DEVICE_INFO)), ref tpmInfo);
                if (tbsRes == 0)
                {
                    if (tpmInfo.tpmVersion == 2) h.TpmStatus = "TPM 2.0 Active";
                    else if (tpmInfo.tpmVersion == 1) h.TpmStatus = "TPM 1.2 Present";
                    else if (tpmInfo.tpmVersion > 0) h.TpmStatus = "TPM Active";
                }
                else if (tbsRes == TBS_E_TPM_NOT_FOUND)
                {
                    tbsDefinitiveAbsent = true;
                }
            }
            catch { }

            if (h.TpmStatus == "Not Detected" && !tbsDefinitiveAbsent)
            {
                try
                {
                    using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"root\CIMV2\Security\MicrosoftTpm", "SELECT SpecVersion, IsEnabled_InitialValue, IsActivated_InitialValue FROM Win32_Tpm"))
                    using (ManagementObjectCollection results = s.Get())
                    {
                        foreach (ManagementObject obj in results)
                        {
                            using (obj)
                            {
                                string ver = CleanString(obj["SpecVersion"], "2.0").Split(',')[0].Trim();
                                bool enabled = obj["IsEnabled_InitialValue"] is bool eb ? eb : true;
                                bool activated = obj["IsActivated_InitialValue"] is bool ab ? ab : true;
                                h.TpmStatus = (enabled && activated)
                                    ? ("TPM " + ver + " Active")
                                    : ("TPM " + ver + " Present (Disabled)");
                                break;
                            }
                        }
                    }
                }
                catch { }
            }

            // Core Isolation (HVCI / Memory Integrity)
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("Enabled");
                        if (v is int && (int)v == 1) h.HvciStatus = "Enabled";
                    }
                }
            }
            catch { }

            // Hardware-Accelerated GPU Scheduling (HAGS)
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("HwSchMode");
                        if (v is int && (int)v == 2) h.HagsStatus = "Enabled";
                    }
                }
            }
            catch { }

            // Windows Game Mode
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar", false))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("AutoGameModeEnabled");
                        if (v is int) h.GameModeStatus = ((int)v == 1) ? "Enabled" : "Disabled";
                    }
                }
            }
            catch { }

            // XMP / EXPO RAM Speed Hint
            if (snap.Memory != null && snap.Memory.Modules.Count > 0)
            {
                MemoryModuleInfo first = snap.Memory.Modules[0];
                if (first.MemoryType == "DDR5" && first.SpeedMhz > 0 && first.SpeedMhz <= 4800)
                {
                    h.RamSpeedHint = first.SpeedMhz + " MHz (Base JEDEC — check BIOS EXPO/XMP)";
                    h.RamSpeedOptimal = false;
                }
                else if (first.MemoryType == "DDR4" && first.SpeedMhz > 0 && first.SpeedMhz <= 2400)
                {
                    h.RamSpeedHint = first.SpeedMhz + " MHz (Base JEDEC — check BIOS XMP)";
                    h.RamSpeedOptimal = false;
                }
                else if (first.SpeedMhz > 0)
                {
                    h.RamSpeedHint = first.SpeedMhz + " MHz " + first.MemoryType + " (Optimal)";
                    h.RamSpeedOptimal = true;
                }
            }

            return h;
        }

        public static List<PingResultInfo> RunPingTests()
        {
            List<PingResultInfo> results = new List<PingResultInfo>();
            string[,] targets = new string[,] {
                { "Cloudflare DNS", "1.1.1.1" },
                { "Google DNS",     "8.8.8.8" },
                { "Quad9 DNS",      "9.9.9.9" }
            };

            for (int i = 0; i < targets.GetLength(0); i++)
                results.Add(new PingResultInfo { Label = targets[i, 0], Host = targets[i, 1] });

            System.Threading.Tasks.Parallel.ForEach(results, r =>
            {
                try
                {
                    using (Ping ping = new Ping())
                    {
                        PingReply reply = ping.Send(r.Host, 1500);
                        if (reply != null && reply.Status == IPStatus.Success)
                        {
                            r.Success = true;
                            r.RoundtripMs = reply.RoundtripTime;
                        }
                    }
                }
                catch { }
            });
            return results;
        }

        public static string FormatBytes(ulong bytes)
        {
            if (bytes == 0) return "0 B";
            string[] units = new string[] { "B", "KB", "MB", "GB", "TB", "PB" };
            double val = (double)bytes;
            int idx = 0;
            while (val >= 1024.0 && idx < units.Length - 1)
            {
                val /= 1024.0;
                idx++;
            }
            return string.Format("{0:0.##} {1}", val, units[idx]);
        }

        public static string FormatClockMhz(uint mhz)
        {
            if (mhz == 0) return "N/A";
            if (mhz >= 1000)
            {
                return string.Format("{0:0.00} GHz ({1} MHz)", mhz / 1000.0, mhz);
            }
            return mhz + " MHz";
        }

        public static string Redact(string value, bool privacyMode)
        {
            if (string.IsNullOrEmpty(value) || value == "N/A" || value == "None") return string.IsNullOrEmpty(value) ? "N/A" : value;
            if (!privacyMode) return value;
            return Localization.T("RedactedText");
        }

        public static string BuildTextSummary(HardwareSnapshot s, bool privacyMode)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== Windows 11 Hardware Info Report ===");
            sb.AppendLine("Generated: " + s.CollectedAt.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
            sb.AppendLine("Privacy:   " + (privacyMode ? "Enabled (sensitive IDs redacted)" : "Disabled"));
            sb.AppendLine("Computer:  " + Redact(s.Os.ComputerName, privacyMode) + " (" + Redact(s.Os.UserName, privacyMode) + ")");
            sb.AppendLine();

            sb.AppendLine("[OS]");
            sb.AppendLine("  Edition: " + s.Os.Caption + " " + s.Os.DisplayVersion);
            sb.AppendLine("  Build:   " + s.Os.BuildNumber + " (" + s.Os.Architecture + ")");
            sb.AppendLine("  Uptime:  " + s.Os.Uptime);
            sb.AppendLine();

            sb.AppendLine("[CPU]");
            sb.AppendLine("  Model:   " + s.Cpu.Name);
            sb.AppendLine("  Cores:   " + s.Cpu.PhysicalCores + " Physical / " + s.Cpu.LogicalProcessors + " Logical");
            sb.AppendLine("  Clock:   Max " + FormatClockMhz(s.Cpu.MaxClockMhz));
            sb.AppendLine("  Socket:  " + s.Cpu.Socket);
            sb.AppendLine();

            sb.AppendLine("[GPU]");
            foreach (GpuInfo g in s.Gpus)
            {
                sb.AppendLine("  - " + g.Name + " | VRAM: " + FormatBytes(g.VramBytes) + " | Driver: " + g.DriverVersion + " | Res: " + g.Resolution);
            }
            sb.AppendLine();

            sb.AppendLine("[Memory]");
            sb.AppendLine("  Total:   " + FormatBytes(s.Memory.TotalBytes) + " (Used: " + FormatBytes(s.Memory.UsedBytes) + " / " + s.Memory.UsagePercent + "%)");
            foreach (MemoryModuleInfo m in s.Memory.Modules)
            {
                sb.AppendLine("  - " + m.Slot + ": " + FormatBytes(m.CapacityBytes) + " " + m.MemoryType + " @ " + m.SpeedMhz + " MHz (" + m.Manufacturer + ")");
            }
            sb.AppendLine();

            sb.AppendLine("[Storage]");
            foreach (PhysicalDiskInfo d in s.PhysicalDisks)
            {
                sb.AppendLine("  - " + d.Model + " (" + FormatBytes(d.SizeBytes) + ", " + d.DriveKind + ", " + d.BusType + ", " + d.HealthStatus + ")");
            }
            foreach (LogicalVolumeInfo v in s.Volumes)
            {
                sb.AppendLine("  * " + v.DriveLetter + " (" + v.VolumeLabel + "): " + FormatBytes(v.FreeBytes) + " free of " + FormatBytes(v.TotalBytes) + " [" + v.FileSystem + "]");
            }
            sb.AppendLine();

            sb.AppendLine("[Motherboard & BIOS]");
            sb.AppendLine("  Board:   " + s.Motherboard.BoardManufacturer + " " + s.Motherboard.BoardProduct);
            sb.AppendLine("  BIOS:    " + s.Motherboard.BiosManufacturer + " " + s.Motherboard.BiosVersion + " (" + s.Motherboard.BiosReleaseDate + ")");
            sb.AppendLine("  UEFI:    " + s.Motherboard.FirmwareType + " | Secure Boot: " + s.Motherboard.SecureBoot);

            if (s.Displays != null && s.Displays.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("[Displays]");
                foreach (DisplayInfo d in s.Displays)
                    sb.AppendLine("  - " + d.Name + ": " + d.Resolution + (d.IsPrimary ? " (Primary)" : ""));
            }

            return sb.ToString();
        }

        private static string CleanString(object val, string fallback)
        {
            if (val == null) return fallback;
            string raw = val.ToString();
            StringBuilder sb = new StringBuilder(Math.Min(raw.Length, 256));
            for (int i = 0; i < raw.Length && sb.Length < 256; i++)
            {
                char ch = raw[i];
                if (!char.IsControl(ch))
                {
                    sb.Append(ch);
                }
            }
            string str = sb.ToString().Trim();
            return str.Length > 0 ? str : fallback;
        }

        private static int ToInt(object val, int fallback)
        {
            if (val == null) return fallback;
            try { return Convert.ToInt32(val); }
            catch { return fallback; }
        }

        private static uint ToUInt(object val, uint fallback)
        {
            if (val == null) return fallback;
            try { return Convert.ToUInt32(val); }
            catch { return fallback; }
        }

        private static ulong ToULong(object val, ulong fallback)
        {
            if (val == null) return fallback;
            try { return Convert.ToUInt64(val); }
            catch { return fallback; }
        }

        private static string FormatWmiDate(string wmiDate)
        {
            if (string.IsNullOrEmpty(wmiDate) || wmiDate.Length < 8) return "N/A";
            try
            {
                return wmiDate.Substring(0, 4) + "-" + wmiDate.Substring(4, 2) + "-" + wmiDate.Substring(6, 2);
            }
            catch
            {
                return wmiDate;
            }
        }

        private static string FormatMac(PhysicalAddress addr)
        {
            if (addr == null) return "N/A";
            byte[] bytes = addr.GetAddressBytes();
            if (bytes == null || bytes.Length == 0) return "N/A";
            return string.Join(":", bytes.Select(b => b.ToString("X2")).ToArray());
        }

        private static string FormatLinkSpeed(long bps)
        {
            if (bps <= 0 || bps == long.MaxValue) return "N/A";
            if (bps >= 1000000000L) return string.Format("{0:0.##} Gbps", bps / 1000000000.0);
            if (bps >= 1000000L) return string.Format("{0:0.##} Mbps", bps / 1000000.0);
            return string.Format("{0:0.##} Kbps", bps / 1000.0);
        }

        private static string MapCpuArchitecture(int arch)
        {
            switch (arch)
            {
                case 0: return "x86 (32-bit)";
                case 5: return "ARM";
                case 6: return "Itanium";
                case 9: return "x64 (AMD64)";
                case 12: return "ARM64";
                default: return "Unknown";
            }
        }

        private static string MapMemoryType(int code)
        {
            switch (code)
            {
                case 20: return "DDR";
                case 21: return "DDR2";
                case 22: return "DDR2 FB-DIMM";
                case 24: return "DDR3";
                case 26: return "DDR4";
                case 27: return "LPDDR";
                case 28: return "LPDDR2";
                case 29: return "LPDDR3";
                case 30: return "LPDDR4";
                case 31: return "Logical NVDIMM";
                case 32: return "HBM";
                case 33: return "HBM2";
                case 34: return "DDR5";
                case 35: return "LPDDR5";
                case 36: return "HBM3";
                default: return (code > 0 && code != 2) ? ("Type " + code) : "Unknown";
            }
        }

        private static string MapFormFactor(int code)
        {
            switch (code)
            {
                case 8: return "DIMM";
                case 12: return "SO-DIMM";
                case 13: return "SRIMM";
                default: return "Standard";
            }
        }

        private static string MapBatteryStatus(int code)
        {
            switch (code)
            {
                case 1: return "Discharging";
                case 2: return "AC Connected / Charged";
                case 3: return "Fully Charged";
                case 4: return "Low";
                case 5: return "Critical";
                case 6: return "Charging";
                case 7: return "Charging (High)";
                case 8: return "Charging (Low)";
                case 9: return "Charging (Critical)";
                default: return "Unknown";
            }
        }
    }
}
