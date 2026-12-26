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

        public static readonly (string Category, string[] Emojis, string[] Keywords)[] Categories =
        {
            ("Folders & Work", new[] { "📁", "📂", "🗂️", "💼", "📌", "⭐", "🔥", "⚡", "🚀", "💎", "🎯", "🧠", "🛠️", "⚙️", "💻", "🖥️", "🔒", "🔑", "📦", "📝", "📊", "📈", "🧪", "🎨" }, new[] { "folder", "work", "project", "dev", "code", "star", "lock" }),
            ("Smileys & Emotion", new[] { "😀", "😄", "😁", "😂", "🥳", "😎", "🤩", "🥰", "😇", "🤔", "🤯", "😴", "🤖", "👾", "👻", "💀", "👽", "🎃", "😺", "😈", "🫶", "💯", "✨", "💫" }, new[] { "smile", "happy", "face", "cool", "robot", "ghost" }),
            ("Nature & Animals", new[] { "🐶", "🐱", "🦊", "🐻", "🐼", "🦁", "🐯", "🐸", "🦄", "🐝", "🦋", "🐢", "🐬", "🦈", "🦉", "🦅", "🌿", "🍀", "🌲", "🌸", "🌻", "🌊", "🌈", "🌙" }, new[] { "animal", "nature", "plant", "tree", "flower", "cat", "dog" }),
            ("Media & Games", new[] { "🎵", "🎶", "🎧", "🎤", "🎹", "🎸", "🥁", "🎬", "📷", "📸", "🎥", "🎮", "🕹️", "🎲", "🧩", "🏆", "🥇", "🎨", "🖌️", "🎭", "📺", "📻", "🪩", "🎧" }, new[] { "music", "audio", "video", "photo", "game", "art" }),
            ("Travel & Food", new[] { "✈️", "🚀", "🚗", "🏎️", "🚲", "⛵", "🏝️", "🏔️", "🏠", "🏰", "🌍", "🗺️", "☕", "🍕", "🍔", "🍣", "🍩", "🍪", "🍎", "🍋", "🍉", "🍺", "🍷", "🎂" }, new[] { "travel", "place", "car", "home", "food", "coffee", "pizza" }),
            ("Symbols & Flags", new[] { "❤️", "🧡", "💛", "💚", "💙", "💜", "🖤", "🤍", "✅", "❌", "⚠️", "⛔", "♻️", "🆕", "🆓", "🔔", "🔍", "🔗", "📎", "🏁", "🇨🇭", "🇺🇸", "🇬🇧", "🇯🇵" }, new[] { "symbol", "heart", "check", "flag", "swiss", "warn" })
        };

        public static List<string> Search(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return Categories.SelectMany(c => c.Emojis).Distinct().ToList();

            string q = query.Trim();
            var results = new List<string>();
            foreach (var (cat, emojis, keywords) in Categories)
            {
                if (cat.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    keywords.Any(k => k.Contains(q, StringComparison.OrdinalIgnoreCase)))
                {
                    results.AddRange(emojis);
                }
            }
            if (results.Count == 0)
            {
                foreach (var (_, emojis, _) in Categories)
                {
                    foreach (var e in emojis)
                        if (e.Contains(q, StringComparison.Ordinal)) results.Add(e);
                }
            }
            return results.Distinct().ToList();
        }

        public static BitmapSource RenderEmojiBitmap(string emoji, int size, string? bgHex = null)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                if (!string.IsNullOrWhiteSpace(bgHex))
                {
                    var bg = ThemeEngine.BrushFromHex(bgHex);
                    dc.DrawRoundedRectangle(bg, null, new Rect(size * 0.04, size * 0.04, size * 0.92, size * 0.92), size * 0.22, size * 0.22);
                }

                var typeface = new Typeface(new FontFamily("Segoe UI Emoji"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                double fontSize = string.IsNullOrWhiteSpace(bgHex) ? size * 0.78 : size * 0.62;
                var ft = new FormattedText(
                    emoji,
                    System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    typeface,
                    fontSize,
                    Brushes.White,
                    1.0);
                double x = (size - ft.Width) / 2.0;
                double y = (size - ft.Height) / 2.0;
                dc.DrawText(ft, new Point(x, y));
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

            // Remove previous generated icons
            foreach (var old in Directory.GetFiles(folder, ".SmartDE_Emoji_*.ico"))
            {
                try { File.SetAttributes(old, FileAttributes.Normal); File.Delete(old); } catch { }
            }

            string icoName = $".SmartDE_Emoji_{Guid.NewGuid():N}.ico";
            string icoPath = Path.Combine(folder, icoName);
            SaveEmojiAsIco(emoji, icoPath, bgHex);
            File.SetAttributes(icoPath, FileAttributes.Hidden | FileAttributes.System);

            string iniPath = Path.Combine(folder, "desktop.ini");
            if (File.Exists(iniPath))
                File.SetAttributes(iniPath, FileAttributes.Normal);

            string iniContent = $"[.ShellClassInfo]\r\nIconResource={icoName},0\r\n";
            File.WriteAllText(iniPath, iniContent, Encoding.Unicode);
            File.SetAttributes(iniPath, FileAttributes.Hidden | FileAttributes.System);

            var attrs = File.GetAttributes(folder);
            File.SetAttributes(folder, attrs | FileAttributes.ReadOnly);

            SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW, folder, IntPtr.Zero);
        }

        public static void ResetFolderIcon(string folderPath)
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
            if (!Directory.Exists(folder)) return;

            string iniPath = Path.Combine(folder, "desktop.ini");
            if (File.Exists(iniPath))
            {
                try { File.SetAttributes(iniPath, FileAttributes.Normal); File.Delete(iniPath); } catch { }
            }
            foreach (var old in Directory.GetFiles(folder, ".SmartDE_Emoji_*.ico"))
            {
                try { File.SetAttributes(old, FileAttributes.Normal); File.Delete(old); } catch { }
            }

            try
            {
                var attrs = File.GetAttributes(folder);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(folder, attrs & ~FileAttributes.ReadOnly);
            }
            catch { }

            SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW, folder, IntPtr.Zero);
        }
    }
}
