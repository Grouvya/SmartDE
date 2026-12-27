using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GrouvyaDesktop.Services
{
    public static class IconHelper
    {
        private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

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

        [ComImport]
        [Guid("46EB5926-582E-4017-9FDF-E8998DAA0950")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IImageList
        {
            int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
            int ReplaceIcon(int i, IntPtr hicon, ref int pi);
            int SetOverlayImage(int iImage, int iOverlay);
            int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
            int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
            int Draw(IntPtr pimldp);
            int Remove(int i);
            int GetIcon(int i, int flags, out IntPtr picon);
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
            string cacheKey = (isDirectory ? "DIR:" : "FILE:") + path;
            if (Cache.TryGetValue(cacheKey, out var cached)) return cached;

            ImageSource? result = null;
            try
            {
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
            catch { }

            Cache[cacheKey] = result;
            return result;
        }

        public static ImageSource? GetWindowIcon(IntPtr hwnd, string? fallbackExePath = null)
        {
            string cacheKey = $"HWND:{hwnd}";
            if (Cache.TryGetValue(cacheKey, out var cached) && cached != null)
                return cached;

            ImageSource? icon = null;
            try
            {
                if (!IsHungAppWindow(hwnd))
                {
                    const uint SMTO_ABORTIFHUNG = 0x0002;
                    const uint SMTO_BLOCK = 0x0001;
                    IntPtr hIcon = IntPtr.Zero;
                    SendMessageTimeout(hwnd, 0x007F /* WM_GETICON */, (IntPtr)1 /* ICON_BIG */, IntPtr.Zero, SMTO_ABORTIFHUNG | SMTO_BLOCK, 25, out hIcon);
                    if (hIcon == IntPtr.Zero)
                        SendMessageTimeout(hwnd, 0x007F, (IntPtr)2 /* ICON_SMALL2 */, IntPtr.Zero, SMTO_ABORTIFHUNG | SMTO_BLOCK, 25, out hIcon);
                    if (hIcon == IntPtr.Zero)
                        SendMessageTimeout(hwnd, 0x007F, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG | SMTO_BLOCK, 25, out hIcon);
                    if (hIcon == IntPtr.Zero)
                        hIcon = IntPtr.Size == 8 ? GetClassLongPtr64(hwnd, -14 /* GCLP_HICON */) : (IntPtr)GetClassLong32(hwnd, -14);

                    if (hIcon != IntPtr.Zero)
                        icon = FromHIcon(hIcon);
                }
            }
            catch { }

            if (icon == null && !string.IsNullOrWhiteSpace(fallbackExePath))
                icon = GetIconForPath(fallbackExePath);

            if (icon != null)
            {
                if (Cache.Count > 300) Cache.Clear();
                Cache[cacheKey] = icon;
            }
            return icon;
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
                return src;
            }
            catch
            {
                return null;
            }
        }

        public static (string TargetPath, string Arguments) ResolveShortcut(string lnkPath)
        {
            try
            {
                if (!lnkPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    return (lnkPath, "");

                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return (lnkPath, "");
                dynamic? shell = Activator.CreateInstance(shellType);
                if (shell == null) return (lnkPath, "");
                dynamic shortcut = shell.CreateShortcut(lnkPath);
                string target = shortcut.TargetPath ?? lnkPath;
                string args = shortcut.Arguments ?? "";
                Marshal.FinalReleaseComObject(shortcut);
                Marshal.FinalReleaseComObject(shell);
                return (string.IsNullOrWhiteSpace(target) ? lnkPath : target, args);
            }
            catch
            {
                return (lnkPath, "");
            }
        }

        public static bool CreateDesktopShortcut(string name, string targetPath, string arguments = "")
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string safeName = string.Join("_", name.Split(Path.GetInvalidFileNameChars())).Trim();
                if (string.IsNullOrWhiteSpace(safeName)) safeName = "Shortcut";

                string lnkFile = Path.Combine(desktop, safeName + ".lnk");
                int idx = 1;
                while (File.Exists(lnkFile))
                {
                    lnkFile = Path.Combine(desktop, $"{safeName} ({idx++}).lnk");
                }

                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return false;
                dynamic? shell = Activator.CreateInstance(shellType);
                if (shell == null) return false;
                dynamic shortcut = shell.CreateShortcut(lnkFile);
                if (targetPath.StartsWith("wsl-app://", StringComparison.OrdinalIgnoreCase) ||
                    targetPath.StartsWith("wsl-term://", StringComparison.OrdinalIgnoreCase))
                {
                    bool isTerm = targetPath.StartsWith("wsl-term://", StringComparison.OrdinalIgnoreCase);
                    string rest = targetPath.Substring(isTerm ? "wsl-term://".Length : "wsl-app://".Length);
                    int slash = rest.IndexOf('/');
                    string distro = slash > 0 ? rest.Substring(0, slash) : rest;
                    string exec = slash > 0 ? rest.Substring(slash + 1) : "bash";
                    shortcut.TargetPath = WslService.GetWslExePath();
                    shortcut.Arguments = isTerm
                        ? $"-d {distro} --cd ~ -- bash -lc \"{exec}; exec bash\""
                        : $"-d {distro} --cd ~ -- bash -lc \"if command -v smartde-wsl-connector >/dev/null 2>&1; then exec smartde-wsl-connector launch {exec}; else exec {exec}; fi\"";
                }
                else
                {
                    shortcut.TargetPath = targetPath;
                    if (!string.IsNullOrWhiteSpace(arguments))
                        shortcut.Arguments = arguments;
                    if (File.Exists(targetPath))
                        shortcut.WorkingDirectory = Path.GetDirectoryName(targetPath) ?? "";
                }
                shortcut.Save();
                Marshal.FinalReleaseComObject(shortcut);
                Marshal.FinalReleaseComObject(shell);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
