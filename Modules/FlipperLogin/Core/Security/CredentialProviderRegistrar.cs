using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using FlipperLogin.Core.Models;
using Microsoft.Win32;
using Windows.ApplicationModel;

namespace FlipperLogin.Core.Security;

/// <summary>
/// Manages Windows Registry registration of the native FlipperCredentialProvider.dll COM server,
/// Credential Provider, optional Credential Provider Filter (Standalone mode), and User Startup entry.
/// </summary>
public static class CredentialProviderRegistrar
{
    private const string ProviderRegRoot =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers";

    private const string FilterRegRoot =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Provider Filters";

    // HKCR can redirect to a per-user key that LogonUI never reads.
    private const string ClassesRoot = @"SOFTWARE\Classes";

    private const string RunRegKey =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

    private const string RunValueName = "FlipperLogin";
    private const string StartupTaskId = "FlipperLoginTrayTask";

    public static bool IsRunningAsMsix()
    {
        try
        {
            uint len = 0;
            int rc = GetCurrentPackageFullName(ref len, null);
            return rc != 15700; // APPMODEL_ERROR_NO_PACKAGE
        }
        catch
        {
            return false;
        }
    }

    public static string SystemDllPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "FlipperCredentialProvider.dll");

    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool IsCredentialProviderRegistered()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"{ProviderRegRoot}\{AppConstants.CredentialProviderClsid}");
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsCredentialProviderFilterRegistered()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"{FilterRegRoot}\{AppConstants.CredentialProviderFilterClsid}");
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsProviderDllInstalled() =>
        File.Exists(FindBundledProviderDll() ?? string.Empty) ||
        (File.Exists(SystemDllPath) && IsProviderRegisteredAtSystemPath());

    public static string? FindBundledProviderDll()
    {
        string baseDir = AppContext.BaseDirectory;
        string? exeDir = !string.IsNullOrWhiteSpace(Environment.ProcessPath)
            ? Path.GetDirectoryName(Environment.ProcessPath)
            : null;

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(exeDir))
        {
            candidates.Add(Path.Combine(exeDir, "FlipperCredentialProvider.dll"));
            candidates.Add(Path.Combine(exeDir, "Assets", "FlipperLogin", "FlipperCredentialProvider.dll"));
            candidates.Add(Path.Combine(exeDir, "native", "FlipperCredentialProvider.dll"));
        }
        candidates.Add(Path.Combine(baseDir, "FlipperCredentialProvider.dll"));
        candidates.Add(Path.Combine(baseDir, "Assets", "FlipperLogin", "FlipperCredentialProvider.dll"));
        candidates.Add(Path.Combine(baseDir, "native", "FlipperCredentialProvider.dll"));
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Installs FlipperCredentialProvider.dll into System32 and registers its COM CLSID + Credential Provider entry.
    /// </summary>
    public static void InstallAndRegister(bool enableStandaloneFilter)
    {
        if (!IsElevated())
            throw new UnauthorizedAccessException("Administrator privileges are required to register the Windows Credential Provider.");

        ConfigStore.EnsureSecureSystemDataDirectory();
        DpapiVault.EnsureSecureVaultStorage();

        string sourceDll = ValidateProviderSource();

        // Copy into System32 if not already pointing at System32
        if (!string.Equals(Path.GetFullPath(sourceDll), Path.GetFullPath(SystemDllPath), StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(SystemDllPath))
            {
                if (!FilesHaveSameContent(sourceDll, SystemDllPath))
                {
                    if (!IsProviderRegisteredAtSystemPath() && !IsLeftoverProviderDll(sourceDll))
                        throw new IOException($"Refusing to replace an existing unregistered file at {SystemDllPath}.");
                    ReplaceSystemDll(sourceDll);
                }
            }
            else
            {
                File.Copy(sourceDll, SystemDllPath, overwrite: false);
            }
        }

        // Leaving Standalone mode: drop the filter before touching anything else.
        if (!enableStandaloneFilter)
            UnregisterFilterOnly();

        // Register COM InprocServer32 for Credential Provider
        RegisterComClass(AppConstants.CredentialProviderClsid, "Flipper Login Credential Provider", SystemDllPath);
        using (var cpKey = Registry.LocalMachine.CreateSubKey($@"{ProviderRegRoot}\{AppConstants.CredentialProviderClsid}"))
        {
            cpKey.SetValue(null, "Flipper Login Credential Provider");
        }

        // Register or unregister Credential Provider Filter (used only in Standalone / Flipper-Only mode)
        if (enableStandaloneFilter)
        {
            RegisterComClass(AppConstants.CredentialProviderFilterClsid, "Flipper Login Credential Provider Filter", SystemDllPath);
            using var filterKey = Registry.LocalMachine.CreateSubKey($@"{FilterRegRoot}\{AppConstants.CredentialProviderFilterClsid}");
            filterKey.SetValue(null, "Flipper Login Credential Provider Filter");
        }

        if (!File.Exists(SystemDllPath) || !IsCredentialProviderRegistered() ||
            IsCredentialProviderFilterRegistered() != enableStandaloneFilter)
        {
            throw new InvalidOperationException(
                "Credential Provider registration could not be verified in System32/HKLM.");
        }
    }

    /// <summary>Returns the DLL to install, throwing before any change is made when it cannot be trusted.</summary>
    public static string ValidateProviderSource()
    {
        string? sourceDll = FindBundledProviderDll();
        if (string.IsNullOrEmpty(sourceDll))
        {
            if (File.Exists(SystemDllPath) && IsProviderRegisteredAtSystemPath())
                return SystemDllPath;
            throw new FileNotFoundException(
                "FlipperCredentialProvider.dll was not found alongside FlipperLogin. Build the native provider DLL first.");
        }
        EnsureProtectedProviderSource(sourceDll);
        return sourceDll;
    }

    // Restoring default login leaves the DLL behind in System32; a later upgrade must still be able to replace it.
    private static bool IsLeftoverProviderDll(string sourceDll)
    {
        try
        {
            // The native DLL has no version resource; both builds embed the same vault marker.
            return ContainsProviderMarker(File.ReadAllBytes(SystemDllPath)) &&
                   ContainsProviderMarker(File.ReadAllBytes(sourceDll));
        }
        catch { return false; }
    }

    public static bool ContainsProviderMarker(byte[] image)
    {
        const string marker = "FlipperLogin.Windows.CredentialVault";
        return image.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(marker)) >= 0 ||
               image.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes(marker)) >= 0;
    }

    private static void ReplaceSystemDll(string sourceDll)
    {
        try
        {
            File.Copy(sourceDll, SystemDllPath, overwrite: true);
        }
        catch (IOException)
        {
            // A loaded DLL cannot be overwritten, but it can be renamed out of the way.
            string retired = $"{SystemDllPath}.{Guid.NewGuid():N}.old";
            File.Move(SystemDllPath, retired);
            try
            {
                File.Copy(sourceDll, SystemDllPath, overwrite: false);
            }
            catch
            {
                try { File.Delete(SystemDllPath); File.Move(retired, SystemDllPath); } catch { }
                throw;
            }
            MoveFileEx(retired, null, 0x4); // MOVEFILE_DELAY_UNTIL_REBOOT
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existingFileName, string? newFileName, int flags);

    /// <summary>
    /// True when an access mask allows changing, deleting or re-permissioning the object.
    /// Composite masks such as Modify and FullControl include read bits, so only individual bits are tested.
    /// </summary>
    public static bool GrantsWriteAccess(FileSystemRights rights)
    {
        const int genericAll = 0x10000000, genericWrite = 0x40000000;
        const int writeBits = (int)(FileSystemRights.WriteData | FileSystemRights.AppendData |
            FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes |
            FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership) | genericAll | genericWrite;
        return ((int)rights & writeBits) != 0;
    }

    private static void EnsureProtectedProviderSource(string sourceDll)
    {
        string fullSource = Path.GetFullPath(sourceDll);
        string fullSystemDll = Path.GetFullPath(SystemDllPath);
        if (fullSource.Equals(fullSystemDll, StringComparison.OrdinalIgnoreCase))
            return;
        if (!File.Exists(fullSource))
            throw new FileNotFoundException("The Flipper credential-provider DLL disappeared before registration.", fullSource);

        string[] roots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        };
        string? protectedRoot = roots
            .Where(root => !string.IsNullOrWhiteSpace(root) && IsSameOrChildPath(fullSource, root))
            .OrderByDescending(root => root.Length)
            .FirstOrDefault();
        if (string.IsNullOrWhiteSpace(protectedRoot))
            throw new UnauthorizedAccessException("Credential-provider registration requires the source DLL to be installed under Program Files, where standard users cannot replace it.");

        protectedRoot = Path.GetFullPath(protectedRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var writablePrincipals = new HashSet<SecurityIdentifier>
        {
            new(WellKnownSidType.WorldSid, null),
            new(WellKnownSidType.AuthenticatedUserSid, null),
            new(WellKnownSidType.InteractiveSid, null),
            new(WellKnownSidType.BuiltinUsersSid, null)
        };
        using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
        {
            if (identity.User != null) writablePrincipals.Add(identity.User);
            SecurityIdentifier admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
            SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null);
            if (identity.Groups != null)
                foreach (IdentityReference group in identity.Groups)
                    if (group is SecurityIdentifier sid && !sid.Equals(admins) && !sid.Equals(system))
                        writablePrincipals.Add(sid);
        }

        string? current = fullSource;
        while (current != null && IsSameOrChildPath(current, protectedRoot))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Credential-provider source paths cannot contain reparse points.");

            FileSystemSecurity security = Directory.Exists(current)
                ? new DirectoryInfo(current).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
                : new FileInfo(current).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            if (security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && writablePrincipals.Contains(owner))
                throw new UnauthorizedAccessException("The credential-provider DLL or one of its parent directories is owned by a non-admin user.");

            AuthorizationRuleCollection rules = security.GetAccessRules(includeExplicit: true, includeInherited: true,
                targetType: typeof(SecurityIdentifier));
            foreach (FileSystemAccessRule rule in rules)
                if (rule.AccessControlType == AccessControlType.Allow &&
                    rule.IdentityReference is SecurityIdentifier sid && writablePrincipals.Contains(sid) &&
                    GrantsWriteAccess(rule.FileSystemRights))
                    throw new UnauthorizedAccessException("The credential-provider DLL or one of its parent directories grants write access to a non-admin user or group.");

            if (string.Equals(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), protectedRoot,
                    StringComparison.OrdinalIgnoreCase))
                break;
            current = Path.GetDirectoryName(current);
        }
    }

    private static bool IsSameOrChildPath(string path, string root)
    {
        string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return fullPath.Equals(fullRoot, StringComparison.OrdinalIgnoreCase) ||
               fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static void UnregisterFilterOnly()
    {
        Registry.LocalMachine.DeleteSubKeyTree($@"{FilterRegRoot}\{AppConstants.CredentialProviderFilterClsid}", throwOnMissingSubKey: false);
        Registry.LocalMachine.DeleteSubKeyTree($@"{ClassesRoot}\CLSID\{AppConstants.CredentialProviderFilterClsid}", throwOnMissingSubKey: false);
    }

    /// <summary>
    /// Completely restores default Windows login by unregistering both the Credential Provider and Filter.
    /// </summary>
    public static void RestoreDefaultWindowsLogin(bool wipeStoredCredentials = false)
    {
        if (!IsElevated())
            throw new UnauthorizedAccessException("Administrator privileges are required to restore Windows login settings.");

        // The filter goes first so an interrupted restore never leaves it hiding the standard sign-in options.
        Registry.LocalMachine.DeleteSubKeyTree($@"{FilterRegRoot}\{AppConstants.CredentialProviderFilterClsid}", throwOnMissingSubKey: false);
        Registry.LocalMachine.DeleteSubKeyTree($@"{ProviderRegRoot}\{AppConstants.CredentialProviderClsid}", throwOnMissingSubKey: false);
        Registry.LocalMachine.DeleteSubKeyTree($@"{ClassesRoot}\CLSID\{AppConstants.CredentialProviderClsid}", throwOnMissingSubKey: false);
        Registry.LocalMachine.DeleteSubKeyTree($@"{ClassesRoot}\CLSID\{AppConstants.CredentialProviderFilterClsid}", throwOnMissingSubKey: false);

        if (wipeStoredCredentials)
            DpapiVault.DeleteAllCredentials();
    }

    private static bool IsProviderRegisteredAtSystemPath()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"{ClassesRoot}\CLSID\{AppConstants.CredentialProviderClsid}\InprocServer32");
            string? rawPath = key?.GetValue(null) as string;
            if (string.IsNullOrWhiteSpace(rawPath)) return false;
            string path = Environment.ExpandEnvironmentVariables(rawPath.Trim().Trim('"'));
            return Path.GetFullPath(path).Equals(Path.GetFullPath(SystemDllPath), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static bool FilesHaveSameContent(string firstPath, string secondPath)
    {
        try
        {
            using var first = File.OpenRead(firstPath);
            using var second = File.OpenRead(secondPath);
            return CryptographicOperations.FixedTimeEquals(SHA256.HashData(first), SHA256.HashData(second));
        }
        catch { return false; }
    }

    public static bool GetStartWithWindows()
    {
        if (IsRunningAsMsix())
        {
            try
            {
                var task = StartupTask.GetAsync(StartupTaskId).AsTask().GetAwaiter().GetResult();
                return task.State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
            }
            catch
            {
                return false;
            }
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegKey);
            return key?.GetValue(RunValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void SetStartWithWindows(bool enabled, string exePath)
    {
        if (IsRunningAsMsix())
        {
            try
            {
                var task = StartupTask.GetAsync(StartupTaskId).AsTask().GetAwaiter().GetResult();
                if (enabled)
                    task.RequestEnableAsync().AsTask().GetAwaiter().GetResult();
                else
                    task.Disable();
                return;
            }
            catch
            {
                // Fall through to registry fallback if StartupTask is unavailable
            }
        }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegKey, writable: true);
            if (key is null)
                return;

            if (enabled)
                key.SetValue(RunValueName, $"\"{exePath}\" --tray");
            else
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
        catch
        {
            // Ignore when registry write is restricted
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, char[]? packageFullName);

    private static void RegisterComClass(string clsid, string description, string dllPath)
    {
        using var clsidKey = Registry.LocalMachine.CreateSubKey($@"{ClassesRoot}\CLSID\{clsid}");
        clsidKey.SetValue(null, description);

        using var inproc = clsidKey.CreateSubKey("InprocServer32");
        inproc.SetValue(null, dllPath);
        inproc.SetValue("ThreadingModel", "Apartment");
    }
}
