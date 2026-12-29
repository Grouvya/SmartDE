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
        private static long _prevRxBytes, _prevTxBytes;
        private static DateTime _prevNetTime = DateTime.UtcNow;
        private static double _lastDownMbps, _lastUpMbps;
        private static string _lastNetAdapter = "Disconnected";
        private static readonly object _networkSampleLock = new();
        private static readonly object _gpuSampleLock = new();
        private static string _cachedCpuName = "";
        private static string _cachedGpuName = "";
        private static PerformanceCounterCategory? _gpuCategory;
        private static List<PerformanceCounter>? _gpuCounters;
        private static bool _gpuAvailable = true;
        private static DateTime _lastGpuRefreshUtc = DateTime.MinValue;
        private static double _lastGpuPercent;
        private static DateTime _lastGpuSampleUtc = DateTime.MinValue;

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
                    long rx = 0, tx = 0;
                    string activeAdapter = "Disconnected";
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus == OperationalStatus.Up &&
                            ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                            ni.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                        {
                            var stats = ni.GetIPv4Statistics();
                            rx += stats.BytesReceived;
                            tx += stats.BytesSent;
                            if (activeAdapter == "Disconnected")
                                activeAdapter = ni.Name;
                        }
                    }

                    var now = DateTime.UtcNow;
                    double secs = (now - _prevNetTime).TotalSeconds;
                    if (secs >= 0.35)
                    {
                        if (_prevRxBytes > 0)
                        {
                            _lastDownMbps = Math.Max(0, (rx - _prevRxBytes) * 8.0 / (secs * 1_000_000.0));
                            _lastUpMbps = Math.Max(0, (tx - _prevTxBytes) * 8.0 / (secs * 1_000_000.0));
                        }
                        _prevRxBytes = rx;
                        _prevTxBytes = tx;
                        _prevNetTime = now;
                        _lastNetAdapter = activeAdapter;
                    }
                    snap.NetworkDownMbps = _lastDownMbps;
                    snap.NetworkUpMbps = _lastUpMbps;
                    snap.NetworkAdapterName = _lastNetAdapter;
                }
            }
            catch { }

            // 5. Disks
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if ((d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Removable) && d.IsReady)
                        {
                            double total = d.TotalSize / (1024.0 * 1024 * 1024);
                            double free = d.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                            double used = total - free;
                            snap.Disks.Add(new DiskStatInfo
                            {
                                Name = d.Name.TrimEnd('\\'),
                                Label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local Disk" : d.VolumeLabel,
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

            return snap;
        }

        private static double SampleCpuPercent()
        {
            lock (_cpuSampleLock)
            {
                var now = DateTime.UtcNow;
                // Reuse recent sample (<350ms) so concurrent Top Bar / Widgets / Monitor
                // calls don't consume a near-zero tick delta and spike to 0% or 100%.
                if (_prevKernel > 0 && (now - _lastCpuSampleUtc).TotalMilliseconds < 350)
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
                var now = DateTime.UtcNow;
                if ((now - _lastGpuSampleUtc).TotalMilliseconds < 350 && _gpuCounters != null)
                    return _lastGpuPercent;

                try
                {
                    bool needRefresh = _gpuCounters == null || (now - _lastGpuRefreshUtc).TotalSeconds >= 10;
                    if (needRefresh)
                    {
                        _lastGpuRefreshUtc = now;
                        if (_gpuCategory == null)
                        {
                            if (!PerformanceCounterCategory.Exists("GPU Engine"))
                            {
                                _gpuAvailable = false;
                                return 0;
                            }
                            _gpuCategory = new PerformanceCounterCategory("GPU Engine");
                        }

                        var instances = _gpuCategory.GetInstanceNames()
                            .Where(n => n.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        var existing = new Dictionary<string, PerformanceCounter>(StringComparer.OrdinalIgnoreCase);
                        if (_gpuCounters != null)
                        {
                            foreach (var c in _gpuCounters)
                                existing[c.InstanceName] = c;
                        }

                        var nextCounters = new List<PerformanceCounter>(instances.Count);
                        var wanted = new HashSet<string>(instances, StringComparer.OrdinalIgnoreCase);
                        foreach (var kv in existing)
                        {
                            if (!wanted.Contains(kv.Key))
                                try { kv.Value.Dispose(); } catch { }
                        }

                        foreach (var inst in instances)
                        {
                            if (existing.TryGetValue(inst, out var kept))
                            {
                                nextCounters.Add(kept);
                                continue;
                            }
                            PerformanceCounter? pc = null;
                            try
                            {
                                pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true);
                                // Prime counter so next read produces a valid delta.
                                _ = pc.NextValue();
                                nextCounters.Add(pc);
                            }
                            catch
                            {
                                try { pc?.Dispose(); } catch { }
                            }
                        }
                        _gpuCounters = nextCounters;
                    }

                    if (_gpuCounters != null && _gpuCounters.Count > 0)
                    {
                        double sum = 0;
                        List<PerformanceCounter>? dead = null;
                        foreach (var c in _gpuCounters)
                        {
                            try
                            {
                                sum += c.NextValue();
                            }
                            catch
                            {
                                dead ??= new List<PerformanceCounter>();
                                dead.Add(c);
                            }
                        }
                        if (dead != null)
                        {
                            foreach (var d in dead)
                            {
                                _gpuCounters.Remove(d);
                                try { d.Dispose(); } catch { }
                            }
                            // Force re-enumeration soon when a tracked GPU process exits.
                            _lastGpuRefreshUtc = DateTime.MinValue;
                        }
                        _lastGpuPercent = Math.Clamp(sum, 0, 100);
                        _lastGpuSampleUtc = now;
                        return _lastGpuPercent;
                    }
                }
                catch { }
                return _lastGpuPercent;
            }
        }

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
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                    {
                        hasWifi = true;
                        name = ni.Name;
                    }
                    else if (ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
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
