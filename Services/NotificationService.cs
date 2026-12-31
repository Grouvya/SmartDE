using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Xml.Linq;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    public static class NotificationService
    {
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private const int MaxNotifications = 200;
        private static readonly object _notifLock = new();
        private static readonly List<NotificationItem> _notifications = new();
        private static readonly HashSet<NotificationItem> _unread = new();
        private static readonly HashSet<string> _seenSignatures = new();
        private static readonly Dictionary<string, long> _recentSignatures = new();
        private static readonly object _listenerLock = new();
        private static bool _listenerStarted = false;
        private static volatile bool _stopped;
        private static AutomationEventHandler? _uiaWindowOpenedHandler;
        private static System.Windows.Threading.DispatcherTimer? _wslBridgeTimer;
        private static int _wslPollActive;
        private static volatile bool _focusMode;

        public static void StartWslNotificationBridge()
        {
            if (_wslBridgeTimer != null) return;
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            _wslBridgeTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(2)
            };
            // Checking a path inside WSL can take seconds, so poll off the UI thread.
            _wslBridgeTimer.Tick += (_, _) =>
            {
                if (System.Threading.Interlocked.Exchange(ref _wslPollActive, 1) == 1) return;
                _ = Task.Run(() =>
                {
                    try { PollWslNotifications(dispatcher); }
                    finally { System.Threading.Interlocked.Exchange(ref _wslPollActive, 0); }
                });
            };
            _wslBridgeTimer.Start();
        }

        public static void Stop()
        {
            _stopped = true;
            try { _wslBridgeTimer?.Stop(); } catch { }
            _wslBridgeTimer = null;
            var handler = _uiaWindowOpenedHandler;
            _uiaWindowOpenedHandler = null;
            _listenerStarted = false;
            if (handler != null)
            {
                // UI Automation calls belong off the UI thread and can hang during shutdown.
                Task.Run(() =>
                {
                    try { Automation.RemoveAutomationEventHandler(WindowPattern.WindowOpenedEvent, AutomationElement.RootElement, handler); }
                    catch { }
                }).Wait(500);
            }
        }

        // Only document, media and source types open directly. Anything else could run code.
        private static readonly HashSet<string> SafeWslOpenExtensions = new(
            (".txt .md .markdown .log .csv .tsv .json .xml .yaml .yml .toml .ini .conf .cfg .rst .diff .patch " +
             ".pdf .rtf .docx .xlsx .pptx .odt .ods .odp .epub .html .htm " +
             ".png .jpg .jpeg .gif .bmp .webp .svg .ico .tif .tiff .avif .heic " +
             ".mp3 .wav .flac .ogg .opus .m4a .aac .mp4 .mkv .webm .mov .avi .m4v " +
             ".zip .tar .gz .tgz .xz .bz2 .7z .zst " +
             ".c .h .cpp .hpp .cc .cs .go .rs .java .kt .swift .ts .tsx .jsx .css .scss .sql .lua .dart .zig .vue .svelte")
            .Split(' '), StringComparer.OrdinalIgnoreCase);

        /// <summary>Returns the normalized target to open, or null when it is not allowed.</summary>
        internal static string? ResolveWslOpenTarget(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return null;
            string trimmed = target.Trim();
            if (trimmed.Any(char.IsControl) || trimmed.Contains('"')) return null;

            if (Regex.IsMatch(trimmed, @"^(https?|mailto):", RegexOptions.IgnoreCase))
            {
                if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var web)) return null;
                if (web.Scheme == "mailto") return web.AbsoluteUri;
                return (web.Scheme == Uri.UriSchemeHttp || web.Scheme == Uri.UriSchemeHttps) && web.Host.Length > 0 ? web.AbsoluteUri : null;
            }
            if (trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var fileUri) || !fileUri.IsFile) return null;
                trimmed = fileUri.LocalPath;
            }

            string path;
            try
            {
                trimmed = trimmed.Replace('/', '\\');
                if (!IsAllowedWslRoot(trimmed)) return null;
                path = Path.GetFullPath(trimmed);
            }
            catch { return null; }
            if (!IsAllowedWslRoot(path)) return null;
            // Launch expands %VARIABLES%, which would open something other than what was checked.
            if (path.Contains('%') && Environment.ExpandEnvironmentVariables(path) != path) return null;

            if (Directory.Exists(path)) return path;
            if (!File.Exists(path)) return null;
            return SafeWslOpenExtensions.Contains(Path.GetExtension(path)) ? path : null;
        }

        /// <summary>Local drive paths and WSL's own shares only; other network and device paths are refused.</summary>
        internal static bool IsAllowedWslRoot(string path)
        {
            if (Regex.IsMatch(path, @"^[A-Za-z]:\\")) return path.IndexOf(':', 2) < 0;
            return Regex.IsMatch(path, @"^\\\\(wsl\.localhost|wsl\$)\\[A-Za-z0-9._-]+(\\|$)", RegexOptions.IgnoreCase) && !path.Contains(':');
        }

        private static bool TryConsumeJsonFile(string file, out string json, out TimeSpan age)
        {
            json = "";
            age = TimeSpan.Zero;
            try
            {
                var info = new FileInfo(file);
                age = DateTime.UtcNow - info.LastWriteTimeUtc;
                if (info.Length > 256 * 1024) { File.Delete(file); return false; }
                json = File.ReadAllText(file);
                if (string.IsNullOrWhiteSpace(json))
                {
                    // Drop empty stale files older than 5s; otherwise retry next tick in case WSL is mid-write
                    if (age.TotalSeconds > 5) try { File.Delete(file); } catch { }
                    return false;
                }
                using (JsonDocument.Parse(json)) { }
                File.Delete(file);
                return true;
            }
            catch (JsonException)
            {
                if (age.TotalSeconds > 5) try { File.Delete(file); } catch { }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static string JsonText(JsonElement root, string name, string fallback, int max)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var v)) return fallback;
            string s = v.ValueKind switch
            {
                JsonValueKind.String => v.GetString() ?? "",
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
                _ => ""
            };
            if (string.IsNullOrWhiteSpace(s)) return fallback;
            return s.Length > max ? s[..max] + "…" : s;
        }

        private static void PollWslNotifications(System.Windows.Threading.Dispatcher dispatcher)
        {
            try
            {
                string rootDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop");
                string dir = Path.Combine(rootDir, "wsl_notifications");
                if (Directory.Exists(dir))
                {
                    // File names start with a timestamp, so this keeps arrival order.
                    foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal).Take(10))
                    {
                        if (!TryConsumeJsonFile(file, out string json, out var age)) continue;
                        try
                        {
                            using var doc = JsonDocument.Parse(json);
                            var root = doc.RootElement;
                            if (root.ValueKind != JsonValueKind.Object) continue;
                            string app = JsonText(root, "app", "WSL Linux", 80);
                            string title = JsonText(root, "title", "Notification", 300);
                            string body = JsonText(root, "body", "", 4000);
                            string? actionLabel = null;
                            Action? actionCallback = null;
                            if (root.TryGetProperty("actions", out var actions) && actions.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var action in actions.EnumerateArray())
                                {
                                    if (action.ValueKind != JsonValueKind.Object) continue;
                                    string label = JsonText(action, "label", "", 40);
                                    string target = JsonText(action, "target", "", 8192);
                                    string? safe = ResolveWslOpenTarget(target);
                                    if (label.Length == 0 || safe == null) continue;
                                    actionLabel = label;
                                    actionCallback = () => Win32ShellService.Launch(safe);
                                    break;
                                }
                            }
                            // A backlog from while Smart DE was closed goes to history without a burst of banners.
                            Add(app, title, body, actionLabel, actionCallback, banner: age < TimeSpan.FromMinutes(5));
                        }
                        catch (Exception ex) { AppLog.Write($"NotificationService: WSL notification failed: {ex.Message}"); }
                    }
                }

                string openDir = Path.Combine(rootDir, "wsl_open");
                if (Directory.Exists(openDir))
                {
                    foreach (var file in Directory.EnumerateFiles(openDir, "*.json").OrderBy(f => f, StringComparer.Ordinal).Take(5))
                    {
                        if (!TryConsumeJsonFile(file, out string json, out var age)) continue;
                        try
                        {
                            if (age > TimeSpan.FromMinutes(2))
                            {
                                AppLog.Write("NotificationService: ignored a stale wsl_open request.");
                                continue;
                            }
                            using var doc = JsonDocument.Parse(json);
                            string target = JsonText(doc.RootElement, "target", "", 8192);
                            if (target.Length == 0) continue;
                            string? safe = ResolveWslOpenTarget(target);
                            if (safe != null) dispatcher.BeginInvoke(() => Win32ShellService.Launch(safe));
                            else
                            {
                                AppLog.Write($"NotificationService: blocked unsafe wsl_open target '{target}'.");
                                AddToast("WSL", "Open request blocked", $"Smart DE does not open this from WSL: {target}");
                            }
                        }
                        catch (Exception ex) { AppLog.Write($"NotificationService: WSL open request failed: {ex.Message}"); }
                    }
                }
            }
            catch (Exception ex) { AppLog.Write($"NotificationService: WSL poll failed: {ex.Message}"); }
        }

        public static event Action? NotificationsChanged;
        public static event Action<NotificationItem>? ToastAdded;
        public static int UnreadCount { get { lock (_notifLock) return _unread.Count; } }
        public static bool IsFocusMode
        {
            get => _focusMode;
            set
            {
                if (_focusMode == value) return;
                _focusMode = value;
                RaiseChanged();
            }
        }

        private static void RaiseChanged()
        {
            try { NotificationsChanged?.Invoke(); }
            catch (Exception ex) { AppLog.Write($"NotificationService: listener failed: {ex.Message}"); }
        }

        public static IReadOnlyList<NotificationItem> GetNotifications()
        {
            lock (_notifLock) return _notifications.ToList();
        }

        public static void MarkAllRead()
        {
            lock (_notifLock)
            {
                if (_unread.Count == 0) return;
                _unread.Clear();
            }
            RaiseChanged();
        }

        public static void ClearAll()
        {
            lock (_notifLock)
            {
                _notifications.Clear();
                _unread.Clear();
            }
            RaiseChanged();
        }

        public static void RemoveNotification(NotificationItem item)
        {
            lock (_notifLock)
            {
                if (!_notifications.Remove(item)) return;
                _unread.Remove(item);
            }
            RaiseChanged();
        }

        public static void RemoveNotifications(IEnumerable<NotificationItem> items)
        {
            lock (_notifLock)
                foreach (var item in items) { _notifications.Remove(item); _unread.Remove(item); }
            RaiseChanged();
        }

        /// <summary>Runs a notification's action once, whether chosen from the banner or the history.</summary>
        public static void InvokeAction(NotificationItem item)
        {
            Action? action;
            lock (_notifLock) { action = item.ActionCallback; item.ActionCallback = null; }
            if (action == null) return;
            try { action(); }
            catch (Exception ex) { AppLog.Write($"Notification action '{item.ActionLabel}' failed: {ex.Message}"); }
            RaiseChanged();
        }

        private static void Insert(NotificationItem item, bool unread, int index = 0)
        {
            _notifications.Insert(index, item);
            if (unread) _unread.Add(item);
            while (_notifications.Count > MaxNotifications)
            {
                _unread.Remove(_notifications[^1]);
                _notifications.RemoveAt(_notifications.Count - 1);
            }
        }

        private static bool Remember(string sig)
        {
            if (_seenSignatures.Count > 1000) _seenSignatures.Clear();
            return _seenSignatures.Add(sig);
        }

        private static bool RememberRecent(string sig, TimeSpan window)
        {
            long now = Environment.TickCount64;
            if (_recentSignatures.Count > 200)
            {
                foreach (var old in _recentSignatures.Where(kv => now - kv.Value > 60_000).Select(kv => kv.Key).ToList())
                    _recentSignatures.Remove(old);
            }
            if (_recentSignatures.TryGetValue(sig, out long seen) && now - seen < window.TotalMilliseconds)
                return false;
            _recentSignatures[sig] = now;
            return true;
        }

        public static void AddToast(string appName, string title, string body, string? actionLabel = null, Action? actionCallback = null)
            => Add(appName, title, body, actionLabel, actionCallback, banner: true);

        /// <summary>For alerts about focus mode itself, which must show even while others are silenced.</summary>
        public static void AddPriorityToast(string appName, string title, string body, string? actionLabel = null, Action? actionCallback = null)
            => Add(appName, title, body, actionLabel, actionCallback, banner: true, priority: true);

        private static void Add(string appName, string title, string body, string? actionLabel, Action? actionCallback, bool banner, bool priority = false)
        {
            var item = new NotificationItem
            {
                AppName = string.IsNullOrWhiteSpace(appName) ? "Smart DE" : appName,
                Title = title ?? "",
                Body = body ?? "",
                Timestamp = DateTime.Now,
                ActionLabel = actionLabel,
                ActionCallback = actionCallback
            };
            lock (_notifLock)
            {
                // Collapse an identical message repeated within a few seconds.
                if (actionCallback == null && _notifications.Count > 0 && _notifications[0] is var last &&
                    last.ActionLabel == null && last.AppName == item.AppName && last.Title == item.Title && last.Body == item.Body &&
                    (item.Timestamp - last.Timestamp).TotalSeconds < 5)
                {
                    _notifications.RemoveAt(0);
                    _unread.Remove(last);
                }
                // Silenced notifications still count as unread so they can be found later.
                Insert(item, unread: true);
            }
            RaiseChanged();
            if (banner && (priority || !IsFocusMode))
            {
                try { ToastAdded?.Invoke(item); }
                catch (Exception ex) { AppLog.Write($"NotificationService: banner failed: {ex.Message}"); }
            }
        }

        public static void Start()
        {
            _stopped = false;
            LoadFromWindowsDatabase();
            StartLiveToastListener();
        }

        public static void OpenWindowsNotificationCenter()
        {
            const byte VK_LWIN = 0x5B;
            byte key = Environment.OSVersion.Version.Build >= 22000 ? (byte)0x4E /* N */ : (byte)0x41 /* A */;
            const uint KEYEVENTF_KEYUP = 0x0002;
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            keybd_event(key, 0, 0, UIntPtr.Zero);
            keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static readonly Regex ToastXml = new(@"<toast\b(?:(?!<toast\b)[\s\S]){10,4000}?</toast>", RegexOptions.Compiled);

        internal static IEnumerable<string> ReadRecentToastXml(Stream source)
        {
            // Bound memory and keep XML that spans two reads. The longest
            // supported match is 4,014 characters including the tags.
            using var reader = new StreamReader(source, Encoding.UTF8, false, 65536, leaveOpen: true);
            var buffer = new char[65536];
            var recent = new Queue<string>(25);
            string carry = "";
            int read;
            while ((read = reader.ReadBlock(buffer, 0, buffer.Length)) > 0)
            {
                string block = carry + new string(buffer, 0, read);
                foreach (Match match in ToastXml.Matches(block))
                {
                    if (match.Index + match.Length <= carry.Length) continue;
                    if (recent.Count == 25) recent.Dequeue();
                    recent.Enqueue(match.Value);
                }
                carry = block.Length > 4096 ? block[^4096..] : block;
            }
            return recent;
        }

        internal static (string Title, string Body)? ParseToastXml(string xml)
        {
            try
            {
                var texts = XDocument.Parse(xml).Descendants("text")
                    .Where(x => (string?)x.Attribute("placement") != "attribution")
                    .Select(x => x.Value.Trim())
                    .Where(s => s.Length > 0 && !(s.StartsWith('{') && s.EndsWith('}')))
                    .ToList();
                return texts.Count == 0 ? null : (texts[0], string.Join(" — ", texts.Skip(1)));
            }
            catch { return null; }
        }

        public static void LoadFromWindowsDatabase()
        {
            try
            {
                string dbPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft", "Windows", "Notifications", "wpndatabase.db");

                if (!File.Exists(dbPath)) return;

                var matches = new List<string>();
                // The newest notifications often sit only in the write-ahead log.
                foreach (var path in new[] { dbPath, dbPath + "-wal" })
                {
                    try
                    {
                        if (!File.Exists(path)) continue;
                        using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        matches.AddRange(ReadRecentToastXml(src));
                    }
                    catch (IOException) { }
                }
                var stamp = File.GetLastWriteTime(dbPath);
                int added = 0;
                foreach (string xml in matches.TakeLast(25))
                {
                    if (ParseToastXml(xml) is not { } parsed) continue;
                    lock (_notifLock)
                    {
                        if (!Remember($"{parsed.Title}|{parsed.Body}")) continue;
                        // Keep imported history below notifications from this session.
                        int at = _notifications.FindIndex(n => n.AppName == "Windows History");
                        Insert(new NotificationItem
                        {
                            AppName = "Windows History",
                            Title = parsed.Title,
                            Body = parsed.Body,
                            Timestamp = DateTime.MinValue
                        }, unread: false, at < 0 ? _notifications.Count : at);
                        added++;
                    }
                }

                // Historical Windows DB items populate history without inflating the unread badge.
                if (added > 0) RaiseChanged();
            }
            catch (Exception ex) { AppLog.Write($"NotificationService: Windows history load failed: {ex.Message}"); }
        }

        internal static bool IsToastWindow(string cls, string name)
        {
            if (cls != "Windows.UI.Core.CoreWindow") return false;
            // The notification center lists many old items and is not a new toast.
            if (name.Contains("center", StringComparison.OrdinalIgnoreCase) || name.Contains("centre", StringComparison.OrdinalIgnoreCase)) return false;
            return name.Contains("notification", StringComparison.OrdinalIgnoreCase) ||
                   name.Contains("toast", StringComparison.OrdinalIgnoreCase);
        }

        internal static string ToastSignature(int hwnd, string title, string body) =>
            $"hwnd|{hwnd}|{title.Length}|{title}|{body}";

        private static void StartLiveToastListener()
        {
            lock (_listenerLock)
            {
                if (_listenerStarted || _stopped) return;
                try
                {
                    AutomationEventHandler handler = (sender, _) =>
                    {
                        try
                        {
                            if (_stopped || sender is not AutomationElement el) return;
                            if (!IsToastWindow(el.Current.ClassName ?? "", el.Current.Name ?? "")) return;

                            var lines = new List<string>();
                            var snapshot = new CacheRequest();
                            snapshot.Add(AutomationElement.NameProperty);
                            // Toast content is often filled in just after the window opens.
                            for (int attempt = 0; attempt < 3 && lines.Count == 0; attempt++)
                            {
                                if (attempt > 0) System.Threading.Thread.Sleep(250);
                                if (_stopped) return;
                                AutomationElementCollection textEls;
                                using (snapshot.Activate())
                                    textEls = el.FindAll(TreeScope.Descendants,
                                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
                                foreach (AutomationElement te in textEls)
                                {
                                    string t = te.Cached.Name?.Trim() ?? "";
                                    if (t.Length > 0 && !lines.Contains(t)) lines.Add(t);
                                }
                            }
                            if (lines.Count == 0) return;

                            string title = lines[0];
                            string body = string.Join(" — ", lines.Skip(1));
                            int toastHwnd = 0;
                            try { toastHwnd = el.Current.NativeWindowHandle; } catch { }
                            lock (_notifLock)
                            {
                                // The same toast window can be reported again after its text finishes loading.
                                if (toastHwnd != 0)
                                {
                                    if (!RememberRecent(ToastSignature(toastHwnd, title, body), TimeSpan.FromSeconds(20))) return;
                                }
                                else if (!Remember($"{title}|{body}|{DateTime.Now:yyyyMMddHHmmss}")) return;
                                Remember($"{title}|{body}"); // so the database import does not repeat it
                                Insert(new NotificationItem
                                {
                                    AppName = "Windows Toast",
                                    Title = title,
                                    Body = body,
                                    Timestamp = DateTime.Now
                                }, unread: true);
                            }
                            RaiseChanged();
                        }
                        catch (ElementNotAvailableException) { /* Window dismissed before capture. */ }
                        catch (COMException ex) when (ex.HResult == unchecked((int)0x80040201)) { /* UIA_E_ELEMENTNOTAVAILABLE */ }
                        catch (Exception ex) { AppLog.Write($"NotificationService: toast read failed: {ex.Message}"); }
                    };
                    Automation.AddAutomationEventHandler(
                        WindowPattern.WindowOpenedEvent,
                        AutomationElement.RootElement,
                        TreeScope.Children,
                        handler);
                    _uiaWindowOpenedHandler = handler;
                    _listenerStarted = true;
                }
                catch (Exception ex)
                {
                    AppLog.Write($"NotificationService: live toast listener failed: {ex.Message}");
                    _uiaWindowOpenedHandler = null;
                    _listenerStarted = false;
                    _ = Task.Delay(3000).ContinueWith(_ =>
                    {
                        if (!_stopped) StartLiveToastListener();
                    });
                }
            }
        }
    }
}
