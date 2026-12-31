using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace EmojiFolderIcon.Core;

public sealed record DesktopIconTarget(string Name, string ClassId, bool RecycleBin = false);
public sealed record ShellIconTarget(string Name, string Index, string Category = "System");

public sealed class DesktopIconManager
{
    public static readonly IReadOnlyList<DesktopIconTarget> Targets = Array.AsReadOnly(new[]
    {
        new DesktopIconTarget("This PC", "{20D04FE0-3AEA-1069-A2D8-08002B30309D}"),
        new DesktopIconTarget("User's Files", "{59031A47-3F72-44A7-89C5-5595FE6B30EE}"),
        new DesktopIconTarget("Network", "{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}"),
        new DesktopIconTarget("Recycle Bin (full and empty)", "{645FF040-5081-101B-9F08-00AA002F954E}", true),
        new DesktopIconTarget("Control Panel", "{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}"),
        new DesktopIconTarget("Libraries", "{031E4825-7B94-4dc3-B131-E946B44C8DD5}"),
        new DesktopIconTarget("Home / Quick Access", "{679f85cb-0220-4080-b29b-5540cc05aab6}"),
        new DesktopIconTarget("Linux (WSL)", "{B2B4A4D1-2754-4140-A2EB-9A76D9D7CDC6}")
    });

    public static readonly IReadOnlyList<ShellIconTarget> ShellIconTargets = Array.AsReadOnly(new[]
    {
        new ShellIconTarget("Default Folder (Closed)", "3", "Folders"),
        new ShellIconTarget("Default Folder (Open)", "4", "Folders"),
        new ShellIconTarget("Shared Folder Overlay", "28", "Overlays"),
        new ShellIconTarget("Shortcut Arrow Overlay", "29", "Overlays"),
        new ShellIconTarget("UAC Shield Overlay", "77", "Overlays"),
        new ShellIconTarget("Local / Hard Drive", "8", "Drives"),
        new ShellIconTarget("Removable / USB Drive", "7", "Drives"),
        new ShellIconTarget("Network Drive", "9", "Drives"),
        new ShellIconTarget("Network Drive (Offline)", "10", "Drives"),
        new ShellIconTarget("Optical / CD Drive", "11", "Drives"),
        new ShellIconTarget("Unknown File Type", "0", "Files"),
        new ShellIconTarget("Default Document", "1", "Files"),
        new ShellIconTarget("Default Application", "2", "Files"),
        new ShellIconTarget("Desktop", "34", "System"),
        new ShellIconTarget("Favorites", "43", "System"),
        new ShellIconTarget("Search", "19", "System"),
        new ShellIconTarget("Printers", "16", "System"),
        new ShellIconTarget("Help", "20", "System"),
        new ShellIconTarget("Run", "21", "System"),
        new ShellIconTarget("Shut Down", "27", "System"),
        new ShellIconTarget("Recycle Bin (Empty)", "31", "System"),
        new ShellIconTarget("Recycle Bin (Full)", "32", "System")
    });

    private const string DefaultShellRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\CLSID";
    private const string DefaultBackupRoot = @"Software\EmojiFolderIcon\DesktopIconRestore";
    private const string DefaultShellIconsRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons";
    private const string DefaultShellIconsBackupRoot = @"Software\EmojiFolderIcon\ShellIconRestore";
    private readonly RegistryKey root;
    private readonly string shellRoot;
    private readonly string backupRoot;
    private readonly string shellIconsRoot;
    private readonly string shellIconsBackupRoot;
    private readonly Action refresh;

    public DesktopIconManager()
        : this(Registry.CurrentUser, DefaultShellRoot, DefaultBackupRoot, DefaultShellIconsRoot, DefaultShellIconsBackupRoot, RefreshShell) { }

    public DesktopIconManager(RegistryKey root, string shellRoot, string backupRoot, Action refresh)
        : this(root, shellRoot, backupRoot, DefaultShellIconsRoot, DefaultShellIconsBackupRoot, refresh) { }

    public DesktopIconManager(
        RegistryKey root, string shellRoot, string backupRoot,
        string shellIconsRoot, string shellIconsBackupRoot, Action refresh)
    {
        this.root = root;
        this.shellRoot = shellRoot;
        this.backupRoot = backupRoot;
        this.shellIconsRoot = shellIconsRoot;
        this.shellIconsBackupRoot = shellIconsBackupRoot;
        this.refresh = refresh;
    }

    private sealed class ValueState
    {
        [JsonRequired]
        public bool Exists { get; set; }
        [JsonRequired]
        public string? Value { get; set; }
        [JsonRequired]
        public RegistryValueKind Kind { get; set; }
    }

    private sealed class Entry
    {
        [JsonRequired]
        public string Name { get; set; } = "";
        [JsonRequired]
        public ValueState Original { get; set; } = new();
        [JsonRequired]
        public List<ValueState> Allowed { get; set; } = new();
    }

    private sealed class RestoreState
    {
        [JsonRequired]
        public int Version { get; set; } = 1;
        [JsonRequired]
        public bool OriginalKeyExists { get; set; }
        [JsonRequired]
        public List<Entry> Entries { get; set; } = new();
    }

    public void Apply(DesktopIconTarget target, string iconPath)
    {
        ValidateTarget(target);
        string fullPath = Path.GetFullPath(iconPath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("Icon file not found.", fullPath);
        if (fullPath.Contains('"')) throw new ArgumentException("The icon path cannot contain a quote.", nameof(iconPath));
        string path = IconKey(target);
        using var currentKey = root.OpenSubKey(path);
        var state = ReadState(target);
        if (state == null)
        {
            state = new RestoreState { OriginalKeyExists = currentKey != null };
            foreach (string name in Names(target))
            {
                var original = ReadValue(currentKey, name);
                state.Entries.Add(new Entry { Name = name, Original = original, Allowed = new List<ValueState> { original } });
            }
        }
        AcceptExplorerRewrite(target, state, currentKey);
        EnsureExpected(state, currentKey);
        var replacement = new ValueState { Exists = true, Value = $"\"{fullPath}\",0", Kind = RegistryValueKind.String };
        foreach (var entry in state.Entries)
            entry.Allowed.Add(replacement);
        WriteState(target, state);

        using var key = root.CreateSubKey(path, true) ?? throw new IOException("Unable to open the desktop icon key.");
        foreach (var entry in state.Entries)
        {
            EnsureExpected(entry, key);
            WriteValue(key, entry.Name, replacement);
        }
        key.Flush();
        foreach (var entry in state.Entries)
            entry.Allowed = new List<ValueState> { replacement };
        WriteState(target, state);
        refresh();
    }

    public bool Restore(DesktopIconTarget target)
    {
        ValidateTarget(target);
        var state = ReadState(target);
        if (state == null) return false;
        string path = IconKey(target);
        using (var current = root.OpenSubKey(path))
        {
            AcceptExplorerRewrite(target, state, current);
            EnsureExpected(state, current);
        }
        foreach (var entry in state.Entries)
            entry.Allowed.Add(entry.Original);
        WriteState(target, state);

        using (var key = root.CreateSubKey(path, true) ?? throw new IOException("Unable to open the desktop icon key."))
        {
            foreach (var entry in state.Entries)
            {
                EnsureExpected(entry, key);
                WriteValue(key, entry.Name, entry.Original);
            }
            key.Flush();
        }
        if (!state.OriginalKeyExists)
        {
            using var key = root.OpenSubKey(path);
            bool empty = key != null && key.ValueCount == 0 && key.SubKeyCount == 0;
            key?.Dispose();
            if (empty) root.DeleteSubKey(path, false);
        }
        using var backups = root.OpenSubKey(backupRoot, true) ?? throw new IOException("Desktop icon restore record is missing.");
        backups.DeleteValue(target.ClassId, false);
        backups.Flush();
        refresh();
        return true;
    }

    public bool HasRestoreRecord(DesktopIconTarget target)
    {
        ValidateTarget(target);
        try { return ReadState(target) != null; }
        catch (InvalidDataException) { return true; }
    }

    public void ApplyShellIcon(ShellIconTarget target, string iconPath)
    {
        ValidateShellIconTarget(target);
        string fullPath = Path.GetFullPath(iconPath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("Icon file not found.", fullPath);
        if (fullPath.Contains('"')) throw new ArgumentException("The icon path cannot contain a quote.", nameof(iconPath));

        using var currentKey = root.OpenSubKey(shellIconsRoot);
        var state = ReadShellIconState(target);
        if (state == null)
        {
            var original = ReadValue(currentKey, target.Index);
            state = new RestoreState
            {
                OriginalKeyExists = currentKey != null,
                Entries = new List<Entry>
                {
                    new Entry { Name = target.Index, Original = original, Allowed = new List<ValueState> { original } }
                }
            };
        }
        EnsureExpected(state, currentKey);
        var replacement = new ValueState { Exists = true, Value = fullPath.Contains(',') ? $"\"{fullPath}\",0" : $"{fullPath},0", Kind = RegistryValueKind.String };
        state.Entries[0].Allowed.Add(replacement);
        WriteShellIconState(target, state);

        using var key = root.CreateSubKey(shellIconsRoot, true) ?? throw new IOException("Unable to open the Shell Icons key.");
        EnsureExpected(state.Entries[0], key);
        WriteValue(key, target.Index, replacement);
        key.Flush();
        state.Entries[0].Allowed = new List<ValueState> { replacement };
        WriteShellIconState(target, state);
        refresh();
    }

    public bool RestoreShellIcon(ShellIconTarget target)
    {
        ValidateShellIconTarget(target);
        var state = ReadShellIconState(target);
        if (state == null) return false;

        using (var current = root.OpenSubKey(shellIconsRoot))
            EnsureExpected(state, current);
        state.Entries[0].Allowed.Add(state.Entries[0].Original);
        WriteShellIconState(target, state);

        using (var key = root.CreateSubKey(shellIconsRoot, true) ?? throw new IOException("Unable to open the Shell Icons key."))
        {
            EnsureExpected(state.Entries[0], key);
            WriteValue(key, target.Index, state.Entries[0].Original);
            key.Flush();
        }
        if (!state.OriginalKeyExists)
        {
            using var key = root.OpenSubKey(shellIconsRoot);
            bool empty = key != null && key.ValueCount == 0 && key.SubKeyCount == 0;
            key?.Dispose();
            if (empty) root.DeleteSubKey(shellIconsRoot, false);
        }
        using var backups = root.OpenSubKey(shellIconsBackupRoot, true) ?? throw new IOException("Shell icon restore record is missing.");
        backups.DeleteValue(target.Index, false);
        backups.Flush();
        refresh();
        return true;
    }

    public bool HasShellIconRestoreRecord(ShellIconTarget target)
    {
        ValidateShellIconTarget(target);
        try { return ReadShellIconState(target) != null; }
        catch (InvalidDataException) { return true; }
    }

    private static void ValidateShellIconTarget(ShellIconTarget target)
    {
        if (!ShellIconTargets.Contains(target)) throw new ArgumentException("Unsupported Windows shell icon.", nameof(target));
    }

    private RestoreState? ReadShellIconState(ShellIconTarget target)
    {
        using var key = root.OpenSubKey(shellIconsBackupRoot);
        if (key == null || !key.GetValueNames().Contains(target.Index, StringComparer.OrdinalIgnoreCase)) return null;
        if (key.GetValueKind(target.Index) != RegistryValueKind.String ||
            key.GetValue(target.Index) is not string json)
            throw new InvalidDataException("Invalid shell icon restore record.");
        var state = ParseState(json, "Invalid shell icon restore record.");
        if (state.Version != 1 || state.Entries == null || state.Entries.Count != 1 ||
            !string.Equals(state.Entries[0]?.Name, target.Index, StringComparison.Ordinal) ||
            state.Entries[0].Original == null || state.Entries[0].Allowed == null || state.Entries[0].Allowed.Count == 0 ||
            !ValidValue(state.Entries[0].Original) || state.Entries[0].Allowed.Any(v => !ValidValue(v)))
            throw new InvalidDataException("Invalid shell icon restore record.");
        return state;
    }

    private void WriteShellIconState(ShellIconTarget target, RestoreState state)
    {
        using var key = root.CreateSubKey(shellIconsBackupRoot, true) ?? throw new IOException("Unable to save shell icon restore record.");
        key.SetValue(target.Index, JsonSerializer.Serialize(state), RegistryValueKind.String);
        key.Flush();
    }

    private static void ValidateTarget(DesktopIconTarget target)
    {
        if (!Targets.Contains(target)) throw new ArgumentException("Unsupported desktop icon.", nameof(target));
    }

    private string IconKey(DesktopIconTarget target) => $@"{shellRoot}\{target.ClassId}\DefaultIcon";
    private static string[] Names(DesktopIconTarget target) => target.RecycleBin ? new[] { "", "empty", "full" } : new[] { "" };

    private RestoreState? ReadState(DesktopIconTarget target)
    {
        using var key = root.OpenSubKey(backupRoot);
        if (key == null || !key.GetValueNames().Contains(target.ClassId, StringComparer.OrdinalIgnoreCase)) return null;
        if (key.GetValueKind(target.ClassId) != RegistryValueKind.String ||
            key.GetValue(target.ClassId) is not string json)
            throw new InvalidDataException("Invalid desktop icon restore record.");
        var state = ParseState(json, "Invalid desktop icon restore record.");
        if (state.Version != 1 || state.Entries == null || state.Entries.Count != Names(target).Length ||
            !state.Entries.Select(e => e?.Name).SequenceEqual(Names(target)) ||
            state.Entries.Any(e => e.Original == null || e.Allowed == null || e.Allowed.Count == 0 ||
                !ValidValue(e.Original) || e.Allowed.Any(v => !ValidValue(v))))
            throw new InvalidDataException("Invalid desktop icon restore record.");
        return state;
    }

    private static RestoreState ParseState(string json, string error)
    {
        try { return JsonSerializer.Deserialize<RestoreState>(json) ?? throw new InvalidDataException(error); }
        catch (JsonException ex) { throw new InvalidDataException(error, ex); }
    }

    // Explorer rewrites the Recycle Bin's default value from "empty" or "full" whenever its contents change.
    private static void AcceptExplorerRewrite(DesktopIconTarget target, RestoreState state, RegistryKey? key)
    {
        if (!target.RecycleBin || key == null) return;
        var entry = state.Entries[0];
        var current = ReadValue(key, entry.Name);
        if (!current.Exists || entry.Allowed.Any(v => Same(v, current))) return;
        static string Normalize(string? v) => Environment.ExpandEnvironmentVariables(v ?? "").Replace("\"", "").Trim();
        bool known = state.Entries.Skip(1).SelectMany(e => e.Allowed.Append(e.Original))
            .Any(v => v.Exists && string.Equals(Normalize(v.Value), Normalize(current.Value), StringComparison.OrdinalIgnoreCase));
        if (known) entry.Allowed.Add(current);
    }

    private static bool ValidValue(ValueState? value) => value != null &&
        (!value.Exists || (value.Value != null &&
            (value.Kind == RegistryValueKind.String || value.Kind == RegistryValueKind.ExpandString)));

    private void WriteState(DesktopIconTarget target, RestoreState state)
    {
        using var key = root.CreateSubKey(backupRoot, true) ?? throw new IOException("Unable to save desktop icon restore record.");
        key.SetValue(target.ClassId, JsonSerializer.Serialize(state), RegistryValueKind.String);
        key.Flush();
    }

    private static ValueState ReadValue(RegistryKey? key, string name)
    {
        if (key == null || !key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
            return new ValueState();
        var kind = key.GetValueKind(name);
        var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if ((kind != RegistryValueKind.String && kind != RegistryValueKind.ExpandString) || value is not string text)
            throw new InvalidDataException($"The desktop icon value '{name}' has an unsupported registry type.");
        return new ValueState { Exists = true, Value = text, Kind = kind };
    }

    private static void WriteValue(RegistryKey key, string name, ValueState value)
    {
        if (value.Exists) key.SetValue(name, value.Value!, value.Kind);
        else key.DeleteValue(name, false);
    }

    private static bool Same(ValueState a, ValueState b) => a.Exists == b.Exists &&
        (!a.Exists || (a.Kind == b.Kind && string.Equals(a.Value, b.Value, StringComparison.Ordinal)));

    private static void EnsureExpected(RestoreState state, RegistryKey? key)
    {
        foreach (var entry in state.Entries) EnsureExpected(entry, key);
    }

    private static void EnsureExpected(Entry entry, RegistryKey? key)
    {
        var current = ReadValue(key, entry.Name);
        if (!entry.Allowed.Any(value => Same(value, current)))
            throw new IOException("The desktop icon was changed outside this app. The operation was stopped to avoid overwriting it.");
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);

    private static void RefreshShell() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
}
