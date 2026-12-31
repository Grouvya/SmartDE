using System;
using System.Diagnostics;
using System.Threading;

namespace HardwareInfoApp
{
    public class BenchmarkResult
    {
        public int SingleCoreScore { get; set; }
        public int MultiCoreScore { get; set; }
        public double MemoryBandwidthGbSec { get; set; }
        public long ElapsedMs { get; set; }
        public int LogicalCores { get; set; }
        public DateTime CompletedAt { get; set; }
    }

    public static class QuickBenchmark
    {
        public static BenchmarkResult Run()
        {
            Stopwatch totalSw = Stopwatch.StartNew();
            BenchmarkResult res = new BenchmarkResult();
            res.LogicalCores = Environment.ProcessorCount;

            RunCpuWorkOpsPerSec(60); // warm up so compilation time is not scored

            // 1. Single-Core test (~450ms): integer + floating-point mix, normalized to ops/sec
            double singleOpsPerSec = RunCpuWorkOpsPerSec(450);
            res.SingleCoreScore = Math.Max(100, (int)Math.Round(singleOpsPerSec / 30000.0));

            // 2. Multi-Core test (~450ms): parallel across all logical cores, normalized by identical ops/sec scale
            int threads = Math.Max(1, Environment.ProcessorCount);
            // Dedicated threads released together; the thread pool may otherwise run them in waves.
            double[] rates = new double[threads];
            Thread[] workers = new Thread[threads];
            using (ManualResetEventSlim start = new ManualResetEventSlim(false))
            {
                for (int i = 0; i < threads; i++)
                {
                    int idx = i;
                    workers[i] = new Thread(delegate()
                    {
                        start.Wait();
                        rates[idx] = RunCpuWorkOpsPerSec(450);
                    });
                    workers[i].IsBackground = true;
                    workers[i].Start();
                }
                start.Set();
                foreach (Thread w in workers) w.Join();
            }
            double totalMultiOpsPerSec = 0.0;
            foreach (double r in rates) totalMultiOpsPerSec += r;
            res.MultiCoreScore = Math.Max(res.SingleCoreScore, (int)Math.Round(totalMultiOpsPerSec / 30000.0));

            // 3. Memory Bandwidth test (~350ms): sequential Buffer.BlockCopy on 32 MB buffer
            res.MemoryBandwidthGbSec = RunMemoryBandwidthTest(350);

            totalSw.Stop();
            res.ElapsedMs = totalSw.ElapsedMilliseconds;
            res.CompletedAt = DateTime.Now;
            return res;
        }

        private static double RunCpuWorkOpsPerSec(int durationMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            long ops = 0;
            double acc = 1.0001;
            uint x = 2463534242u;

            while (sw.ElapsedMilliseconds < durationMs)
            {
                for (int i = 0; i < 4096; i++)
                {
                    x ^= x << 13;
                    x ^= x >> 17;
                    x ^= x << 5;
                    acc = (acc * 1.0000001) + ((x & 255) * 0.0001);
                    if (acc > 1000000.0) acc *= 0.0001;
                }
                ops += 4096;
            }
            sw.Stop();
            if (acc < 0) ops++; // prevent dead-code elimination
            double sec = Math.Max(0.05, sw.Elapsed.TotalSeconds);
            return ops / sec;
        }

        private static double RunMemoryBandwidthTest(int durationMs)
        {
            const int sizeBytes = 32 * 1024 * 1024; // 32 MB
            byte[] src = new byte[sizeBytes];
            byte[] dst = new byte[sizeBytes];
            for (int i = 0; i < sizeBytes; i += 4096) src[i] = (byte)((i >> 12) | 1);
            Buffer.BlockCopy(src, 0, dst, 0, sizeBytes); // commit pages before timing

            Stopwatch sw = Stopwatch.StartNew();
            long bytesCopied = 0;
            while (sw.ElapsedMilliseconds < durationMs)
            {
                Buffer.BlockCopy(src, 0, dst, 0, sizeBytes);
                bytesCopied += sizeBytes * 2L; // read + write
            }
            sw.Stop();
            double sec = Math.Max(0.001, sw.Elapsed.TotalSeconds);
            return (bytesCopied / (1024.0 * 1024.0 * 1024.0)) / sec;
        }
    }
}
