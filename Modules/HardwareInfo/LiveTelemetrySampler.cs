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

        private bool _initialized;
        private ulong _prevIdle;
        private ulong _prevKernel;
        private ulong _prevUser;
        private long _prevRxBytes;
        private long _prevTxBytes;
        private DateTime _prevTime;
        private readonly object _gpuLock = new object();
        private bool _gpuInitStarted;
        private DateTime _lastGpuRefreshUtc = DateTime.MinValue;
        private int _gpuRefreshInFlight;
        private List<PerformanceCounter> _gpuEngineCounters = new List<PerformanceCounter>();
        private List<PerformanceCounter> _gpuMemCounters = new List<PerformanceCounter>();
        private volatile float _lastGpuPct;
        private long _lastGpuVramBytes;
        private int _gpuSampleBusy;
        private volatile bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_gpuLock)
            {
                foreach (PerformanceCounter pc in _gpuEngineCounters)
                {
                    try { pc.Dispose(); } catch { }
                }
                _gpuEngineCounters.Clear();
                foreach (PerformanceCounter pc in _gpuMemCounters)
                {
                    try { pc.Dispose(); } catch { }
                }
                _gpuMemCounters.Clear();
            }
        }

        private void EnsureGpuCountersAsync(bool forceRefresh = false)
        {
            if (_disposed) return;
            if (!forceRefresh && _gpuInitStarted) return;
            if (Interlocked.CompareExchange(ref _gpuRefreshInFlight, 1, 0) != 0) return;
            _gpuInitStarted = true;
            _lastGpuRefreshUtc = DateTime.UtcNow;

            Task.Factory.StartNew(delegate
            {
                try
                {
                    if (_disposed) return;
                    if (PerformanceCounterCategory.Exists("GPU Engine"))
                    {
                        PerformanceCounterCategory cat = new PerformanceCounterCategory("GPU Engine");
                        string[] names = cat.GetInstanceNames();
                        List<PerformanceCounter> list = new List<PerformanceCounter>();
                        foreach (string n in names)
                        {
                            if (_disposed) break;
                            if (n.IndexOf("engtype_3D", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                PerformanceCounter pc = null;
                                try
                                {
                                    pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", n, true);
                                    pc.NextValue();
                                    list.Add(pc);
                                    pc = null;
                                }
                                catch
                                {
                                    if (pc != null) { try { pc.Dispose(); } catch { } }
                                }
                            }
                        }
                        List<PerformanceCounter> oldEngine = null;
                        lock (_gpuLock)
                        {
                            if (_disposed)
                            {
                                oldEngine = list;
                            }
                            else
                            {
                                oldEngine = _gpuEngineCounters;
                                _gpuEngineCounters = list;
                            }
                        }
                        if (oldEngine != null)
                        {
                            foreach (PerformanceCounter pc in oldEngine) { try { pc.Dispose(); } catch { } }
                        }
                    }

                    if (!_disposed && PerformanceCounterCategory.Exists("GPU Adapter Memory"))
                    {
                        PerformanceCounterCategory memCat = new PerformanceCounterCategory("GPU Adapter Memory");
                        string[] names = memCat.GetInstanceNames();
                        List<PerformanceCounter> mlist = new List<PerformanceCounter>();
                        foreach (string n in names)
                        {
                            if (_disposed) break;
                            PerformanceCounter pc = null;
                            try
                            {
                                pc = new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", n, true);
                                pc.NextValue();
                                mlist.Add(pc);
                                pc = null;
                            }
                            catch
                            {
                                if (pc != null) { try { pc.Dispose(); } catch { } }
                            }
                        }
                        List<PerformanceCounter> oldMem = null;
                        lock (_gpuLock)
                        {
                            if (_disposed)
                            {
                                oldMem = mlist;
                            }
                            else
                            {
                                oldMem = _gpuMemCounters;
                                _gpuMemCounters = mlist;
                            }
                        }
                        if (oldMem != null)
                        {
                            foreach (PerformanceCounter pc in oldMem) { try { pc.Dispose(); } catch { } }
                        }
                    }
                }
                catch { }
                finally
                {
                    _lastGpuRefreshUtc = DateTime.UtcNow;
                    Interlocked.Exchange(ref _gpuRefreshInFlight, 0);
                }
            });
        }

        private void TriggerGpuSampleAsync()
        {
            if (_disposed) return;
            if (_gpuInitStarted && (DateTime.UtcNow - _lastGpuRefreshUtc).TotalSeconds >= 10.0)
            {
                EnsureGpuCountersAsync(forceRefresh: true);
            }
            if (Interlocked.CompareExchange(ref _gpuSampleBusy, 1, 0) != 0) return;
            Task.Factory.StartNew(delegate
            {
                try
                {
                    if (_disposed) return;
                    float totalPct = 0f;
                    long maxVram = 0;
                    lock (_gpuLock)
                    {
                        if (_disposed) return;
                        for (int i = _gpuEngineCounters.Count - 1; i >= 0; i--)
                        {
                            PerformanceCounter pc = _gpuEngineCounters[i];
                            try
                            {
                                totalPct += pc.NextValue();
                            }
                            catch
                            {
                                _gpuEngineCounters.RemoveAt(i);
                                try { pc.Dispose(); } catch { }
                            }
                        }
                        for (int i = _gpuMemCounters.Count - 1; i >= 0; i--)
                        {
                            PerformanceCounter pc = _gpuMemCounters[i];
                            try
                            {
                                long v = (long)pc.NextValue();
                                if (v > maxVram) maxVram = v;
                            }
                            catch
                            {
                                _gpuMemCounters.RemoveAt(i);
                                try { pc.Dispose(); } catch { }
                            }
                        }
                    }
                    _lastGpuPct = Math.Max(0f, Math.Min(100f, totalPct));
                    Interlocked.Exchange(ref _lastGpuVramBytes, maxVram);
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

                    if (_initialized)
                    {
                        ulong idleDelta = idle >= _prevIdle ? (idle - _prevIdle) : 0;
                        ulong kernelDelta = kernel >= _prevKernel ? (kernel - _prevKernel) : 0;
                        ulong userDelta = user >= _prevUser ? (user - _prevUser) : 0;
                        ulong total = kernelDelta + userDelta;
                        if (total > 0)
                        {
                            double busy = (double)(total - idleDelta) * 100.0 / (double)total;
                            s.CpuPercent = Math.Max(0.0, Math.Min(100.0, busy));
                        }
                    }

                    _prevIdle = idle;
                    _prevKernel = kernel;
                    _prevUser = user;
                }
            }
            catch
            {
            }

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
                long rx = 0;
                long tx = 0;
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                        ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    try
                    {
                        IPInterfaceStatistics stats = ni.GetIPStatistics();
                        rx += stats.BytesReceived;
                        tx += stats.BytesSent;
                    }
                    catch { }
                }

                DateTime now = DateTime.UtcNow;
                if (_initialized)
                {
                    double sec = (now - _prevTime).TotalSeconds;
                    if (sec > 0.1)
                    {
                        s.NetDownBytesPerSec = rx >= _prevRxBytes ? (rx - _prevRxBytes) / sec : 0;
                        s.NetUpBytesPerSec = tx >= _prevTxBytes ? (tx - _prevTxBytes) / sec : 0;
                    }
                }

                _prevRxBytes = rx;
                _prevTxBytes = tx;
                _prevTime = now;
            }
            catch
            {
            }

            _initialized = true;

            // 4. GPU % & Dedicated VRAM Usage (non-blocking background refresh)
            EnsureGpuCountersAsync();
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

        public static string FormatRate(double bytesPerSec)
        {
            if (bytesPerSec < 1024.0) return string.Format("{0:0} B/s", bytesPerSec);
            if (bytesPerSec < 1024.0 * 1024.0) return string.Format("{0:0.0} KB/s", bytesPerSec / 1024.0);
            return string.Format("{0:0.00} MB/s", bytesPerSec / (1024.0 * 1024.0));
        }
    }
}
