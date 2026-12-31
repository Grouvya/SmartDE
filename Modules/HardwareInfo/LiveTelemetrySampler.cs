using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace HardwareInfoApp
{
    public class LiveTelemetrySampler : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
        }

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

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        private bool _hasCpuBaseline;
        private ulong _prevIdle;
        private ulong _prevKernel;
        private ulong _prevUser;
        private double _lastCpuPct;

        private Dictionary<string, long[]> _prevNet;
        private long _prevNetTicks;
        private double _lastDown;
        private double _lastUp;

        private PerformanceCounterCategory _gpuEngineCategory;
        private PerformanceCounterCategory _gpuMemCategory;
        private bool _gpuChecked;
        private Dictionary<string, CounterSample> _prevGpu = new Dictionary<string, CounterSample>();
        private volatile float _lastGpuPct;
        private long _lastGpuVramBytes;
        private int _gpuSampleBusy;
        private volatile bool _disposed;

        public void Dispose()
        {
            _disposed = true;
        }

        public static double ComputeCpuPercent(ulong idleDelta, ulong kernelDelta, ulong userDelta)
        {
            // Kernel time includes idle time, and the two can disagree slightly over short windows.
            ulong total = kernelDelta + userDelta;
            if (total == 0 || idleDelta >= total) return 0.0;
            return Math.Min(100.0, (double)(total - idleDelta) * 100.0 / (double)total);
        }

        // Counts only adapters seen in both samples, so a reconnecting adapter's lifetime total is ignored.
        public static long SumNetworkDelta(Dictionary<string, long[]> previous, Dictionary<string, long[]> current, int index)
        {
            long sum = 0;
            foreach (KeyValuePair<string, long[]> kv in current)
            {
                long[] before;
                if (previous.TryGetValue(kv.Key, out before) && kv.Value[index] > before[index])
                    sum += kv.Value[index] - before[index];
            }
            return sum;
        }

        // Matches Task Manager: add up processes per engine, then report the busiest engine.
        public static float ComputeGpuPercent(IEnumerable<KeyValuePair<string, float>> instances)
        {
            Dictionary<string, float> engines = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            float busiest = 0f;
            foreach (KeyValuePair<string, float> kv in instances)
            {
                if (float.IsNaN(kv.Value) || kv.Value <= 0f) continue;
                int at = kv.Key.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
                string engine = at >= 0 ? kv.Key.Substring(at) : kv.Key;
                float sum;
                engines.TryGetValue(engine, out sum);
                sum += kv.Value;
                engines[engine] = sum;
                if (sum > busiest) busiest = sum;
            }
            return Math.Min(100f, busiest);
        }

        private void TriggerGpuSampleAsync()
        {
            if (_disposed) return;
            if (Interlocked.CompareExchange(ref _gpuSampleBusy, 1, 0) != 0) return;
            Task.Run(delegate
            {
                try
                {
                    if (!_gpuChecked)
                    {
                        _gpuChecked = true;
                        if (PerformanceCounterCategory.Exists("GPU Engine")) _gpuEngineCategory = new PerformanceCounterCategory("GPU Engine");
                        if (PerformanceCounterCategory.Exists("GPU Adapter Memory")) _gpuMemCategory = new PerformanceCounterCategory("GPU Adapter Memory");
                    }

                    // One read of the whole category is far cheaper than a counter per process.
                    if (_gpuEngineCategory != null && !_disposed)
                    {
                        InstanceDataCollection data = _gpuEngineCategory.ReadCategory()["Utilization Percentage"];
                        if (data != null)
                        {
                            Dictionary<string, CounterSample> now = new Dictionary<string, CounterSample>(StringComparer.OrdinalIgnoreCase);
                            List<KeyValuePair<string, float>> values = new List<KeyValuePair<string, float>>();
                            foreach (InstanceData item in data.Values)
                            {
                                now[item.InstanceName] = item.Sample;
                                CounterSample before;
                                if (_prevGpu.TryGetValue(item.InstanceName, out before))
                                    values.Add(new KeyValuePair<string, float>(item.InstanceName, CounterSample.Calculate(before, item.Sample)));
                            }
                            _prevGpu = now;
                            _lastGpuPct = ComputeGpuPercent(values);
                        }
                    }

                    if (_gpuMemCategory != null && !_disposed)
                    {
                        InstanceDataCollection data = _gpuMemCategory.ReadCategory()["Dedicated Usage"];
                        long maxVram = 0;
                        if (data != null)
                        {
                            foreach (InstanceData item in data.Values)
                                if (item.RawValue > maxVram) maxVram = item.RawValue;
                        }
                        Interlocked.Exchange(ref _lastGpuVramBytes, maxVram);
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref _gpuSampleBusy, 0); }
            });
        }

        public LiveSample Sample()
        {
            LiveSample s = new LiveSample();

            // 1. CPU % via GetSystemTimes delta
            try
            {
                FILETIME ftIdle, ftKernel, ftUser;
                if (GetSystemTimes(out ftIdle, out ftKernel, out ftUser))
                {
                    ulong idle = ToUInt64(ftIdle);
                    ulong kernel = ToUInt64(ftKernel);
                    ulong user = ToUInt64(ftUser);

                    if (_hasCpuBaseline && idle >= _prevIdle && kernel >= _prevKernel && user >= _prevUser)
                    {
                        ulong kernelDelta = kernel - _prevKernel;
                        ulong userDelta = user - _prevUser;
                        if (kernelDelta + userDelta > 0)
                            _lastCpuPct = ComputeCpuPercent(idle - _prevIdle, kernelDelta, userDelta);
                    }

                    _prevIdle = idle;
                    _prevKernel = kernel;
                    _prevUser = user;
                    _hasCpuBaseline = true;
                }
            }
            catch
            {
            }
            s.CpuPercent = _lastCpuPct;

            // 2. RAM % via GlobalMemoryStatusEx
            try
            {
                MEMORYSTATUSEX mem = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(mem))
                {
                    s.RamTotalBytes = mem.ullTotalPhys;
                    s.RamUsedBytes = mem.ullTotalPhys >= mem.ullAvailPhys ? (mem.ullTotalPhys - mem.ullAvailPhys) : 0;
                    s.RamPercent = mem.dwMemoryLoad;
                }
            }
            catch
            {
            }

            // 3. Network RX/TX speed delta
            try
            {
                double sec = _prevNet == null ? 0 : (Stopwatch.GetTimestamp() - _prevNetTicks) / (double)Stopwatch.Frequency;
                if (_prevNet == null || sec > 0.1)
                {
                    Dictionary<string, long[]> current = new Dictionary<string, long[]>();
                    foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up) continue;
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                            ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                        if (IsVirtualAdapter(ni) && !HasGateway(ni)) continue;
                        if (!HasGateway(ni) && AnyGatewayAdapter()) continue;
                        try
                        {
                            IPInterfaceStatistics stats = ni.GetIPStatistics();
                            current[ni.Id] = new long[] { stats.BytesReceived, stats.BytesSent };
                        }
                        catch { }
                    }

                    long now = Stopwatch.GetTimestamp();
                    if (_prevNet != null)
                    {
                        sec = (now - _prevNetTicks) / (double)Stopwatch.Frequency;
                        _lastDown = SumNetworkDelta(_prevNet, current, 0) / sec;
                        _lastUp = SumNetworkDelta(_prevNet, current, 1) / sec;
                    }
                    _prevNet = current;
                    _prevNetTicks = now;
                }
            }
            catch
            {
            }
            s.NetDownBytesPerSec = _lastDown;
            s.NetUpBytesPerSec = _lastUp;

            // 4. GPU % & Dedicated VRAM Usage (non-blocking background refresh)
            TriggerGpuSampleAsync();
            s.GpuPercent = _lastGpuPct;
            long vram = Interlocked.Read(ref _lastGpuVramBytes);
            s.GpuVramUsedBytes = vram > 0 ? (ulong)vram : 0;

            return s;
        }

        private static ulong ToUInt64(FILETIME ft)
        {
            return ((ulong)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
        }

        private static bool HasGateway(NetworkInterface ni)
        {
            try
            {
                foreach (GatewayIPAddressInformation g in ni.GetIPProperties().GatewayAddresses)
                {
                    if (g.Address != null && !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any))
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static bool AnyGatewayAdapter()
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    if (HasGateway(ni)) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool IsVirtualAdapter(NetworkInterface ni)
        {
            string text = (ni.Description ?? "") + " " + (ni.Name ?? "");
            return text.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("WSL", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("vEthernet", StringComparison.OrdinalIgnoreCase);
        }

        public static string FormatRate(double bytesPerSec)
        {
            if (double.IsNaN(bytesPerSec) || bytesPerSec < 0) bytesPerSec = 0;
            if (bytesPerSec < 1024.0) return string.Format("{0:0} B/s", bytesPerSec);
            if (bytesPerSec < 1024.0 * 1024.0) return string.Format("{0:0.0} KB/s", bytesPerSec / 1024.0);
            return string.Format("{0:0.00} MB/s", bytesPerSec / (1024.0 * 1024.0));
        }

    }
}
