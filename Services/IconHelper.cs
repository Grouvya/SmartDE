using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GrouvyaDesktop.Services
{
    public static class IconHelper
    {
        private sealed class CachedIcon
        {
            public CachedIcon(ImageSource? icon, long accessOrder)
            {
                Icon = icon;
                AccessOrder = accessOrder;
                StoredUtcTicks = DateTime.UtcNow.Ticks;
            }

            public ImageSource? Icon { get; }
            public long AccessOrder;
            public long StoredUtcTicks { get; }
        }

        private const int MaximumCachedIcons = 512;
        private const int MaximumWindowCachedIcons = 128;
        private static long _cacheAccessOrder;
        private static readonly ConcurrentDictionary<string, CachedIcon> Cache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, CachedIcon> WindowIconCache = new(StringComparer.OrdinalIgnoreCase);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        private static bool TryGetCachedIcon(string key, out ImageSource? icon)
        {
            if (Cache.TryGetValue(key, out var entry))
            {
                if (entry.Icon == null && DateTime.UtcNow.Ticks - entry.StoredUtcTicks > TimeSpan.FromSeconds(15).Ticks)
                {
                    Cache.TryRemove(key, out _);
                    icon = null;
                    return false;
                }
                Interlocked.Exchange(ref entry.AccessOrder, Interlocked.Increment(ref _cacheAccessOrder));
                icon = entry.Icon;
                return true;
            }
            icon = null;
            return false;
        }

        private static void StoreCachedIcon(string key, ImageSource? icon)
        {
            Cache[key] = new CachedIcon(icon, Interlocked.Increment(ref _cacheAccessOrder));
            int excess = Cache.Count - MaximumCachedIcons;
            if (excess <= 0) return;

            // Keep the hot working set and evict only the least recently used
            // entries. The previous all-or-nothing clear made every icon cold
            // as soon as a large app catalog crossed its threshold.
            // Evict a batch so each following insert doesn't sort the whole cache again.
            foreach (var stale in Cache.OrderBy(pair => Volatile.Read(ref pair.Value.AccessOrder)).Take(excess + MaximumCachedIcons / 8))
                Cache.TryRemove(stale.Key, out _);
        }

        internal static bool TryGetCachedFileIcon(string path, out ImageSource? icon) => TryGetCachedIcon("FILE:" + path, out icon);

        /// <summary>Icon for a folder inside a listing. Ordinary folders share one image, so a
        /// directory with hundreds of subfolders doesn't ask the shell about each of them.</summary>
        internal static ImageSource? GetListedFolderIcon(string folderPath, FileAttributes attributes)
        {
            string descriptor = ResolveDesktopIniIcon(folderPath, out string? iconPath, out int iconIndex);
            if (!string.IsNullOrWhiteSpace(iconPath))
            {
                string cacheKey = $"DESKTOPINI:{folderPath}:{descriptor}";
                if (!TryGetCachedIcon(cacheKey, out var custom))
                {
                    custom = ExtractIconResource(iconPath, iconIndex);
                    StoreCachedIcon(cacheKey, custom);
                }
                if (custom != null) return custom;
            }
            // Windows only customizes folders marked read-only or system, or named with a CLSID.
            bool plain = descriptor == "missing" &&
                (attributes & (FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.ReparsePoint)) == 0 &&
                !folderPath.EndsWith('}');
            if (plain && GetIconForPath(@"C:\__smartde_generic_folder__", isDirectory: true) is { } generic) return generic;
            return GetIconForPath(folderPath, isDirectory: true);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

        [DllImport("shell32.dll", EntryPoint = "#727")]
        private static extern int SHGetImageList(int iImageList, ref Guid riid, out IImageList ppv);

        [DllImport("shell32.dll", EntryPoint = "SHDefExtractIconW", CharSet = CharSet.Unicode)]
        private static extern int SHDefExtractIcon(string pszIconFile, int iIndex, uint uFlags,
            out IntPtr phiconLarge, out IntPtr phiconSmall, uint nIconSize);

        [ComImport]
        [Guid("46EB5926-582E-4017-9FDF-E8998DAA0950")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IImageList
        {
            [PreserveSig] int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
            [PreserveSig] int ReplaceIcon(int i, IntPtr hicon, ref int pi);
            [PreserveSig] int SetOverlayImage(int iImage, int iOverlay);
            [PreserveSig] int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
            [PreserveSig] int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
            [PreserveSig] int Draw(IntPtr pimldp);
            [PreserveSig] int Remove(int i);
            [PreserveSig] int GetIcon(int i, int flags, out IntPtr picon);
        }

        private const uint SHGFI_ICON = 0x100;
        private const uint SHGFI_SYSICONINDEX = 0x4000;
        private const uint SHGFI_LARGEICON = 0x0;
        private const uint SHGFI_USEFILEATTRIBUTES = 0x10;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
        private const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        private const int SHIL_EXTRALARGE = 0x2; // 48x48
        private const int SHIL_JUMBO = 0x4;      // 256x256

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll")]
        private static extern bool IsHungAppWindow(IntPtr hwnd);

        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
        private static extern IntPtr GetClassLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetClassLongW")]
        private static extern uint GetClassLong32(IntPtr hWnd, int nIndex);

        public static ImageSource? GetIconForPath(string path, bool isDirectory = false)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (path.StartsWith("smartde://", StringComparison.OrdinalIgnoreCase))
            {
                if (path.Equals("smartde://emoji-folder-icon", StringComparison.OrdinalIgnoreCase))
                    return ColorfulIconHelper.GetEmojiFolderLogo();
                if (path.Equals("smartde://flipper-login", StringComparison.OrdinalIgnoreCase))
                    return ColorfulIconHelper.GetFlipperLogo();
                if (path.Equals("smartde://anivia-light", StringComparison.OrdinalIgnoreCase))
                    return ColorfulIconHelper.GetAniviaLightLogo();
                if (path.Equals("smartde://hardware-info", StringComparison.OrdinalIgnoreCase))
                    return ColorfulIconHelper.GetHardwareInfoLogo();
                if (path.Equals("smartde://batch-rename", StringComparison.OrdinalIgnoreCase))
                    return ColorfulIconHelper.GetIcon("batchrename");
                if (path.Equals("smartde://command-palette", StringComparison.OrdinalIgnoreCase))
                    return ColorfulIconHelper.GetIcon("commandpalette");
                if (path.Equals("smartde://run-dialog", StringComparison.OrdinalIgnoreCase))
                    return ColorfulIconHelper.GetIcon("terminal");
                return ColorfulIconHelper.GetAppLogo();
            }
            string? customFolderIconPath = null;
            int customFolderIconIndex = 0;
            string cacheKey = (isDirectory ? "DIR:" : "FILE:") + path;
            if (isDirectory)
            {
                string descriptor = ResolveDesktopIniIcon(path, out customFolderIconPath, out customFolderIconIndex);
                cacheKey += ":desktop.ini:" + descriptor;
            }
            if (TryGetCachedIcon(cacheKey, out var cached)) return cached;

            ImageSource? result = null;
            try
            {
                if (isDirectory && !string.IsNullOrWhiteSpace(customFolderIconPath))
                    result = ExtractIconResource(customFolderIconPath, customFolderIconIndex);

                if (path.Equals("ms-settings:", StringComparison.OrdinalIgnoreCase))
                {
                    path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "SystemSettingsAdminFlows.exe");
                    if (!File.Exists(path))
                        path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ImmersiveControlPanel", "SystemSettings.exe");
                }
                else if (path.StartsWith("shell:::", StringComparison.OrdinalIgnoreCase))
                {
                    path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "control.exe");
                }
                else if (!Path.IsPathRooted(path) && !path.Contains('\\'))
                {
                    string sys32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", path);
                    string win = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path);
                    if (File.Exists(sys32)) path = sys32;
                    else if (File.Exists(win)) path = win;
                }

                if (result == null)
                {
                    var shinfo = new SHFILEINFO();
                    uint attrs = 0;
                    uint attrFlag = 0;
                    if (!File.Exists(path) && !Directory.Exists(path))
                    {
                        attrFlag = SHGFI_USEFILEATTRIBUTES;
                        attrs = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
                    }

                    // Try high-resolution 48x48 / 256x256 system image list first
                    IntPtr hSys = SHGetFileInfo(path, attrs, ref shinfo, (uint)Marshal.SizeOf(shinfo), SHGFI_SYSICONINDEX | attrFlag);
                    if (hSys != IntPtr.Zero)
                    {
                        Guid iid = new("46EB5926-582E-4017-9FDF-E8998DAA0950");
                        foreach (int shil in new[] { SHIL_EXTRALARGE, SHIL_JUMBO })
                        {
                            if (SHGetImageList(shil, ref iid, out var imgList) == 0 && imgList != null)
                            {
                                try
                                {
                                    if (imgList.GetIcon(shinfo.iIcon, 0x0001 /* ILD_TRANSPARENT */, out IntPtr hHighIcon) == 0 && hHighIcon != IntPtr.Zero)
                                    {
                                        result = FromHIcon(hHighIcon);
                                        DestroyIcon(hHighIcon);
                                        if (result != null) break;
                                    }
                                }
                                finally
                                {
                                    try { Marshal.ReleaseComObject(imgList); } catch { }
                                }
                            }
                        }
                    }

                    if (result == null)
                    {
                        IntPtr hImg = SHGetFileInfo(path, attrs, ref shinfo, (uint)Marshal.SizeOf(shinfo), SHGFI_ICON | SHGFI_LARGEICON | attrFlag);
                        if (hImg != IntPtr.Zero && shinfo.hIcon != IntPtr.Zero)
                        {
                            result = FromHIcon(shinfo.hIcon);
                            DestroyIcon(shinfo.hIcon);
                        }
                    }
                }
            }
            catch { }

            if (IsFullyTransparent(result)) result = null;
            StoreCachedIcon(cacheKey, result);
            return result;
        }

        /// <summary>Returns an icon explicitly assigned to a folder in its desktop.ini file.</summary>
        public static ImageSource? GetDesktopIniFolderIcon(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath)) return null;
            string descriptor = ResolveDesktopIniIcon(folderPath, out string? iconPath, out int iconIndex);
            if (string.IsNullOrWhiteSpace(iconPath)) return null;

            string cacheKey = $"DESKTOPINI:{folderPath}:{descriptor}";
            if (TryGetCachedIcon(cacheKey, out var cached)) return cached;
            var icon = ExtractIconResource(iconPath, iconIndex);
            StoreCachedIcon(cacheKey, icon);
            return icon;
        }

        private static string ResolveDesktopIniIcon(string folderPath, out string? iconPath, out int iconIndex)
        {
            iconPath = null;
            iconIndex = 0;
            try
            {
                string folder = Path.GetFullPath(folderPath);
                string iniPath = Path.Combine(folder, "desktop.ini");
                if (!File.Exists(iniPath)) return "missing";
                var iniInfo = new FileInfo(iniPath);
                if (iniInfo.Length > 1024 * 1024) return $"oversized:{iniInfo.LastWriteTimeUtc.Ticks}:{iniInfo.Length}";
                string iniText = DecodeDesktopIni(File.ReadAllBytes(iniPath));

                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                bool inShellClassInfo = false;
                foreach (string rawLine in iniText.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line[0] is ';' or '#') continue;
                    if (line[0] == '[' && line[^1] == ']')
                    {
                        inShellClassInfo = line[1..^1].Trim().Equals(".ShellClassInfo", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }
                    if (!inShellClassInfo) continue;
                    int equals = line.IndexOf('=');
                    if (equals <= 0) continue;
                    values[line[..equals].Trim()] = line[(equals + 1)..].Trim();
                }

                string location = values.TryGetValue("IconResource", out string? resource) ? resource : "";
                if (!string.IsNullOrWhiteSpace(location))
                {
                    location = location.Trim().Trim('"');
                    int comma = location.LastIndexOf(',');
                    if (comma > 0 && int.TryParse(location[(comma + 1)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                    {
                        iconIndex = parsed;
                        location = location[..comma].Trim().Trim('"');
                    }
                }
                else if (values.TryGetValue("IconFile", out string? iconFile))
                {
                    location = iconFile.Trim().Trim('"');
                    if (values.TryGetValue("IconIndex", out string? indexText))
                        int.TryParse(indexText.Trim().Trim('"'), NumberStyles.Integer, CultureInfo.InvariantCulture, out iconIndex);
                }

                if (string.IsNullOrWhiteSpace(location))
                    return $"{iniInfo.LastWriteTimeUtc.Ticks}:none";

                if (location.StartsWith('@')) location = location[1..];
                location = Environment.ExpandEnvironmentVariables(location);
                if (!Path.IsPathRooted(location)) location = Path.Combine(folder, location);
                location = Path.GetFullPath(location);
                iconPath = location;

                string fileStamp = File.Exists(location)
                    ? $"{new FileInfo(location).LastWriteTimeUtc.Ticks}:{new FileInfo(location).Length}"
                    : "missing-icon-file";
                return $"{iniInfo.LastWriteTimeUtc.Ticks}:{location}:{iconIndex}:{fileStamp}";
            }
            catch
            {
                return "unreadable";
            }
        }

        private static string DecodeDesktopIni(byte[] bytes)
        {
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

            int nulOdd = 0;
            int sample = Math.Min(bytes.Length, 64);
            for (int i = 1; i < sample; i += 2)
                if (bytes[i] == 0) nulOdd++;
            if (sample >= 8 && nulOdd >= sample / 4)
                return Encoding.Unicode.GetString(bytes);

            try { return new UTF8Encoding(false, true).GetString(bytes); }
            catch (DecoderFallbackException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage).GetString(bytes);
            }
        }

        private static ImageSource? ExtractIconResource(string iconPath, int iconIndex)
        {
            IntPtr large = IntPtr.Zero;
            IntPtr small = IntPtr.Zero;
            try
            {
                SHDefExtractIcon(iconPath, iconIndex, 0, out large, out small, (uint)(96 | (32 << 16)));
                ImageSource? icon = large != IntPtr.Zero ? FromHIcon(large) : null;
                return IsFullyTransparent(icon) ? null : icon;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (large != IntPtr.Zero) DestroyIcon(large);
                if (small != IntPtr.Zero) DestroyIcon(small);
            }
        }

        public static ImageSource? GetWindowIcon(IntPtr hwnd, string? fallbackExePath = null)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return !string.IsNullOrWhiteSpace(fallbackExePath) ? GetIconForPath(fallbackExePath) : null;

            string cacheKey = $"HWND:{hwnd}:{fallbackExePath ?? ""}";
            if (WindowIconCache.TryGetValue(cacheKey, out var entry))
            {
                long ageTicks = DateTime.UtcNow.Ticks - entry.StoredUtcTicks;
                long ttlTicks = entry.Icon == null ? TimeSpan.FromSeconds(15).Ticks : TimeSpan.FromMinutes(2).Ticks;
                if (ageTicks <= ttlTicks)
                {
                    Interlocked.Exchange(ref entry.AccessOrder, Interlocked.Increment(ref _cacheAccessOrder));
                    return entry.Icon;
                }
                WindowIconCache.TryRemove(cacheKey, out _);
            }

            ImageSource? icon = null;
            try
            {
                if (!IsHungAppWindow(hwnd))
                {
                    const uint SMTO_ABORTIFHUNG = 0x0002;
                    const uint SMTO_BLOCK = 0x0001;
                    // Dock scans can inspect many unrelated app windows. Keep each
                    // cross-process icon probe short; if a window does not answer,
                    // the executable icon fallback below is safer than stalling the
                    // full scan for 75 ms per window.
                    const uint ICON_MESSAGE_TIMEOUT_MS = 12;
                    IntPtr hIcon = IntPtr.Zero;
                    // A timeout means the window isn't answering. Fall back to
                    // its class icon instead of waiting twice more.
                    foreach (int size in new[] { 1, 2, 0 })
                    {
                        if (SendMessageTimeout(hwnd, 0x007F, (IntPtr)size, IntPtr.Zero,
                            SMTO_ABORTIFHUNG | SMTO_BLOCK, ICON_MESSAGE_TIMEOUT_MS, out hIcon) == IntPtr.Zero)
                        {
                            hIcon = IntPtr.Zero;
                            break;
                        }
                        if (hIcon != IntPtr.Zero) break;
                    }
                    if (hIcon == IntPtr.Zero)
                        hIcon = IntPtr.Size == 8 ? GetClassLongPtr64(hwnd, -14 /* GCLP_HICON */) : (IntPtr)GetClassLong32(hwnd, -14);

                    if (hIcon != IntPtr.Zero)
                    {
                        var extracted = FromHIcon(hIcon);
                        if (!IsFullyTransparent(extracted))
                            icon = extracted;
                    }
                }
            }
            catch { }

            if (icon == null && !string.IsNullOrWhiteSpace(fallbackExePath))
                icon = GetIconForPath(fallbackExePath);

            StoreWindowCachedIcon(cacheKey, icon);
            return icon;
        }

        private static void StoreWindowCachedIcon(string key, ImageSource? icon)
        {
            WindowIconCache[key] = new CachedIcon(icon, Interlocked.Increment(ref _cacheAccessOrder));
            if (WindowIconCache.Count <= MaximumWindowCachedIcons) return;

            // Prune closed windows first before LRU eviction.
            foreach (var pair in WindowIconCache)
            {
                int sep1 = pair.Key.IndexOf(':');
                int sep2 = sep1 >= 0 ? pair.Key.IndexOf(':', sep1 + 1) : -1;
                if (sep2 > sep1 + 1 && long.TryParse(pair.Key.AsSpan(sep1 + 1, sep2 - sep1 - 1), out long rawHwnd))
                {
                    if (!IsWindow(new IntPtr(rawHwnd)))
                        WindowIconCache.TryRemove(pair.Key, out _);
                }
            }

            int excess = WindowIconCache.Count - MaximumWindowCachedIcons;
            if (excess <= 0) return;
            foreach (var stale in WindowIconCache.OrderBy(pair => Volatile.Read(ref pair.Value.AccessOrder)).Take(excess))
                WindowIconCache.TryRemove(stale.Key, out _);
        }

        public static void ClearCache()
        {
            Cache.Clear();
            WindowIconCache.Clear();
        }

        private static ImageSource? FromHIcon(IntPtr hIcon)
        {
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(
                    hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return ColorfulIconHelper.ToMonochromeOrTrack(src);
            }
            catch
            {
                return null;
            }
        }

        private static bool IsFullyTransparent(ImageSource? source)
        {
            if (source is not BitmapSource bitmap || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0 ||
                bitmap.PixelWidth > 1024 || bitmap.PixelHeight > 1024)
                return false;

            try
            {
                BitmapSource bgra = bitmap.Format == PixelFormats.Bgra32
                    ? bitmap
                    : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
                int stride = checked(bgra.PixelWidth * 4);
                var pixels = new byte[checked(stride * bgra.PixelHeight)];
                bgra.CopyPixels(pixels, stride, 0);
                for (int i = 3; i < pixels.Length; i += 4)
                    if (pixels[i] != 0) return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static (string TargetPath, string Arguments) ResolveShortcut(string lnkPath)
        {
            object? shell = null;
            object? shortcut = null;
            try
            {
                if (!lnkPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    return (lnkPath, "");

                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return (lnkPath, "");
                shell = Activator.CreateInstance(shellType);
                if (shell == null) return (lnkPath, "");
                dynamic dynShell = shell;
                dynamic dynShortcut = dynShell.CreateShortcut(lnkPath);
                shortcut = dynShortcut;
                string target = dynShortcut.TargetPath ?? lnkPath;
                string args = dynShortcut.Arguments ?? "";
                return (string.IsNullOrWhiteSpace(target) ? lnkPath : target, args);
            }
            catch
            {
                return (lnkPath, "");
            }
            finally
            {
                if (shortcut != null) try { Marshal.FinalReleaseComObject(shortcut); } catch { }
                if (shell != null) try { Marshal.FinalReleaseComObject(shell); } catch { }
            }
        }

        private static string QuoteWindowsCmdArg(string value)
        {
            var sb = new System.Text.StringBuilder(value.Length + 4);
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in value)
            {
                if (c is '\r' or '\n' or '\0') continue;
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        private static string WslShortcutArguments(string distro, string command, bool terminal, bool legacy = false)
        {
            string script = terminal
                ? $"{command}; exec bash"
                : $"if command -v smartde-wsl-connector >/dev/null 2>&1; then exec smartde-wsl-connector launch {command}; else exec {command}; fi";
            // wsl.exe rejects a quoted distro name, and "--" would expand the command twice.
            return legacy
                ? $"-d {QuoteWindowsCmdArg(distro)} --cd ~ -- bash -lc {QuoteWindowsCmdArg(script)}"
                : $"{WslService.DistroArg(distro)}--cd ~ --exec bash -lc {QuoteWindowsCmdArg(script)}";
        }

        public static (int Updated, int Failed) RepairWslShortcuts(string distro)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(distro, @"\A[a-zA-Z0-9._][a-zA-Z0-9._-]*\z"))
                throw new ArgumentException("Unsupported distribution name.");
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var wsl = WslService.GetWslExePath();
            if (!Directory.Exists(desktop) || !Path.IsPathFullyQualified(wsl) || !File.Exists(wsl))
                throw new IOException("The desktop or WSL executable is unavailable.");
            var apps = WslService.GetDistroApps(distro);
            if (apps.Count == 0) throw new IOException("No WSL applications were found. Check the selected distribution.");
            var replacements = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var app in apps)
            {
                string raw = app.Exec.Trim();
                if (!WslService.TryPrepareWslExec(raw, out var quoted, out _, preserveWrapper: true)) continue;
                var newArgs = WslShortcutArguments(distro, quoted, app.IsTerminal);
                replacements[WslShortcutArguments(distro, raw, app.IsTerminal, legacy: true)] = newArgs;
                replacements[WslShortcutArguments(distro, quoted, app.IsTerminal, legacy: true)] = newArgs;
            }
            replacements[WslShortcutArguments(distro, "bash", true, legacy: true)] = WslShortcutArguments(distro, "bash", true);

            int updated = 0, failed = 0;
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
            try
            {
                foreach (string path in Directory.EnumerateFiles(desktop, "*.lnk"))
                {
                    string temp = Path.Combine(desktop, Guid.NewGuid().ToString("N") + ".lnk");
                    bool copied = false;
                    try
                    {
                        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                        var original = ResolveShortcut(path);
                        if (!wsl.Equals(original.TargetPath, StringComparison.OrdinalIgnoreCase) ||
                            !replacements.TryGetValue(original.Arguments, out var args)) continue;
                        File.Copy(path, temp, false);
                        copied = true;
                        dynamic link = shell.CreateShortcut(temp);
                        try
                        {
                            link.Arguments = args;
                            link.Save();
                        }
                        finally { Marshal.FinalReleaseComObject(link); }
                        var saved = ResolveShortcut(temp);
                        if (!wsl.Equals(saved.TargetPath, StringComparison.OrdinalIgnoreCase) ||
                            saved.Arguments != args || ResolveShortcut(path) != original)
                            throw new IOException("Shortcut changed or could not be saved.");
                        File.Replace(temp, path, path + "." + Guid.NewGuid().ToString("N") + ".bak");
                        copied = false;
                        updated++;
                    }
                    catch { failed++; }
                    finally { if (copied) try { File.Delete(temp); } catch { } }
                }
            }
            finally { Marshal.FinalReleaseComObject(shell); }
            return (updated, failed);
        }

        public static bool CreateDesktopShortcut(string name, string targetPath, string arguments = "")
        {
            object? shell = null;
            object? shortcut = null;
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string safeName = string.Join("_", name.Split(Path.GetInvalidFileNameChars())).Trim();
                if (string.IsNullOrWhiteSpace(safeName)) safeName = "Shortcut";

                bool isUrlFile = targetPath.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && File.Exists(targetPath);
                string linkExt = isUrlFile ? ".url" : ".lnk";
                string lnkFile = Path.Combine(desktop, safeName + linkExt);
                int idx = 1;
                while (File.Exists(lnkFile))
                {
                    lnkFile = Path.Combine(desktop, $"{safeName} ({idx++}){linkExt}");
                }
                // Copying an existing shortcut keeps its icon, arguments and working folder.
                if (isUrlFile || (targetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(targetPath) &&
                                  (string.IsNullOrEmpty(arguments) || ResolveShortcut(targetPath).Arguments == arguments)))
                {
                    File.Copy(targetPath, lnkFile);
                    File.SetAttributes(lnkFile, FileAttributes.Normal);
                    return true;
                }

                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return false;
                shell = Activator.CreateInstance(shellType);
                if (shell == null) return false;
                dynamic dynShell = shell;
                dynamic dynShortcut = dynShell.CreateShortcut(lnkFile);
                shortcut = dynShortcut;
                if (targetPath.StartsWith("wsl-app://", StringComparison.OrdinalIgnoreCase) ||
                    targetPath.StartsWith("wsl-term://", StringComparison.OrdinalIgnoreCase))
                {
                    bool isTerm = targetPath.StartsWith("wsl-term://", StringComparison.OrdinalIgnoreCase);
                    string rest = targetPath.Substring(isTerm ? "wsl-term://".Length : "wsl-app://".Length);
                    int slash = rest.IndexOf('/');
                    string distro = (slash > 0 ? rest.Substring(0, slash) : rest).Trim();
                    string exec = (slash > 0 ? rest.Substring(slash + 1) : "bash").Trim();
                    if (string.IsNullOrWhiteSpace(distro) || distro.StartsWith('-') ||
                        !System.Text.RegularExpressions.Regex.IsMatch(distro, @"^[a-zA-Z0-9._-]+$"))
                        return false;
                    if (!WslService.TryPrepareWslExec(exec, out string safeCommand, out _, preserveWrapper: true))
                        return false;
                    dynShortcut.TargetPath = WslService.GetWslExePath();
                    dynShortcut.Arguments = WslShortcutArguments(distro, safeCommand, isTerm);
                }
                else if (targetPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ||
                         targetPath.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
                {
                    // A .lnk cannot point straight at a Store app or a settings page.
                    dynShortcut.TargetPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    dynShortcut.Arguments = targetPath;
                }
                else if (targetPath.StartsWith("wsl-files://", StringComparison.OrdinalIgnoreCase))
                {
                    dynShortcut.TargetPath = WslService.GetWslUncRoot(targetPath["wsl-files://".Length..].Trim('/'));
                }
                else if (targetPath.Contains("://"))
                {
                    return false;
                }
                else
                {
                    dynShortcut.TargetPath = targetPath;
                    if (!string.IsNullOrWhiteSpace(arguments))
                        dynShortcut.Arguments = arguments;
                    if (File.Exists(targetPath))
                        dynShortcut.WorkingDirectory = Path.GetDirectoryName(targetPath) ?? "";
                }
                dynShortcut.Save();
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (shortcut != null) try { Marshal.FinalReleaseComObject(shortcut); } catch { }
                if (shell != null) try { Marshal.FinalReleaseComObject(shell); } catch { }
            }
        }
    }
}
