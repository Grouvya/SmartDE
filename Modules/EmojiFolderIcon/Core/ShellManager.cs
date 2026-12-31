using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EmojiFolderIcon.Core
{
    public sealed record FolderIconStatus(bool HasRestoreRecord, bool CanUndo, bool HasDesktopIni, string? CurrentIconPath = null);

    public class ShellManager
    {
        private const string StateName = ".EmojiFolderIcon.restore.json";
        private const int StateVersion = 1;
        private const uint SHCNE_UPDATEITEM = 0x00002000;
        private const uint SHCNF_PATHW = 0x0005;
        private const uint SHCNF_FLUSHNOWAIT = 0x2000;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern void SHChangeNotify(uint wEventId, uint uFlags, string? dwItem1, IntPtr dwItem2);

        private sealed class RestoreState
        {
            public int Version { get; set; }
            public bool OriginalExists { get; set; }
            public byte[]? OriginalBytes { get; set; }
            public bool OriginalIniHidden { get; set; }
            public bool OriginalFolderReadOnly { get; set; }
            public bool HasPrevious { get; set; }
            public byte[]? PreviousBytes { get; set; }
            public List<byte[]?>? History { get; set; }
            public List<byte[]?>? PendingHistory { get; set; }
            public byte[]?[] Expected { get; set; } = Array.Empty<byte[]?>();
        }

        /// <summary>Applies an icon, keeping a persistent restore record in the selected folder.</summary>
        public void SetFolderIcon(string folderPath, string iconPath) => SetFolderIcon(folderPath, iconPath, false);

        /// <summary>
        /// Applies an icon. If portable is true, a uniquely named copy is stored in the folder
        /// and referenced relatively. Generated copies are deliberately not deleted on restore.
        /// </summary>
        public void SetFolderIcon(string folderPath, string iconPath, bool portable)
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
            string source = Path.GetFullPath(iconPath);
            if (!File.Exists(source)) throw new FileNotFoundException("Icon file not found.", source);
            string ini = Path.Combine(folder, "desktop.ini");
            string statePath = Path.Combine(folder, StateName);
            byte[]? current = File.Exists(ini) ? File.ReadAllBytes(ini) : null;
            RestoreState state;
            if (File.Exists(statePath))
            {
                state = ReadState(statePath);
                EnsureExpected(state, current);
                ResolveHistory(state, current);
            }
            else
            {
                state = new RestoreState
                {
                    Version = StateVersion,
                    OriginalExists = current != null,
                    OriginalBytes = current,
                    OriginalIniHidden = current != null && (File.GetAttributes(ini) & FileAttributes.Hidden) != 0,
                    OriginalFolderReadOnly = (File.GetAttributes(folder) & FileAttributes.ReadOnly) != 0,
                    History = new List<byte[]?>()
                };
            }

            string reference = source;
            string? createdCopy = null;
            bool relative = string.Equals(Path.GetDirectoryName(source), folder, StringComparison.OrdinalIgnoreCase);
            if (source.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                throw new ArgumentException("Icon paths cannot contain line breaks.", nameof(iconPath));
            if (portable && !relative)
            {
                reference = createdCopy = Path.Combine(folder, $"EmojiFolderIcon_{Guid.NewGuid():N}.ico");
                File.Copy(source, reference, false);
                File.SetAttributes(reference, File.GetAttributes(reference) | FileAttributes.Hidden);
                relative = true;
            }
            if (relative) reference = Path.GetFileName(reference);

            var history = new List<byte[]?>(state.History!);
            byte[] updated;
            try
            {
                updated = UpdateIni(current, reference, relative);
                // Applying the same icon again must not add an undo step that does nothing.
                if (SameBytes(current, updated) && history.Count > 0)
                {
                    File.SetAttributes(ini, File.GetAttributes(ini) | FileAttributes.Hidden | FileAttributes.System);
                    SetReadOnly(folder, true);
                    NotifyShellFolder(folder);
                    return;
                }

                // Record both sides before changing desktop.ini so interrupted writes remain recoverable.
                history.Add(current);
                state.PendingHistory = history;
                state.Expected = new byte[]?[] { current, updated };
                WriteState(statePath, state);
                ReplaceBytes(ini, updated);
            }
            catch
            {
                DeleteUnusedCopy(createdCopy, ini);
                throw;
            }
            File.SetAttributes(ini, File.GetAttributes(ini) | FileAttributes.Hidden | FileAttributes.System);
            SetReadOnly(folder, true);
            state.History = history;
            state.PendingHistory = null;
            state.Expected = new byte[]?[] { updated };
            WriteState(statePath, state);
            NotifyShellFolder(folder);
        }

        /// <summary>
        /// Undoes the most recent application. If that application was the first, this
        /// restores the original state. Earlier applications can also be undone.
        /// Returns false when no undo history exists.
        /// </summary>
        public bool UndoFolderIcon(string folderPath)
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
            string statePath = Path.Combine(folder, StateName);
            if (!File.Exists(statePath)) return false;
            RestoreState state = ReadState(statePath);
            string ini = Path.Combine(folder, "desktop.ini");
            byte[]? current = File.Exists(ini) ? File.ReadAllBytes(ini) : null;
            EnsureExpected(state, current);
            ResolveHistory(state, current);
            if (state.History!.Count == 0) return false;
            byte[]? previous = state.History[^1];
            if (state.History.Count == 1 && SameBytes(previous, state.OriginalBytes))
            {
                return RemoveFolderIcon(folder);
            }
            if (previous == null) throw new InvalidDataException("The previous icon state is invalid.");
            var history = new List<byte[]?>(state.History);
            history.RemoveAt(history.Count - 1);
            state.Expected = new byte[]?[] { current, previous };
            state.PendingHistory = history;
            WriteState(statePath, state);
            ReplaceBytes(ini, previous);
            state.History = history;
            state.PendingHistory = null;
            state.Expected = new byte[]?[] { previous };
            WriteState(statePath, state);
            NotifyShellFolder(folder);
            return true;
        }

        /// <summary>
        /// Restores the original desktop.ini only if it still matches an applied version.
        /// Returns false without a restore record, including legacy installations.
        /// </summary>
        public bool RemoveFolderIcon(string folderPath)
        {
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
            string ini = Path.Combine(folder, "desktop.ini");
            string statePath = Path.Combine(folder, StateName);
            if (!File.Exists(statePath)) return false;
            RestoreState state = ReadState(statePath);
            byte[]? current = File.Exists(ini) ? File.ReadAllBytes(ini) : null;
            EnsureExpected(state, current);
            ResolveHistory(state, current);
            state.Expected = new byte[]?[] { current, state.OriginalBytes };
            WriteState(statePath, state);
            if (state.OriginalExists)
            {
                ReplaceBytes(ini, state.OriginalBytes!);
                FileAttributes attributes = File.GetAttributes(ini);
                if (!state.OriginalIniHidden && (attributes & FileAttributes.Hidden) != 0)
                    File.SetAttributes(ini, attributes & ~FileAttributes.Hidden);
            }
            else if (current != null)
            {
                File.SetAttributes(ini, File.GetAttributes(ini) & ~FileAttributes.ReadOnly);
                File.Delete(ini);
            }
            if (!state.OriginalFolderReadOnly) SetReadOnly(folder, false);
            File.Delete(statePath);
            NotifyShellFolder(folder);
            return true;
        }

        /// <summary>
        /// Migrates a folder's current icon between central storage and portable per-folder storage,
        /// preserving restore history and refusing to overwrite externally modified desktop.ini.
        /// </summary>
        public bool MigrateFolderIcon(string folderPath, bool toPortable, Func<string> createCentralPath)
        {
            ArgumentNullException.ThrowIfNull(createCentralPath);
            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
            string ini = Path.Combine(folder, "desktop.ini");
            string statePath = Path.Combine(folder, StateName);
            if (!File.Exists(ini) || !File.Exists(statePath))
                return false;

            RestoreState state = ReadState(statePath);
            byte[] current = File.ReadAllBytes(ini);
            EnsureExpected(state, current);
            ResolveHistory(state, current);

            string? refValue = ExtractIconReference(current, out bool isRelative);
            if (string.IsNullOrWhiteSpace(refValue))
                return false;
            if (toPortable && isRelative)
                return false;
            if (!toPortable && !isRelative)
                return false;

            string sourcePath = isRelative ? Path.Combine(folder, refValue) : refValue;
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("The current icon file could not be found.", sourcePath);

            string targetPath = toPortable
                ? Path.Combine(folder, $"EmojiFolderIcon_{Guid.NewGuid():N}.ico")
                : createCentralPath();
            File.Copy(sourcePath, targetPath, false);
            try
            {
                File.SetAttributes(targetPath, (File.GetAttributes(targetPath) & ~FileAttributes.ReadOnly) | FileAttributes.Hidden);
                SetFolderIcon(folder, targetPath, toPortable);
            }
            catch
            {
                DeleteUnusedCopy(targetPath, ini);
                throw;
            }
            return true;
        }

        /// <summary>Removes an icon generated for a folder when applying it failed.</summary>
        public static void DiscardUnusedIcon(string folderPath, string iconPath)
        {
            if (File.Exists(iconPath)) DeleteUnusedCopy(iconPath, Path.Combine(folderPath, "desktop.ini"));
        }

        private static void DeleteUnusedCopy(string? copy, string ini)
        {
            if (copy == null) return;
            try
            {
                if (File.Exists(ini) && DecodeIniBytes(File.ReadAllBytes(ini)).Contains(Path.GetFileName(copy), StringComparison.OrdinalIgnoreCase))
                    return;
                File.SetAttributes(copy, FileAttributes.Normal);
                File.Delete(copy);
            }
            catch { }
        }

        // Heuristic for BOM-less UTF-16 LE desktop.ini
        private static bool IsBomlessUtf16(byte[] bytes)
        {
            int nulOdd = 0;
            int sample = Math.Min(bytes.Length, 64);
            for (int i = 1; i < sample; i += 2)
                if (bytes[i] == 0) nulOdd++;
            return sample >= 8 && bytes.Length % 2 == 0 && nulOdd >= sample / 4;
        }

        private static string DecodeIniBytes(byte[] iniBytes)
        {
            if (iniBytes.Length >= 2 && iniBytes[0] == 0xFF && iniBytes[1] == 0xFE)
                return Encoding.Unicode.GetString(iniBytes, 2, iniBytes.Length - 2);
            if (iniBytes.Length >= 2 && iniBytes[0] == 0xFE && iniBytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(iniBytes, 2, iniBytes.Length - 2);
            if (iniBytes.Length >= 3 && iniBytes[0] == 0xEF && iniBytes[1] == 0xBB && iniBytes[2] == 0xBF)
                return Encoding.UTF8.GetString(iniBytes, 3, iniBytes.Length - 3);

            if (IsBomlessUtf16(iniBytes))
                return Encoding.Unicode.GetString(iniBytes);

            try { return new UTF8Encoding(false, true).GetString(iniBytes); }
            catch (DecoderFallbackException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage).GetString(iniBytes);
            }
        }

        private static string? ExtractIconReference(byte[] iniBytes, out bool isRelative)
        {
            isRelative = false;
            string text = DecodeIniBytes(iniBytes);
            foreach (string raw in text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = raw.IndexOf('=');
                if (equals < 0) continue;
                string key = raw[..equals].Trim();
                string val = raw[(equals + 1)..].Trim();
                if (key.Equals("IconResource", StringComparison.OrdinalIgnoreCase))
                {
                    // Only a trailing number is an index; the path itself may contain commas.
                    int comma = val.LastIndexOf(',');
                    if (comma > 0 && int.TryParse(val[(comma + 1)..].Trim(), out _)) val = val[..comma];
                }
                else if (!key.Equals("IconFile", StringComparison.OrdinalIgnoreCase)) continue;

                val = Environment.ExpandEnvironmentVariables(val.Trim().Trim('"'));
                isRelative = !Path.IsPathRooted(val);
                return val;
            }
            return null;
        }

        /// <summary>Inspects the folder's current icon and restore state without modifying files.</summary>
        public FolderIconStatus GetFolderIconStatus(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return new FolderIconStatus(false, false, false);

            string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
            string ini = Path.Combine(folder, "desktop.ini");
            string statePath = Path.Combine(folder, StateName);
            bool hasIni = File.Exists(ini);
            string? resolvedIcon = null;
            if (hasIni)
            {
                try
                {
                    string? refVal = ExtractIconReference(File.ReadAllBytes(ini), out bool isRel);
                    if (!string.IsNullOrWhiteSpace(refVal))
                    {
                        string candidate = isRel ? Path.Combine(folder, refVal) : refVal;
                        if (File.Exists(candidate)) resolvedIcon = candidate;
                    }
                }
                catch { }
            }
            if (!File.Exists(statePath))
                return new FolderIconStatus(false, false, hasIni, resolvedIcon);

            try
            {
                RestoreState state = ReadState(statePath);
                byte[]? current = hasIni ? File.ReadAllBytes(ini) : null;
                ResolveHistory(state, current);
                bool canUndo = state.History != null && state.History.Count > 0 &&
                               state.Expected.Any(expected => SameBytes(expected, current));
                return new FolderIconStatus(true, canUndo, hasIni, resolvedIcon);
            }
            catch
            {
                return new FolderIconStatus(true, false, hasIni, resolvedIcon);
            }
        }

        /// <summary>Refreshes the shell folder attribute without changing its final state.</summary>
        public void RefreshCache(string folderPath)
        {
            bool wasReadOnly = (File.GetAttributes(folderPath) & FileAttributes.ReadOnly) != 0;
            try { SetReadOnly(folderPath, false); Thread.Sleep(50); }
            finally { SetReadOnly(folderPath, wasReadOnly); }
            NotifyShellFolder(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath)));
        }

        private static void NotifyShellFolder(string folder)
        {
            try
            {
                SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, folder, IntPtr.Zero);
            }
            catch
            {
                // Best-effort shell notification; ignore on non-shell hosts.
            }
        }

        private static RestoreState ReadState(string path)
        {
            try
            {
                RestoreState? state = JsonSerializer.Deserialize<RestoreState>(File.ReadAllBytes(path));
                if (state == null || state.Version != StateVersion || state.Expected == null || state.Expected.Length == 0 ||
                    state.OriginalExists != (state.OriginalBytes != null)) throw new InvalidDataException();
                return state;
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidDataException || ex is NotSupportedException)
            {
                throw new InvalidDataException("The icon restore record is invalid; no files were changed.", ex);
            }
        }

        private static void EnsureExpected(RestoreState state, byte[]? current)
        {
            if (!state.Expected.Any(expected => SameBytes(expected, current)))
                throw new IOException("desktop.ini changed since the icon was applied; refusing to overwrite it.");
        }

        private static void ResolveHistory(RestoreState state, byte[]? current)
        {
            state.History ??= state.HasPrevious ? new List<byte[]?> { state.PreviousBytes } : new List<byte[]?>();
            if (state.PendingHistory != null)
            {
                if (state.Expected.Length != 2)
                    throw new InvalidDataException("The pending icon history is invalid.");
                if (SameBytes(current, state.Expected[1]))
                    state.History = state.PendingHistory;
                state.PendingHistory = null;
            }
            state.HasPrevious = false;
            state.PreviousBytes = null;
        }

        private static bool SameBytes(byte[]? a, byte[]? b) =>
            a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);

        private static void WriteState(string path, RestoreState state)
        {
            ReplaceBytes(path, JsonSerializer.SerializeToUtf8Bytes(state));
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
        }

        private static void ReplaceBytes(string path, byte[] bytes)
        {
            string temp = Path.Combine(Path.GetDirectoryName(path)!, ".EmojiFolderIcon-" + Guid.NewGuid().ToString("N") + ".tmp");
            FileAttributes? attributes = File.Exists(path) ? File.GetAttributes(path) : null;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes);
                    stream.Flush(true);
                }
                if (attributes.HasValue)
                {
                    if ((attributes.Value & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(path, attributes.Value & ~FileAttributes.ReadOnly);
                    try { File.Replace(temp, path, null); }
                    catch
                    {
                        if (File.Exists(path)) File.SetAttributes(path, attributes.Value);
                        throw;
                    }
                    File.SetAttributes(path, attributes.Value);
                }
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private static byte[] UpdateIni(byte[]? bytes, string reference, bool relative)
        {
            Encoding encoding;
            int preamble;
            if (bytes == null) { encoding = new UTF8Encoding(false, true); preamble = 0; }
            else if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE })) { encoding = new UnicodeEncoding(false, true, true); preamble = 2; }
            else if (bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF })) { encoding = new UnicodeEncoding(true, true, true); preamble = 2; }
            else if (bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) { encoding = new UTF8Encoding(true, true); preamble = 3; }
            else if (IsBomlessUtf16(bytes)) { encoding = new UnicodeEncoding(false, false, true); preamble = 0; }
            else { encoding = new UTF8Encoding(false, true); preamble = 0; }
            string text;
            try { text = bytes == null ? "" : encoding.GetString(bytes, preamble, bytes.Length - preamble); }
            catch (DecoderFallbackException) when (preamble == 0)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                encoding = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage,
                    EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                text = encoding.GetString(bytes!);
            }
            string newline = text.Contains("\r\n") ? "\r\n" : text.Contains('\n') ? "\n" : "\r\n";
            // IconResource treats text after the last comma as an index, so paths with commas use IconFile.
            string entries = relative || reference.Contains(',')
                ? $"IconFile={reference}{newline}IconIndex=0{newline}"
                : $"IconResource={reference}{newline}";
            var output = new StringBuilder();
            bool inShell = false, inserted = false;
            foreach (Match match in Regex.Matches(text, @"[^\r\n]+(?:\r\n|\r|\n)?|\r\n|\r|\n"))
            {
                string line = match.Value;
                string trimmed = line.Trim();
                if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
                {
                    inShell = string.Equals(trimmed, "[.ShellClassInfo]", StringComparison.OrdinalIgnoreCase);
                    output.Append(line);
                    if (inShell && !inserted)
                    {
                        if (!line.EndsWith("\n") && !line.EndsWith("\r")) output.Append(newline);
                        output.Append(entries);
                        inserted = true;
                    }
                    continue;
                }
                if (inShell && Regex.IsMatch(trimmed, @"^(IconResource|IconFile|IconIndex)\s*=", RegexOptions.IgnoreCase)) continue;
                output.Append(line);
            }
            if (!inserted)
            {
                if (output.Length > 0 && output[output.Length - 1] != '\n' && output[output.Length - 1] != '\r') output.Append(newline);
                output.Append("[.ShellClassInfo]").Append(newline).Append(entries);
            }
            // Windows reads BOM-less desktop.ini as ANSI, so non-ASCII text needs UTF-16 with a BOM.
            bool unicode = encoding is UnicodeEncoding && preamble == 2;
            if (!unicode && (encoding is UnicodeEncoding || reference.Any(c => c > 127)))
            {
                encoding = new UnicodeEncoding(false, true, true);
                preamble = 2;
            }
            byte[] body = encoding.GetBytes(output.ToString());
            byte[] prefix = preamble == 0 ? Array.Empty<byte>() : encoding.GetPreamble();
            return prefix.Concat(body).ToArray();
        }

        private static void SetReadOnly(string folderPath, bool readOnly)
        {
            FileAttributes attributes = File.GetAttributes(folderPath);
            File.SetAttributes(folderPath, readOnly ? attributes | FileAttributes.ReadOnly : attributes & ~FileAttributes.ReadOnly);
        }
    }
}
