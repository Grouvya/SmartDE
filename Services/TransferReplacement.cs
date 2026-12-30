using System;
using System.IO;

namespace GrouvyaDesktop.Services;

internal static class TransferReplacement
{
    private static string SetAside(string path, string label)
    {
        string prefix = $"SmartDE-{label}-{Guid.NewGuid():N}";
        string name = Path.GetFileName(path);
        string sibling = Path.Combine(Path.GetDirectoryName(path)!,
            prefix.Length + name.Length < 255 ? $"{prefix}-{name}" : prefix);
        Rename(path, sibling);
        return sibling;
    }

    private static void Rename(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
    }

    public static string Run(string destination, Action transfer)
    {
        string backup = SetAside(destination, "original");
        try
        {
            transfer();
            if (!File.Exists(destination) && !Directory.Exists(destination))
                throw new IOException("Transfer did not create the destination.");
            return backup;
        }
        catch (Exception failure)
        {
            string? partial = null;
            try
            {
                // A failed cross-volume move may already have removed source files.
                if (File.Exists(destination) || Directory.Exists(destination))
                    partial = SetAside(destination, "incomplete");
                Rename(backup, destination);
            }
            catch (Exception rollback)
            {
                throw new IOException($"Original backup: {backup}. Incomplete transfer: {partial ?? destination}. " +
                    $"Restore failed: {rollback.Message}", failure);
            }
            if (partial != null)
                throw new IOException($"Original restored. Incomplete transfer saved at {partial}. {failure.Message}", failure);
            throw;
        }
    }
}
