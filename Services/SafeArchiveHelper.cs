using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Defensive archive extraction helpers that guard against Zip Slip
    /// (path traversal / rooted entries / ADS names), duplicate output paths,
    /// and runaway zip-bomb disk exhaustion while preserving normal extraction.
    /// </summary>
    public static class SafeArchiveHelper
    {
        public const long DefaultMaxTotalUncompressedBytes = 2L * 1024 * 1024 * 1024; // 2 GiB
        public const int DefaultMaxEntryCount = 25_000;

        public static void CreateZip(string destination, IEnumerable<string> sources, bool includeRoot = true)
        {
            string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, $".{Guid.NewGuid():N}.tmp");
            bool owned = false;
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    owned = true;
                    using var zip = new ZipArchive(output, ZipArchiveMode.Create);
                    var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    void Add(string path, string name)
                    {
                        var attrs = File.GetAttributes(path);
                        if ((attrs & FileAttributes.ReparsePoint) != 0)
                        {
                            string? link = (attrs & FileAttributes.Directory) != 0
                                ? new DirectoryInfo(path).LinkTarget
                                : new FileInfo(path).LinkTarget;
                            if (link != null)
                                throw new IOException($"Cannot archive linked item: {path}");
                        }
                        if (!names.Add(name))
                            throw new IOException($"Duplicate archive path: {name}");
                        if ((attrs & FileAttributes.Directory) == 0)
                        {
                            zip.CreateEntryFromFile(path, name);
                            return;
                        }
                        bool empty = true;
                        foreach (string child in Directory.EnumerateFileSystemEntries(path))
                        {
                            empty = false;
                            Add(child, (name.Length == 0 ? "" : name + "/") + Path.GetFileName(child));
                        }
                        if (empty && name.Length > 0) zip.CreateEntry(name + "/");
                    }
                    foreach (string raw in sources)
                    {
                        string source = NormalizeRoot(raw);
                        if (Directory.Exists(source) && temp.StartsWith(source.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                            throw new IOException($"Cannot create an archive inside the folder being archived: {source}");
                        string top = Path.GetFileName(source);
                        if (top.Length == 0) throw new IOException($"Cannot archive a drive root: {source}");
                        if (!includeRoot && Directory.Exists(source)) { Add(source, ""); continue; }
                        // Items with the same name from different folders both go in.
                        string unique = top;
                        for (int n = 2; names.Contains(unique); n++)
                            unique = Directory.Exists(source) ? $"{top} ({n})"
                                : $"{Path.GetFileNameWithoutExtension(top)} ({n}){Path.GetExtension(top)}";
                        Add(source, unique);
                    }
                }
                File.Move(temp, destination);
                owned = false;
            }
            finally
            {
                if (owned) try { File.Delete(temp); } catch (IOException) { }
            }
        }

        public static string ValidateDestinationInsideRoot(string rootDir, string relativeOrFileName)
        {
            if (string.IsNullOrWhiteSpace(relativeOrFileName))
                throw new InvalidDataException("Archive entry path is empty.");
            if (relativeOrFileName.Contains('\0'))
                throw new InvalidDataException($"Archive entry contains null character: {relativeOrFileName}");

            string normalizedRoot = NormalizeRoot(rootDir);
            string rootPrefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
                ? normalizedRoot
                : normalizedRoot + Path.DirectorySeparatorChar;

            string cleaned = relativeOrFileName
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);

            if (Path.IsPathRooted(cleaned) || cleaned.Contains(':'))
                throw new InvalidDataException($"Archive entry uses a rooted or invalid path: {relativeOrFileName}");

            foreach (string part in cleaned.Split(Path.DirectorySeparatorChar))
            {
                if (part == ".") continue;
                if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("Invalid archive path component.");
                string stem = part.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
                if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                    (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) &&
                     "0123456789¹²³".Contains(stem[3])))
                    throw new InvalidDataException("Reserved Windows device name in archive.");
            }
            string fullDest = Path.GetFullPath(Path.Combine(normalizedRoot, cleaned));
            if (fullDest.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                !fullDest.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Archive entry escapes the target directory: {relativeOrFileName}");

            return fullDest;
        }

        /// <summary>
        /// Creates a destination directory only after confirming that the
        /// extraction root and every descendant component are ordinary
        /// directories. Lexical Zip Slip checks alone do not stop a junction
        /// inside the destination from redirecting an elevated extraction.
        /// </summary>
        public static void EnsureSafeDirectoryTree(string rootDir, string directoryPath)
        {
            string root = NormalizeRoot(rootDir);
            string target = NormalizeRoot(directoryPath);
            string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;
            if (!target.Equals(root, StringComparison.OrdinalIgnoreCase) &&
                !target.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Archive destination directory escapes its extraction root.");

            Directory.CreateDirectory(root);
            RejectReparseDirectory(root);
            if (target.Equals(root, StringComparison.OrdinalIgnoreCase)) return;

            string relative = Path.GetRelativePath(root, target);
            string current = root;
            foreach (string segment in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                if (segment is "." or "..")
                    throw new InvalidDataException("Archive destination contains an invalid path component.");
                current = Path.Combine(current, segment);
                Directory.CreateDirectory(current);
                RejectReparseDirectory(current);
            }
        }

        public static void EnsureSafeFileDestination(string filePath)
        {
            try
            {
                var attributes = File.GetAttributes(filePath);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Refusing to overwrite a reparse-point archive destination file.");
                if ((attributes & FileAttributes.Directory) != 0)
                    throw new InvalidDataException("Archive output path collides with a directory.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        private static void RejectReparseDirectory(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Archive destination contains a reparse-point directory: {path}");
        }

        private static string NormalizeRoot(string path)
        {
            string full = Path.GetFullPath(path);
            string volumeRoot = Path.GetPathRoot(full) ?? "";
            if (full.Length > volumeRoot.Length)
                full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full;
        }

        public static void ExtractNewFile(ZipArchiveEntry entry, string destination, bool overwrite = false,
            long maxBytes = DefaultMaxTotalUncompressedBytes)
        {
            if (entry.Length < 0 || entry.Length > maxBytes)
                throw new InvalidDataException("Archive entry exceeds the extraction limit.");
            using var source = entry.Open();
            string staging = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetRandomFileName());
            using var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                byte[] buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(81920);
                try
                {
                    long remaining = entry.Length;
                    int read;
                    while ((read = source.Read(buffer)) != 0)
                    {
                        if (read > remaining) throw new InvalidDataException("Archive entry exceeds its declared size.");
                        output.Write(buffer, 0, read);
                        remaining -= read;
                    }
                    if (remaining != 0) throw new InvalidDataException("Incomplete archive entry.");
                    output.Flush();
                }
                finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
                output.Dispose();
                EnsureSafeFileDestination(destination);
                File.Move(staging, destination, overwrite);
            }
            catch
            {
                output.Dispose();
                try { File.Delete(staging); } catch (IOException) { }
                throw;
            }
        }

        public static void SafeExtractToDirectory(
            string zipPath,
            string destinationDirectory,
            bool overwriteFiles = false,
            long maxTotalBytes = DefaultMaxTotalUncompressedBytes,
            int maxEntries = DefaultMaxEntryCount)
        {
            if (overwriteFiles) Extract(destinationDirectory);
            else PublishNewFolder(destinationDirectory, Extract);

            void Extract(string root) => ExtractArchive(zipPath, root, overwriteFiles, maxTotalBytes, maxEntries);
        }

        private static void ExtractArchive(string zipPath, string destinationDirectory,
            bool overwriteFiles, long maxTotalBytes, int maxEntries)
        {
            using var archive = ZipFile.OpenRead(zipPath);
            if (archive.Entries.Count > maxEntries)
                throw new InvalidDataException($"Archive contains too many entries ({archive.Entries.Count}).");

            var planned = new List<(ZipArchiveEntry Entry, string DestPath)>(archive.Entries.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long totalDeclaredBytes = 0;

            foreach (var entry in archive.Entries)
            {
                string norm = entry.FullName.Replace('\\', '/');
                bool directory = norm.EndsWith("/");
                if (directory)
                {
                    if (entry.Length != 0) throw new InvalidDataException("Directory entry contains data.");
                    norm = norm[..^1];
                    // "./" names the extraction root itself, which is created below.
                    if (norm == ".") continue;
                }

                string destFile = ValidateDestinationInsideRoot(destinationDirectory, norm);
                if (!seen.Add(destFile))
                    throw new InvalidDataException($"Archive contains duplicate destination path: {entry.FullName}");

                long entryLength = Math.Max(0, entry.Length);
                if (entryLength > maxTotalBytes - totalDeclaredBytes)
                    throw new InvalidDataException("Archive exceeds safe maximum uncompressed size limit.");
                totalDeclaredBytes += entryLength;

                planned.Add((entry, destFile));
            }

            EnsureSafeDirectoryTree(destinationDirectory, destinationDirectory);
            foreach (var (entry, destFile) in planned)
            {
                string? parent = Path.GetDirectoryName(destFile);
                if (!string.IsNullOrEmpty(parent))
                    EnsureSafeDirectoryTree(destinationDirectory, parent);
                if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
                    EnsureSafeDirectoryTree(destinationDirectory, destFile);
                else
                    ExtractNewFile(entry, destFile, overwriteFiles, maxTotalBytes);
            }
        }

        // Only publish a completed sibling. Never clean up a user-chosen path.
        internal static void PublishNewFolder(string destination, Action<string> fill)
        {
            destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
            if (Path.Exists(destination)) throw new IOException($"Destination already exists: {destination}");
            var parent = Path.GetDirectoryName(destination) ?? throw new IOException("Invalid destination.");
            Directory.CreateDirectory(parent);
            string stage = Path.Combine(parent, $".smartde-stage-{Guid.NewGuid():N}");
            if (!CreateDirectoryW(stage, IntPtr.Zero))
                throw new IOException("Could not reserve a temporary folder.",
                    new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error()));
            var stamp = FileStamp.Read(stage);
            try
            {
                fill(stage);
                RejectReparseDirectory(stage);
                if (stamp.HasValue && !stamp.Value.MatchesRename(stage))
                    throw new IOException("Temporary folder changed during transfer.");
                Directory.Move(stage, destination);
            }
            catch
            {
                if (stamp.HasValue && stamp.Value.MatchesRename(stage))
                    DiscardNewFolder(stage);
                throw;
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode,
            ExactSpelling = true, SetLastError = true)]
        private static extern bool CreateDirectoryW(string path, IntPtr securityAttributes);

        /// <summary>Best-effort removal of a folder this operation just created and failed to fill.</summary>
        private static void DiscardNewFolder(string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                RejectReparseDirectory(folder);
                var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", opts))
                    if (f.IsReadOnly) f.IsReadOnly = false;
                Directory.Delete(folder, true);
            }
            catch (Exception ex) { AppLog.Write($"Could not remove incomplete folder '{folder}': {ex.Message}"); }
        }

        /// <summary>Declared entry count and uncompressed size, for asking before extracting large archives.</summary>
        public static (int Entries, long Bytes) Measure(string zipPath)
        {
            using var archive = ZipFile.OpenRead(zipPath);
            long bytes = 0;
            foreach (var e in archive.Entries)
            {
                long len = Math.Max(0, e.Length);
                if (len > long.MaxValue - bytes) throw new InvalidDataException("Archive declares an invalid size.");
                bytes += len;
            }
            return (archive.Entries.Count, bytes);
        }

        public static bool ExceedsDefaultLimits(int entries, long bytes) =>
            entries > DefaultMaxEntryCount || bytes > DefaultMaxTotalUncompressedBytes;
    }
}
