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
                SearchActionService.GetDownloadsFolder(),
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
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

        private static IEnumerable<string> TempRoots()
        {
            // TEMP can be redirected to a drive root or a folder containing user data.
            foreach (var location in new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.Windows })
            {
                string parent = Environment.GetFolderPath(location);
                if (!Path.IsPathFullyQualified(parent)) continue;
                string root = Path.Combine(parent, "Temp");
                if (IsPlainDirectory(root)) yield return root;
            }
        }

        private static bool IsPlainDirectory(string path)
        {
            try
            {
                return (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint))
                    == FileAttributes.Directory;
            }
            catch { return false; }
        }

        public static long GetTempSizeBytes() => TempRoots().Sum(dir => MeasureDirSafe(dir, maxDepth: 32));

        public static (int DeletedFiles, long FreedBytes) CleanTempFiles()
        {
            int count = 0;
            long freed = 0;
            DateTime cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (string root in TempRoots())
            {
                var plan = new List<FileSystemInfo>();
                try
                {
                    foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
                    {
                        plan.Clear();
                        if (!CollectOldItems(entry, cutoff, plan, 0)) continue;
                        foreach (var item in plan)
                        {
                            try
                            {
                                if (!ParentsArePlain(root, item.FullName)) break;
                                if (item is DirectoryInfo folder)
                                {
                                    // Never delete unexamined children that arrived after the scan.
                                    if (IsPlainDirectory(folder.FullName)) folder.Delete(false);
                                    continue;
                                }
                                var file = (FileInfo)item;
                                long length = file.Length;
                                DateTime modified = file.LastWriteTimeUtc;
                                file.Refresh();
                                if (!file.Exists || file.Length != length || file.LastWriteTimeUtc != modified ||
                                    !Eligible(file, cutoff)) continue;
                                file.Delete();
                                count++;
                                freed += length;
                            }
                            catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return (count, freed);
        }

        private static bool ParentsArePlain(string root, string path)
        {
            for (string? parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
            {
                if (!IsPlainDirectory(parent)) return false;
                if (parent.Equals(root, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // Exports left by a failed WSL move can be the only copy of a distro.
        internal static bool IsRecoveryExport(string name) =>
            name.StartsWith("smartde_move_", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase);

        private static bool Eligible(FileSystemInfo item, DateTime cutoff) =>
            !IsRecoveryExport(item.Name) &&
            item.LastWriteTimeUtc < cutoff && item.CreationTimeUtc < cutoff &&
            (item.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) == 0;

        private static bool CollectOldItems(FileSystemInfo item, DateTime cutoff, List<FileSystemInfo> plan, int depth)
        {
            try
            {
                if (depth > 64 || plan.Count >= 50000 || !Eligible(item, cutoff)) return false;
                if (item is DirectoryInfo directory)
                    foreach (var child in directory.EnumerateFileSystemInfos())
                        if (!CollectOldItems(child, cutoff, plan, depth + 1)) return false;
                plan.Add(item);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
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
