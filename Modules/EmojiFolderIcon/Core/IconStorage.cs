using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace EmojiFolderIcon.Core
{
    public static class IconStorage
    {
        public static string CreateIconPath()
        {
            return CreateIconPath(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        }

        public static string CreateIconPath(string documentsPath)
        {
            string directory = GetIconDirectory(documentsPath);
            return Path.Combine(directory, $"EmojiFolderIcon_{Guid.NewGuid():N}.ico");
        }

        /// <summary>
        /// Returns a deterministic .ico path in Documents\EmojiFolderIcon based on the cache key
        /// so identical emojis or identical edited images can reuse an existing icon file.
        /// </summary>
        public static string CreateCachedIconPath(string cacheKey)
        {
            return CreateCachedIconPath(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), cacheKey);
        }

        public static string CreateCachedIconPath(string documentsPath, string cacheKey)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(cacheKey);
            string directory = GetIconDirectory(documentsPath);
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cacheKey)))[..32].ToLowerInvariant();
            return Path.Combine(directory, $"EmojiFolderIcon_{hash}.ico");
        }

        /// <summary>True when the file holds a complete ICO, so a truncated cache entry gets regenerated.</summary>
        public static bool IsUsableIcon(string path)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new BinaryReader(stream);
                if (stream.Length < 22 || reader.ReadUInt16() != 0 || reader.ReadUInt16() != 1) return false;
                int count = reader.ReadUInt16();
                if (count == 0 || stream.Length < 6 + 16L * count) return false;
                for (int i = 0; i < count; i++)
                {
                    stream.Position = 6 + 16L * i + 8;
                    long size = reader.ReadUInt32(), offset = reader.ReadUInt32();
                    if (size == 0 || offset + size > stream.Length) return false;
                }
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        private static string GetIconDirectory(string documentsPath)
        {
            if (string.IsNullOrWhiteSpace(documentsPath))
                throw new DirectoryNotFoundException("The user's Documents folder could not be located.");

            string directory = Path.Combine(documentsPath, "EmojiFolderIcon");
            Directory.CreateDirectory(directory);
            File.SetAttributes(directory, File.GetAttributes(directory) | FileAttributes.Hidden);
            return directory;
        }
    }
}
