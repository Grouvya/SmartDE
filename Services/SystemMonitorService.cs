using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using GrouvyaDesktop.Models;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    public static class SystemMonitorService
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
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
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        private static ulong _prevIdle, _prevKernel, _prevUser;
        private static DateTime _lastCpuSampleUtc = DateTime.MinValue;
        private static double _lastCpuPercent;
        private static readonly object _cpuSampleLock = new();
        private static Dictionary<string, (long Rx, long Tx)> _prevNet = new();
        private static long _prevNetTicks;
        private static List<(NetworkInterface Ni, bool HasGateway)> _adapters = new();
        private static long _adaptersTicks;
        private static List<DiskStatInfo> _cachedDisks = new();
        private static long _disksTicks;
        private static readonly object _diskLock = new();
        private static double _lastDownMbps, _lastUpMbps;
        private static string _lastNetAdapter = "Disconnected";
        private static readonly object _networkSampleLock = new();
        private static readonly object _gpuSampleLock = new();
        private static string _cachedCpuName = "";
        private static string _cachedGpuName = "";
        private static PerformanceCounterCategory? _gpuCategory;
        private static Dictionary<string, CounterSample>? _gpuSamples;
        private static bool _gpuAvailable = true;
        private static double _lastGpuPercent;
        private static long _lastGpuTicks;

        private static ulong ToUInt64(FILETIME ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

        public static (double CpuPercent, double RamPercent) CaptureLite()
        {
            double ram = GetMemoryLoadPercent();
            return (SampleCpuPercent(), ram);
        }

        public static SystemStatsSnapshot Capture()
        {
            var snap = new SystemStatsSnapshot
            {
                CpuName = GetCpuName(),
                GpuName = GetGpuName()
            };

            // Sampling counters can be requested by multiple windows at once.
            snap.CpuPercent = SampleCpuPercent();

            // 2. RAM
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
            {
                snap.RamTotalGb = mem.ullTotalPhys / (1024.0 * 1024 * 1024);
                double availGb = mem.ullAvailPhys / (1024.0 * 1024 * 1024);
                snap.RamUsedGb = snap.RamTotalGb - availGb;
                snap.RamPercent = mem.dwMemoryLoad;
            }

            // 3. GPU %
            snap.GpuPercent = SampleGpuPercent();

            // 4. Network
            try
            {
                lock (_networkSampleLock)
                {
                    long now = Environment.TickCount64;
                    double secs = (now - _prevNetTicks) / 1000.0;
                    if (_prevNetTicks == 0 || secs >= 0.35)
                    {
                        if (_adaptersTicks == 0 || now - _adaptersTicks > 5000)
                        {
                            _adapters = NetworkInterface.GetAllNetworkInterfaces()
                                .Where(ni => ni.OperationalStatus == OperationalStatus.Up &&
                                    ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                    ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                                .Select(ni => (ni, HasGateway(ni))).ToList();
                            _adaptersTicks = now;
                        }
                        // Count only adapters that reach a network, so WSL and VM switches
                        // neither take the label nor double-count traffic.
                        var counted = _adapters.Any(a => a.HasGateway) ? _adapters.Where(a => a.HasGateway).ToList() : _adapters;
                        var current = new Dictionary<string, (long Rx, long Tx)>();
                        string activeAdapter = "Disconnected";
                        long best = -1;
                        foreach (var (ni, _) in counted)
                        {
                            try
                            {
                                var stats = ni.GetIPStatistics();
                                current[ni.Id] = (stats.BytesReceived, stats.BytesSent);
                                if (stats.BytesReceived > best) { best = stats.BytesReceived; activeAdapter = ni.Name; }
                            }
                            catch { _adaptersTicks = 0; }
                        }
                        // After a long pause the old counters say nothing about current traffic.
                        (_lastDownMbps, _lastUpMbps) = secs > 15 ? (0, 0) : NetworkRates(_prevNet, current, secs);
                        _prevNet = current;
                        _prevNetTicks = now;
                        _lastNetAdapter = activeAdapter;
                    }
                    snap.NetworkDownMbps = _lastDownMbps;
                    snap.NetworkUpMbps = _lastUpMbps;
                    snap.NetworkAdapterName = _lastNetAdapter;
                }
            }
            catch { }

            // 5. Disks
            snap.Disks.AddRange(GetDisks());
            return snap;
        }

        /// <summary>Per-adapter deltas, so an adapter that appears mid-session causes no spike.</summary>
        internal static (double Down, double Up) NetworkRates(Dictionary<string, (long Rx, long Tx)> before,
            Dictionary<string, (long Rx, long Tx)> after, double secs)
        {
            if (secs <= 0) return (0, 0);
            long rx = 0, tx = 0;
            foreach (var (id, cur) in after)
                if (before.TryGetValue(id, out var old))
                {
                    rx += Math.Max(0, cur.Rx - old.Rx);
                    tx += Math.Max(0, cur.Tx - old.Tx);
                }
            return (rx * 8.0 / (secs * 1_000_000.0), tx * 8.0 / (secs * 1_000_000.0));
        }

        private static bool HasGateway(NetworkInterface ni)
        {
            try
            {
                return ni.GetIPProperties().GatewayAddresses.Any(g =>
                    !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any));
            }
            catch { return false; }
        }

        public static List<DiskStatInfo> GetDisks(bool fresh = false)
        {
            lock (_diskLock)
            {
                long now = Environment.TickCount64;
                if (!fresh && _disksTicks != 0 && now - _disksTicks < 10000) return new List<DiskStatInfo>(_cachedDisks);
                var disks = new List<DiskStatInfo>();
                try
                {
                    foreach (var d in DriveInfo.GetDrives())
                    {
                        try
                        {
                            if ((d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable) && d.IsReady)
                            {
                                double total = d.TotalSize / (1024.0 * 1024 * 1024);
                                double free = d.TotalFreeSpace / (1024.0 * 1024 * 1024);
                                double used = total - free;
                                string label = "";
                                try { label = d.VolumeLabel; } catch { }
                                disks.Add(new DiskStatInfo
                                {
                                    Name = d.Name.TrimEnd('\\'),
                                    Label = !string.IsNullOrWhiteSpace(label) ? label : d.DriveType == DriveType.Removable ? "Removable Disk" : "Local Disk",
                                    TotalGb = total,
                                    UsedGb = used,
                                    UsedPercent = total > 0 ? (used / total) * 100.0 : 0
                                });
                            }
                        }
                        catch { }
                    }
                }
                catch { }
                _cachedDisks = disks;
                _disksTicks = now;
                return new List<DiskStatInfo>(disks);
            }
        }

        private static double SampleCpuPercent()
        {
            lock (_cpuSampleLock)
            {
                var now = DateTime.UtcNow;
                // Reuse recent sample (<350ms) so concurrent Top Bar / Widgets / Monitor
                // calls don't consume a near-zero tick delta and spike to 0% or 100%.
                double sinceMs = (now - _lastCpuSampleUtc).TotalMilliseconds;
                if (_prevKernel > 0 && sinceMs >= 0 && sinceMs < 350)
                    return _lastCpuPercent;

                if (!GetSystemTimes(out var idle, out var kernel, out var user)) return _lastCpuPercent;
                ulong i = ToUInt64(idle);
                ulong k = ToUInt64(kernel);
                ulong u = ToUInt64(user);
                double cpu = _lastCpuPercent;
                if (_prevKernel > 0 && i >= _prevIdle && k >= _prevKernel && u >= _prevUser)
                {
                    ulong idleDiff = i - _prevIdle;
                    ulong totalDiff = (k - _prevKernel) + (u - _prevUser);
                    if (totalDiff > 0)
                        cpu = Math.Clamp(100.0 * (1.0 - (double)idleDiff / totalDiff), 0, 100);
                }
                _prevIdle = i;
                _prevKernel = k;
                _prevUser = u;
                _lastCpuSampleUtc = now;
                _lastCpuPercent = cpu;
                return cpu;
            }
        }

        private static double GetMemoryLoadPercent()
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            return GlobalMemoryStatusEx(ref mem) ? mem.dwMemoryLoad : 0;
        }

        private static string GetCpuName()
        {
            if (!string.IsNullOrEmpty(_cachedCpuName)) return _cachedCpuName;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                _cachedCpuName = key?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? "Processor";
            }
            catch { _cachedCpuName = "Processor"; }
            return _cachedCpuName;
        }

        private static string GetGpuName()
        {
            if (!string.IsNullOrEmpty(_cachedGpuName)) return _cachedGpuName;
            try
            {
                var dxgi = GpuAccelerationService.GetPrimaryAdapter();
                if (dxgi != null && !string.IsNullOrWhiteSpace(dxgi.Name))
                {
                    _cachedGpuName = dxgi.Name;
                    return _cachedGpuName;
                }
            }
            catch { }
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000");
                _cachedGpuName = key?.GetValue("DriverDesc")?.ToString()?.Trim() ?? "GPU";
            }
            catch { _cachedGpuName = "GPU"; }
            return _cachedGpuName;
        }

        private static double SampleGpuPercent()
        {
            lock (_gpuSampleLock)
            {
                if (!_gpuAvailable) return 0;
                long now = Environment.TickCount64;
                if (_gpuSamples != null && now - _lastGpuTicks < 500) return _lastGpuPercent;

                try
                {
                    if (_gpuCategory == null)
                    {
                        if (!PerformanceCounterCategory.Exists("GPU Engine"))
                        {
                            _gpuAvailable = false;
                            return 0;
                        }
                        _gpuCategory = new PerformanceCounterCategory("GPU Engine");
                    }

                    // One read covers every engine; separate counters each re-read the whole category.
                    var counter = _gpuCategory.ReadCategory()["Utilization Percentage"];
                    var next = new Dictionary<string, CounterSample>(StringComparer.OrdinalIgnoreCase);
                    var perEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    bool stale = _gpuSamples != null && now - _lastGpuTicks > 15000;
                    if (counter != null)
                    {
                        foreach (InstanceData inst in counter.Values)
                        {
                            next[inst.InstanceName] = inst.Sample;
                            if (stale || _gpuSamples == null || !_gpuSamples.TryGetValue(inst.InstanceName, out var prev)) continue;
                            double v = CounterSample.Calculate(prev, inst.Sample);
                            if (v <= 0 || double.IsNaN(v)) continue;
                            string engine = GpuEngineKey(inst.InstanceName);
                            perEngine[engine] = perEngine.GetValueOrDefault(engine) + v;
                        }
                    }
                    _gpuSamples = next;
                    _lastGpuTicks = now;
                    // Like Task Manager, report the busiest engine.
                    _lastGpuPercent = Math.Clamp(perEngine.Count == 0 ? 0 : perEngine.Values.Max(), 0, 100);
                }
                catch
                {
                    _lastGpuTicks = now;
                    _lastGpuPercent = 0;
                    if (_gpuSamples == null) _gpuAvailable = false;
                }
                return _lastGpuPercent;
            }
        }

        internal static int GpuSampleCount { get { lock (_gpuSampleLock) return _gpuSamples?.Count ?? 0; } }

        /// <summary>"pid_12_luid_0x0_0x1_phys_0_eng_0_engtype_3D" becomes the part shared by all processes.</summary>
        internal static string GpuEngineKey(string instance)
        {
            int at = instance.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            return at < 0 ? instance : instance[at..];
        }

        internal static bool IsVirtualSwitch(string name, string description) =>
            name.StartsWith("vEthernet", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("VMware Virtual Ethernet", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("VirtualBox Host-Only", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("Wi-Fi Direct Virtual", StringComparison.OrdinalIgnoreCase) ||
            description.Contains("Bluetooth Device (Personal Area Network)", StringComparison.OrdinalIgnoreCase);

        public static (bool IsWifiConnected, string SsidOrAdapter, bool HasEthernet) GetNetworkSummary()
        {
            bool hasEth = false;
            bool hasWifi = false;
            string name = "Offline";
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    // WSL and VM switches stay up with no real connection. A Hyper-V external switch has a gateway.
                    if (IsVirtualSwitch(ni.Name, ni.Description) && !HasGateway(ni)) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                    {
                        hasWifi = true;
                        name = ni.Name;
                    }
                    else if (ni.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                             or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit)
                    {
                        hasEth = true;
                        if (!hasWifi) name = ni.Name;
                    }
                }
            }
            catch { }
            return (hasWifi, name, hasEth);
        }

        public static bool IsBluetoothPresent()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Any(n => n.Description.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }
    }
}
