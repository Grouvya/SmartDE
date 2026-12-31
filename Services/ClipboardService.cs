using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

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

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterClipboardFormat(string name);

        [DllImport("user32.dll")]
        private static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll")]
        private static extern bool OpenClipboard(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo info);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [StructLayout(LayoutKind.Sequential)]
        private struct GuiThreadInfo
        {
            public int Size;
            public int Flags;
            public IntPtr Active;
            public IntPtr Focus;
            public IntPtr Capture;
            public IntPtr MenuOwner;
            public IntPtr MoveSize;
            public IntPtr Caret;
            public int CaretLeft, CaretTop, CaretRight, CaretBottom;
        }

        [DllImport("user32.dll")]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll")]
        private static extern IntPtr GetClipboardData(uint format);

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalLock(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern bool GlobalUnlock(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern UIntPtr GlobalSize(IntPtr handle);

        private const int WM_CLIPBOARDUPDATE = 0x031D;
        private const int MaxHistoryItems = 30;
        private const int MaxImageHistoryItems = 8;
        // Entries are kept whole. Larger copies are skipped so history never hands back a cut-off value.
        internal const int MaxTextLength = 100_000;
        private const long MaxImagePixels = 40_000_000;
        private static readonly List<ClipboardEntry> _history = new();
        private static IntPtr _hwnd;
        private static HwndSource? _hwndSource;
        private static DispatcherTimer? _captureTimer;
        private static int _captureAttempts;
        private static uint _lastSequence;

        // Markers password managers set to keep secrets out of clipboard history.
        private static readonly uint ExcludeFormat = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        private static readonly uint ViewerIgnoreFormat = RegisterClipboardFormat("Clipboard Viewer Ignore");
        private static readonly uint CanIncludeFormat = RegisterClipboardFormat("CanIncludeInClipboardHistory");

        private static readonly Regex SecretPattern = new(
            @"-----BEGIN [A-Z0-9 ]*PRIVATE KEY" +
            @"|\b(?:sk-[A-Za-z0-9_-]{20,}|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{30,}|glpat-[A-Za-z0-9_-]{20,}" +
            @"|xox[abposr]-[A-Za-z0-9-]{10,}|AIza[0-9A-Za-z_-]{30,}|AKIA[0-9A-Z]{16}|[sr]k_live_[A-Za-z0-9]{16,}" +
            @"|eyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,})" +
            @"|(?i:\bbearer\s+)[A-Za-z0-9._~+/-]{16,}",
            RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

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
                _lastSequence = 0;
                ScheduleCapture();
            }
            catch { }
        }

        public static void Detach()
        {
            _captureTimer?.Stop();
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

        public static bool CopyToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            if (TryWrite(() => Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true))) return true;
            // Flushing can report an error after the data is already on the clipboard.
            try { return Clipboard.GetText() == text; } catch { return false; }
        }

        // WPF already retries a busy clipboard; one more attempt covers slower owners.
        private static bool TryWrite(Action write)
        {
            for (int i = 0; i < 2; i++)
            {
                try { write(); return true; }
                catch (ExternalException) { }
                catch (Exception ex)
                {
                    AppLog.Write($"Clipboard: write failed ({ex.GetType().Name}).");
                    return false;
                }
            }
            AppLog.Write("Clipboard: write failed because another app holds the clipboard.");
            return false;
        }

        public static string ExpandSnippetVariables(string text)
        {
            if (string.IsNullOrEmpty(text) || !text.Contains('{')) return text;
            var now = DateTime.Now;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return text
                .Replace("{date}", now.ToString("yyyy-MM-dd", inv), StringComparison.OrdinalIgnoreCase)
                .Replace("{time}", now.ToString("HH:mm:ss", inv), StringComparison.OrdinalIgnoreCase)
                .Replace("{iso}", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", inv), StringComparison.OrdinalIgnoreCase)
                .Replace("{uuid}", Guid.NewGuid().ToString(), StringComparison.OrdinalIgnoreCase)
                .Replace("{user}", Environment.UserName, StringComparison.OrdinalIgnoreCase);
        }

        public static bool CopyFilesToClipboard(IEnumerable<string> paths, bool cut)
        {
            var files = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
            if (files.Length == 0) return false;
            var list = new System.Collections.Specialized.StringCollection();
            foreach (var path in files) list.Add(path);
            var data = new DataObject();
            data.SetFileDropList(list);
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5)));
            return TryWrite(() => Clipboard.SetDataObject(data, true));
        }

        public static bool CopyImageToClipboard(BitmapSource img)
        {
            try
            {
                var data = BuildImageData(img);
                return TryWrite(() => Clipboard.SetDataObject(data, true));
            }
            catch
            {
                return TryWrite(() => Clipboard.SetImage(img));
            }
        }

        internal static DataObject BuildImageData(BitmapSource img)
        {
            // A PNG copy keeps transparency that the plain bitmap format loses.
            var png = new MemoryStream();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(img));
            encoder.Save(png);
            png.Position = 0;
            var data = new DataObject();
            data.SetImage(img);
            data.SetData("PNG", png, false);
            return data;
        }

        public static IReadOnlyList<string> GetPinnedItems()
        {
            var pins = ConfigService.Current.PinnedClipboardItems ??= new();
            pins.RemoveAll(string.IsNullOrWhiteSpace);
            return pins;
        }

        public static bool IsPinned(string text) => GetPinnedItems().Contains(text);

        public static bool TogglePin(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            GetPinnedItems();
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
            if (msg == WM_CLIPBOARDUPDATE) ScheduleCapture();
            return IntPtr.Zero;
        }

        // Many apps update the clipboard several times per copy. Wait briefly so the
        // owner can finish and only the settled content is read.
        private static void ScheduleCapture()
        {
            if (_captureTimer == null)
            {
                _captureTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                _captureTimer.Tick += (_, _) =>
                {
                    _captureTimer.Stop();
                    if (_hwnd == IntPtr.Zero) return;
                    try
                    {
                        uint seq = GetClipboardSequenceNumber();
                        if (seq != 0 && seq == _lastSequence) return;
                        CaptureCurrentClipboard();
                        // Remember the sequence we actually read. A later copy must be captured on the next tick.
                        _lastSequence = seq != 0 ? seq : GetClipboardSequenceNumber();
                        uint after = GetClipboardSequenceNumber();
                        if (after != 0 && after != _lastSequence) _captureTimer.Start();
                    }
                    catch (ExternalException)
                    {
                        if (++_captureAttempts < 8) _captureTimer.Start();
                        else if (!CaptureTextOnly() && _captureAttempts < 16) _captureTimer.Start();
                    }
                    catch (Exception ex) { AppLog.Write($"Clipboard: capture failed ({ex.GetType().Name})."); }
                };
            }
            _captureAttempts = 0;
            _captureTimer.Stop();
            _captureTimer.Start();
        }

        /// <summary>True when the copying app asked monitors and history tools to skip this content.</summary>
        public static bool IsCurrentContentPrivate()
        {
            if (IsClipboardFormatAvailable(ExcludeFormat) || IsClipboardFormatAvailable(ViewerIgnoreFormat)) return true;
            if (!IsClipboardFormatAvailable(CanIncludeFormat)) return false;
            if (!OpenClipboard(_hwnd)) throw new ExternalException("Clipboard busy");
            try
            {
                IntPtr handle = GetClipboardData(CanIncludeFormat);
                if (handle == IntPtr.Zero || GlobalSize(handle).ToUInt64() < 4) return true;
                IntPtr ptr = GlobalLock(handle);
                if (ptr == IntPtr.Zero) return true;
                try { return Marshal.ReadInt32(ptr) == 0; }
                finally { GlobalUnlock(handle); }
            }
            finally { CloseClipboard(); }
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

        internal static BitmapSource? ReadPng(IDataObject data)
        {
            try
            {
                if (data.GetDataPresent("PNG", false) && data.GetData("PNG", false) is MemoryStream ms)
                {
                    ms.Position = 0;
                    var frame = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    if ((long)frame.PixelWidth * frame.PixelHeight > MaxImagePixels) return null;
                    return Detach(frame);
                }
            }
            catch (Exception ex) when (ex is not ExternalException) { }
            return null;
        }

        private static BitmapSource? ReadImage(IDataObject data)
        {
            if (ReadPng(data) is { } png) return png;
            if (!Clipboard.ContainsImage()) return null;
            var img = Clipboard.GetImage();
            if (img == null || (long)img.PixelWidth * img.PixelHeight > MaxImagePixels) return null;
            return NormalizeAlpha(Detach(img));
        }

        // Copy the pixels so the entry does not depend on the clipboard owner's data.
        private static BitmapSource Detach(BitmapSource src)
        {
            var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int stride = conv.PixelWidth * 4;
            var pixels = new byte[stride * conv.PixelHeight];
            conv.CopyPixels(pixels, stride, 0);
            var copy = BitmapSource.Create(conv.PixelWidth, conv.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            copy.Freeze();
            return copy;
        }

        /// <summary>Many apps put a 32-bit bitmap with every alpha byte at zero, which would render invisible.</summary>
        internal static BitmapSource NormalizeAlpha(BitmapSource img)
        {
            int stride = img.PixelWidth * 4;
            var pixels = new byte[stride * img.PixelHeight];
            img.CopyPixels(pixels, stride, 0);
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] != 0) return img;
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            var fixedImg = BitmapSource.Create(img.PixelWidth, img.PixelHeight, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            fixedImg.Freeze();
            return fixedImg;
        }

        private static void CaptureCurrentClipboard()
        {
            if (IsCurrentContentPrivate() || IsForegroundPasswordField()) return;
            var data = Clipboard.GetDataObject();
            if (data == null) return;

            string txt = data.GetDataPresent(DataFormats.UnicodeText) ? data.GetData(DataFormats.UnicodeText) as string ?? "" : "";
            // Office apps add a picture of copied cells or paragraphs; the text is what the user copied.
            bool officeText = !string.IsNullOrWhiteSpace(txt) &&
                (data.GetDataPresent(DataFormats.Rtf) || data.GetDataPresent(DataFormats.CommaSeparatedValue) ||
                 data.GetDataPresent("XML Spreadsheet") || data.GetDataPresent("Biff12"));

            if (!officeText)
            {
                BitmapSource? img = null;
                try { img = ReadImage(data); }
                catch (Exception ex) when (ex is not ExternalException && !string.IsNullOrWhiteSpace(txt)) { }
                if (img != null)
                {
                    string hash = ComputeImageHash(img);
                    if (!string.IsNullOrEmpty(hash))
                        _history.RemoveAll(h => h.IsImage && h.ImageHash == hash);
                    _history.Insert(0, new ClipboardEntry
                    {
                        Text = $"[Image {img.PixelWidth}×{img.PixelHeight}]",
                        Image = img,
                        ImageHash = hash,
                        CopiedAt = DateTime.Now
                    });
                    int imgCount = 0;
                    _history.RemoveAll(h => h.IsImage && ++imgCount > MaxImageHistoryItems);
                    TrimHistory();
                    HistoryChanged?.Invoke();
                    return;
                }
            }

            if (AddText(txt)) HistoryChanged?.Invoke();
        }

        // A busy clipboard can fail the full read. Retry the full capture, including images.
        private static bool CaptureTextOnly()
        {
            for (int i = 0; i < 3; i++)
            {
                try { CaptureCurrentClipboard(); return true; }
                catch (ExternalException) { }
                catch { break; }
            }
            try
            {
                if (IsCurrentContentPrivate() || IsForegroundPasswordField()) return true;
                if (Clipboard.ContainsImage())
                {
                    CaptureCurrentClipboard();
                    return true;
                }
                if (Clipboard.ContainsText() && AddText(Clipboard.GetText()))
                    HistoryChanged?.Invoke();
                return true;
            }
            catch { return false; }
        }

        internal static bool AddText(string txt)
        {
            if (string.IsNullOrWhiteSpace(txt) || txt.Length > MaxTextLength || LooksLikeSecret(txt)) return false;
            _history.RemoveAll(h => !h.IsImage && h.Text == txt);
            _history.Insert(0, new ClipboardEntry { Text = txt, CopiedAt = DateTime.Now });
            TrimHistory();
            return true;
        }

        private static void TrimHistory()
        {
            if (_history.Count > MaxHistoryItems)
                _history.RemoveRange(MaxHistoryItems, _history.Count - MaxHistoryItems);
        }

        internal static bool LooksLikeSecret(string txt)
        {
            try { return SecretPattern.IsMatch(txt) || LooksLikeCopiedPassword(txt); }
            catch (RegexMatchTimeoutException) { return true; }
        }

        // Single-token copies with mixed character classes are usually passwords, not notes.
        private static bool LooksLikeCopiedPassword(string txt)
        {
            string t = txt.Trim();
            if (t.Length < 8 || t.Length > 72) return false;
            if (t.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0) return false;
            if (t.Contains("://", StringComparison.Ordinal) || t.Contains('\\') || t.Contains('/')) return false;
            bool lower = false, upper = false, digit = false, symbol = false;
            foreach (char c in t)
            {
                if (char.IsLower(c)) lower = true;
                else if (char.IsUpper(c)) upper = true;
                else if (char.IsDigit(c)) digit = true;
                else symbol = true;
            }
            int classes = (lower ? 1 : 0) + (upper ? 1 : 0) + (digit ? 1 : 0) + (symbol ? 1 : 0);
            // Ordinary names such as Office365 mix letters and digits; require a symbol or all four classes.
            if (classes >= 4) return true;
            return classes >= 3 && symbol;
        }

        private static bool IsForegroundPasswordField()
        {
            try
            {
                IntPtr foreground = GetForegroundWindow();
                if (foreground == IntPtr.Zero) return false;
                uint thread = GetWindowThreadProcessId(foreground, out _);
                var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
                if (!GetGUIThreadInfo(thread, ref info) || info.Focus == IntPtr.Zero) return false;
                const int GwlStyle = -16;
                const int EsPassword = 0x20;
                return (GetWindowLong(info.Focus, GwlStyle) & EsPassword) != 0;
            }
            catch { return false; }
        }

        /// <summary>Single-line preview that avoids scanning very long entries.</summary>
        public static string Preview(string text, int max)
        {
            var span = text.AsSpan().TrimStart();
            bool cut = span.Length > max;
            if (cut) span = span[..(char.IsHighSurrogate(span[max - 1]) ? max - 1 : max)];
            string s = span.ToString().Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            return cut ? s + "…" : s;
        }
    }
}
