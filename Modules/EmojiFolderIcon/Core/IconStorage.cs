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
