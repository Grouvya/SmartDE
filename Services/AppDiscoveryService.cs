using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using GrouvyaDesktop.Models;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    public static class AppDiscoveryService
    {
        private static readonly object _cacheLock = new();
        // Serialize catalog scans without blocking UI-thread readers of the cached snapshot.
        private static readonly object _scanLock = new();
        private static List<AppEntry>? _cachedApps;
        private static bool _cacheIncludesStoreApps;
        private static bool _cacheIncludesWslApps;

        // Live auto-discovery watchers for Windows Start Menu, Store/MSIX packages, and WSL .desktop apps
        private static readonly object _watchLock = new();
        private static readonly List<FileSystemWatcher> _watchers = new();
        private static System.Threading.Timer? _debounceTimer;
        private static System.Threading.Timer? _wslPollTimer;
        private static bool _autoDiscoveryStarted;
        private static bool _pendingStoreRefresh;
        private static bool _pendingWslRefresh;
        private static int _refreshInFlight;
        private static readonly Dictionary<string, string> _wslSignatures = new(StringComparer.OrdinalIgnoreCase);
        private static int _wslPollInFlight;
        private static HashSet<string>? _knownAppNames;

        /// <summary>
        /// Fired whenever installed Windows or WSL apps change. Args: (allApps, newlyAddedApps).
        /// </summary>
        public static event Action<List<AppEntry>, List<AppEntry>>? AppsUpdated;

        public static void StartAutoDiscovery()
        {
            lock (_watchLock)
            {
                if (_autoDiscoveryStarted) return;
                _autoDiscoveryStarted = true;

                TryAddWatcher(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "*", includeSubdirs: true, isStore: false);
                TryAddWatcher(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "*", includeSubdirs: true, isStore: false);

                // MSIX / Microsoft Store apps install under %LOCALAPPDATA%\Packages
                string pkgsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages");
                TryAddWatcher(pkgsDir, "*", includeSubdirs: false, isStore: true);

                _debounceTimer = new System.Threading.Timer(_ => RunDebouncedRefresh(), null,
                    System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);

                // Poll running WSL distros every 12s for newly installed .desktop files (never boots stopped distros)
                _wslPollTimer = new System.Threading.Timer(_ => PollRunningWslApps(), null,
                    TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(12));
            }
        }

        /// <summary>Refreshes the catalog after the asynchronous AppsFolder STA enumeration completes.</summary>
        public static void RefreshAfterStoreAppsLoaded()
        {
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    // A debounced refresh is waiting on this scan and reports what changed.
                    if (System.Threading.Volatile.Read(ref _refreshInFlight) != 0) return;
                    var fresh = GetAllApps(forceRefresh: true);
                    lock (_cacheLock)
                        _knownAppNames = new HashSet<string>(fresh.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
                    AppsUpdated?.Invoke(fresh, new List<AppEntry>());
                }
                catch (Exception ex)
                {
                    AppLog.Write($"AppDiscovery: catalog refresh after Store app scan failed: {ex.GetType().Name}: {ex.Message}");
                }
            });
        }

        public static void StopAutoDiscovery()
        {
            lock (_watchLock)
            {
                _autoDiscoveryStarted = false;
                try { _debounceTimer?.Dispose(); } catch { }
                _debounceTimer = null;
                try { _wslPollTimer?.Dispose(); } catch { }
                _wslPollTimer = null;
                foreach (var w in _watchers)
                {
                    try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
                }
                _watchers.Clear();
            }
        }

        private static void ArmDebounceTimerLocked(int dueMs)
        {
            try { _debounceTimer?.Change(dueMs, System.Threading.Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }

        public static void NotifyExternalAppsChanged(bool includeStoreApps = true, bool includeWslApps = true)
        {
            lock (_watchLock)
            {
                if (includeStoreApps) _pendingStoreRefresh = true;
                if (includeWslApps) _pendingWslRefresh = true;
                ArmDebounceTimerLocked(1200);
            }
        }

        private static void TryAddWatcher(string dir, string filter, bool includeSubdirs, bool isStore)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
                var fsw = new FileSystemWatcher(dir, filter)
                {
                    IncludeSubdirectories = includeSubdirs,
                    InternalBufferSize = 32768,
                    NotifyFilter = isStore
                        ? NotifyFilters.DirectoryName
                        : NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.CreationTime | NotifyFilters.LastWrite
                };
                void ScheduleChange()
                {
                    lock (_watchLock)
                    {
                        if (isStore) _pendingStoreRefresh = true;
                        ArmDebounceTimerLocked(1800);
                    }
                }
                // Uninstallers often remove a whole folder, which raises no per-shortcut events.
                static bool Relevant(string path, bool allowFolder) =>
                    IsShortcutFile(path) || (allowFolder && !Path.HasExtension(path));
                void OnChange(object? s, FileSystemEventArgs e)
                {
                    if (isStore || Relevant(e.FullPath, true) || Directory.Exists(e.FullPath)) ScheduleChange();
                }
                fsw.Created += OnChange;
                fsw.Deleted += OnChange;
                fsw.Renamed += (s, e) =>
                {
                    if (isStore || Relevant(e.FullPath, true) || Relevant(e.OldFullPath, true) || Directory.Exists(e.FullPath)) ScheduleChange();
                };
                fsw.Error += (_, _) => ScheduleChange();
                if (!isStore) fsw.Changed += (_, e) => { if (Relevant(e.FullPath, false)) ScheduleChange(); };
                fsw.EnableRaisingEvents = true;
                _watchers.Add(fsw);
            }
            catch { }
        }

        private static void PollRunningWslApps()
        {
            if (System.Threading.Interlocked.Exchange(ref _wslPollInFlight, 1) != 0) return;
            try
            {
                if (!ConfigService.Current.EnableWslDesktopIntegration) return;
                string sig = WslService.GetRunningWslDesktopSignature();
                if (string.IsNullOrEmpty(sig)) return;

                bool changed = false;
                lock (_watchLock)
                {
                    // Compare per distro: a distro starting or stopping is not an app change.
                    foreach (var part in sig.Split('|', StringSplitOptions.RemoveEmptyEntries))
                    {
                        int colon = part.IndexOf(':');
                        if (colon <= 0) continue;
                        string distro = part[..colon], value = part[(colon + 1)..];
                        if (!_wslSignatures.TryGetValue(distro, out var previous) || previous != value)
                        {
                            _pendingWslRefresh = true;
                            changed = true;
                        }
                        _wslSignatures[distro] = value;
                    }
                }
                if (changed)
                {
                    lock (_watchLock)
                        ArmDebounceTimerLocked(1200);
                }
            }
            catch { }
            finally { System.Threading.Interlocked.Exchange(ref _wslPollInFlight, 0); }
        }

        private static bool IsShortcutFile(string path) =>
            path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".url", StringComparison.OrdinalIgnoreCase);

        /// <summary>Steam, Epic and similar launchers add games as .url shortcuts. Plain web links are skipped.</summary>
        private static bool IsGameUrlShortcut(string path)
        {
            try
            {
                if (new FileInfo(path).Length > 16384) return false;
                foreach (var line in File.ReadLines(path))
                {
                    if (!line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) continue;
                    string url = line[4..].Trim();
                    return new[] { "steam://rungameid/", "com.epicgames.launcher://apps/", "uplay://", "origin://", "origin2://", "battlenet://", "goggalaxy://" }
                        .Any(p => url.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                }
            }
            catch { }
            return false;
        }

        internal static bool IsAuxiliaryShortcut(string name) =>
            name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("Readme", StringComparison.OrdinalIgnoreCase) ||
            System.Text.RegularExpressions.Regex.IsMatch(name, @"\bhelp\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private static bool _refreshRequestedWhileBusy;

        private static void RunDebouncedRefresh()
        {
            if (System.Threading.Interlocked.Exchange(ref _refreshInFlight, 1) != 0)
            {
                lock (_watchLock) _refreshRequestedWhileBusy = true;
                return;
            }
            try
            {
                bool doStore;
                bool doWsl;
                lock (_watchLock)
                {
                    doStore = _pendingStoreRefresh;
                    doWsl = _pendingWslRefresh;
                    _pendingStoreRefresh = false;
                    _pendingWslRefresh = false;
                    _refreshRequestedWhileBusy = false;
                }

                if (doStore)
                {
                    StoreAppService.InvalidateCache();
                    // Wait for the rescan so newly installed Store apps are announced.
                    if (ConfigService.Current.ShowStoreApps)
                        try { StoreAppService.GetStoreAppsAsync().Wait(TimeSpan.FromSeconds(20)); } catch { }
                }
                if (doWsl) WslService.InvalidateAppCache();

                HashSet<string>? prevNames;
                lock (_cacheLock)
                {
                    prevNames = _knownAppNames != null
                        ? new HashSet<string>(_knownAppNames, StringComparer.OrdinalIgnoreCase)
                        : (_cachedApps != null ? new HashSet<string>(_cachedApps.Select(a => a.Name), StringComparer.OrdinalIgnoreCase) : null);
                }

                var fresh = GetAllApps(forceRefresh: true);
                var added = prevNames == null
                    ? new List<AppEntry>()
                    : fresh.Where(a => !prevNames.Contains(a.Name)).ToList();

                lock (_cacheLock)
                    _knownAppNames = new HashSet<string>(fresh.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);

                if (added.Count > 0)
                {
                    string body = added.Count == 1
                        ? $"Added '{added[0].Name}' to Start Menu."
                        : $"Added {added.Count} apps to Start Menu: {string.Join(", ", added.Take(3).Select(a => a.Name))}{(added.Count > 3 ? "..." : "")}";
                    AppLog.Write($"AppDiscovery: {body}");
                    NotificationService.AddToast("Apps Updated", added.Count == 1 ? "New App Added to Menu" : $"{added.Count} New Apps Added", body);
                }

                AppsUpdated?.Invoke(fresh, added);
            }
            catch { }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _refreshInFlight, 0);
                lock (_watchLock)
                {
                    if (_refreshRequestedWhileBusy || _pendingStoreRefresh || _pendingWslRefresh)
                    {
                        _refreshRequestedWhileBusy = false;
                        ArmDebounceTimerLocked(1000);
                    }
                }
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct NETRESOURCE
        {
            public int dwScope;
            public int dwType;
            public int dwDisplayType;
            public int dwUsage;
            public string? lpLocalName;
            public string? lpRemoteName;
            public string? lpComment;
            public string? lpProvider;
        }

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        private static extern int WNetOpenEnum(int dwScope, int dwType, int dwUsage, IntPtr lpNetResource, out IntPtr lphEnum);

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        private static extern int WNetEnumResource(IntPtr hEnum, ref int lpcCount, IntPtr lpBuffer, ref int lpBufferSize);

        [DllImport("mpr.dll")]
        private static extern int WNetCloseEnum(IntPtr hEnum);

        public static List<AppEntry>? TryGetCachedApps()
        {
            bool wantStoreApps = ConfigService.Current.ShowStoreApps;
            bool wantWslApps = ConfigService.Current.EnableWslDesktopIntegration;
            lock (_cacheLock)
            {
                if (_cachedApps != null && _cacheIncludesStoreApps == wantStoreApps && _cacheIncludesWslApps == wantWslApps)
                    return new List<AppEntry>(_cachedApps);
            }
            return null;
        }

        public static List<AppEntry> GetAllApps(bool forceRefresh = false)
        {
            lock (_scanLock)
            {
                bool wantStoreApps = ConfigService.Current.ShowStoreApps;
                bool wantWslApps = ConfigService.Current.EnableWslDesktopIntegration;
                lock (_cacheLock)
                {
                    if (_cachedApps != null && !forceRefresh && _cacheIncludesStoreApps == wantStoreApps && _cacheIncludesWslApps == wantWslApps)
                        return new List<AppEntry>(_cachedApps);
                }

                var apps = new List<AppEntry>();
                var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            AddSystemApp(apps, seenNames, "Windows Settings", "ms-settings:", "System & Admin");
            AddSystemApp(apps, seenNames, "Control Panel", "control.exe", "System & Admin");
            AddSystemApp(apps, seenNames, "God Mode", "shell:::{ED7BA470-8E54-465E-825C-99712043E01C}", "System & Admin");
            AddSystemApp(apps, seenNames, "User Folder", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "System & Admin");
            AddSystemApp(apps, seenNames, "File Explorer", "explorer.exe", "System & Admin");
            AddSystemApp(apps, seenNames, "Task Manager", "taskmgr.exe", "System & Admin");
            AddSystemApp(apps, seenNames, "Windows Terminal", "wt.exe", "System & Admin");
            AddSystemApp(apps, seenNames, "PowerShell", "powershell.exe", "System & Admin");
            AddSystemApp(apps, seenNames, "Command Prompt", "cmd.exe", "System & Admin");
            AddSystemApp(apps, seenNames, "Notepad", "notepad.exe", "Utilities & Tools");
            AddSystemApp(apps, seenNames, "Calculator", "calc.exe", "Utilities & Tools");

            string[] startMenuDirs =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu)
            };

            foreach (var dir in startMenuDirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    var scan = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
                    foreach (var file in Directory.EnumerateFiles(dir, "*", scan))
                    {
                        if (!IsShortcutFile(file)) continue;
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (IsAuxiliaryShortcut(name)) continue;
                        bool isUrl = file.EndsWith(".url", StringComparison.OrdinalIgnoreCase);
                        if (isUrl && !IsGameUrlShortcut(file)) continue;

                        var (target, args) = IconHelper.ResolveShortcut(file);
                        if (!seenNames.Add(file + "|" + (target ?? "") + "|" + (args ?? ""))) continue;
                        string category = isUrl ? "Games" : InferCategory(name, file, dir);
                        string resolvedTarget = string.IsNullOrWhiteSpace(target) ? file : target;
                        bool isNew = false;
                        try
                        {
                            DateTime createdUtc = File.GetCreationTimeUtc(file);
                            isNew = (DateTime.UtcNow - createdUtc).TotalDays <= 7;
                        }
                        catch { }
                        apps.Add(new AppEntry
                        {
                            Name = name,
                            TargetPath = resolvedTarget,
                            SourceShortcut = file,
                            Arguments = args ?? "",
                            Category = category,
                            Icon = IconHelper.GetIconForPath(file),
                            IsSystemItem = false,
                            IsNew = isNew
                        });
                    }
                }
                catch { }
            }

            // Microsoft Store / packaged apps (shell AppsFolder), merged with the
            // Win32 list and deduplicated by display name like everything else.
            if (wantStoreApps)
            {
                try
                {
                    foreach (var storeApp in StoreAppService.GetStoreApps())
                    {
                        if (!seenNames.Add(storeApp.Name + "|" + (storeApp.TargetPath ?? ""))) continue;
                        apps.Add(storeApp);
                    }
                }
                catch { }
            }

            // WSL Linux Apps & Desktop Environment integration
            if (wantWslApps)
            {
                try
                {
                    var wslIcon = IconHelper.GetIconForPath(WslService.GetWslExePath());
                    foreach (var d in WslService.GetDistros())
                    {
                        if (d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string termName = $"WSL Terminal ({d.Name})";
                        if (seenNames.Add(termName))
                        {
                            apps.Add(new AppEntry
                            {
                                Name = termName,
                                TargetPath = $"wsl-term://{d.Name}/bash",
                                Category = "WSL Linux Apps",
                                Icon = wslIcon,
                                IsSystemItem = false
                            });
                        }

                        string filesName = $"WSL Files ({d.Name})";
                        if (seenNames.Add(filesName))
                        {
                            apps.Add(new AppEntry
                            {
                                Name = filesName,
                                TargetPath = $"wsl-files://{d.Name}",
                                Category = "WSL Linux Apps",
                                Icon = wslIcon,
                                IsSystemItem = false
                            });
                        }
                    }

                    foreach (var wslApp in WslService.GetAllWslApps(forceRefresh))
                    {
                        string displayName = $"{wslApp.Name} (WSL: {wslApp.Distro})";
                        if (!seenNames.Add(displayName)) continue;

                        System.Windows.Media.ImageSource? appIcon = wslIcon;
                        if (!string.IsNullOrWhiteSpace(wslApp.IconPath) && File.Exists(wslApp.IconPath))
                        {
                            try
                            {
                                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                                bmp.BeginInit();
                                bmp.UriSource = new Uri(wslApp.IconPath, UriKind.Absolute);
                                bmp.DecodePixelWidth = 48;
                                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                                bmp.EndInit();
                                bmp.Freeze();
                                appIcon = bmp;
                            }
                            catch { }
                        }

                        string scheme = wslApp.IsTerminal ? "wsl-term" : "wsl-app";
                        apps.Add(new AppEntry
                        {
                            Name = displayName,
                            TargetPath = $"{scheme}://{wslApp.Distro}/{wslApp.Exec}",
                            Category = "WSL Linux Apps",
                            Icon = appIcon,
                            IsSystemItem = false,
                            IsNew = wslApp.IsNew
                        });
                    }
                }
                catch { }
            }

                var sortedApps = apps
                    .OrderByDescending(a => a.IsSystemItem)
                    .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                lock (_cacheLock)
                {
                    _cacheIncludesStoreApps = wantStoreApps;
                    _cacheIncludesWslApps = wantWslApps;
                    _cachedApps = sortedApps;
                    _knownAppNames ??= new HashSet<string>(sortedApps.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
                    return new List<AppEntry>(sortedApps);
                }
            }
        }

        internal static string InferCategoryByName(string name) => InferCategory(name, "", "");

        public static List<DesktopIconItem> GetStoreAppDesktopItems()
        {
            if (!ConfigService.Current.ShowStoreApps) return new List<DesktopIconItem>();
            try { return StoreAppService.GetStoreDesktopItems(); }
            catch { return new List<DesktopIconItem>(); }
        }

        private static string InferCategory(string name, string lnkPath, string rootDir)
        {
            string n = name.ToLowerInvariant();
            if (n.Contains("code") || n.Contains("studio") && !n.Contains("fl studio") && !n.Contains("tiktok") && !n.Contains("obs") ||
                n.Contains("git") && !n.Contains("digit") || n.Contains("python") || n.Contains("node") || n.Contains("docker") ||
                n.Contains("antigravity") || n.Contains("jetbrains") || n.Contains("rider") || n.Contains("sdk"))
                return "Development";

            if (n.Contains("edge") || n.Contains("chrome") || n.Contains("firefox") || n.Contains("brave") ||
                n.Contains("opera") || n.Contains("discord") || n.Contains("telegram") || n.Contains("slack") ||
                n.Contains("outlook") || n.Contains("teams") || n.Contains("zoom") || n.Contains("mail"))
                return "Internet & Communication";

            if (n.Contains("steam") || n.Contains("epic") || n.Contains("xbox") || n.Contains("game") ||
                n.Contains("battle.net") || n.Contains("ubisoft") || n.Contains("riot"))
                return "Games";

            if (n.Contains("fl studio") || n.Contains("spotify") || n.Contains("vlc") || n.Contains("obs") ||
                n.Contains("tiktok") || n.Contains("audacity") || n.Contains("media") || n.Contains("music") ||
                n.Contains("video") || n.Contains("photo") || n.Contains("paint"))
                return "Media & Creative";

            if (n.Contains("7-zip") || n.Contains("sharex") || n.Contains("powertoys") || n.Contains("backup") ||
                n.Contains("utorrent") || n.Contains("cpu") || n.Contains("hwinfo") || n.Contains("winrar"))
                return "Utilities & Tools";

            if (n.Contains("admin") || n.Contains("system") || n.Contains("powershell") || n.Contains("cmd") ||
                n.Contains("terminal") || n.Contains("registry") || n.Contains("defender") || n.Contains("security"))
                return "System & Admin";

            try
            {
                string rel = Path.GetRelativePath(rootDir, lnkPath);
                var parts = rel.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3 && parts[0].Equals("Programs", StringComparison.OrdinalIgnoreCase))
                    return parts[1];
            }
            catch { }

            return "Applications";
        }

        private static string InferDesktopCategory(string name, string target, string fullPath, bool isDir, string ext)
        {
            if (isDir) return "Folders";

            string cat = InferCategory(name + " " + Path.GetFileNameWithoutExtension(target), fullPath, "");
            if (cat != "Applications") return cat;

            if (ext is "PDF" or "DOC" or "DOCX" or "TXT" or "MD" or "XLS" or "XLSX" or "PPT" or "PPTX" or "CSV" or "RTF")
                return "Documents";
            if (ext is "PNG" or "JPG" or "JPEG" or "WEBP" or "GIF" or "SVG" or "MP4" or "MKV" or "MOV" or "MP3" or "WAV" or "FLAC")
                return "Media & Creative";
            if (ext is "ZIP" or "7Z" or "RAR" or "TAR" or "GZ" or "MSI" or "ISO")
                return "Archives & Installers";
            if (ext is "LNK" or "URL" or "EXE" or "BAT" or "CMD" or "PS1")
                return "Apps & Shortcuts";

            return "Files";
        }

        private static void AddSystemApp(List<AppEntry> list, HashSet<string> seen, string name, string target, string cat)
        {
            if (!seen.Add(name)) return;
            bool isDir = Directory.Exists(target);
            list.Add(new AppEntry
            {
                Name = name,
                TargetPath = target,
                Category = cat,
                Icon = IconHelper.GetIconForPath(target, isDir),
                IsSystemItem = true
            });
        }

        public static List<DesktopIconItem> GetDesktopItems()
        {
            var items = new List<DesktopIconItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string[] dirs =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
            };

            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
                    {
                        string fileName = Path.GetFileName(entry);
                        if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!seen.Add(entry)) continue;

                        bool isDir = Directory.Exists(entry);
                        string displayName = isDir ? fileName : Path.GetFileNameWithoutExtension(entry);
                        string target = entry;
                        string lnkArgs = "";
                        if (!isDir && entry.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                        {
                            // 19.8.3: keep the shortcut's ARGUMENTS too —
                            // they used to be dropped here, so an app
                            // pinned from the desktop lost them (Squirrel
                            // Update.exe --processStart case).
                            var resolved = IconHelper.ResolveShortcut(entry);
                            target = resolved.TargetPath;
                            lnkArgs = resolved.Arguments;
                        }

                        long size = 0;
                        DateTime lastUsed = DateTime.MinValue;
                        DateTime created = DateTime.MinValue;
                        string ext = isDir ? "Folder" : Path.GetExtension(entry).TrimStart('.').ToUpperInvariant();
                        try
                        {
                            if (isDir)
                            {
                                var di = new DirectoryInfo(entry);
                                lastUsed = di.LastAccessTime > di.LastWriteTime ? di.LastAccessTime : di.LastWriteTime;
                                created = di.CreationTime;
                            }
                            else
                            {
                                var fi = new FileInfo(entry);
                                size = fi.Length;
                                lastUsed = fi.LastAccessTime > fi.LastWriteTime ? fi.LastAccessTime : fi.LastWriteTime;
                                created = fi.CreationTime;
                            }
                        }
                        catch { }

                        items.Add(new DesktopIconItem
                        {
                            Name = displayName,
                            FullPath = entry,
                            TargetPath = target,
                            Arguments = lnkArgs,
                            Extension = string.IsNullOrEmpty(ext) ? "File" : ext,
                            Category = InferDesktopCategory(displayName, target, entry, isDir, ext),
                            SizeBytes = size,
                            LastUsed = lastUsed,
                            CreationDate = created,
                            IsDirectory = isDir,
                            Icon = IconHelper.GetIconForPath(entry, isDir)
                        });
                    }
                }
                catch { }
            }

            return items;
        }

        public static List<DesktopIconItem> GetDesktopDrivesAndShares(bool includeConnected, bool includeNetworkDrives, bool includeNetworkShares)
        {
            var result = new List<DesktopIconItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (includeConnected || includeNetworkDrives)
            {
                try
                {
                    foreach (var d in DriveInfo.GetDrives())
                    {
                        bool isNet = d.DriveType == DriveType.Network;
                        if (isNet && !includeNetworkDrives) continue;
                        if (!isNet && !includeConnected) continue;

                        string root = d.Name;
                        if (!seen.Add(root)) continue;

                        string letter = root.TrimEnd('\\');
                        string label = letter;
                        try
                        {
                            if (d.IsReady && !string.IsNullOrWhiteSpace(d.VolumeLabel))
                                label = $"{d.VolumeLabel} ({letter})";
                        }
                        catch { }

                        result.Add(new DesktopIconItem
                        {
                            Name = label,
                            FullPath = root,
                            TargetPath = root,
                            IsDirectory = true,
                            IsDriveOrShare = true,
                            DriveTypeTag = isNet ? "Network Drive" : "Drive",
                            Icon = IconHelper.GetIconForPath(root, isDirectory: true)
                        });
                    }
                }
                catch { }
            }

            if (includeNetworkShares)
            {
                foreach (var (name, unc) in EnumerateNetworkShares())
                {
                    if (!seen.Add(unc)) continue;
                    result.Add(new DesktopIconItem
                    {
                        Name = name,
                        FullPath = unc,
                        TargetPath = unc,
                        IsDirectory = true,
                        IsDriveOrShare = true,
                        DriveTypeTag = "Network Share",
                        Icon = IconHelper.GetIconForPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows), isDirectory: true)
                    });
                }
            }

            return result;
        }

        private static List<(string Name, string UncPath)> EnumerateNetworkShares()
        {
            var shares = new List<(string, string)>();
            try
            {
                if (WNetOpenEnum(1 /* RESOURCE_CONNECTED */, 1 /* RESOURCETYPE_DISK */, 0, IntPtr.Zero, out IntPtr hEnum) == 0)
                {
                    try
                    {
                        int bufSize = 16384;
                        IntPtr buf = Marshal.AllocHGlobal(bufSize);
                        try
                        {
                            while (true)
                            {
                                int count = -1;
                                int size = bufSize;
                                int res = WNetEnumResource(hEnum, ref count, buf, ref size);
                                if (res != 0 || count <= 0) break;

                                int structSize = Marshal.SizeOf<NETRESOURCE>();
                                for (int i = 0; i < count; i++)
                                {
                                    var nr = Marshal.PtrToStructure<NETRESOURCE>(IntPtr.Add(buf, i * structSize));
                                    if (!string.IsNullOrWhiteSpace(nr.lpRemoteName))
                                    {
                                        string disp = string.IsNullOrWhiteSpace(nr.lpLocalName)
                                            ? Path.GetFileName(nr.lpRemoteName.TrimEnd('\\'))
                                            : $"{Path.GetFileName(nr.lpRemoteName.TrimEnd('\\'))} ({nr.lpLocalName})";
                                        if (string.IsNullOrWhiteSpace(disp)) disp = nr.lpRemoteName;
                                        shares.Add((disp, nr.lpRemoteName));
                                    }
                                }
                            }
                        }
                        finally { Marshal.FreeHGlobal(buf); }
                    }
                    finally { WNetCloseEnum(hEnum); }
                }
            }
            catch { }

            // Also check persisted mapped network shares in HKCU\Network
            try
            {
                using var netKey = Registry.CurrentUser.OpenSubKey("Network");
                if (netKey != null)
                {
                    foreach (var letter in netKey.GetSubKeyNames())
                    {
                        using var sub = netKey.OpenSubKey(letter);
                        string? remote = sub?.GetValue("RemotePath")?.ToString();
                        if (!string.IsNullOrWhiteSpace(remote))
                            shares.Add(($"{Path.GetFileName(remote.TrimEnd('\\'))} ({letter}:)", remote));
                    }
                }
            }
            catch { }

            return shares;
        }
    }
}
