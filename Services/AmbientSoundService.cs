using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Loops generated noise on its own audio stream. PlaySound shares one slot per process,
    /// so any system sound played by the app used to cut the loop off.
    /// </summary>
    public static class AmbientSoundService
    {
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        private struct WaveFormat
        {
            public ushort FormatTag, Channels;
            public uint SamplesPerSec, AvgBytesPerSec;
            public ushort BlockAlign, BitsPerSample, ExtraSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WaveHeader
        {
            public IntPtr Data;
            public uint BufferLength, BytesRecorded;
            public IntPtr User;
            public uint Flags, Loops;
            public IntPtr Next, Reserved;
        }

        private const uint WaveMapper = 0xFFFFFFFF, WHDR_BEGINLOOP = 0x4, WHDR_ENDLOOP = 0x8;
        private static readonly uint HeaderSize = (uint)Marshal.SizeOf<WaveHeader>();

        [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr device, uint id, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);
        [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr device, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr device, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr device, IntPtr header, uint size);
        [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr device);
        [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr device);

        internal const int SampleRate = 22050;
        private static readonly object _lock = new();
        private static readonly Dictionary<string, short[]> _cache = new();
        private static IntPtr _device, _header, _data;
        private static volatile string _activeMode = "Off";

        public static string ActiveMode => _activeMode;

        public static string? Normalize(string? mode) => mode?.Trim().ToLowerInvariant() switch
        {
            "brown" => "Brown",
            "pink" => "Pink",
            "rain" => "Rain",
            _ => null
        };

        public static bool Play(string mode)
        {
            string? name = Normalize(mode);
            if (name == null) { Stop(); return false; }
            lock (_lock)
            {
                if (_activeMode == name) return true;
                Stop();
                if (_device != IntPtr.Zero)
                {
                    AppLog.Write("Ambient sound failed: the previous audio device did not release.");
                }
                else try
                {
                    if (!_cache.TryGetValue(name, out var pcm))
                        _cache[name] = pcm = GenerateLoop(name, seconds: 12, SampleRate);
                    Start(pcm);
                    _activeMode = name;
                    return true;
                }
                catch (Exception ex)
                {
                    Stop();
                    AppLog.Write($"Ambient sound failed: {ex.Message}");
                }
            }
            NotificationService.AddToast("Ambient Sound", "Couldn't play sound", "Check that an audio output device is connected.");
            return false;
        }

        internal static bool CanOpenDevice()
        {
            lock (_lock)
            {
                if (_device != IntPtr.Zero) return true;
                try { Start(new short[SampleRate / 10]); return true; }
                catch { return false; }
                finally { Stop(); }
            }
        }

        private static void Start(short[] pcm)
        {
            var format = new WaveFormat
            {
                FormatTag = 1, Channels = 1, SamplesPerSec = SampleRate,
                AvgBytesPerSec = SampleRate * 2, BlockAlign = 2, BitsPerSample = 16
            };
            Check(waveOutOpen(out IntPtr device, WaveMapper, ref format, IntPtr.Zero, IntPtr.Zero, 0), "open");
            _device = device;
            _data = Marshal.AllocHGlobal(pcm.Length * 2);
            Marshal.Copy(pcm, 0, _data, pcm.Length);
            _header = Marshal.AllocHGlobal((int)HeaderSize);
            Marshal.StructureToPtr(new WaveHeader
            {
                Data = _data, BufferLength = (uint)pcm.Length * 2,
                Flags = WHDR_BEGINLOOP | WHDR_ENDLOOP, Loops = 0x7FFFFFFF
            }, _header, false);
            Check(waveOutPrepareHeader(_device, _header, HeaderSize), "prepare");
            Check(waveOutWrite(_device, _header, HeaderSize), "write");
        }

        private static void Check(int result, string step)
        {
            if (result != 0) throw new InvalidOperationException($"waveOut {step} error {result}");
        }

        public static void Stop()
        {
            lock (_lock)
            {
                _activeMode = "Off";
                bool released = true;
                if (_device != IntPtr.Zero)
                {
                    waveOutReset(_device);
                    if (_header != IntPtr.Zero)
                    {
                        released = false;
                        for (int i = 0; i < 8 && !released; i++)
                        {
                            released = waveOutUnprepareHeader(_device, _header, HeaderSize) == 0;
                            if (!released) System.Threading.Thread.Sleep(15);
                        }
                    }
                    if (released && waveOutClose(_device) != 0) released = false;
                }
                // Never free memory the driver may still be reading, and keep the handles so a later Stop can retry.
                if (!released) return;
                if (_header != IntPtr.Zero) Marshal.FreeHGlobal(_header);
                if (_data != IntPtr.Zero) Marshal.FreeHGlobal(_data);
                _device = _header = _data = IntPtr.Zero;
            }
        }

        internal static short[] GenerateLoop(string mode, int seconds, int sampleRate)
        {
            int total = seconds * sampleRate;
            int fade = Math.Min(total / 4, sampleRate / 4);
            var raw = new double[total + fade];
            var rng = new Random(42);
            string? name = Normalize(mode);

            double last = 0, b0 = 0, b1 = 0, b2 = 0, drop = 0;
            double decay = Math.Exp(-1.0 / (sampleRate * 0.004));
            const int warmup = 4000;

            for (int i = -warmup; i < raw.Length; i++)
            {
                double white = rng.NextDouble() * 2.0 - 1.0;
                double sample;
                if (name == "Brown")
                {
                    last = (last + 0.03 * white) / 1.03;
                    sample = last * 3.5;
                }
                else if (name == "Rain")
                {
                    last = (last + 0.08 * white) / 1.08;
                    if (rng.NextDouble() > 0.9985) drop = Math.Max(drop, rng.NextDouble() * 0.6);
                    sample = (last * 1.8) + drop * white;
                    drop *= decay;
                }
                else
                {
                    b0 = 0.997 * b0 + white * 0.029;
                    b1 = 0.985 * b1 + white * 0.032;
                    b2 = 0.950 * b2 + white * 0.048;
                    sample = (b0 + b1 + b2 + white * 0.05) * 1.1;
                }
                if (i >= 0) raw[i] = sample;
            }

            // Blend the extra tail into the start so the loop point keeps a constant level.
            var pcm = new short[total];
            for (int i = 0; i < total; i++)
            {
                double sample = raw[i];
                if (i < fade)
                {
                    double t = (double)i / fade * Math.PI / 2;
                    sample = raw[i] * Math.Sin(t) + raw[total + i] * Math.Cos(t);
                }
                pcm[i] = (short)Math.Clamp(sample * 7000.0, short.MinValue, short.MaxValue);
            }
            return pcm;
        }
    }
}
