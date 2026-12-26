using System;
using System.IO;
using System.Media;

namespace GrouvyaDesktop.Services
{
    public static class AmbientSoundService
    {
        private static SoundPlayer? _player;
        private static MemoryStream? _stream;
        public static string ActiveMode { get; private set; } = "Off";

        public static void Play(string mode)
        {
            Stop();
            if (string.IsNullOrWhiteSpace(mode) || mode.Equals("Off", StringComparison.OrdinalIgnoreCase))
                return;

            try
            {
                byte[] wav = GenerateLoopWav(mode, seconds: 5, sampleRate: 22050);
                _stream = new MemoryStream(wav);
                _player = new SoundPlayer(_stream);
                _player.PlayLooping();
                ActiveMode = mode;
            }
            catch
            {
                ActiveMode = "Off";
            }
        }

        public static void Stop()
        {
            try { _player?.Stop(); } catch { }
            try { _player?.Dispose(); } catch { }
            try { _stream?.Dispose(); } catch { }
            _player = null;
            _stream = null;
            ActiveMode = "Off";
        }

        private static byte[] GenerateLoopWav(string mode, int seconds, int sampleRate)
        {
            int totalSamples = seconds * sampleRate;
            short[] pcm = new short[totalSamples];
            var rng = new Random(42);

            double last = 0;
            double b0 = 0, b1 = 0, b2 = 0;

            for (int i = 0; i < totalSamples; i++)
            {
                double white = rng.NextDouble() * 2.0 - 1.0;
                double sample;
                if (mode.Equals("Brown", StringComparison.OrdinalIgnoreCase))
                {
                    last = (last + 0.03 * white) / 1.03;
                    sample = last * 3.5;
                }
                else if (mode.Equals("Rain", StringComparison.OrdinalIgnoreCase))
                {
                    last = (last + 0.08 * white) / 1.08;
                    double drop = rng.NextDouble() > 0.9985 ? (rng.NextDouble() * 0.5) : 0.0;
                    sample = (last * 1.8) + drop;
                }
                else // Pink
                {
                    b0 = 0.997 * b0 + white * 0.029;
                    b1 = 0.985 * b1 + white * 0.032;
                    b2 = 0.950 * b2 + white * 0.048;
                    sample = (b0 + b1 + b2 + white * 0.05) * 1.1;
                }

                // Smooth crossfade at loop boundaries to prevent clicks
                if (i < 1000) sample *= i / 1000.0;
                else if (i > totalSamples - 1000) sample *= (totalSamples - i) / 1000.0;

                pcm[i] = (short)Math.Clamp(sample * 7000.0, short.MinValue, short.MaxValue);
            }

            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms);
            int dataBytes = pcm.Length * 2;
            bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + dataBytes);
            bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16);
            bw.Write((short)1); // PCM
            bw.Write((short)1); // Mono
            bw.Write(sampleRate);
            bw.Write(sampleRate * 2);
            bw.Write((short)2);
            bw.Write((short)16);
            bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            bw.Write(dataBytes);
            foreach (short s in pcm) bw.Write(s);
            return ms.ToArray();
        }
    }
}
