using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace GrouvyaDesktop.Services
{
    public class FolderSizeInfo
    {
        public string Name { get; set; } = "";
        public string FullPath { get; set; } = "";
        public long SizeBytes { get; set; }
    }

    public static class StorageCleanupService
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct SHQUERYRBINFO
        {
            public int cbSize;
            public long i64Size;
            public long i64NumItems;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

        public static (long Items, long Bytes) GetRecycleBinInfo()
        {
            try
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                if (SHQueryRecycleBin(null, ref info) == 0)
                    return (info.i64NumItems, info.i64Size);
            }
            catch { }
            return (0, 0);
        }

        private const uint SHERB_NOCONFIRMATION = 0x00000001;
        private const uint SHERB_NOPROGRESSUI = 0x00000002;
        private const uint SHERB_NOSOUND = 0x00000004;

        public static List<FolderSizeInfo> GetTopUserFolders(int topN = 10)
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var list = new List<FolderSizeInfo>();
            try
            {
                foreach (var dir in Directory.GetDirectories(root))
                {
                    string name = Path.GetFileName(dir);
                    if (name.StartsWith(".")) continue;
                    long sz = MeasureDirSafe(dir, maxDepth: 3);
                    list.Add(new FolderSizeInfo { Name = name, FullPath = dir, SizeBytes = sz });
                }
            }
            catch { }

            return list.OrderByDescending(x => x.SizeBytes).Take(topN).ToList();
        }

        public static List<FolderSizeInfo> GetLargestUserFiles(int topN = 12, long minBytes = 100L * 1024 * 1024)
        {
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] roots =
            {
                Path.Combine(user, "Downloads"),
                Path.Combine(user, "Videos"),
                Path.Combine(user, "Desktop"),
                Path.Combine(user, "Documents")
            };
            var found = new List<FolderSizeInfo>();
            foreach (var r in roots)
            {
                if (!Directory.Exists(r)) continue;
                CollectLargeFiles(r, minBytes, found, depth: 0, maxDepth: 3);
            }
            return found.OrderByDescending(x => x.SizeBytes).Take(topN).ToList();
        }

        private static void CollectLargeFiles(string dir, long minBytes, List<FolderSizeInfo> acc, int depth, int maxDepth)
        {
            if (depth > maxDepth) return;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (fi.Length >= minBytes)
                            acc.Add(new FolderSizeInfo { Name = fi.Name, FullPath = f, SizeBytes = fi.Length });
                    }
                    catch { }
                }
                foreach (var d in Directory.EnumerateDirectories(dir))
                {
                    try
                    {
                        if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) continue;
                        CollectLargeFiles(d, minBytes, acc, depth + 1, maxDepth);
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static long GetTempSizeBytes()
        {
            long total = 0;
            foreach (var dir in new[] { Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") })
            {
                total += MeasureDirSafe(dir, maxDepth: 3);
            }
            return total;
        }

        public static (int DeletedFiles, long FreedBytes) CleanTempFiles()
        {
            int count = 0;
            long freed = 0;
            DateTime cutoffUtc = DateTime.UtcNow.AddDays(-1);
            foreach (var dir in new[] { Path.GetTempPath(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") })
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
                    {
                        try
                        {
                            var info = new FileInfo(f);
                            if (info.LastWriteTimeUtc >= cutoffUtc || (info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            long len = info.Length;
                            File.Delete(f);
                            freed += len;
                            count++;
                        }
                        catch { }
                    }
                    foreach (var d in Directory.EnumerateDirectories(dir, "*", SearchOption.TopDirectoryOnly))
                    {
                        try
                        {
                            // Never recursively follow symlinks or junctions out of temp directories.
                            if ((new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            if (!IsOldTempTree(d, cutoffUtc)) continue;
                            long sz = MeasureDirSafe(d, maxDepth: 2);
                            Directory.Delete(d, true);
                            freed += sz;
                            count++;
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return (count, freed);
        }

        private static bool IsOldTempTree(string directory, DateTime cutoffUtc)
        {
            try
            {
                var dirInfo = new DirectoryInfo(directory);
                if (dirInfo.LastWriteTimeUtc >= cutoffUtc || (dirInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                    return false;

                foreach (var filePath in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
                {
                    var file = new FileInfo(filePath);
                    if (file.LastWriteTimeUtc >= cutoffUtc || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                        return false;
                }
                foreach (var childPath in Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly))
                {
                    if (!IsOldTempTree(childPath, cutoffUtc)) return false;
                }
                return true;
            }
            catch { return false; }
        }

        public static bool EmptyRecycleBin()
        {
            try
            {
                uint hr = SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                return hr == 0;
            }
            catch { return false; }
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
            return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        }

        private static long MeasureDirSafe(string path, int maxDepth, int depth = 0)
        {
            if (!Directory.Exists(path)) return 0;
            long total = 0;
            try
            {
                foreach (var f in Directory.EnumerateFiles(path))
                {
                    try { total += new FileInfo(f).Length; } catch { }
                }
                if (depth < maxDepth)
                {
                    foreach (var d in Directory.EnumerateDirectories(path))
                    {
                        var attr = File.GetAttributes(d);
                        if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                        total += MeasureDirSafe(d, maxDepth, depth + 1);
                    }
                }
            }
            catch { }
            return total;
        }
    }
}
