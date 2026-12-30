using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using System.Xml.Linq;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    public static class NotificationService
    {
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private static readonly object _notifLock = new();
        private static readonly List<NotificationItem> _notifications = new();
        private static readonly HashSet<string> _seenSignatures = new();
        private static bool _listenerStarted = false;
        private static AutomationEventHandler? _uiaWindowOpenedHandler;
        private static System.Windows.Threading.DispatcherTimer? _wslBridgeTimer;

        public static void StartWslNotificationBridge()
        {
            if (_wslBridgeTimer != null) return;
            _wslBridgeTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(2)
            };
            _wslBridgeTimer.Tick += (_, _) => PollWslNotifications();
            _wslBridgeTimer.Start();
        }

        public static void Stop()
        {
            try { _wslBridgeTimer?.Stop(); } catch { }
            _wslBridgeTimer = null;
            if (_uiaWindowOpenedHandler != null)
            {
                try
                {
                    Automation.RemoveAutomationEventHandler(
                        WindowPattern.WindowOpenedEvent,
                        AutomationElement.RootElement,
                        _uiaWindowOpenedHandler);
                }
                catch { }
                _uiaWindowOpenedHandler = null;
                _listenerStarted = false;
            }
        }

        private static readonly HashSet<string> BlockedWslOpenExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".com", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
            ".msi", ".msp", ".msu", ".scr", ".pif", ".hta", ".cpl", ".msc", ".reg", ".lnk", ".url",
            ".jar", ".dll", ".ocx", ".sys", ".drv", ".inf", ".appref-ms", ".application", ".gadget", ".chm"
        };

        private static bool IsSafeWslOpenTarget(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return false;
            string trimmed = target.Trim();

            if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            {
                if (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
                    uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ||
                    uri.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase))
                    return true;

                if (uri.IsFile && !uri.IsUnc)
                {
                    trimmed = uri.LocalPath;
                }
                else
                {
                    return false;
                }
            }

            // Reject UNC paths (\\server\share) and non-rooted relative command strings
            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathRooted(trimmed))
                return false;

            if (Directory.Exists(trimmed)) return true;
            if (!File.Exists(trimmed)) return false;

            string ext = Path.GetExtension(trimmed);
            if (string.IsNullOrEmpty(ext)) return true;
            return !BlockedWslOpenExtensions.Contains(ext);
        }

        private static bool TryConsumeJsonFile(string file, out string json)
        {
            json = "";
            try
            {
                json = File.ReadAllText(file);
                if (string.IsNullOrWhiteSpace(json))
                {
                    // Drop empty stale files older than 5s; otherwise retry next tick in case WSL is mid-write
                    if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).TotalSeconds > 5)
                        try { File.Delete(file); } catch { }
                    return false;
                }
                using (System.Text.Json.JsonDocument.Parse(json)) { }
                File.Delete(file);
                return true;
            }
            catch (System.Text.Json.JsonException)
            {
                if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).TotalSeconds > 5)
                    try { File.Delete(file); } catch { }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static void PollWslNotifications()
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GrouvyaDesktop", "wsl_notifications");
                if (Directory.Exists(dir))
                {
                    foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
                    {
                        if (!TryConsumeJsonFile(file, out string json)) continue;
                        try
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(json);
                            var root = doc.RootElement;
                            string app = root.TryGetProperty("app", out var a) ? a.GetString() ?? "WSL Linux" : "WSL Linux";
                            string title = root.TryGetProperty("title", out var t) ? t.GetString() ?? "Notification" : "Notification";
                            string body = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
                            AddToast(app, title, body);
                        }
                        catch { }
                    }
                }

                string openDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GrouvyaDesktop", "wsl_open");
                if (Directory.Exists(openDir))
                {
                    foreach (var file in Directory.EnumerateFiles(openDir, "*.json"))
                    {
                        if (!TryConsumeJsonFile(file, out string json)) continue;
                        try
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(json);
                            if (doc.RootElement.TryGetProperty("target", out var t))
                            {
                                string? target = t.GetString();
                                if (!string.IsNullOrWhiteSpace(target) && IsSafeWslOpenTarget(target))
                                    Win32ShellService.Launch(target);
                                else if (!string.IsNullOrWhiteSpace(target))
                                    AppLog.Write($"NotificationService: blocked unsafe wsl_open target '{target}'.");
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        public static event Action? NotificationsChanged;
        public static event Action<NotificationItem>? ToastAdded;
        public static int UnreadCount { get; private set; }
        public static bool IsFocusMode { get; set; } = false;

        public static IReadOnlyList<NotificationItem> GetNotifications()
        {
            lock (_notifLock) return _notifications.ToList();
        }

        public static void MarkAllRead()
        {
            lock (_notifLock) UnreadCount = 0;
            NotificationsChanged?.Invoke();
        }

        public static void ClearAll()
        {
            lock (_notifLock)
            {
                _notifications.Clear();
                UnreadCount = 0;
            }
            NotificationsChanged?.Invoke();
        }

        public static void RemoveNotification(NotificationItem item)
        {
            lock (_notifLock) _notifications.Remove(item);
            NotificationsChanged?.Invoke();
        }

        public static void AddToast(string appName, string title, string body, string? actionLabel = null, Action? actionCallback = null)
        {
            var item = new NotificationItem
            {
                AppName = appName,
                Title = title,
                Body = body,
                Timestamp = DateTime.Now,
                ActionLabel = actionLabel,
                ActionCallback = actionCallback
            };
            lock (_notifLock)
            {
                _notifications.Insert(0, item);
                if (_notifications.Count > 200) _notifications.RemoveRange(200, _notifications.Count - 200);
                if (!IsFocusMode) UnreadCount++;
            }
            NotificationsChanged?.Invoke();
            if (!IsFocusMode) ToastAdded?.Invoke(item);
        }

        public static void Start()
        {
            LoadFromWindowsDatabase();
            StartLiveToastListener();
        }

        public static void OpenWindowsNotificationCenter()
        {
            const byte VK_LWIN = 0x5B;
            const byte VK_N = 0x4E;
            const uint KEYEVENTF_KEYUP = 0x0002;
            keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
            keybd_event(VK_N, 0, 0, UIntPtr.Zero);
            keybd_event(VK_N, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static IEnumerable<string> ReadRecentToastXml(Stream source)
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
                foreach (Match match in Regex.Matches(block, @"<toast\b[\s\S]{10,4000}?</toast>"))
                {
                    if (match.Index + match.Length <= carry.Length) continue;
                    if (recent.Count == 25) recent.Dequeue();
                    recent.Enqueue(match.Value);
                }
                carry = block.Length > 4096 ? block[^4096..] : block;
            }
            return recent;
        }

        public static void LoadFromWindowsDatabase()
        {
            try
            {
                string dbPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft", "Windows", "Notifications", "wpndatabase.db");

                if (!File.Exists(dbPath)) return;

                IEnumerable<string> matches;
                using (var src = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    matches = ReadRecentToastXml(src);
                int added = 0;
                foreach (string xml in matches)
                {
                    try
                    {
                        var doc = XDocument.Parse(xml);
                        var texts = doc.Descendants("text")
                            .Select(x => x.Value.Trim())
                            .Where(s => !string.IsNullOrWhiteSpace(s))
                            .ToList();
                        if (texts.Count == 0) continue;

                        string title = texts[0];
                        string body = texts.Count > 1 ? string.Join(" — ", texts.Skip(1)) : "";
                        string sig = $"{title}|{body}";
                        lock (_notifLock)
                        {
                            if (_seenSignatures.Count > 1000) _seenSignatures.Clear();
                            if (_seenSignatures.Add(sig))
                            {
                                _notifications.Insert(0, new NotificationItem
                                {
                                    AppName = "Windows History",
                                    Title = title,
                                    Body = body,
                                    Timestamp = File.GetLastWriteTime(dbPath)
                                });
                                if (_notifications.Count > 200)
                                    _notifications.RemoveRange(200, _notifications.Count - 200);
                                added++;
                            }
                        }
                    }
                    catch { }
                }

                if (added > 0)
                {
                    // Historical Windows DB items should populate history without inflating unread badge count
                    NotificationsChanged?.Invoke();
                }
            }
            catch { }
        }

        private static void StartLiveToastListener()
        {
            if (_listenerStarted) return;
            try
            {
                _uiaWindowOpenedHandler = (sender, _) =>
                {
                    try
                    {
                        if (sender is not AutomationElement el) return;
                        string cls = el.Current.ClassName ?? "";
                        string name = el.Current.Name ?? "";
                        if (cls == "Windows.UI.Core.CoreWindow" &&
                            (name.Contains("notification", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("toast", StringComparison.OrdinalIgnoreCase)))
                        {
                            var textEls = el.FindAll(TreeScope.Descendants,
                                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
                            var lines = new List<string>();
                            foreach (AutomationElement te in textEls)
                            {
                                string t = te.Current.Name?.Trim() ?? "";
                                if (!string.IsNullOrWhiteSpace(t)) lines.Add(t);
                            }

                            if (lines.Count > 0)
                            {
                                string title = lines[0];
                                string body = lines.Count > 1 ? string.Join(" — ", lines.Skip(1)) : "";
                                string sig = $"{title}|{body}|{DateTime.Now:HHmm}";
                                bool inserted = false;
                                lock (_notifLock)
                                {
                                    if (_seenSignatures.Count > 1000) _seenSignatures.Clear();
                                    if (_seenSignatures.Add(sig))
                                    {
                                        _notifications.Insert(0, new NotificationItem
                                        {
                                            AppName = "Windows Toast",
                                            Title = title,
                                            Body = body,
                                            Timestamp = DateTime.Now
                                        });
                                        if (_notifications.Count > 200)
                                            _notifications.RemoveRange(200, _notifications.Count - 200);
                                        if (!IsFocusMode) UnreadCount++;
                                        inserted = true;
                                    }
                                }
                                if (inserted) NotificationsChanged?.Invoke();
                            }
                        }
                    }
                    catch { }
                };
                Automation.AddAutomationEventHandler(
                    WindowPattern.WindowOpenedEvent,
                    AutomationElement.RootElement,
                    TreeScope.Children,
                    _uiaWindowOpenedHandler);
                _listenerStarted = true;
            }
            catch
            {
                _uiaWindowOpenedHandler = null;
                _listenerStarted = false;
            }
        }
    }
}
