using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace GrouvyaDesktop.Services
{
    public class ClipboardEntry
    {
        public string Text { get; set; } = "";
        public BitmapSource? Image { get; set; }
        public string ImageHash { get; set; } = "";
        public bool IsImage => Image != null;
        public DateTime CopiedAt { get; set; } = DateTime.Now;
    }

    public static class ClipboardService
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        private const int WM_CLIPBOARDUPDATE = 0x031D;
        private const int MaxHistoryItems = 30;
        private const int MaxImageHistoryItems = 8;
        private static readonly List<ClipboardEntry> _history = new();
        private static IntPtr _hwnd;
        private static HwndSource? _hwndSource;

        public static event Action? HistoryChanged;

        public static void Attach(Window host)
        {
            try
            {
                Detach();
                _hwnd = new WindowInteropHelper(host).Handle;
                if (_hwnd == IntPtr.Zero) return;
                AddClipboardFormatListener(_hwnd);
                _hwndSource = HwndSource.FromHwnd(_hwnd);
                _hwndSource?.AddHook(WndProc);
                CaptureCurrentClipboard();
            }
            catch { }
        }

        public static void Detach()
        {
            if (_hwndSource != null)
            {
                try { _hwndSource.RemoveHook(WndProc); } catch { }
                _hwndSource = null;
            }
            if (_hwnd != IntPtr.Zero)
            {
                try { RemoveClipboardFormatListener(_hwnd); } catch { }
                _hwnd = IntPtr.Zero;
            }
        }

        public static IReadOnlyList<ClipboardEntry> GetHistory() => _history.ToArray();

        public static void ClearHistory()
        {
            _history.Clear();
            HistoryChanged?.Invoke();
        }

        public static void CopyToClipboard(string text)
        {
            try { Clipboard.SetText(text); } catch { }
        }

        public static string ExpandSnippetVariables(string text)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains('{')) return text;
            var now = DateTime.Now;
            return text
                .Replace("{date}", now.ToString("yyyy-MM-dd"), StringComparison.OrdinalIgnoreCase)
                .Replace("{time}", now.ToString("HH:mm:ss"), StringComparison.OrdinalIgnoreCase)
                .Replace("{iso}", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), StringComparison.OrdinalIgnoreCase)
                .Replace("{uuid}", Guid.NewGuid().ToString(), StringComparison.OrdinalIgnoreCase)
                .Replace("{user}", Environment.UserName, StringComparison.OrdinalIgnoreCase);
        }

        public static void CopyImageToClipboard(BitmapSource img)
        {
            try { Clipboard.SetImage(img); } catch { }
        }

        public static IReadOnlyList<string> GetPinnedItems() => ConfigService.Current.PinnedClipboardItems;

        public static bool IsPinned(string text) => ConfigService.Current.PinnedClipboardItems.Contains(text);

        public static bool TogglePin(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var pins = ConfigService.Current.PinnedClipboardItems;
            if (pins.Contains(text))
            {
                pins.Remove(text);
                ConfigService.Save();
                HistoryChanged?.Invoke();
                return false;
            }
            pins.Insert(0, text);
            ConfigService.Save();
            HistoryChanged?.Invoke();
            return true;
        }

        private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_CLIPBOARDUPDATE)
            {
                CaptureCurrentClipboard();
            }
            return IntPtr.Zero;
        }

        private static string ComputeImageHash(BitmapSource img)
        {
            try
            {
                int w = img.PixelWidth;
                int h = img.PixelHeight;
                int stride = w * ((img.Format.BitsPerPixel + 7) / 8);
                if (w <= 0 || h <= 0 || stride <= 0) return "";
                // Sample up to 32 rows evenly across the image for fast deterministic deduplication
                int sampleRows = Math.Min(h, 32);
                byte[] rowBuf = new byte[stride];
                using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                sha.AppendData(BitConverter.GetBytes(w));
                sha.AppendData(BitConverter.GetBytes(h));
                for (int i = 0; i < sampleRows; i++)
                {
                    int y = (int)((long)i * (h - 1) / Math.Max(1, sampleRows - 1));
                    img.CopyPixels(new Int32Rect(0, y, w, 1), rowBuf, stride, 0);
                    sha.AppendData(rowBuf);
                }
                return Convert.ToHexString(sha.GetHashAndReset());
            }
            catch { return ""; }
        }

        private static void CaptureCurrentClipboard()
        {
            try
            {
                if (Clipboard.ContainsImage())
                {
                    var img = Clipboard.GetImage();
                    if (img != null)
                    {
                        var frozen = img.Clone();
                        frozen.Freeze();
                        string hash = ComputeImageHash(frozen);
                        if (!string.IsNullOrEmpty(hash))
                            _history.RemoveAll(h => h.IsImage && h.ImageHash == hash);
                        _history.Insert(0, new ClipboardEntry
                        {
                            Text = $"[Image {img.PixelWidth}×{img.PixelHeight}]",
                            Image = frozen,
                            ImageHash = hash,
                            CopiedAt = DateTime.Now
                        });
                        int imgCount = 0;
                        for (int i = 0; i < _history.Count; i++)
                        {
                            if (_history[i].IsImage && ++imgCount > MaxImageHistoryItems)
                            {
                                _history.RemoveAt(i);
                                i--;
                            }
                        }
                        if (_history.Count > MaxHistoryItems) _history.RemoveAt(_history.Count - 1);
                        HistoryChanged?.Invoke();
                        return;
                    }
                }

                if (!Clipboard.ContainsText()) return;
                string txt = Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(txt)) return;
                if (txt.Length > 4000)
                {
                    int len = char.IsHighSurrogate(txt[3999]) ? 3999 : 4000;
                    txt = txt.Substring(0, len);
                }

                _history.RemoveAll(h => h.Text == txt);
                _history.Insert(0, new ClipboardEntry { Text = txt, CopiedAt = DateTime.Now });
                if (_history.Count > 30) _history.RemoveAt(_history.Count - 1);
                HistoryChanged?.Invoke();

                if (LooksLikeSecret(txt))
                {
                    string secretCopy = txt;
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(60));
                        Application.Current?.Dispatcher.BeginInvoke(() =>
                        {
                            if (_history.RemoveAll(h => h.Text == secretCopy) > 0)
                                HistoryChanged?.Invoke();
                        });
                    });
                }
            }
            catch { }
        }

        private static bool LooksLikeSecret(string txt)
        {
            string t = txt.Trim();
            return t.StartsWith("sk-", StringComparison.Ordinal)
                || t.StartsWith("ghp_", StringComparison.Ordinal)
                || t.StartsWith("AIza", StringComparison.Ordinal)
                || t.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                || t.Contains("PRIVATE KEY-----", StringComparison.Ordinal);
        }
    }
}
