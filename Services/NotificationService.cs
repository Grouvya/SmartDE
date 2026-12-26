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

        private static readonly List<NotificationItem> _notifications = new();
        private static readonly HashSet<string> _seenSignatures = new();
        private static bool _listenerStarted = false;

        public static event Action? NotificationsChanged;
        public static int UnreadCount { get; private set; }
        public static bool IsFocusMode { get; set; } = false;

        public static IReadOnlyList<NotificationItem> GetNotifications() => _notifications.ToList();

        public static void MarkAllRead()
        {
            UnreadCount = 0;
            NotificationsChanged?.Invoke();
        }

        public static void ClearAll()
        {
            _notifications.Clear();
            UnreadCount = 0;
            NotificationsChanged?.Invoke();
        }

        public static void RemoveNotification(NotificationItem item)
        {
            _notifications.Remove(item);
            NotificationsChanged?.Invoke();
        }

        public static void AddToast(string appName, string title, string body)
        {
            _notifications.Insert(0, new NotificationItem
            {
                AppName = appName,
                Title = title,
                Body = body,
                Timestamp = DateTime.Now
            });
            if (!IsFocusMode) UnreadCount++;
            NotificationsChanged?.Invoke();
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

        public static void LoadFromWindowsDatabase()
        {
            try
            {
                string dbPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Microsoft", "Windows", "Notifications", "wpndatabase.db");

                if (!File.Exists(dbPath)) return;

                string tmp = Path.Combine(Path.GetTempPath(), $"grouvya_wpn_{Environment.ProcessId}.db");
                using (var src = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    src.CopyTo(dst);
                }

                byte[] bytes = File.ReadAllBytes(tmp);
                try { File.Delete(tmp); } catch { }

                string rawText = Encoding.UTF8.GetString(bytes);
                var matches = Regex.Matches(rawText, @"<toast\b[\s\S]{10,4000}?</toast>");
                int added = 0;
                foreach (Match m in matches.Cast<Match>().Reverse().Take(25))
                {
                    try
                    {
                        var doc = XDocument.Parse(m.Value);
                        var texts = doc.Descendants("text")
                            .Select(x => x.Value.Trim())
                            .Where(s => !string.IsNullOrWhiteSpace(s))
                            .ToList();
                        if (texts.Count == 0) continue;

                        string title = texts[0];
                        string body = texts.Count > 1 ? string.Join(" — ", texts.Skip(1)) : "";
                        string sig = $"{title}|{body}";
                        if (_seenSignatures.Add(sig))
                        {
                            _notifications.Add(new NotificationItem
                            {
                                AppName = "Windows Notification",
                                Title = title,
                                Body = body,
                                Timestamp = DateTime.Now
                            });
                            added++;
                        }
                    }
                    catch { }
                }

                if (added > 0)
                {
                    UnreadCount = Math.Min(99, _notifications.Count);
                    NotificationsChanged?.Invoke();
                }
            }
            catch { }
        }

        private static void StartLiveToastListener()
        {
            if (_listenerStarted) return;
            _listenerStarted = true;
            try
            {
                Automation.AddAutomationEventHandler(
                    WindowPattern.WindowOpenedEvent,
                    AutomationElement.RootElement,
                    TreeScope.Children,
                    (sender, _) =>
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
                                    if (_seenSignatures.Add(sig))
                                    {
                                        _notifications.Insert(0, new NotificationItem
                                        {
                                            AppName = "Windows Toast",
                                            Title = title,
                                            Body = body,
                                            Timestamp = DateTime.Now
                                        });
                                        if (!IsFocusMode) UnreadCount++;
                                        NotificationsChanged?.Invoke();
                                    }
                                }
                            }
                        }
                        catch { }
                    });
            }
            catch { }
        }
    }
}
