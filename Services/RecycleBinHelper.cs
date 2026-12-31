using System;
using System.IO;
using System.Runtime.InteropServices;

namespace GrouvyaDesktop.Services;

/// <summary>Sends items to the Recycle Bin without silently deleting them permanently.</summary>
internal static class RecycleBinHelper
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>False for network shares and removable media, which have no Recycle Bin.</summary>
    public static bool HasRecycleBin(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return false;
            return new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch { return false; }
    }

    /// <summary>
    /// Windows asks before permanently deleting an item that can't be recycled.
    /// Throws <see cref="OperationCanceledException"/> if the user declines.
    /// </summary>
    public static void Recycle(string path)
    {
        string full = Path.GetFullPath(path);
        if (full.IndexOfAny(new[] { '*', '?' }) >= 0) throw new IOException("Invalid path.");
        if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException("The item no longer exists.", full);
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = full + "\0\0",
            fFlags = FOF_SILENT | FOF_NOCONFIRMATION | FOF_ALLOWUNDO | FOF_WANTNUKEWARNING
        };
        int rc = SHFileOperation(ref op);
        if (op.fAnyOperationsAborted || rc == 1223 || rc == 0x75) throw new OperationCanceledException("Deletion was cancelled.");
        if (rc != 0) throw new IOException($"Windows couldn't delete '{Path.GetFileName(full)}' (code 0x{rc:X}).");
    }
}
