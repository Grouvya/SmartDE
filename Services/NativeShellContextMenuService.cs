using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GrouvyaDesktop.Services
{
    public sealed class NativeMenuExtraItem
    {
        public string Text { get; set; } = "";
        public Action? OnClick { get; set; }
        public bool IsSeparator { get; set; }
        public bool IsDisabled { get; set; }
        public bool IsChecked { get; set; }
        public List<NativeMenuExtraItem>? SubItems { get; set; }

        public static NativeMenuExtraItem Separator() => new() { IsSeparator = true };

        public static NativeMenuExtraItem Item(string text, Action onClick, bool disabled = false, bool isChecked = false) =>
            new() { Text = text, OnClick = onClick, IsDisabled = disabled, IsChecked = isChecked };

        public static NativeMenuExtraItem Submenu(string text, List<NativeMenuExtraItem> subItems, bool disabled = false) =>
            new() { Text = text, SubItems = subItems, IsDisabled = disabled };
    }

    /// <summary>
    /// Lets a file view handle the shell verbs that need host cooperation and
    /// learn whether a shell command actually ran.
    /// </summary>
    public sealed class NativeMenuHost
    {
        public Action? OnRename { get; init; }
        public Action? OnOpen { get; init; }
        public bool ShellCommandInvoked { get; internal set; }
    }

    /// <summary>
    /// Native Windows Shell click &amp; right-click forwarding via COM IShellFolder / IContextMenu / IContextMenu2 / IContextMenu3.
    /// Displays the genuine Windows Explorer / Desktop context menu (7-Zip, WinRAR, Git, Visual Studio, Defender,
    /// Send To, Open With, Display settings, Personalise, New, Cut/Copy/Paste, Properties, etc.) with Smart DE's
    /// custom options seamlessly merged into the exact same Win32 HMENU on normal right-click.
    /// </summary>
    public static class NativeShellContextMenuService
    {
        private const uint CmdFirst = 1;
        private const uint CmdLast = 0x6FFF;
        private const uint ExtraCmdFirst = 0x7000;
        private const uint ExtraCmdLast = 0x7FFE;

        private const uint CMF_NORMAL = 0x00000000;
        private const uint CMF_DEFAULTONLY = 0x00000001;
        private const uint CMF_EXPLORE = 0x00000004;
        private const uint CMF_CANRENAME = 0x00000010;
        private const uint CMF_EXTENDEDVERBS = 0x00000100;

        private const uint TPM_LEFTALIGN = 0x0000;
        private const uint TPM_TOPALIGN = 0x0000;
        private const uint TPM_RIGHTBUTTON = 0x0002;
        private const uint TPM_RETURNCMD = 0x0100;

        private const uint MF_STRING = 0x00000000;
        private const uint MF_GRAYED = 0x00000001;
        private const uint MF_CHECKED = 0x00000008;
        private const uint MF_POPUP = 0x00000010;
        private const uint MF_SEPARATOR = 0x00000800;

        private const uint CMIC_MASK_UNICODE = 0x00004000;
        private const uint CMIC_MASK_PTINVOKE = 0x20000000;
        private const uint CMIC_MASK_SHIFT_DOWN = 0x10000000;
        private const uint CMIC_MASK_CONTROL_DOWN = 0x40000000;

        private const int SW_SHOWNORMAL = 1;

        private const int WM_NULL = 0x0000;
        private const int WM_INITMENUPOPUP = 0x0117;
        private const int WM_DRAWITEM = 0x002B;
        private const int WM_MEASUREITEM = 0x002C;
        private const int WM_MENUCHAR = 0x0120;

        private static readonly Guid IID_IShellFolder = new("000214E6-0000-0000-C000-000000000046");
        private static readonly Guid IID_IContextMenu = new("000214E4-0000-0000-C000-000000000046");

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CMINVOKECOMMANDINFOEX
        {
            public uint cbSize;
            public uint fMask;
            public IntPtr hwnd;
            public IntPtr lpVerb;
            public IntPtr lpParameters;
            public IntPtr lpDirectory;
            public int nShow;
            public uint dwHotKey;
            public IntPtr hIcon;
            public IntPtr lpTitle;
            public IntPtr lpVerbW;
            public IntPtr lpParametersW;
            public IntPtr lpDirectoryW;
            public IntPtr lpTitleW;
            public POINT ptInvoke;
        }

        [ComImport]
        [Guid("000214E6-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellFolder
        {
            [PreserveSig]
            int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName,
                ref uint pchEaten, out IntPtr ppidl, ref uint pdwAttributes);

            [PreserveSig]
            int EnumObjects(IntPtr hwnd, uint grfFlags, out IntPtr ppenumIDList);

            [PreserveSig]
            int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);

            [PreserveSig]
            int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);

            [PreserveSig]
            int CompareIDs(IntPtr lParam, IntPtr pidl1, IntPtr pidl2);

            [PreserveSig]
            int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);

            [PreserveSig]
            int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint rgfInOut);

            [PreserveSig]
            int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl,
                ref Guid riid, IntPtr rgfReserved, out IntPtr ppv);

            [PreserveSig]
            int GetDisplayNameOf(IntPtr pidl, uint uFlags, IntPtr pName);

            [PreserveSig]
            int SetNameOf(IntPtr hwnd, IntPtr pidl, [MarshalAs(UnmanagedType.LPWStr)] string pszName,
                uint uFlags, out IntPtr ppidlOut);
        }

        [ComImport]
        [Guid("000214E4-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu
        {
            [PreserveSig]
            int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);

            [PreserveSig]
            int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);

            [PreserveSig]
            int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
        }

        [ComImport]
        [Guid("000214F4-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu2
        {
            [PreserveSig]
            int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);

            [PreserveSig]
            int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);

            [PreserveSig]
            int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);

            [PreserveSig]
            int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        }

        [ComImport]
        [Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu3
        {
            [PreserveSig]
            int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);

            [PreserveSig]
            int InvokeCommand(ref CMINVOKECOMMANDINFOEX pici);

            [PreserveSig]
            int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);

            [PreserveSig]
            int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);

            [PreserveSig]
            int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr plResult);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHParseDisplayName(string pszName, IntPtr pbc, out IntPtr ppidl, uint sfgaoIn, out uint psfgaoOut);

        [DllImport("shell32.dll")]
        private static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr ppidlLast);

        [DllImport("shell32.dll")]
        private static extern int SHGetDesktopFolder(out IShellFolder ppshf);

        [DllImport("ole32.dll")]
        private static extern void CoTaskMemFree(IntPtr pv);

        [DllImport("user32.dll")]
        private static extern IntPtr CreatePopupMenu();

        [DllImport("user32.dll")]
        private static extern bool DestroyMenu(IntPtr hMenu);

        [DllImport("user32.dll")]
        private static extern int GetMenuItemCount(IntPtr hMenu);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

        [DllImport("user32.dll")]
        private static extern uint TrackPopupMenuEx(IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

        [DllImport("user32.dll")]
        private static extern int GetMenuDefaultItem(IntPtr hMenu, uint fByPos, uint gmdiFlags);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        public static POINT GetCurrentCursorPos()
        {
            GetCursorPos(out POINT pt);
            return pt;
        }

        /// <summary>
        /// Native left/double-click forwarding: invokes the Windows Shell default verb (CMF_DEFAULTONLY)
        /// via IContextMenu for the target path (files, .lnk, .url, shell::: items, etc.), falling back
        /// cleanly to Win32ShellService.Launch if no default verb is returned.
        /// </summary>
        public static bool InvokeDefaultVerb(Window? owner, string path, string? displayName = null)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;

            IntPtr ownerHwnd = owner != null ? new WindowInteropHelper(owner).Handle : IntPtr.Zero;
            var fullPidls = new List<IntPtr>();
            IntPtr hMenu = IntPtr.Zero;
            IShellFolder? parentFolder = null;
            IContextMenu? cm = null;

            try
            {
                if (TryBindContextMenu(ownerHwnd, new[] { path }, fullPidls, out parentFolder, out cm, out string? workDir) && cm != null)
                {
                    hMenu = CreatePopupMenu();
                    if (hMenu != IntPtr.Zero)
                    {
                        int hr = cm.QueryContextMenu(hMenu, 0, CmdFirst, CmdLast, CMF_DEFAULTONLY);
                        if (hr >= 0)
                        {
                            int defId = GetMenuDefaultItem(hMenu, 0, 0);
                            if (defId >= (int)CmdFirst && defId <= (int)CmdLast)
                            {
                                GetCursorPos(out POINT pt);
                                if (InvokeMenuCommand(cm, ownerHwnd, (uint)defId - CmdFirst, pt, workDir))
                                    return true;
                            }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                CleanupCom(hMenu, fullPidls, cm, parentFolder);
            }

            Win32ShellService.Launch(path, displayName: displayName);
            return true;
        }

        /// <summary>
        /// Displays the real native Windows Explorer right-click context menu (including all shell extensions)
        /// for one or more file/folder paths at the cursor position, optionally merging Smart DE extra items
        /// into the exact same native HMENU.
        /// </summary>
        public static bool ShowForItems(
            Window owner,
            IReadOnlyList<string> paths,
            IReadOnlyList<NativeMenuExtraItem>? extraItems = null,
            POINT? screenPt = null,
            NativeMenuHost? host = null)
        {
            if (owner == null || paths == null || paths.Count == 0) return false;
            var validPaths = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (validPaths.Count == 0) return false;

            IntPtr ownerHwnd = new WindowInteropHelper(owner).Handle;
            if (ownerHwnd == IntPtr.Zero) return false;

            var fullPidls = new List<IntPtr>();
            IShellFolder? parentFolder = null;
            IContextMenu? cm = null;

            try
            {
                if (!TryBindContextMenu(ownerHwnd, validPaths, fullPidls, out parentFolder, out cm, out string? workDir) || cm == null)
                    return false;

                return TrackAndInvokeContextMenu(ownerHwnd, cm, extraItems, screenPt, workDir, host);
            }
            catch (Exception ex)
            {
                AppLog.Write($"NativeShellContextMenu.ShowForItems failed: {ex.Message}");
                return false;
            }
            finally
            {
                CleanupCom(IntPtr.Zero, fullPidls, cm, parentFolder);
            }
        }

        /// <summary>
        /// Displays the real native Windows Explorer / Desktop background right-click context menu
        /// (Display settings, Personalise, NVIDIA Control Panel, New, Paste, Git Bash, Properties, etc.)
        /// with Smart DE extra items merged directly into the same HMENU.
        /// </summary>
        public static bool ShowForFolderBackground(
            Window owner,
            string folderPath,
            IReadOnlyList<NativeMenuExtraItem>? extraItems = null,
            bool isTrueDesktop = false,
            POINT? screenPt = null,
            NativeMenuHost? host = null)
        {
            if (owner == null || string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return false;

            IntPtr ownerHwnd = new WindowInteropHelper(owner).Handle;
            if (ownerHwnd == IntPtr.Zero) return false;

            IntPtr folderPidl = IntPtr.Zero;
            IShellFolder? desktop = null;
            IShellFolder? folder = null;
            IContextMenu? cm = null;

            try
            {
                if (SHGetDesktopFolder(out desktop) != 0 || desktop == null)
                    return false;

                Guid iidCm = IID_IContextMenu;

                // For the Windows Desktop itself, SHGetDesktopFolder().CreateViewObject gives the genuine
                // Desktop context menu (Display settings, Personalise, GPU Control Panel, New, Git, etc.).
                if (isTrueDesktop)
                {
                    if (desktop.CreateViewObject(ownerHwnd, ref iidCm, out IntPtr pDesktopCm) == 0 && pDesktopCm != IntPtr.Zero)
                    {
                        try { cm = (IContextMenu)Marshal.GetObjectForIUnknown(pDesktopCm); }
                        finally { Marshal.Release(pDesktopCm); }
                    }
                }

                if (cm == null)
                {
                    if (SHParseDisplayName(folderPath, IntPtr.Zero, out folderPidl, 0, out _) != 0 || folderPidl == IntPtr.Zero)
                        return false;

                    Guid iidFolder = IID_IShellFolder;
                    if (desktop.BindToObject(folderPidl, IntPtr.Zero, ref iidFolder, out IntPtr pFolder) != 0 || pFolder == IntPtr.Zero)
                        return false;

                    try { folder = (IShellFolder)Marshal.GetObjectForIUnknown(pFolder); }
                    finally { Marshal.Release(pFolder); }

                    if (folder.CreateViewObject(ownerHwnd, ref iidCm, out IntPtr pCm) != 0 || pCm == IntPtr.Zero)
                        return false;

                    try { cm = (IContextMenu)Marshal.GetObjectForIUnknown(pCm); }
                    finally { Marshal.Release(pCm); }
                }

                return TrackAndInvokeContextMenu(ownerHwnd, cm, extraItems, screenPt, folderPath, host);
            }
            catch (Exception ex)
            {
                AppLog.Write($"NativeShellContextMenu.ShowForFolderBackground failed: {ex.Message}");
                return false;
            }
            finally
            {
                if (cm != null) try { Marshal.ReleaseComObject(cm); } catch { }
                if (folder != null) try { Marshal.ReleaseComObject(folder); } catch { }
                if (desktop != null) try { Marshal.ReleaseComObject(desktop); } catch { }
                if (folderPidl != IntPtr.Zero) CoTaskMemFree(folderPidl);
            }
        }

        private static bool TryBindContextMenu(
            IntPtr ownerHwnd,
            IReadOnlyList<string> paths,
            List<IntPtr> fullPidls,
            out IShellFolder? parentFolder,
            out IContextMenu? contextMenu,
            out string? workDir)
        {
            parentFolder = null;
            contextMenu = null;
            workDir = null;

            // IShellFolder.GetUIObjectOf requires all child PIDLs to belong to the SAME parent folder.
            string? firstParent = null;
            try
            {
                string trimmed0 = paths[0].TrimEnd('\\');
                firstParent = Path.GetDirectoryName(trimmed0);
                workDir = !string.IsNullOrWhiteSpace(firstParent) && Directory.Exists(firstParent) ? firstParent : null;
            }
            catch { }

            var childPidls = new List<IntPtr>();
            Guid iidFolder = IID_IShellFolder;

            foreach (string rawPath in paths)
            {
                if (childPidls.Count > 0 && !string.IsNullOrWhiteSpace(firstParent))
                {
                    try
                    {
                        string? pDir = Path.GetDirectoryName(rawPath.TrimEnd('\\'));
                        if (!string.Equals(pDir, firstParent, StringComparison.OrdinalIgnoreCase))
                            continue;
                    }
                    catch { continue; }
                }

                if (SHParseDisplayName(rawPath, IntPtr.Zero, out IntPtr pidl, 0, out _) != 0 || pidl == IntPtr.Zero)
                    continue;
                fullPidls.Add(pidl);

                if (SHBindToParent(pidl, ref iidFolder, out IntPtr pParent, out IntPtr pidlChild) != 0 || pParent == IntPtr.Zero)
                    continue;

                if (parentFolder == null)
                {
                    try { parentFolder = (IShellFolder)Marshal.GetObjectForIUnknown(pParent); }
                    finally { Marshal.Release(pParent); }
                }
                else
                {
                    Marshal.Release(pParent);
                }

                if (pidlChild != IntPtr.Zero)
                    childPidls.Add(pidlChild);
            }

            if (parentFolder == null || childPidls.Count == 0)
                return false;

            Guid iidCm = IID_IContextMenu;
            int hr = parentFolder.GetUIObjectOf(
                ownerHwnd,
                (uint)childPidls.Count,
                childPidls.ToArray(),
                ref iidCm,
                IntPtr.Zero,
                out IntPtr pCm);

            if (hr != 0 || pCm == IntPtr.Zero)
                return false;

            try
            {
                contextMenu = (IContextMenu)Marshal.GetObjectForIUnknown(pCm);
                return contextMenu != null;
            }
            finally
            {
                Marshal.Release(pCm);
            }
        }

        private static bool TrackAndInvokeContextMenu(
            IntPtr realOwnerHwnd,
            IContextMenu cm,
            IReadOnlyList<NativeMenuExtraItem>? extraItems,
            POINT? screenPt,
            string? workDir,
            NativeMenuHost? host)
        {
            IntPtr hMenu = CreatePopupMenu();
            if (hMenu == IntPtr.Zero) return false;

            IContextMenu2? cm2 = cm as IContextMenu2;
            IContextMenu3? cm3 = cm as IContextMenu3;

            POINT pt;
            if (screenPt.HasValue) pt = screenPt.Value;
            else GetCursorPos(out pt);

            // Use a dedicated temporary topmost Win32 popup host for TrackPopupMenuEx so
            // DesktopIconsWindow's HWND_BOTTOM + Activated->SendToBottom() never interferes,
            // and owner-drawn shell submenus (Open with, Send to, New, 7-Zip, etc.) dispatch cleanly.
            var hostParams = new HwndSourceParameters("SmartDeNativeShellMenuHost")
            {
                PositionX = pt.X,
                PositionY = pt.Y,
                Width = 0,
                Height = 0,
                WindowStyle = unchecked((int)0x80000000), // WS_POPUP
                ExtendedWindowStyle = 0x00000080 | 0x00000008 // WS_EX_TOOLWINDOW | WS_EX_TOPMOST
            };

            HwndSource? menuHost = null;
            IntPtr menuHookHwnd = realOwnerHwnd;

            IntPtr MenuHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                if (msg is WM_INITMENUPOPUP or WM_DRAWITEM or WM_MEASUREITEM or WM_MENUCHAR)
                {
                    try
                    {
                        if (cm3 != null)
                        {
                            if (cm3.HandleMenuMsg2((uint)msg, wParam, lParam, out IntPtr res) == 0)
                            {
                                handled = true;
                                return res;
                            }
                        }
                        else if (cm2 != null && msg != WM_MENUCHAR)
                        {
                            if (cm2.HandleMenuMsg((uint)msg, wParam, lParam) == 0)
                            {
                                handled = true;
                                return IntPtr.Zero;
                            }
                        }
                    }
                    catch { }
                }
                return IntPtr.Zero;
            }

            try
            {
                uint flags = CMF_NORMAL | CMF_EXPLORE;
                if (host == null || host.OnRename != null) flags |= CMF_CANRENAME;
                if ((GetKeyState(0x10 /* VK_SHIFT */) & 0x8000) != 0)
                    flags |= CMF_EXTENDEDVERBS;

                if (cm.QueryContextMenu(hMenu, 0, CmdFirst, CmdLast, flags) < 0)
                    return false;

                var extraHandlers = new Dictionary<uint, Action>();
                if (extraItems != null && extraItems.Count > 0)
                {
                    uint nextId = ExtraCmdFirst;
                    if (GetMenuItemCount(hMenu) > 0)
                        AppendMenu(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);
                    AppendExtraItems(hMenu, extraItems, extraHandlers, ref nextId);
                }

                menuHost = new HwndSource(hostParams);
                menuHookHwnd = menuHost.Handle;
                menuHost.AddHook(MenuHook);

                SetForegroundWindow(menuHookHwnd);
                uint selected = TrackPopupMenuEx(
                    hMenu,
                    TPM_LEFTALIGN | TPM_TOPALIGN | TPM_RIGHTBUTTON | TPM_RETURNCMD,
                    pt.X, pt.Y,
                    menuHookHwnd,
                    IntPtr.Zero);
                PostMessage(menuHookHwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);

                if (selected >= ExtraCmdFirst && selected <= ExtraCmdLast)
                {
                    if (extraHandlers.TryGetValue(selected, out var action))
                    {
                        try { action(); }
                        catch (Exception ex) { AppLog.Write($"NativeMenu extra action error: {ex.Message}"); }
                    }
                    return true;
                }

                if (selected >= CmdFirst && selected <= CmdLast)
                {
                    if (host != null)
                    {
                        string verb = GetVerb(cm, selected - CmdFirst).ToLowerInvariant();
                        Action? handled = verb switch
                        {
                            "rename" => host.OnRename,
                            "open" or "explore" or "smartdefilemanager" => host.OnOpen,
                            _ => null
                        };
                        if (handled != null)
                        {
                            SetForegroundWindow(realOwnerHwnd);
                            try { handled(); }
                            catch (Exception ex) { AppLog.Write($"NativeMenu {verb} error: {ex.Message}"); }
                            return true;
                        }
                        host.ShellCommandInvoked = true;
                    }
                    InvokeMenuCommand(cm, realOwnerHwnd, selected - CmdFirst, pt, workDir);
                    return true;
                }

                // User clicked outside / pressed Escape — native menu was still shown cleanly
                return true;
            }
            finally
            {
                try { menuHost?.RemoveHook(MenuHook); } catch { }
                try { menuHost?.Dispose(); } catch { }
                DestroyMenu(hMenu);
            }
        }

        private static string GetVerb(IContextMenu cm, uint cmdOffset)
        {
            const int chars = 260;
            IntPtr buffer = Marshal.AllocHGlobal(chars * 2);
            try
            {
                Marshal.Copy(new byte[chars * 2], 0, buffer, chars * 2);
                return cm.GetCommandString((UIntPtr)cmdOffset, 4 /* GCS_VERBW */, IntPtr.Zero, buffer, chars - 1) == 0
                    ? Marshal.PtrToStringUni(buffer) ?? ""
                    : "";
            }
            catch { return ""; }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private static void AppendExtraItems(
            IntPtr hMenu,
            IReadOnlyList<NativeMenuExtraItem> items,
            Dictionary<uint, Action> handlers,
            ref uint nextId)
        {
            foreach (var item in items)
            {
                if (nextId > ExtraCmdLast) break;

                if (item.IsSeparator)
                {
                    AppendMenu(hMenu, MF_SEPARATOR, UIntPtr.Zero, null);
                    continue;
                }

                string label = (item.Text ?? "").Replace("&", "&&");
                if (item.SubItems != null && item.SubItems.Count > 0)
                {
                    IntPtr sub = CreatePopupMenu();
                    if (sub == IntPtr.Zero) continue;
                    AppendExtraItems(sub, item.SubItems, handlers, ref nextId);
                    uint subFlags = MF_POPUP | MF_STRING | (item.IsDisabled ? MF_GRAYED : 0);
                    AppendMenu(hMenu, subFlags, (UIntPtr)(ulong)sub.ToInt64(), label);
                }
                else
                {
                    uint id = nextId++;
                    if (item.OnClick != null)
                        handlers[id] = item.OnClick;
                    uint itemFlags = MF_STRING
                        | (item.IsDisabled ? MF_GRAYED : 0)
                        | (item.IsChecked ? MF_CHECKED : 0);
                    AppendMenu(hMenu, itemFlags, (UIntPtr)id, label);
                }
            }
        }

        private static bool InvokeMenuCommand(IContextMenu cm, IntPtr ownerHwnd, uint cmdOffset, POINT pt, string? workDir)
        {
            IntPtr dirAnsi = IntPtr.Zero;
            IntPtr dirUni = IntPtr.Zero;
            try
            {
                if (!string.IsNullOrWhiteSpace(workDir) && Directory.Exists(workDir))
                {
                    dirAnsi = Marshal.StringToHGlobalAnsi(workDir);
                    dirUni = Marshal.StringToHGlobalUni(workDir);
                }

                uint mask = CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE;
                if ((GetKeyState(0x10 /* VK_SHIFT */) & 0x8000) != 0) mask |= CMIC_MASK_SHIFT_DOWN;
                if ((GetKeyState(0x11 /* VK_CONTROL */) & 0x8000) != 0) mask |= CMIC_MASK_CONTROL_DOWN;

                var ici = new CMINVOKECOMMANDINFOEX
                {
                    cbSize = (uint)Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
                    fMask = mask,
                    hwnd = ownerHwnd,
                    lpVerb = (IntPtr)cmdOffset,
                    lpVerbW = (IntPtr)cmdOffset,
                    lpDirectory = dirAnsi,
                    lpDirectoryW = dirUni,
                    nShow = SW_SHOWNORMAL,
                    ptInvoke = pt
                };
                return cm.InvokeCommand(ref ici) >= 0;
            }
            finally
            {
                if (dirAnsi != IntPtr.Zero) Marshal.FreeHGlobal(dirAnsi);
                if (dirUni != IntPtr.Zero) Marshal.FreeHGlobal(dirUni);
            }
        }

        private static void CleanupCom(IntPtr hMenu, List<IntPtr> fullPidls, IContextMenu? cm, IShellFolder? parentFolder)
        {
            if (hMenu != IntPtr.Zero) try { DestroyMenu(hMenu); } catch { }
            if (cm != null) try { Marshal.ReleaseComObject(cm); } catch { }
            if (parentFolder != null) try { Marshal.ReleaseComObject(parentFolder); } catch { }
            foreach (var p in fullPidls)
            {
                if (p != IntPtr.Zero) CoTaskMemFree(p);
            }
        }
    }
}
