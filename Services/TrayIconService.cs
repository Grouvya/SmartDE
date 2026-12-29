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
        private sealed record RunningTrayProcess(int ProcessId, IntPtr Hwnd, string ProcessName, string ExecutablePath, long StartTimeUtcTicks);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr pszPath);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, System.Text.StringBuilder lpExeName, ref uint lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(IntPtr hProcess, out long lpCreationTime, out long lpExitTime, out long lpKernelTime, out long lpUserTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        internal static (string? ExePath, long StartUtcTicks) QueryProcessPathAndStartTime(Process p)
        {
            string? path = null;
            long startTicks = 0;
            try { path = p.MainModule?.FileName; } catch { }
            try { startTicks = p.StartTime.ToUniversalTime().Ticks; } catch { }

            if (!string.IsNullOrWhiteSpace(path) && startTicks > 0)
                return (path, startTicks);

            // Fallback for elevated processes when Smart DE runs unelevated
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
            if (hProc != IntPtr.Zero)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(path))
                    {
                        var sb = new System.Text.StringBuilder(1024);
                        uint size = (uint)sb.Capacity;
                        if (QueryFullProcessImageName(hProc, 0, sb, ref size) && size > 0)
                            path = sb.ToString();
                    }
                    if (startTicks <= 0 && GetProcessTimes(hProc, out long creationFileTime, out _, out _, out _))
                    {
                        try { startTicks = DateTime.FromFileTimeUtc(creationFileTime).Ticks; } catch { }
                    }
                }
                finally
                {
                    CloseHandle(hProc);
                }
            }
            return (path, startTicks);
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> KnownFolderCache = new(StringComparer.OrdinalIgnoreCase);

        public static List<TrayAppItem> GetActiveTrayIcons()
        {
            var result = new List<TrayAppItem>();
            var candidates = new List<(string RegistryId, string ExePath, string FileNameNoExt, string Tooltip, bool IsPromoted, byte[]? Snapshot)>();

            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
                if (root == null) return result;

                foreach (var subName in root.GetSubKeyNames())
                {
                    try
                    {
                        using var sub = root.OpenSubKey(subName);
                        if (sub == null) continue;

                        string? rawExe = sub.GetValue("ExecutablePath")?.ToString();
                        if (string.IsNullOrWhiteSpace(rawExe)) continue;

                        string exePath = Environment.ExpandEnvironmentVariables(ResolveKnownFolderPath(rawExe).Trim().Trim('"'));
                        string fileNameNoExt = Path.GetFileNameWithoutExtension(exePath);
                        if (string.IsNullOrWhiteSpace(fileNameNoExt)) continue;

                        if (fileNameNoExt.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
                            fileNameNoExt.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string tooltip = sub.GetValue("InitialTooltip")?.ToString()?.Trim() ?? "";
                        if (string.IsNullOrWhiteSpace(tooltip)) tooltip = fileNameNoExt;
                        if (candidates.Any(c => c.ExePath.Equals(exePath, StringComparison.OrdinalIgnoreCase) &&
                                                c.Tooltip.Equals(tooltip, StringComparison.OrdinalIgnoreCase))) continue;
                        bool promoted = sub.GetValue("IsPromoted") is int iv && iv == 1;
                        byte[]? snapshot = sub.GetValue("IconSnapshot") as byte[];

                        candidates.Add((subName, exePath, fileNameNoExt, tooltip, promoted, snapshot));
                    }
                    catch (Exception ex) { LogDiscoveryFailure("registry entry", ex); }
                }
            }
            catch (Exception ex) { LogDiscoveryFailure("registry read", ex); return result; }

            if (candidates.Count == 0) return result;

            var candidateNames = new HashSet<string>(candidates.Select(c => c.FileNameNoExt), StringComparer.OrdinalIgnoreCase);
            var runningProcesses = new List<RunningTrayProcess>();
            Process[] allProcs;
            try { allProcs = Process.GetProcesses(); }
            catch (Exception ex) { LogDiscoveryFailure("process enumeration", ex); return result; }
            try
            {
                foreach (var p in allProcs)
                {
                    try
                    {
                        if (!candidateNames.Contains(p.ProcessName)) continue;
                        IntPtr mh = IntPtr.Zero;
                        try
                        {
                            mh = p.MainWindowHandle;
                            if (!Win32ShellService.IsUserFacingWindow(mh, (uint)p.Id)) mh = IntPtr.Zero;
                        }
                        catch { }
                        var (actualPath, startTicks) = QueryProcessPathAndStartTime(p);
                        if (string.IsNullOrWhiteSpace(actualPath)) continue;
                        if (startTicks <= 0) startTicks = 1;
                        runningProcesses.Add(new RunningTrayProcess(
                            p.Id, mh, p.ProcessName, Path.GetFullPath(actualPath), startTicks));
                    }
                    catch { }
                }

                foreach (var c in candidates)
                {
                    try
                    {
                        if (string.IsNullOrWhiteSpace(c.ExePath) || c.ExePath.StartsWith("{", StringComparison.Ordinal))
                            continue;
                        string expectedPath = Path.GetFullPath(c.ExePath);
                        // Prefer processes with a visible/minimized app window, then earliest-started
                        // (the parent/main process of Electron/Chrome/Discord/Steam rather than a renderer/GPU child).
                        var matched = runningProcesses
                            .Where(p => p.ProcessName.Equals(c.FileNameNoExt, StringComparison.OrdinalIgnoreCase) &&
                                        p.ExecutablePath.Equals(expectedPath, StringComparison.OrdinalIgnoreCase))
                            .OrderByDescending(p => p.Hwnd != IntPtr.Zero)
                            .ThenBy(p => p.StartTimeUtcTicks)
                            .FirstOrDefault();
                        if (matched == null) continue;
                        var icon = IconHelper.GetIconForPath(c.ExePath) ?? DecodeSnapshotIcon(c.Snapshot);
                        result.Add(new TrayAppItem
                        {
                            RegistryId = c.RegistryId,
                            Name = c.FileNameNoExt,
                            Tooltip = c.Tooltip,
                            ProcessName = matched.ProcessName,
                            ExecutablePath = c.ExePath,
                            IsPromoted = c.IsPromoted,
                            ProcessId = matched.ProcessId,
                            ProcessStartTimeUtcTicks = matched.StartTimeUtcTicks,
                            Hwnd = matched.Hwnd,
                            Icon = icon
                        });
                    }
                    catch (Exception ex) { LogDiscoveryFailure("process match", ex); }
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
                .ThenBy(t => t.Tooltip, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> LastDiscoveryLogUtc = new();
        private static void LogDiscoveryFailure(string stage, Exception ex)
        {
            DateTime now = DateTime.UtcNow;
            DateTime last = LastDiscoveryLogUtc.GetOrAdd(stage, DateTime.MinValue);
            if (now - last < TimeSpan.FromSeconds(30) || !LastDiscoveryLogUtc.TryUpdate(stage, now, last)) return;
            AppLog.Write($"Tray discovery {stage} failed: {ex.GetType().Name}: {ex.Message}");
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
                return ColorfulIconHelper.ToMonochromeOrTrack(bi);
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
