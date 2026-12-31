using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace GrouvyaDesktop.Services;

internal readonly record struct FileStamp(uint Volume, ulong Id, long Created, long Written, ulong Size, bool Folder)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoByHandle
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
        IntPtr security, FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInfoByHandle info);

    internal static FileStamp? Read(string path)
    {
        // Antivirus and indexers can briefly deny a metadata open. Retry while
        // the path still exists so a transient miss does not look like a replace.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (TryRead(path) is FileStamp stamp) return stamp;
            if (!Path.Exists(path)) return null;
            if (attempt < 2) System.Threading.Thread.Sleep(15);
        }
        return null;
    }

    private static FileStamp? TryRead(string path)
    {
        // Read metadata without following a link or taking a write lock.
        using var handle = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, FileMode.Open, 0x02000000 | 0x00200000, IntPtr.Zero);
        return ReadHandle(handle);
    }

    internal static FileStamp? ReadHandle(SafeFileHandle handle)
    {
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return null;
        static long Time(System.Runtime.InteropServices.ComTypes.FILETIME t) =>
            ((long)t.dwHighDateTime << 32) | (uint)t.dwLowDateTime;
        ulong id = ((ulong)info.IndexHigh << 32) | info.IndexLow;
        if (id == 0) return null;
        return new(info.Volume, id, Time(info.Creation), Time(info.Write),
            ((ulong)info.SizeHigh << 32) | info.SizeLow, (info.Attributes & (uint)FileAttributes.Directory) != 0);
    }

    // NTFS can transfer the destination name's creation time during a swap.
    // Same-directory moves retain the volume and file ID throughout rollback.
    internal bool MatchesRename(string path) =>
        Read(path) is FileStamp current && current.Volume == Volume &&
        current.Id == Id && current.Folder == Folder;

    internal bool Matches(string path, bool requireUnchanged)
    {
        if (Read(path) is not FileStamp current) return false;
        if (current.Volume != Volume || current.Id != Id || current.Folder != Folder) return false;
        // Copy undo still refuses a recycled file whose contents changed.
        // Creation time is ignored: NTFS can rewrite it during rename or swap.
        return !requireUnchanged || (current.Size == Size && current.Written == Written);
    }
}

internal static class FileOperationSafety
{
    internal static bool ValidName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 255 || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        string stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") &&
            !(stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "0123456789¹²³".Contains(stem[3]));
    }

    internal readonly record struct Rename(string Source, string Target, FileStamp Stamp);

    internal static void Apply(IReadOnlyList<Rename> plan)
    {
        var sources = plan.Select(p => p.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (sources.Count != plan.Count) throw new IOException("The same source appears twice.");
        foreach (var p in plan)
        {
            if (!ValidName(Path.GetFileName(p.Target)) ||
                !string.Equals(Path.GetDirectoryName(p.Source), Path.GetDirectoryName(p.Target), StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Invalid rename target: {p.Target}");
            if (!targets.Add(p.Target) || (!sources.Contains(p.Target) && Path.Exists(p.Target)))
                throw new IOException($"Name already in use: {p.Target}");
            if (p.Stamp.Folder || !p.Stamp.MatchesRename(p.Source))
                throw new IOException($"File missing or replaced: {p.Source}");
        }

        var staged = new List<(Rename Item, string Temp)>();
        int committed = 0;
        try
        {
            foreach (var p in plan)
            {
                string temp = Path.Combine(Path.GetDirectoryName(p.Source)!, $".smartde_ren_{Guid.NewGuid():N}.tmp");
                File.Move(p.Source, temp);
                staged.Add((p, temp));
            }
            foreach (var (p, temp) in staged)
            {
                File.Move(temp, p.Target);
                committed++;
            }
        }
        catch (Exception failure)
        {
            // Unwind completed destinations first so swaps can recover both originals.
            var recovery = new List<string>();
            void Recover(Rename item, string from, string to)
            {
                try
                {
                    if (!item.Stamp.MatchesRename(from)) throw new IOException("Item changed.");
                    File.Move(from, to);
                }
                catch { recovery.Add($"{item.Source} → {from}"); }
            }
            for (int i = committed - 1; i >= 0; i--)
                Recover(staged[i].Item, staged[i].Item.Target, staged[i].Temp);
            foreach (var (p, temp) in staged)
                if (Path.Exists(temp)) Recover(p, temp, p.Source);
            if (recovery.Count != 0)
                throw new IOException("Some files need manual recovery:\n" + string.Join("\n", recovery), failure);
            throw;
        }
    }
}
