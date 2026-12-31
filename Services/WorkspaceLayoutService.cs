using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services;

internal static class WorkspaceLayoutService
{
    private static int _restoring;

    // Every Store app window shares this host process, so only the title identifies it.
    private static bool IsSharedHost(SnapshotWindowEntry entry) =>
        string.Equals(entry.ProcessName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Path.GetFileName(entry.ExecutablePath ?? ""), "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

    internal static bool Matches(SnapshotWindowEntry entry, RunningWindowInfo window)
    {
        if (!string.IsNullOrEmpty(entry.Title) && IsSharedHost(entry) && entry.Title != window.Title) return false;
        if (!string.IsNullOrWhiteSpace(entry.ExecutablePath) && !string.IsNullOrWhiteSpace(window.ExecutablePath))
            return string.Equals(entry.ExecutablePath, window.ExecutablePath, StringComparison.OrdinalIgnoreCase) ||
                   (string.Equals(Path.GetFileName(entry.ExecutablePath), Path.GetFileName(window.ExecutablePath), StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(Win32ShellService.FindUpdatedVersionPath(entry.ExecutablePath), window.ExecutablePath, StringComparison.OrdinalIgnoreCase));
        return !string.IsNullOrWhiteSpace(entry.ProcessName) &&
            string.Equals(entry.ProcessName, window.ProcessName, StringComparison.OrdinalIgnoreCase);
    }

    internal static RunningWindowInfo? TakeMatch(SnapshotWindowEntry entry, List<RunningWindowInfo> windows)
    {
        var match = (string.IsNullOrEmpty(entry.Title) ? null : windows.FirstOrDefault(w => w.Title == entry.Title && Matches(entry, w)))
            ?? windows.FirstOrDefault(w => !string.IsNullOrEmpty(entry.ExecutablePath) &&
            string.Equals(w.ExecutablePath, entry.ExecutablePath, StringComparison.OrdinalIgnoreCase) && Matches(entry, w))
            ?? windows.FirstOrDefault(w => Matches(entry, w));
        if (match != null) windows.RemoveAll(w => w.Hwnd == match.Hwnd);
        return match;
    }

    /// <summary>Moves a window saved on a since-disconnected monitor onto the first screen.</summary>
    internal static System.Drawing.Rectangle KeepOnScreen(System.Drawing.Rectangle rect, System.Drawing.Rectangle[] screens)
    {
        if (screens.Length == 0) return rect;
        var titleBar = new System.Drawing.Rectangle(rect.X, rect.Y, rect.Width, Math.Min(40, rect.Height));
        if (screens.Any(s => System.Drawing.Rectangle.Intersect(s, titleBar) is { Width: >= 80, Height: >= 10 })) return rect;
        var target = screens[0];
        int w = Math.Min(rect.Width, target.Width), h = Math.Min(rect.Height, target.Height);
        return new System.Drawing.Rectangle(target.X + (target.Width - w) / 2, target.Y + (target.Height - h) / 2, w, h);
    }

    internal static async Task RestoreAsync(WorkspaceSnapshot snapshot)
    {
        if (Interlocked.Exchange(ref _restoring, 1) != 0) return;
        try
        {
            var entries = snapshot.Windows.ToArray();
            int restored = await Task.Run(async () =>
            {
                var used = new HashSet<IntPtr>();
                var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var open = Win32ShellService.GetOpenWindows(includeIcons: false);
                // Claim exact title matches first so another entry can't take that window.
                var claimed = new Dictionary<SnapshotWindowEntry, RunningWindowInfo>(ReferenceEqualityComparer.Instance);
                foreach (var entry in entries)
                {
                    if (string.IsNullOrEmpty(entry.Title)) continue;
                    var exact = open.FirstOrDefault(w => w.Title == entry.Title && Matches(entry, w));
                    if (exact == null) continue;
                    claimed[entry] = exact;
                    used.Add(exact.Hwnd);
                    open.Remove(exact);
                }
                foreach (var entry in entries)
                {
                    if (App.IsShuttingDown) break;
                    // Older versions saved Windows' minimized placeholder rectangle.
                    if (entry.Width <= 0 || entry.Height <= 0 || (entry.X == -32000 && entry.Y == -32000)) continue;
                    var match = claimed.GetValueOrDefault(entry) ?? TakeMatch(entry, open);
                    if (match == null && !IsSharedHost(entry) && Path.IsPathFullyQualified(entry.ExecutablePath) &&
                        attempted.Add(entry.ExecutablePath) &&
                        (File.Exists(entry.ExecutablePath) || Win32ShellService.FindUpdatedVersionPath(entry.ExecutablePath) != null))
                    {
                        Win32ShellService.Launch(entry.ExecutablePath);
                        for (int i = 0; i < 32 && match == null; i++)
                        {
                            await Task.Delay(250);
                            if (App.IsShuttingDown) return used.Count;
                            open = Win32ShellService.GetOpenWindows(includeIcons: false);
                            open.RemoveAll(w => used.Contains(w.Hwnd));
                            match = TakeMatch(entry, open);
                        }
                    }
                    if (match == null) continue;
                    if (!Win32ShellService.IsUserFacingWindow(match.Hwnd, match.ProcessId) ||
                        Win32ShellService.IsWindowHung(match.Hwnd)) { used.Remove(match.Hwnd); continue; }
                    used.Add(match.Hwnd);
                    var rect = KeepOnScreen(new System.Drawing.Rectangle(entry.X, entry.Y, entry.Width, entry.Height),
                        System.Windows.Forms.Screen.AllScreens.Select(s => s.WorkingArea).ToArray());
                    if (entry.IsMaximized)
                    {
                        if (System.Windows.Forms.Screen.FromHandle(match.Hwnd).Bounds.IntersectsWith(rect) && match.IsMaximized) continue;
                        Win32ShellService.PlaceVisibleFrame(match.Hwnd, rect.X, rect.Y, rect.Width, rect.Height, animate: false);
                        Win32ShellService.MaximizeWindow(match.Hwnd);
                        continue;
                    }
                    Win32ShellService.MoveResizeWindow(match.Hwnd, rect.X, rect.Y, rect.Width, rect.Height);
                }
                return used.Count;
            });
            if (!App.IsShuttingDown && restored < entries.Length)
                NotificationService.AddToast("Workspace", "Layout partially restored",
                    $"Matched {restored} of {entries.Length} windows. Some apps may need another window opened manually.");
        }
        catch (Exception ex)
        {
            AppLog.Write($"Layout restore failed: {ex.GetType().Name}");
            if (!App.IsShuttingDown) NotificationService.AddToast("Workspace", "Layout restore failed", ex.Message);
        }
        finally { Interlocked.Exchange(ref _restoring, 0); }
    }
}
