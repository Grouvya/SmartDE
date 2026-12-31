using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    /// <summary>Moves a window onto a Windows virtual desktop. Desktop numbers are 1-based and follow the order in VirtualDesktopIDs.</summary>
    public static class VirtualDesktopService
    {
        private const string DesktopKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
        private static readonly Guid ManagerClsid = new("aa509086-5ca9-4c25-8f95-589d3c07b48a");

        public static IReadOnlyList<Guid> ParseDesktopIds(byte[]? bytes)
        {
            var ids = new List<Guid>();
            if (bytes == null || bytes.Length < 16) return ids;
            int count = bytes.Length / 16;
            for (int i = 0; i < count; i++)
            {
                var id = new Guid(bytes.AsSpan(i * 16, 16));
                if (id != Guid.Empty) ids.Add(id);
            }
            return ids;
        }

        public static IReadOnlyList<Guid> GetDesktopIds()
        {
            try
            {
                return ParseDesktopIds(Registry.GetValue(@"HKEY_CURRENT_USER\" + DesktopKey, "VirtualDesktopIDs", null) as byte[]);
            }
            catch
            {
                return Array.Empty<Guid>();
            }
        }

        public static int GetCurrentDesktopIndex()
        {
            try
            {
                if (Registry.GetValue(@"HKEY_CURRENT_USER\" + DesktopKey, "CurrentVirtualDesktop", null) is not byte[] current || current.Length < 16)
                    return 0;
                var id = new Guid(current.AsSpan(0, 16));
                var ids = GetDesktopIds();
                for (int i = 0; i < ids.Count; i++)
                    if (ids[i] == id) return i + 1;
                return 0;
            }
            catch
            {
                return 0;
            }
        }

        public static bool TryGetDesktopId(int workspace, out Guid desktopId)
        {
            desktopId = Guid.Empty;
            if (workspace < 1) return false;
            var ids = GetDesktopIds();
            if (workspace > ids.Count) return false;
            desktopId = ids[workspace - 1];
            return desktopId != Guid.Empty;
        }

        /// <summary>True when the shell virtual-desktop manager can be created. Does not move any window.</summary>
        public static bool ManagerAvailable()
        {
            object? com = null;
            try
            {
                var type = Type.GetTypeFromCLSID(ManagerClsid, throwOnError: false);
                if (type == null) return false;
                com = Activator.CreateInstance(type);
                return com is IVirtualDesktopManager;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (com != null && Marshal.IsComObject(com))
                    Marshal.FinalReleaseComObject(com);
            }
        }

        public static bool MoveWindowToWorkspace(IntPtr hwnd, int workspace)
        {
            if (hwnd == IntPtr.Zero || !TryGetDesktopId(workspace, out var target)) return false;
            object? com = null;
            try
            {
                var type = Type.GetTypeFromCLSID(ManagerClsid, throwOnError: true);
                if (type == null) return false;
                com = Activator.CreateInstance(type);
                if (com is not IVirtualDesktopManager manager) return false;
                if (manager.GetWindowDesktopId(hwnd) == target) return true;
                manager.MoveWindowToDesktop(hwnd, ref target);
                return manager.GetWindowDesktopId(hwnd) == target;
            }
            catch (Exception ex)
            {
                AppLog.Write($"Virtual desktop move failed: {ex.GetType().Name}");
                return false;
            }
            finally
            {
                if (com != null && Marshal.IsComObject(com))
                    Marshal.FinalReleaseComObject(com);
            }
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b")]
        private interface IVirtualDesktopManager
        {
            [return: MarshalAs(UnmanagedType.Bool)]
            bool IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow);

            Guid GetWindowDesktopId(IntPtr topLevelWindow);

            void MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
        }
    }
}
