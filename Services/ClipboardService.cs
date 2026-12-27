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
        private static readonly List<ClipboardEntry> _history = new();
        private static IntPtr _hwnd;

        public static event Action? HistoryChanged;

        public static void Attach(Window host)
        {
            try
            {
                _hwnd = new WindowInteropHelper(host).Handle;
                if (_hwnd == IntPtr.Zero) return;
                AddClipboardFormatListener(_hwnd);
                HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
                CaptureCurrentClipboard();
            }
            catch { }
        }

        public static void Detach()
        {
            if (_hwnd != IntPtr.Zero)
            {
                try { RemoveClipboardFormatListener(_hwnd); } catch { }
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
                        _history.Insert(0, new ClipboardEntry
                        {
                            Text = $"[Image {img.PixelWidth}×{img.PixelHeight}]",
                            Image = frozen,
                            CopiedAt = DateTime.Now
                        });
                        if (_history.Count > 30) _history.RemoveAt(_history.Count - 1);
                        HistoryChanged?.Invoke();
                        return;
                    }
                }

                if (!Clipboard.ContainsText()) return;
                string txt = Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(txt)) return;
                if (txt.Length > 4000) txt = txt.Substring(0, 4000);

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
