using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;

namespace GrouvyaDesktop.Services;

internal static class FileClipboard
{
    // Reserve the name before writing so a concurrent paste cannot truncate a file.
    public static string SaveNew(string folder, string name, Action<Stream> write)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        for (int index = 0; ; index++)
        {
            string path = Path.Combine(folder, index == 0 ? name : $"{stem} ({index}){extension}");
            FileStream output;
            try { output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { continue; }
            catch (UnauthorizedAccessException) when (Directory.Exists(path)) { continue; }
            using (output) write(output);
            return path;
        }
    }

    public static string SaveText(string folder, string name, string text) =>
        SaveNew(folder, name, stream =>
        {
            using var writer = new StreamWriter(stream);
            writer.Write(text);
        });

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    public static bool TryRead(out List<string> files, out bool move)
    {
        files = new();
        move = false;
        var sequence = GetClipboardSequenceNumber();
        var data = Clipboard.GetDataObject();
        if (data?.GetData(DataFormats.FileDrop) is not string[] paths) return false;

        files = paths.Where(IsTransferItem).ToList();
        // Mixed allowed effects are not an explicit Cut.
        move = data.GetData("Preferred DropEffect") is MemoryStream { Length: 4 } effect
            && BitConverter.ToInt32(effect.ToArray(), 0) == 2;
        if (sequence != GetClipboardSequenceNumber())
            throw new IOException("The clipboard changed. Please paste again.");
        if (sequence == 0) move = false;
        if (files.Count == 0) throw new IOException("No transferable files or folders. Select items inside the drive.");
        return true;
    }

    public static void Clear()
    {
        try { Clipboard.Clear(); } catch { }
    }

    public static bool IsTransferItem(string path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
        && Path.GetFileName(path.TrimEnd('\\', '/')) is not ("" or "." or "..")
        && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) != null;
}
