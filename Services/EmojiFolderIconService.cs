using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GrouvyaDesktop.Services
{
    public static class EmojiFolderIconService
    {
        private const uint SHCNE_UPDATEITEM = 0x00002000;
        private const uint SHCNF_PATHW = 0x0005;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern void SHChangeNotify(uint wEventId, uint uFlags, string? dwItem1, IntPtr dwItem2);

        private const int MaxIconCacheEntries = 1024;
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Emoji, int Size), BitmapSource?> _iconCache = new();
        private static readonly object _renderLock = new();

        public static IReadOnlyList<(string Category, string[] Emojis, string[] Keywords)> Categories
            => global::EmojiFolderIcon.Core.EmojiLibrary.Categories;

        public static string GetEmojiName(string emoji)
            => global::EmojiFolderIcon.Core.EmojiSearch.GetName(emoji);

        public static BitmapSource? TryGetCachedIcon(string emoji, int size = 96)
            => _iconCache.TryGetValue((emoji, size), out var bmp) ? bmp : null;

        /// <summary>
        /// Renders an emoji in full color using Emoji Folder Icon's SkiaSharp/HarfBuzz engine,
        /// returning a cached frozen WPF BitmapSource, or null if no visible glyph exists.
        /// </summary>
        public static BitmapSource? TryRenderEmojiIcon(string emoji, int size = 96)
        {
            if (string.IsNullOrEmpty(emoji)) return null;
            if (_iconCache.TryGetValue((emoji, size), out var cached))
                return cached;

            BitmapSource? rendered;
            lock (_renderLock)
            {
                if (_iconCache.TryGetValue((emoji, size), out cached))
                    return cached;
                if (_iconCache.Count >= MaxIconCacheEntries)
                    _iconCache.Clear();
                rendered = global::EmojiFolderIcon.UI.EmojiRenderer.TryRenderEmojiSource(emoji, size);
                _iconCache[(emoji, size)] = rendered;
            }
            return rendered;
        }

        /// <summary>
        /// Renders an emoji in full color using Emoji Folder Icon's SkiaSharp/HarfBuzz engine,
        /// returning a cached frozen WPF BitmapSource.
        /// </summary>
        public static BitmapSource RenderEmojiIcon(string emoji, int size = 96)
        {
            var bmp = TryRenderEmojiIcon(emoji, size);
            if (bmp != null) return bmp;
            lock (_renderLock)
            {
                var fallback = global::EmojiFolderIcon.UI.EmojiRenderer.RenderEmojiSource(emoji, size);
                _iconCache[(emoji, size)] = fallback;
                return fallback;
            }
        }

        public static List<string> Search(string query, string? category = null)
        {
            var entries = new List<(string Emoji, string Category)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (cat, emojis, _) in global::EmojiFolderIcon.Core.EmojiLibrary.Categories)
            {
                if (!string.IsNullOrWhiteSpace(category) &&
                    !category.Equals("All", StringComparison.OrdinalIgnoreCase) &&
                    !cat.Equals(category, StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var e in emojis)
                {
                    if (seen.Add(e))
                        entries.Add((e, cat));
                }
            }

            if (string.IsNullOrWhiteSpace(query))
                return entries.Select(x => x.Emoji).ToList();

            string q = query.Trim();
            return entries
                .Select(x => (x.Emoji, Score: global::EmojiFolderIcon.Core.EmojiSearch.GetMatchScore(x.Emoji, x.Category, q)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .Select(x => x.Emoji)
                .ToList();
        }

        public static BitmapSource RenderEmojiBitmap(string emoji, int size, string? bgHex = null)
        {
            if (string.IsNullOrWhiteSpace(bgHex))
                return RenderEmojiIcon(emoji, size);

            var colorIcon = RenderEmojiIcon(emoji, Math.Max(size, 96));
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var bg = ThemeEngine.BrushFromHex(bgHex);
                dc.DrawRoundedRectangle(bg, null, new Rect(size * 0.04, size * 0.04, size * 0.92, size * 0.92), size * 0.22, size * 0.22);
                double pad = size * 0.14;
                dc.DrawImage(colorIcon, new Rect(pad, pad, size - pad * 2, size - pad * 2));
            }

            var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        public static void SaveEmojiAsIco(string emoji, string icoPath, string? bgHex = null)
        {
            int[] sizes = { 256, 48, 32, 16 };
            var pngChunks = new List<(int Size, byte[] Data)>();

            foreach (int sz in sizes)
            {
                var bmp = RenderEmojiBitmap(emoji, sz, bgHex);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bmp));
                using var ms = new MemoryStream();
                enc.Save(ms);
                pngChunks.Add((sz, ms.ToArray()));
            }

            using var fs = File.Create(icoPath);
            using var bw = new BinaryWriter(fs);
            bw.Write((ushort)0); // Reserved
            bw.Write((ushort)1); // Type = ICO
            bw.Write((ushort)pngChunks.Count);

            int offset = 6 + (16 * pngChunks.Count);
            foreach (var (sz, data) in pngChunks)
            {
                bw.Write((byte)(sz >= 256 ? 0 : sz));
                bw.Write((byte)(sz >= 256 ? 0 : sz));
                bw.Write((byte)0); // Color count
                bw.Write((byte)0); // Reserved
                bw.Write((ushort)1); // Planes
                bw.Write((ushort)32); // BitCount
                bw.Write(data.Length);
                bw.Write(offset);
                offset += data.Length;
            }
            foreach (var (_, data) in pngChunks)
                bw.Write(data);
        }

        public static void ApplyEmojiToFolder(string folderPath, string emoji, string? bgHex = null)
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);

            string iniPath = Path.Combine(folder, "desktop.ini");
            string backupPath = Path.Combine(folder, ".SmartDE_Emoji_desktop.ini.backup");
            string statePath = Path.Combine(folder, ".SmartDE_Emoji_desktop.ini.state");
            CaptureOriginalDesktopIni(folder, iniPath, backupPath, statePath);

            string icoName = $".SmartDE_Emoji_{Guid.NewGuid():N}.ico";
            string icoPath = Path.Combine(folder, icoName);
            try
            {
                SaveEmojiAsIco(emoji, icoPath, bgHex);
                File.SetAttributes(icoPath, FileAttributes.Hidden | FileAttributes.System);

                string existing = File.Exists(iniPath) ? File.ReadAllText(iniPath) : "";
                string iniContent = SetEmojiIconResource(existing, icoName);
                if (File.Exists(iniPath)) File.SetAttributes(iniPath, FileAttributes.Normal);
                File.WriteAllText(iniPath, iniContent, Encoding.Unicode);
                File.SetAttributes(iniPath, FileAttributes.Hidden | FileAttributes.System);

                var attrs = File.GetAttributes(folder);
                File.SetAttributes(folder, attrs | FileAttributes.ReadOnly);
            }
            catch
            {
                try { if (File.Exists(icoPath)) { File.SetAttributes(icoPath, FileAttributes.Normal); File.Delete(icoPath); } } catch { }
                throw;
            }

            // Delete older generated icons only after desktop.ini points at the new one.
            foreach (var old in Directory.GetFiles(folder, ".SmartDE_Emoji_*.ico"))
            {
                if (old.Equals(icoPath, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.SetAttributes(old, FileAttributes.Normal); File.Delete(old); } catch { }
            }

            SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW, folder, IntPtr.Zero);
        }

        public static void ResetFolderIcon(string folderPath)
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
            if (!Directory.Exists(folder)) return;

            string iniPath = Path.Combine(folder, "desktop.ini");
            string backupPath = Path.Combine(folder, ".SmartDE_Emoji_desktop.ini.backup");
            string statePath = Path.Combine(folder, ".SmartDE_Emoji_desktop.ini.state");
            bool restoredFolderReadOnly = false;
            bool originalFolderReadOnly = false;
            bool hadOriginalIni = false;
            FileAttributes originalIniAttributes = FileAttributes.Normal;
            bool stateRead = TryReadDesktopIniState(statePath, out hadOriginalIni, out originalIniAttributes, out originalFolderReadOnly);

            if (stateRead && hadOriginalIni && File.Exists(backupPath))
            {
                if (File.Exists(iniPath)) File.SetAttributes(iniPath, FileAttributes.Normal);
                File.Copy(backupPath, iniPath, overwrite: true);
                File.SetAttributes(iniPath, originalIniAttributes);
            }
            else if (File.Exists(iniPath) && HasEmojiIconResource(File.ReadAllText(iniPath)))
            {
                // For folders customized by older builds, remove only Smart DE's
                // generated IconResource entry. Keep unrelated desktop.ini values.
                string current = File.ReadAllText(iniPath);
                string cleaned = RemoveEmojiIconResource(current);
                if (!HasIniSettings(cleaned))
                {
                    File.SetAttributes(iniPath, FileAttributes.Normal);
                    File.Delete(iniPath);
                }
                else
                {
                    File.SetAttributes(iniPath, FileAttributes.Normal);
                    File.WriteAllText(iniPath, cleaned, Encoding.Unicode);
                    File.SetAttributes(iniPath, FileAttributes.Hidden | FileAttributes.System);
                }
            }
            restoredFolderReadOnly = stateRead;

            foreach (var old in Directory.GetFiles(folder, ".SmartDE_Emoji_*.ico"))
            {
                try { File.SetAttributes(old, FileAttributes.Normal); File.Delete(old); } catch { }
            }

            if (restoredFolderReadOnly)
            {
                var attrs = File.GetAttributes(folder);
                var desired = originalFolderReadOnly ? attrs | FileAttributes.ReadOnly : attrs & ~FileAttributes.ReadOnly;
                File.SetAttributes(folder, desired);
            }

            DeleteSidecar(backupPath);
            DeleteSidecar(statePath);

            SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW, folder, IntPtr.Zero);
        }

        private static void CaptureOriginalDesktopIni(string folder, string iniPath, string backupPath, string statePath)
        {
            if (File.Exists(statePath)) return;

            var folderAttributes = File.GetAttributes(folder);
            bool folderWasReadOnly = (folderAttributes & FileAttributes.ReadOnly) != 0;
            bool hadOriginalIni = false;
            FileAttributes iniAttributes = FileAttributes.Normal;

            if (File.Exists(backupPath))
            {
                // Recover an interrupted first apply that copied the backup before writing state.
                hadOriginalIni = true;
                try { iniAttributes = File.GetAttributes(backupPath); } catch { }
            }
            else if (File.Exists(iniPath))
            {
                string existing = File.ReadAllText(iniPath);
                if (!HasEmojiIconResource(existing))
                {
                    hadOriginalIni = true;
                    iniAttributes = File.GetAttributes(iniPath);
                    File.Copy(iniPath, backupPath, overwrite: false);
                    File.SetAttributes(backupPath, FileAttributes.Hidden | FileAttributes.System);
                }
                else
                {
                    // A pre-state file with our generated icon is from an older Smart DE build.
                    // It cannot be treated as the user's original desktop.ini.
                    folderWasReadOnly = false;
                }
            }

            string state = string.Join(Environment.NewLine,
                hadOriginalIni ? "1" : "0",
                ((int)iniAttributes).ToString(),
                folderWasReadOnly ? "1" : "0");
            File.WriteAllText(statePath, state, Encoding.ASCII);
            File.SetAttributes(statePath, FileAttributes.Hidden | FileAttributes.System);
        }

        private static bool TryReadDesktopIniState(string statePath, out bool hadOriginalIni,
            out FileAttributes originalIniAttributes, out bool originalFolderReadOnly)
        {
            hadOriginalIni = false;
            originalIniAttributes = FileAttributes.Normal;
            originalFolderReadOnly = false;
            try
            {
                string[] lines = File.ReadAllLines(statePath);
                if (lines.Length < 3) return false;
                hadOriginalIni = lines[0].Trim() == "1";
                if (int.TryParse(lines[1].Trim(), out int attrs)) originalIniAttributes = (FileAttributes)attrs;
                originalFolderReadOnly = lines[2].Trim() == "1";
                return true;
            }
            catch { return false; }
        }

        private static string SetEmojiIconResource(string content, string iconFileName)
        {
            var lines = SplitIniLines(content);
            int section = FindShellClassInfoSection(lines);
            if (section < 0)
            {
                if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1])) lines.Add("");
                lines.Add("[.ShellClassInfo]");
                section = lines.Count - 1;
            }

            int end = FindNextIniSection(lines, section + 1);
            for (int i = end - 1; i > section; i--)
                if (IsIniKey(lines[i], "IconResource") || IsIniKey(lines[i], "IconFile") || IsIniKey(lines[i], "IconIndex"))
                    lines.RemoveAt(i);
            lines.Insert(section + 1, $"IconResource={iconFileName},0");
            return string.Join("\r\n", lines).TrimEnd('\r', '\n') + "\r\n";
        }

        private static string RemoveEmojiIconResource(string content)
        {
            var lines = SplitIniLines(content);
            int section = FindShellClassInfoSection(lines);
            if (section < 0) return content;
            int end = FindNextIniSection(lines, section + 1);
            for (int i = end - 1; i > section; i--)
            {
                string line = lines[i].Trim();
                int equals = line.IndexOf('=');
                if (equals <= 0 || !line[..equals].Trim().Equals("IconResource", StringComparison.OrdinalIgnoreCase)) continue;
                string value = line[(equals + 1)..].Trim().Trim('"');
                int comma = value.LastIndexOf(',');
                string iconPath = comma > 0 ? value[..comma].Trim().Trim('"') : value;
                if (Path.GetFileName(iconPath).StartsWith(".SmartDE_Emoji_", StringComparison.OrdinalIgnoreCase))
                    lines.RemoveAt(i);
            }
            return string.Join("\r\n", lines).TrimEnd('\r', '\n') + "\r\n";
        }

        private static bool HasEmojiIconResource(string content)
        {
            var lines = SplitIniLines(content);
            int section = FindShellClassInfoSection(lines);
            if (section < 0) return false;
            int end = FindNextIniSection(lines, section + 1);
            for (int i = section + 1; i < end; i++)
            {
                string line = lines[i].Trim();
                int equals = line.IndexOf('=');
                if (equals <= 0 || !line[..equals].Trim().Equals("IconResource", StringComparison.OrdinalIgnoreCase))
                    continue;
                string value = line[(equals + 1)..].Trim().Trim('"');
                int comma = value.LastIndexOf(',');
                string iconPath = comma > 0 ? value[..comma].Trim().Trim('"') : value;
                if (Path.GetFileName(iconPath).StartsWith(".SmartDE_Emoji_", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static bool HasIniSettings(string content)
        {
            foreach (string raw in SplitIniLines(content))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] is ';' or '#' || (line[0] == '[' && line[^1] == ']')) continue;
                if (line.Contains('=')) return true;
            }
            return false;
        }

        private static List<string> SplitIniLines(string content)
            => content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();

        private static int FindShellClassInfoSection(List<string> lines)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i].Trim();
                if (line.Length >= 2 && line[0] == '[' && line[^1] == ']' &&
                    line[1..^1].Trim().Equals(".ShellClassInfo", StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        private static int FindNextIniSection(List<string> lines, int start)
        {
            for (int i = start; i < lines.Count; i++)
            {
                string line = lines[i].Trim();
                if (line.Length >= 2 && line[0] == '[' && line[^1] == ']') return i;
            }
            return lines.Count;
        }

        private static bool IsIniKey(string line, string key)
        {
            int equals = line.IndexOf('=');
            return equals > 0 && line[..equals].Trim().Equals(key, StringComparison.OrdinalIgnoreCase);
        }

        private static void DeleteSidecar(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            catch { }
        }
    }
}
