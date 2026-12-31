using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Enumerates installed Microsoft Store / packaged (UWP/MSIX) apps by reading the
    /// shell AppsFolder (shell:AppsFolder) through Shell.Application COM — the same
    /// dynamic-COM style the rest of the codebase uses (WScript.Shell, Shell.Application).
    /// Each app is launched through its AppsFolder parsing name:
    /// shell:AppsFolder\&lt;AppUserModelID&gt; (ShellExecute / explorer handles it).
    /// Icons come from IShellItemImageFactory on that same parsing name.
    /// </summary>
    public static class StoreAppService
    {
        private static readonly object _cacheLock = new();
        private static List<AppEntry>? _cachedApps;
        private static Task<List<AppEntry>>? _enumerationTask;
        private static bool _stale;

        /// <summary>Marks the list for a rescan. The previous list stays available meanwhile.</summary>
        public static void InvalidateCache()
        {
            lock (_cacheLock) _stale = true;
        }

        [ComImport]
        [Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE
        {
            public int cx;
            public int cy;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, ref Guid riid, out IShellItemImageFactory ppv);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        private const int SIIGBF_BIGGERSIZEOK = 0x00000001;

        public static List<AppEntry> GetStoreApps(bool forceRefresh = false)
        {
            var task = EnsureEnumeration(forceRefresh);
            if (task.IsCompletedSuccessfully) return new List<AppEntry>(task.Result);
            lock (_cacheLock)
                return _cachedApps != null ? new List<AppEntry>(_cachedApps) : new List<AppEntry>();
        }

        public static Task<List<AppEntry>> GetStoreAppsAsync(bool forceRefresh = false)
            => EnsureEnumeration(forceRefresh);

        private static Task<List<AppEntry>> EnsureEnumeration(bool forceRefresh)
        {
            lock (_cacheLock)
            {
                if (_cachedApps != null && !forceRefresh && !_stale)
                    return Task.FromResult(new List<AppEntry>(_cachedApps));
                if (_enumerationTask != null && !_enumerationTask.IsCompleted)
                    return _enumerationTask;
                _stale = false;

                var completion = new TaskCompletionSource<List<AppEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
                _enumerationTask = completion.Task;
                var thread = new Thread(() =>
                {
                    List<AppEntry> result;
                    try { result = EnumerateAppsFolder(); }
                    catch { result = new List<AppEntry>(); }
                    lock (_cacheLock) _cachedApps = result;
                    completion.TrySetResult(new List<AppEntry>(result));
                    AppDiscoveryService.RefreshAfterStoreAppsLoaded();
                });
                try
                {
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.IsBackground = true;
                    thread.Start();
                }
                catch
                {
                    _cachedApps ??= new List<AppEntry>();
                    completion.TrySetResult(new List<AppEntry>(_cachedApps));
                }
                return _enumerationTask;
            }
        }

        public static List<DesktopIconItem> GetStoreDesktopItems()
        {
            var items = new List<DesktopIconItem>();
            foreach (var app in GetStoreApps())
            {
                items.Add(new DesktopIconItem
                {
                    Name = app.Name,
                    FullPath = app.TargetPath,
                    TargetPath = app.TargetPath,
                    Extension = "Store App",
                    Category = "Microsoft Store",
                    IsDirectory = false,
                    IsDriveOrShare = false,
                    Icon = app.Icon
                });
            }
            return items;
        }

        /// <summary>
        /// 19.8.3: maps an exe path under a WindowsApps package folder back
        /// to the app's AppUserModelID, using the AppsFolder enumeration
        /// cache. The package folder name has the form
        /// &lt;Name&gt;_&lt;Version&gt;_&lt;Arch&gt;_&lt;ResourceId&gt;_&lt;PublisherId&gt;;
        /// the Package Family Name is &lt;Name&gt;_&lt;PublisherId&gt; (first and
        /// LAST segments — the ResourceId segment may itself be empty,
        /// producing a double underscore, which is why only the first and
        /// last segments are used). The family name is matched against the
        /// part of each cached AUMID before the '!'. When several apps of
        /// one family exist, the one whose AppId is "App" (the near-universal
        /// default) wins. Returns false when nothing matches.
        /// </summary>
        public static bool TryFindAumidForWindowsAppsPath(string exePath, out string aumid)
            => TryFindAumidForWindowsAppsPath(exePath, GetStoreApps(), out aumid);

        public static bool TryFindAumidForWindowsAppsPath(string exePath, IReadOnlyList<AppEntry> apps, out string aumid)
        {
            aumid = "";
            try
            {
                if (string.IsNullOrWhiteSpace(exePath)) return false;
                string normalized = exePath.Trim().Trim('"');
                int marker = normalized.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase);
                if (marker < 0) return false;
                string rest = normalized.Substring(marker + "\\WindowsApps\\".Length);
                int slash = rest.IndexOf('\\');
                string folderName = slash >= 0 ? rest.Substring(0, slash) : rest;
                var segments = folderName.Split('_');
                if (segments.Length < 2) return false;
                string familyName = segments[0] + "_" + segments[^1];

                string? fallback = null;
                string? primary = null;
                string executable = System.IO.Path.GetFileNameWithoutExtension(normalized);
                foreach (var app in apps)
                {
                    string target = app.TargetPath ?? "";
                    if (!target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase)) continue;
                    string candidate = target.Substring("shell:AppsFolder\\".Length);
                    int bang = candidate.IndexOf('!');
                    if (bang <= 0) continue;
                    if (!candidate.Substring(0, bang).Equals(familyName, StringComparison.OrdinalIgnoreCase)) continue;
                    string appId = candidate.Substring(bang + 1);
                    if (appId.Equals(executable, StringComparison.OrdinalIgnoreCase))
                    {
                        aumid = candidate;
                        return true;
                    }
                    if (appId.Equals("App", StringComparison.OrdinalIgnoreCase)) primary = candidate;
                    fallback ??= candidate;
                }
                if (primary != null) { aumid = primary; return true; }
                if (fallback != null) { aumid = fallback; return true; }
            }
            catch { }
            return false;
        }

        // A running packaged process can be a worker rather than its registered
        // launcher. Ask Windows for the current user's entries on a cache miss.
        internal static async Task<string?> FindRegisteredLauncherAsync(string path)
        {
            try
            {
                const string marker = "\\WindowsApps\\";
                int offset = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (offset < 0) return null;
                string package = path[(offset + marker.Length)..].Split('\\')[0];
                var segments = package.Split('_');
                if (segments.Length != 5 || !Version.TryParse(segments[1], out _)) return null;
                string family = segments[0] + "_" + segments[^1];
                string executable = System.IO.Path.GetFileNameWithoutExtension(path);
                var manager = new Windows.Management.Deployment.PackageManager();
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var installed in manager.FindPackagesForUser("", family))
                {
                    if (installed.IsFramework || installed.IsResourcePackage) continue;
                    foreach (var entry in await installed.GetAppListEntriesAsync())
                    {
                        string id = entry.AppUserModelId;
                        if (!id.StartsWith(family + "!", StringComparison.OrdinalIgnoreCase)) continue;
                        if (id.Equals(family + "!" + executable, StringComparison.OrdinalIgnoreCase)) return id;
                        ids.Add(id);
                    }
                }
                foreach (string id in ids)
                    if (ids.Count == 1 || id.Equals(family + "!App", StringComparison.OrdinalIgnoreCase)) return id;
            }
            catch (Exception ex) { AppLog.Write($"Store launcher lookup failed: {ex.GetType().Name}"); }
            return null;
        }

        private static List<AppEntry> EnumerateAppsFolder()
        {
            var apps = new List<AppEntry>();
            var seenAumids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType == null) return apps;
            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell == null) return apps;

            try
            {
                dynamic? folder = shell.NameSpace("shell:AppsFolder");
                if (folder == null) return apps;
                try
                {
                    dynamic? items = folder.Items();
                    try
                    {
                        int count = 0;
                        try { count = (int)(items?.Count ?? 0); } catch { }
                        for (int i = 0; i < count; i++)
                        {
                            dynamic? item = null;
                            try
                            {
                                item = items!.Item(i);
                                if (item == null) continue;

                                string name = (item.Name ?? "").ToString().Trim();
                                string aumid = (item.Path ?? "").ToString().Trim();
                                if (string.IsNullOrWhiteSpace(name) || !IsPackagedAppId(aumid)) continue;
                                if (!seenAumids.Add(aumid)) continue;

                                string target = "shell:AppsFolder\\" + aumid;
                                apps.Add(new AppEntry
                                {
                                    Name = name,
                                    TargetPath = target,
                                    Arguments = "",
                                    Category = AppDiscoveryService.InferCategoryByName(name),
                                    Icon = GetAppsFolderIcon(aumid),
                                    IsSystemItem = false
                                });
                            }
                            catch { }
                            finally
                            {
                                if (item != null)
                                {
                                    try { Marshal.FinalReleaseComObject(item); } catch { }
                                }
                            }
                        }
                    }
                    finally
                    {
                        if (items != null)
                        {
                            try { Marshal.FinalReleaseComObject(items); } catch { }
                        }
                    }
                }
                finally
                {
                    try { Marshal.FinalReleaseComObject(folder); } catch { }
                }
            }
            finally
            {
                Marshal.FinalReleaseComObject(shell);
            }

            return apps;
        }

        /// <summary>
        /// An AppsFolder item is a packaged (Store/MSIX) app when its Path is an
        /// AppUserModelID: "PackageFamilyName!AppId", where the family name always
        /// carries the "_publisherhash" suffix. Win32 entries in AppsFolder use file
        /// paths, GUIDs or "Microsoft.AutoGenerated.{…}" ids instead — excluded here.
        /// </summary>
        private static bool IsPackagedAppId(string aumid)
        {
            if (string.IsNullOrWhiteSpace(aumid)) return false;
            int bang = aumid.IndexOf('!');
            if (bang <= 0 || bang == aumid.Length - 1) return false;
            if (aumid.IndexOf('\\') >= 0 || aumid.IndexOf('/') >= 0 || aumid.IndexOf(':') >= 0) return false;
            string family = aumid.Substring(0, bang);
            if (family.StartsWith("Microsoft.AutoGenerated.", StringComparison.OrdinalIgnoreCase)) return false;
            return family.Contains('_');
        }

        internal static ImageSource? GetAppsFolderIcon(string aumid)
        {
            IntPtr hbm = IntPtr.Zero;
            IShellItemImageFactory? factory = null;
            try
            {
                Guid iid = new("BCC18B79-BA16-442F-80C4-8A59C30C463B");
                int hrCreate = SHCreateItemFromParsingName("shell:AppsFolder\\" + aumid, IntPtr.Zero, ref iid, out factory);
                if (hrCreate != 0 || factory == null) return null;

                int hr = factory.GetImage(new SIZE { cx = 48, cy = 48 }, SIIGBF_BIGGERSIZEOK, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero) return null;

                var src = Imaging.CreateBitmapSourceFromHBitmap(
                    hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return ColorfulIconHelper.ToMonochromeOrTrack(src);
            }
            catch
            {
                return null;
            }
            finally
            {
                if (factory != null)
                {
                    try { Marshal.ReleaseComObject(factory); } catch { }
                }
                if (hbm != IntPtr.Zero) DeleteObject(hbm);
            }
        }
    }
}
