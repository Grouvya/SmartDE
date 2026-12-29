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

        public static string ValidateDestinationInsideRoot(string rootDir, string relativeOrFileName)
        {
            if (string.IsNullOrWhiteSpace(relativeOrFileName))
                throw new InvalidDataException("Archive entry path is empty.");
            if (relativeOrFileName.Contains('\0'))
                throw new InvalidDataException($"Archive entry contains null character: {relativeOrFileName}");

            string normalizedRoot = Path.GetFullPath(rootDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string rootPrefix = normalizedRoot + Path.DirectorySeparatorChar;

            string cleaned = relativeOrFileName
                .Replace('/', Path.DirectorySeparatorChar)
                .Replace('\\', Path.DirectorySeparatorChar);

            if (Path.IsPathRooted(cleaned) || cleaned.Contains(':'))
                throw new InvalidDataException($"Archive entry uses a rooted or invalid path: {relativeOrFileName}");

            string fullDest = Path.GetFullPath(Path.Combine(normalizedRoot, cleaned));
            if (!fullDest.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Archive entry escapes the target directory: {relativeOrFileName}");

            return fullDest;
        }

        public static void SafeExtractToDirectory(
            string zipPath,
            string destinationDirectory,
            bool overwriteFiles = false,
            long maxTotalBytes = DefaultMaxTotalUncompressedBytes,
            int maxEntries = DefaultMaxEntryCount)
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
                if (norm.EndsWith("/")) continue; // directory marker

                string destFile = ValidateDestinationInsideRoot(destinationDirectory, norm);
                if (!seen.Add(destFile))
                    throw new InvalidDataException($"Archive contains duplicate destination path: {entry.FullName}");

                totalDeclaredBytes += Math.Max(0, entry.Length);
                if (totalDeclaredBytes > maxTotalBytes)
                    throw new InvalidDataException("Archive exceeds safe maximum uncompressed size limit.");

                planned.Add((entry, destFile));
            }

            Directory.CreateDirectory(destinationDirectory);
            long totalWritten = 0;
            byte[] buffer = new byte[81920];

            foreach (var (entry, destFile) in planned)
            {
                string? parent = Path.GetDirectoryName(destFile);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);

                using var src = entry.Open();
                using var dst = new FileStream(
                    destFile,
                    overwriteFiles ? FileMode.Create : FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None);

                int read;
                while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                {
                    totalWritten += read;
                    if (totalWritten > maxTotalBytes)
                        throw new InvalidDataException("Archive extraction exceeded safe maximum size limit.");
                    dst.Write(buffer, 0, read);
                }
            }
        }
    }
}
