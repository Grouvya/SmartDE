using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using GrouvyaDesktop.Models;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    public static class TrayIconService
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr pszPath);

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> KnownFolderCache = new(StringComparer.OrdinalIgnoreCase);

        public static List<TrayAppItem> GetActiveTrayIcons()
        {
            var result = new List<TrayAppItem>();
            var candidates = new List<(string ExePath, string FileNameNoExt, string Tooltip, bool IsPromoted, byte[]? Snapshot)>();

            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
                if (root == null) return result;

                var seenExe = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var subName in root.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = root.OpenSubKey(subName);
                        if (sub == null) continue;

                        string? rawExe = sub.GetValue("ExecutablePath")?.ToString();
                        if (string.IsNullOrWhiteSpace(rawExe)) continue;

                        string exePath = ResolveKnownFolderPath(rawExe);
                        string fileNameNoExt = Path.GetFileNameWithoutExtension(exePath);
                        if (string.IsNullOrWhiteSpace(fileNameNoExt)) continue;

                        if (fileNameNoExt.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
                            fileNameNoExt.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (!seenExe.Add(exePath)) continue;

                        string tooltip = sub.GetValue("InitialTooltip")?.ToString()?.Trim() ?? "";
                        if (string.IsNullOrWhiteSpace(tooltip)) tooltip = fileNameNoExt;
                        bool promoted = sub.GetValue("IsPromoted") is int iv && iv == 1;
                        byte[]? snapshot = sub.GetValue("IconSnapshot") as byte[];

                        candidates.Add((exePath, fileNameNoExt, tooltip, promoted, snapshot));
                    }
                    catch { }
                }
            }
            catch { return result; }

            if (candidates.Count == 0) return result;

            var candidateNames = new HashSet<string>(candidates.Select(c => c.FileNameNoExt), StringComparer.OrdinalIgnoreCase);
            var runningByName = new Dictionary<string, (int Pid, IntPtr Hwnd, string ProcessName)>(StringComparer.OrdinalIgnoreCase);
            var allProcs = Process.GetProcesses();
            try
            {
                foreach (var p in allProcs)
                {
                    try
                    {
                        if (!candidateNames.Contains(p.ProcessName)) continue;
                        IntPtr mh = IntPtr.Zero;
                        try { mh = p.MainWindowHandle; } catch { }
                        if (!runningByName.TryGetValue(p.ProcessName, out var existing) ||
                            (existing.Hwnd == IntPtr.Zero && mh != IntPtr.Zero))
                        {
                            runningByName[p.ProcessName] = (p.Id, mh, p.ProcessName);
                        }
                    }
                    catch { }
                }

                foreach (var c in candidates)
                {
                    try
                    {
                        if (!runningByName.TryGetValue(c.FileNameNoExt, out var matched)) continue;
                        var icon = IconHelper.GetIconForPath(c.ExePath) ?? DecodeSnapshotIcon(c.Snapshot);
                        result.Add(new TrayAppItem
                        {
                            Name = c.FileNameNoExt,
                            Tooltip = c.Tooltip,
                            ProcessName = matched.ProcessName,
                            ExecutablePath = c.ExePath,
                            IsPromoted = c.IsPromoted,
                            ProcessId = matched.Pid,
                            Hwnd = matched.Hwnd,
                            Icon = icon
                        });
                    }
                    catch { }
                }
            }
            finally
            {
                foreach (var p in allProcs)
                {
                    try { p.Dispose(); } catch { }
                }
            }

            return result
                .OrderByDescending(t => t.IsPromoted)
                .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static System.Windows.Media.ImageSource? DecodeSnapshotIcon(byte[]? pngBytes)
        {
            if (pngBytes == null || pngBytes.Length < 16) return null;
            try
            {
                using var ms = new MemoryStream(pngBytes);
                var bi = new System.Windows.Media.Imaging.BitmapImage();
                bi.BeginInit();
                bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        private static string ResolveKnownFolderPath(string path)
        {
            if (!path.StartsWith("{")) return path;
            int endBrace = path.IndexOf('}');
            if (endBrace <= 1) return path;

            string guidStr = path.Substring(1, endBrace - 1);
            string rest = path.Substring(endBrace + 1).TrimStart('\\');

            if (!KnownFolderCache.TryGetValue(guidStr, out string? baseFolder))
            {
                baseFolder = "";
                if (Guid.TryParse(guidStr, out Guid g))
                {
                    if (SHGetKnownFolderPath(ref g, 0, IntPtr.Zero, out IntPtr pPath) == 0 && pPath != IntPtr.Zero)
                    {
                        baseFolder = Marshal.PtrToStringUni(pPath) ?? "";
                        Marshal.FreeCoTaskMem(pPath);
                    }
                }
                KnownFolderCache[guidStr] = baseFolder;
            }

            return string.IsNullOrEmpty(baseFolder) ? path : Path.Combine(baseFolder, rest);
        }
    }
}
