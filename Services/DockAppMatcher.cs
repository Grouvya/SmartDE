using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services;

/// <summary>Decides which dock pin owns a running window, and resolves pin icons.</summary>
internal static class DockAppMatcher
{
    private const string AppsFolder = @"shell:AppsFolder\";
    private const string SettingsAumid = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";
    private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;
    private static readonly Regex ProcessStart = new(
        """(?i)(?:^|\s)--process[-]?start(?:=|\s+)(?:"(?<quoted>[^"]+)"|(?<bare>[^\s]+))""", RegexOptions.Compiled);

    internal static bool SamePin(PinnedApp? pin, string path, string? args) =>
        pin != null && Ci.Equals(pin.ExecutablePath, path) &&
        string.Equals((pin.Arguments ?? "").Trim(), (args ?? "").Trim(), StringComparison.Ordinal);

    internal static string PinId(string path, string? args) =>
        string.IsNullOrWhiteSpace(args) ? path : path + "\n" + args.Trim();

    internal static bool IsFrameHost(RunningWindowInfo w) => Ci.Equals(w.ProcessName, "ApplicationFrameHost");

    private static bool IsSharedHost(string name) => name.ToLowerInvariant() is
        "applicationframehost" or "wsl" or "wslg" or "msrdc" or "javaw" or "java" or "rundll32" or "mmc" or "dllhost";

    /// <summary>False for targets that can never be relaunched from a pin.</summary>
    internal static bool CanPin(DockItemViewModel item)
    {
        if (item.IsPinned) return true;
        string path = item.ExecutablePath ?? "";
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        return Path.GetFileNameWithoutExtension(path).ToLowerInvariant() is not
            ("applicationframehost" or "msrdc" or "wslg" or "consent" or "credentialuibroker" or "dllhost");
    }

    /// <summary>True when the item can take a dropped file as a command-line argument.</summary>
    internal static bool AcceptsFileDrop(DockItemViewModel item)
    {
        string path = item.ExecutablePath ?? "";
        if (string.IsNullOrWhiteSpace(path) || !CanPin(item)) return false;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".exe" or ".lnk" or ".bat" or ".cmd" or ".com")) return false;
        if (path.Contains("://", StringComparison.Ordinal) || path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return false;
        string name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        // These launchers need their own arguments; replacing them opens the wrong thing.
        if (!string.IsNullOrWhiteSpace(item.Arguments) && (IsSharedHost(name) || name is "update" or "explorer" ||
            item.Arguments.Contains("--app", StringComparison.OrdinalIgnoreCase))) return false;
        return !Directory.Exists(path);
    }

    private static string BaseName(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "" : Path.GetFileNameWithoutExtension(value.Trim().Trim('"', '\''));

    private static string PinAumid(string path)
    {
        if (path.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase)) return path[AppsFolder.Length..];
        return path.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) ? SettingsAumid : "";
    }

    private static string Family(string aumid)
    {
        int bang = aumid.IndexOf('!');
        return bang > 0 ? aumid[..bang] : "";
    }

    internal static string FamilyFromPath(string? path)
    {
        const string marker = @"\WindowsApps\";
        if (string.IsNullOrEmpty(path)) return "";
        int at = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return "";
        string folder = path[(at + marker.Length)..].Split('\\')[0];
        var parts = folder.Split('_');
        return parts.Length == 5 && Version.TryParse(parts[1], out _) ? parts[0] + "_" + parts[4] : "";
    }

    /// <summary>Higher is a better match; 0 means unrelated.</summary>
    internal static int Score(PinnedApp pin, RunningWindowInfo w, string aumid = "")
    {
        string path = (pin.ExecutablePath ?? "").Trim().Trim('"');
        if (path.Length == 0) return 0;
        string args = pin.Arguments ?? "";
        string exe = w.ExecutablePath ?? "";
        string proc = w.ProcessName ?? "";
        string pinAumid = PinAumid(path);

        if (pinAumid.Length > 0)
        {
            if (aumid.Length > 0) return Ci.Equals(pinAumid, aumid) ? 100 : 0;
            string family = Family(pinAumid);
            if (family.Length == 0) return 0;
            string appId = pinAumid[(family.Length + 1)..];
            if (path.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) && Ci.Equals(proc, "SystemSettings")) return 80;
            if (Ci.Equals(family, FamilyFromPath(exe))) return Ci.Equals(appId, proc) ? 90 : 70;
            if (IsFrameHost(w)) return Ci.Equals(pin.Name, w.Title) ? 40 : 0;
            return !Ci.Equals(appId, "App") && Ci.Equals(appId, proc) ? 50 : 0;
        }

        if (path.Contains("://", StringComparison.Ordinal) || path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            return 0;

        if (path.Contains('%')) path = Environment.ExpandEnvironmentVariables(path);
        string baseName = BaseName(path);
        int penalty = string.IsNullOrWhiteSpace(args) ? 0 : 5;

        var start = ProcessStart.Match(args);
        if (start.Success)
        {
            string target = BaseName(start.Groups["quoted"].Success ? start.Groups["quoted"].Value : start.Groups["bare"].Value);
            if (Ci.Equals(target, proc)) return 85;
        }
        // A browser web-app shortcut must not claim every browser window.
        if (args.Contains("--app-id", StringComparison.OrdinalIgnoreCase) || args.Contains("--app=", StringComparison.OrdinalIgnoreCase))
            return 0;
        if (IsSharedHost(baseName))
            return !string.IsNullOrWhiteSpace(pin.Name) && (Ci.Equals(pin.Name, w.Title) || Ci.Equals(pin.Name, proc)) ? 40 : 0;

        if (exe.Length > 0 && Ci.Equals(path, exe)) return 100 - penalty;
        if (proc.Length == 0 || IsSharedHost(proc)) return 0;

        // A pinned document or folder named like a process is not that process.
        string ext = Path.GetExtension(path);
        bool launchable = ext.Length == 0 || Ci.Equals(ext, ".exe") || Ci.Equals(ext, ".lnk");
        if (!launchable) return 0;

        if (Ci.Equals(baseName, proc)) return 80 - penalty;
        string lower = baseName.ToLowerInvariant();
        if ((lower == "wt" && Ci.Equals(proc, "WindowsTerminal")) ||
            (lower == "calc" && Ci.Equals(proc, "CalculatorApp"))) return 75 - penalty;
        string pinFamily = FamilyFromPath(path);
        if (pinFamily.Length > 0 && Ci.Equals(pinFamily, FamilyFromPath(exe))) return 70 - penalty;
        return Ci.Equals(BaseName(pin.Name), proc) ? 50 - penalty : 0;
    }

    /// <summary>Assigns every window to at most one pin.</summary>
    internal static List<RunningWindowInfo>[] Assign(IReadOnlyList<PinnedApp> pins, IEnumerable<RunningWindowInfo> windows,
        Func<RunningWindowInfo, string>? aumidFor = null)
    {
        var result = pins.Select(_ => new List<RunningWindowInfo>()).ToArray();
        if (pins.Count == 0) return result;
        foreach (var w in windows)
        {
            string aumid = aumidFor?.Invoke(w) ?? "";
            int best = -1, bestScore = 0;
            for (int i = 0; i < pins.Count; i++)
            {
                int score = Score(pins[i], w, aumid);
                if (score > bestScore) { best = i; bestScore = score; }
            }
            if (best >= 0) result[best].Add(w);
        }
        return result;
    }

    // ── Window identity ──────────────────────────────────────────────

    private static readonly ConcurrentDictionary<(IntPtr, uint), string> AumidCache = new();

    internal static string CachedAumid(RunningWindowInfo w) =>
        AumidCache.TryGetValue((w.Hwnd, w.ProcessId), out var id) ? id : "";

    /// <summary>Call off the UI thread.</summary>
    internal static void ResolveAumids(IEnumerable<RunningWindowInfo> windows)
    {
        if (AumidCache.Count > 256) AumidCache.Clear();
        foreach (var w in windows)
        {
            var key = (w.Hwnd, w.ProcessId);
            if (AumidCache.ContainsKey(key)) continue;
            string id = "";
            try
            {
                if (IsFrameHost(w))
                {
                    id = WindowAumid(w.Hwnd);
                    if (id.Length == 0) id = ChildAumid(w.Hwnd, w.ProcessId);
                }
                else if (FamilyFromPath(w.ExecutablePath).Length > 0 || Ci.Equals(w.ProcessName, "SystemSettings"))
                {
                    id = ProcessAumid(w.ProcessId);
                }
            }
            catch { }
            if (id.Length > 0) AumidCache[key] = id;
        }
    }

    internal static string GroupKey(RunningWindowInfo w)
    {
        if (IsFrameHost(w))
        {
            string id = CachedAumid(w);
            return "frame:" + (id.Length > 0 ? id : w.Hwnd.ToString());
        }
        return string.IsNullOrEmpty(w.ExecutablePath) ? w.ProcessName : w.ExecutablePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p, p2; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, out IPropertyStore store);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pv);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder id);

    /// <summary>Maps an owned dialog to the top-level window the dock lists.</summary>
    internal static IntPtr RootOwner(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return hwnd;
        IntPtr root = GetAncestor(hwnd, 3 /* GA_ROOTOWNER */);
        return root == IntPtr.Zero ? hwnd : root;
    }

    private static string WindowAumid(IntPtr hwnd)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0 || store == null) return "";
        try
        {
            var key = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
            if (store.GetValue(ref key, out var pv) != 0) return "";
            try { return pv.vt == 31 ? Marshal.PtrToStringUni(pv.p) ?? "" : ""; }
            finally { PropVariantClear(ref pv); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    private static string ChildAumid(IntPtr hwnd, uint hostPid)
    {
        string found = "";
        EnumChildWindows(hwnd, (child, _) =>
        {
            GetWindowThreadProcessId(child, out uint pid);
            if (pid != 0 && pid != hostPid) found = ProcessAumid(pid);
            return found.Length == 0;
        }, IntPtr.Zero);
        return found;
    }

    private static string ProcessAumid(uint pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            uint len = 256;
            var sb = new StringBuilder((int)len);
            return GetApplicationUserModelId(h, ref len, sb) == 0 ? sb.ToString() : "";
        }
        finally { CloseHandle(h); }
    }

    // ── Icons ────────────────────────────────────────────────────────

    private static readonly ConcurrentDictionary<string, (ImageSource? Icon, DateTime At)> IconCache = new(Ci);

    internal static void ClearIconCache() => IconCache.Clear();

    internal static ImageSource? LoadPinIcon(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            bool store = path.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase);
            bool wsl = path.StartsWith("wsl-", StringComparison.OrdinalIgnoreCase) && path.Contains("://");
            bool terminal = Ci.Equals(path, "wt.exe") || Ci.Equals(path, "wt");
            if (!store && !wsl && !terminal)
            {
                string resolved = path.Contains('%') ? Environment.ExpandEnvironmentVariables(path) : path;
                return IconHelper.GetIconForPath(resolved, Path.IsPathFullyQualified(resolved) && Directory.Exists(resolved));
            }
            if (IconCache.TryGetValue(path, out var hit) &&
                (hit.Icon != null || DateTime.UtcNow - hit.At < TimeSpan.FromSeconds(15)))
                return hit.Icon ?? (wsl ? IconHelper.GetIconForPath(WslService.GetWslExePath()) : IconHelper.GetIconForPath(path));

            ImageSource? icon;
            if (store) icon = StoreAppService.GetAppsFolderIcon(path[AppsFolder.Length..]);
            else if (terminal) icon = StoreAppService.GetAppsFolderIcon("Microsoft.WindowsTerminal_8wekyb3d8bbwe!App");
            else
            {
                icon = AppDiscoveryService.TryGetCachedApps()?
                    .FirstOrDefault(a => Ci.Equals(a.TargetPath, path))?.Icon;
                if (icon is { IsFrozen: false }) icon = null;
            }
            IconCache[path] = (icon, DateTime.UtcNow);
            return icon ?? IconHelper.GetIconForPath(wsl ? WslService.GetWslExePath() : path);
        }
        catch { return null; }
    }
}
