using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using FlipperLogin.Core.Models;

namespace FlipperLogin.Core.Security;

/// <summary>
/// Atomic JSON configuration and key store for Flipper Login on Windows.
/// </summary>
public static class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static string ReadAllTextShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    public static KeysStoreFile LoadKeysStore(string? path = null)
    {
        if (path is null && CredentialProviderRegistrar.IsElevated())
            EnsureSecureSystemDataDirectory();
        string target = path ?? AppConstants.KeysFilePath;
        try
        {
            return ReadKeysStore(target);
        }
        catch
        {
            return new KeysStoreFile();
        }
    }

    /// <summary>Throws when the key store exists but cannot be read, so a later write cannot erase it.</summary>
    public static void EnsureKeysStoreWritable(string? path = null) => LoadKeysStoreForUpdate(path);

    private static KeysStoreFile LoadKeysStoreForUpdate(string? path)
    {
        if (path is null) EnsureSecureSystemDataDirectory();
        string target = path ?? AppConstants.KeysFilePath;
        try
        {
            return ReadKeysStore(target);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException(
                $"The registered keys file '{target}' could not be read, so it was left unchanged. {ex.Message}", ex);
        }
    }

    private static KeysStoreFile ReadKeysStore(string target)
    {
        string json;
        try { json = ReadAllTextShared(target); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new KeysStoreFile(); }

        var store = JsonSerializer.Deserialize<KeysStoreFile>(json, JsonOptions)
            ?? throw new InvalidDataException("The keys file is empty.");
        store.AppId ??= AppConstants.U2fAppId;
        store.Keys = (store.Keys ?? new List<KeyRecord>())
            .Where(k => k is not null)
            .Select(k => k with
            {
                Id = k.Id ?? string.Empty,
                Username = k.Username ?? string.Empty,
                Label = k.Label ?? "Flipper Zero",
                KeyHandleBase64 = k.KeyHandleBase64 ?? string.Empty,
                PublicKeyBase64 = k.PublicKeyBase64 ?? string.Empty,
                AddedAt = k.AddedAt ?? string.Empty,
                LastUsedAt = k.LastUsedAt ?? string.Empty
            })
            .ToList();
        return store;
    }

    public static List<KeyRecord> LoadUserKeys(string username, string? path = null)
    {
        var store = LoadKeysStore(path);
        return store.Keys
            .Where(k => string.Equals(k.Username, username, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public static void SaveKeysStore(KeysStoreFile store, string? path = null)
    {
        if (path is null) EnsureSecureSystemDataDirectory();
        string target = path ?? AppConstants.KeysFilePath;
        if (path is null) BackupFileIfExists(target, "keys");
        WriteAtomicJson(target, store);
    }

    public static KeyRecord AddKey(string username, string label, byte[] keyHandle, byte[] publicKey, string keyId, string? path = null)
    {
        var store = LoadKeysStoreForUpdate(path);
        string khB64 = Convert.ToBase64String(keyHandle);
        string pkB64 = Convert.ToBase64String(publicKey);

        // Avoid duplicate key handle for the same user
        store.Keys.RemoveAll(k =>
            string.Equals(k.Username, username, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(k.KeyHandleBase64, khB64, StringComparison.Ordinal));

        var record = new KeyRecord
        {
            Id = keyId,
            Username = username,
            Label = string.IsNullOrWhiteSpace(label) ? "Flipper Zero" : label.Trim(),
            KeyHandleBase64 = khB64,
            PublicKeyBase64 = pkB64,
            Counter = 0,
            AddedAt = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'")
        };

        store.Keys.Add(record);
        SaveKeysStore(store, path);
        return record;
    }

    public static bool RemoveKey(string username, string keyId, string? path = null)
    {
        var store = LoadKeysStoreForUpdate(path);
        int removed = store.Keys.RemoveAll(k =>
            string.Equals(k.Username, username, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(k.Id, keyId, StringComparison.OrdinalIgnoreCase));

        if (removed > 0)
            SaveKeysStore(store, path);

        return removed > 0;
    }

    public static bool RenameKey(string username, string keyId, string newLabel, string? path = null)
    {
        if (string.IsNullOrWhiteSpace(newLabel))
            return false;

        var store = LoadKeysStoreForUpdate(path);
        bool changed = false;
        string trimmed = newLabel.Trim();
        for (int i = 0; i < store.Keys.Count; i++)
        {
            var k = store.Keys[i];
            if (string.Equals(k.Username, username, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(k.Id, keyId, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(k.Label, trimmed, StringComparison.Ordinal))
            {
                store.Keys[i] = k with { Label = trimmed };
                changed = true;
            }
        }
        if (changed)
            SaveKeysStore(store, path);
        return changed;
    }

    public static void UpdateKeyCounter(string username, string keyId, uint newCounter, string? path = null)
    {
        var store = LoadKeysStoreForUpdate(path);
        bool changed = false;
        string nowStr = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'");
        for (int i = 0; i < store.Keys.Count; i++)
        {
            var k = store.Keys[i];
            if (string.Equals(k.Username, username, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(k.Id, keyId, StringComparison.OrdinalIgnoreCase) &&
                (k.Counter == 0 ? newCounter >= k.Counter : newCounter > k.Counter))
            {
                store.Keys[i] = k with { Counter = newCounter, LastUsedAt = nowStr };
                changed = true;
            }
        }
        if (changed)
            SaveKeysStore(store, path);
    }

    public static SystemAuthConfig LoadSystemConfig(string? path = null)
    {
        if (path is null && CredentialProviderRegistrar.IsElevated())
            EnsureSecureSystemDataDirectory();
        string target = path ?? AppConstants.SystemConfigPath;
        if (!File.Exists(target))
            return new SystemAuthConfig();

        try
        {
            string json = ReadAllTextShared(target);
            var config = JsonSerializer.Deserialize<SystemAuthConfig>(json, JsonOptions) ?? new SystemAuthConfig();
            config.Mode ??= "passwordless";
            config.PrimaryDeviceName ??= "Flipper Zero";
            config.TargetUsername ??= string.Empty;
            config.TargetDomain ??= ".";
            config.CredentialType ??= "password";
            return config;
        }
        catch
        {
            return new SystemAuthConfig();
        }
    }

    public static void SaveSystemConfig(SystemAuthConfig config, string? path = null)
    {
        if (path is null) EnsureSecureSystemDataDirectory();
        string target = path ?? AppConstants.SystemConfigPath;
        if (path is null) BackupFileIfExists(target, "config");
        WriteAtomicJson(target, config);
    }

    public static UserSettings LoadUserSettings(string? path = null)
    {
        string target = path ?? AppConstants.UserSettingsPath;
        if (!File.Exists(target))
            return new UserSettings();

        try
        {
            string json = ReadAllTextShared(target);
            var parsed = JsonSerializer.Deserialize<UserSettings>(json, JsonOptions);
            return parsed?.Normalized() ?? new UserSettings();
        }
        catch
        {
            return new UserSettings();
        }
    }

    public static UserSettings SaveUserSettings(UserSettings settings, string? path = null)
    {
        var norm = settings.Normalized();
        string target = path ?? AppConstants.UserSettingsPath;
        WriteAtomicJson(target, norm);
        return norm;
    }

    public sealed class BackupBundle
    {
        public string ExportedAtUtc { get; set; } = string.Empty;
        public List<KeyRecord> Keys { get; set; } = new();
        public UserSettings Settings { get; set; } = new();
    }

    public static void ExportBackupBundle(string destinationPath, string username, string? keysPath = null, string? settingsPath = null)
    {
        var bundle = new BackupBundle
        {
            ExportedAtUtc = DateTime.UtcNow.ToString("O"),
            Keys = LoadUserKeys(username, keysPath),
            Settings = LoadUserSettings(settingsPath)
        };
        WriteAtomicJson(destinationPath, bundle);
    }

    public static int ImportBackupBundle(string sourcePath, string username, string? keysPath = null, string? settingsPath = null)
    {
        if (keysPath is null && settingsPath is null) EnsureSecureSystemDataDirectory();
        string json = ReadAllTextShared(sourcePath);
        using (var doc = JsonDocument.Parse(json))
        {
            bool IsBundleField(JsonProperty p) =>
                p.Name.Equals(nameof(BackupBundle.ExportedAtUtc), StringComparison.OrdinalIgnoreCase) ||
                p.Name.Equals(nameof(BackupBundle.Settings), StringComparison.OrdinalIgnoreCase);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.EnumerateObject().Any(IsBundleField))
                throw new InvalidDataException("This file is not a Flipper Login backup.");
        }

        var bundle = JsonSerializer.Deserialize<BackupBundle>(json, JsonOptions)
            ?? throw new InvalidDataException("Invalid Flipper Login backup file.");

        int imported = 0;
        if (bundle.Keys is { Count: > 0 })
        {
            var store = LoadKeysStoreForUpdate(keysPath);
            foreach (var k in bundle.Keys)
            {
                if (k is null || string.IsNullOrWhiteSpace(k.KeyHandleBase64) || string.IsNullOrWhiteSpace(k.PublicKeyBase64))
                    continue;

                byte[] keyHandle;
                byte[] pubKey;
                try
                {
                    keyHandle = Convert.FromBase64String(k.KeyHandleBase64.Trim());
                    pubKey = Convert.FromBase64String(k.PublicKeyBase64.Trim());
                }
                catch (FormatException)
                {
                    continue;
                }

                if (keyHandle.Length is 0 or > 255 || pubKey.Length != 65 || pubKey[0] != 0x04)
                    continue;

                string normalizedKh = Convert.ToBase64String(keyHandle);
                string normalizedPk = Convert.ToBase64String(pubKey);
                string derivedId = Convert.ToHexString(SHA256.HashData(keyHandle)).ToLowerInvariant()[..12];
                string keyId = string.IsNullOrWhiteSpace(k.Id) ? derivedId : k.Id.Trim();
                string label = string.IsNullOrWhiteSpace(k.Label) ? "Flipper Zero" : k.Label.Trim();

                bool SameKey(KeyRecord existing) =>
                    string.Equals(existing.Username, username, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existing.KeyHandleBase64, normalizedKh, StringComparison.Ordinal);
                var previous = store.Keys.Where(SameKey).MaxBy(existing => existing.Counter);
                store.Keys.RemoveAll(SameKey);

                bool IdTaken(string id) => store.Keys.Any(existing =>
                    string.Equals(existing.Username, username, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existing.Id, id, StringComparison.OrdinalIgnoreCase));
                if (IdTaken(keyId)) keyId = derivedId;
                if (IdTaken(keyId)) keyId = Guid.NewGuid().ToString("N")[..12];

                // An older backup must not roll back the clone-detection counter.
                bool keepPrevious = previous is not null && previous.Counter > k.Counter;
                store.Keys.Add(k with
                {
                    Id = keyId,
                    Username = username,
                    Label = label,
                    KeyHandleBase64 = normalizedKh,
                    PublicKeyBase64 = normalizedPk,
                    Counter = keepPrevious ? previous!.Counter : k.Counter,
                    AddedAt = k.AddedAt ?? string.Empty,
                    LastUsedAt = (keepPrevious ? previous!.LastUsedAt : k.LastUsedAt) ?? string.Empty
                });
                imported++;
            }
            if (imported > 0)
                SaveKeysStore(store, keysPath);
        }

        if (bundle.Settings is not null)
            SaveUserSettings(bundle.Settings, settingsPath);

        return imported;
    }

    private static void BackupFileIfExists(string sourcePath, string prefix)
    {
        try
        {
            if (!File.Exists(sourcePath))
                return;

            Directory.CreateDirectory(AppConstants.BackupDir);
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff");
            string dest = Path.Combine(AppConstants.BackupDir, $"{prefix}_{stamp}.json");
            File.Copy(sourcePath, dest, overwrite: true);

            var old = Directory.GetFiles(AppConstants.BackupDir, $"{prefix}_*.json")
                .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                .Skip(10);
            foreach (var f in old)
            {
                try { File.Delete(f); } catch { /* ignore */ }
            }
        }
        catch
        {
            // Best-effort backup
        }
    }

    private static void WriteAtomicJson<T>(string path, T value)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(value, JsonOptions) + Environment.NewLine;
        string tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(tmp, json);
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch { /* ignore */ }
            }
        }
    }

    public static void EnsureSecureSystemDataDirectory()
    {
        if (!CredentialProviderRegistrar.IsElevated())
            throw new UnauthorizedAccessException("Administrator privileges are required to validate Flipper Login's machine-wide security data.");

        string commonData = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string directory = Path.GetFullPath(AppConstants.ProgramDataDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!directory.StartsWith(commonData + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Flipper Login's machine-wide data path is outside ProgramData.");

        Directory.CreateDirectory(directory);
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("Flipper Login's machine-wide data directory cannot be a reparse point.");

        SecurityIdentifier admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null);
        SecurityIdentifier users = new(WellKnownSidType.BuiltinUsersSid, null);
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier? currentUser = identity.User;

        var directoryInfo = new DirectoryInfo(directory);
        FileSystemSecurity currentDirectorySecurity = directoryInfo.GetAccessControl(AccessControlSections.Owner);
        if (currentDirectorySecurity.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier directoryOwner ||
            !IsTrustedMachineOwner(directoryOwner, admins, system, currentUser))
            throw new UnauthorizedAccessException("Flipper Login's machine-wide data directory is owned by a non-admin user. Refusing to trust pre-existing security data.");

        var safeDirectorySecurity = new DirectorySecurity();
        safeDirectorySecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        safeDirectorySecurity.SetOwner(admins);
        safeDirectorySecurity.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        safeDirectorySecurity.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        safeDirectorySecurity.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directoryInfo.SetAccessControl(safeDirectorySecurity);

        SecureExistingMachineFile(AppConstants.KeysFilePath, admins, system, users, currentUser);
        SecureExistingMachineFile(AppConstants.SystemConfigPath, admins, system, users, currentUser);
    }

    private static void SecureExistingMachineFile(string path, SecurityIdentifier admins, SecurityIdentifier system,
        SecurityIdentifier users, SecurityIdentifier? currentUser)
    {
        if (!File.Exists(path)) return;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException($"Flipper Login security data cannot be a reparse point: {Path.GetFileName(path)}.");

        var fileInfo = new FileInfo(path);
        FileSystemSecurity currentSecurity = fileInfo.GetAccessControl(AccessControlSections.Owner);
        if (currentSecurity.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner ||
            !IsTrustedMachineOwner(owner, admins, system, currentUser))
            throw new UnauthorizedAccessException($"Flipper Login security data '{Path.GetFileName(path)}' is owned by a non-admin user. Refusing to trust it.");

        var safeSecurity = new FileSecurity();
        safeSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        safeSecurity.SetOwner(admins);
        safeSecurity.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));
        safeSecurity.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow));
        safeSecurity.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        fileInfo.SetAccessControl(safeSecurity);
    }

    private static bool IsTrustedMachineOwner(SecurityIdentifier owner, SecurityIdentifier admins,
        SecurityIdentifier system, SecurityIdentifier? currentUser) =>
        owner.Equals(admins) || owner.Equals(system) || (currentUser != null && owner.Equals(currentUser));
}
