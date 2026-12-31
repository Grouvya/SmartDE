using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;


namespace GrouvyaDesktop.Services
{
    public enum SmartDeServiceState
    {
        NotInstalled,
        Stopped,
        StartPending,
        StopPending,
        Running,
        Paused,
        Unknown
    }

    /// <summary>
    /// Install / uninstall / start / stop / status for the Smart DE watchdog
    /// Windows service, implemented directly on the Service Control Manager API
    /// (advapi32) so the app needs no extra NuGet packages. Install, uninstall,
    /// start and stop require an elevated (administrator) process; the UI helpers
    /// here detect that and relaunch the exe elevated with a mode argument
    /// (handled in Program.Main) when needed.
    /// </summary>
    public static class ServiceManager
    {
        public const string ServiceName = "GrouvyaSmartDE";
        public const string ServiceDisplayName = "Smart DE Watchdog Service";
        public const string ServiceDescription =
            "Starts Smart DE when a user signs in and restarts the Smart DE shell if it crashes. The shell UI itself runs in the user session, never inside the service.";


        private static string ServiceLogDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GrouvyaDesktopWatchdogLogs");
        public static string ServiceLogPath => Path.Combine(ServiceLogDirectory, "service.log");
        private static readonly object LogStorageLock = new();
        private static bool _logStorageValidated;

        public static void Log(string message)
        {
            try
            {
                lock (LogStorageLock)
                {
                    if (!EnsureSecureLogStorage()) return;
                    var info = new FileInfo(ServiceLogPath);
                    if (info.Exists && info.Length > 2 * 1024 * 1024)
                    {
                        // The directory is admin-only, so rotating inside it is safe.
                        File.Move(ServiceLogPath, ServiceLogPath + ".old", overwrite: true);
                    }
                    File.AppendAllText(ServiceLogPath,
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
                }
            }
            catch { }
        }

        private static bool EnsureSecureLogStorage()
        {
            lock (LogStorageLock)
            {
                if (_logStorageValidated) return true;
                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                SecurityIdentifier admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
                SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null);
                SecurityIdentifier? currentUser = identity.User;
                bool privileged = (currentUser != null && currentUser.Equals(system)) ||
                    new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                if (!privileged) return false;

                try
                {
                    if ((File.GetAttributes(ServiceLogDirectory) & FileAttributes.ReparsePoint) != 0)
                        throw new UnauthorizedAccessException("The watchdog log directory cannot be a reparse point.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
                Directory.CreateDirectory(ServiceLogDirectory);
                string commonData = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string? currentPath = Path.GetFullPath(ServiceLogDirectory);
                while (currentPath != null && IsSameOrChildPath(currentPath, commonData))
                {
                    if ((File.GetAttributes(currentPath) & FileAttributes.ReparsePoint) != 0)
                        throw new UnauthorizedAccessException("The watchdog log path cannot contain reparse points.");
                    if (string.Equals(currentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                            commonData, StringComparison.OrdinalIgnoreCase))
                        break;
                    currentPath = Path.GetDirectoryName(currentPath);
                }
                var directoryInfo = new DirectoryInfo(ServiceLogDirectory);
                if ((directoryInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException("The watchdog log directory cannot be a reparse point.");
                FileSystemSecurity currentDirectorySecurity = directoryInfo.GetAccessControl(AccessControlSections.Owner);
                if (currentDirectorySecurity.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier directoryOwner ||
                    !(directoryOwner.Equals(admins) || directoryOwner.Equals(system) ||
                      (currentUser != null && directoryOwner.Equals(currentUser))))
                    throw new UnauthorizedAccessException("The watchdog log directory is owned by a non-admin user.");

                var safeDirectorySecurity = new DirectorySecurity();
                safeDirectorySecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                safeDirectorySecurity.SetOwner(admins);
                safeDirectorySecurity.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                safeDirectorySecurity.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                safeDirectorySecurity.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                    FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
                directoryInfo.SetAccessControl(safeDirectorySecurity);

                bool logExists;
                try
                {
                    FileAttributes logAttributes = File.GetAttributes(ServiceLogPath);
                    if ((logAttributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                        throw new UnauthorizedAccessException("The watchdog log cannot be a reparse point.");
                    logExists = true;
                }
                catch (FileNotFoundException) { logExists = false; }
                catch (DirectoryNotFoundException) { logExists = false; }

                if (logExists)
                {
                    var logInfo = new FileInfo(ServiceLogPath);
                    FileSystemSecurity currentFileSecurity = logInfo.GetAccessControl(AccessControlSections.Owner);
                    if (currentFileSecurity.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier fileOwner ||
                        !(fileOwner.Equals(admins) || fileOwner.Equals(system) ||
                          (currentUser != null && fileOwner.Equals(currentUser))))
                        throw new UnauthorizedAccessException("The watchdog log is owned by a non-admin user.");

                    using (var file = new FileStream(ServiceLogPath, FileMode.Open, FileAccess.Read,
                               FileShare.ReadWrite | FileShare.Delete))
                    {
                        if (!GetFileInformationByHandle(file.SafeFileHandle.DangerousGetHandle(), out var info) || info.NumberOfLinks != 1)
                            throw new UnauthorizedAccessException("The watchdog log must be a regular file with a single hard link.");
                    }

                    var safeFileSecurity = new FileSecurity();
                    safeFileSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                    safeFileSecurity.SetOwner(admins);
                    safeFileSecurity.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));
                    safeFileSecurity.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow));
                    safeFileSecurity.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                        FileSystemRights.ReadAndExecute, AccessControlType.Allow));
                    logInfo.SetAccessControl(safeFileSecurity);
                }

                _logStorageValidated = true;
                return true;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleFileInformation
        {
            public uint FileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(IntPtr hFile, out ByHandleFileInformation lpFileInformation);

        public static string GetLatestHealthEvent()
        {
            try
            {
                if (!File.Exists(ServiceLogPath)) return "No watchdog events have been logged yet.";
                using var file = new FileStream(ServiceLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                int tailLength = (int)Math.Min(file.Length, 64 * 1024);
                file.Seek(-tailLength, SeekOrigin.End);
                byte[] tail = new byte[tailLength];
                int read = file.Read(tail, 0, tail.Length);
                string[] lines = System.Text.Encoding.UTF8.GetString(tail, 0, read).Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                string latest = "";
                foreach (string line in lines.Reverse())
                {
                    if (line.Contains("service is running", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("launched Smart DE UI", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("UI process exited", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("taskbar restore helper", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("restart", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("giving up until", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("safe recovery", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("Service stopped", StringComparison.OrdinalIgnoreCase))
                    {
                        latest = line;
                        break;
                    }
                }
                if (latest.Length == 0) return "No watchdog health event found in the service log.";
                int stampEnd = latest.IndexOf("] ", StringComparison.Ordinal);
                if (stampEnd >= 0) latest = latest[(stampEnd + 2)..];
                return latest.Length > 180 ? latest[..177] + "…" : latest;
            }
            catch (Exception ex) { return $"Could not read watchdog log: {ex.Message}"; }
        }

        public static string GetRecentRestartHistory(int maximumEvents = 4)
        {
            try
            {
                if (!File.Exists(ServiceLogPath)) return "No watchdog recovery history yet.";
                using var file = new FileStream(ServiceLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                int tailLength = (int)Math.Min(file.Length, 128 * 1024);
                file.Seek(-tailLength, SeekOrigin.End);
                byte[] tail = new byte[tailLength];
                int read = file.Read(tail, 0, tail.Length);
                var events = System.Text.Encoding.UTF8.GetString(tail, 0, read)
                    .Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                    .Where(line => line.Contains("UI process exited", StringComparison.OrdinalIgnoreCase) ||
                                   line.Contains("restart scheduled", StringComparison.OrdinalIgnoreCase) ||
                                   line.Contains("launched Smart DE UI", StringComparison.OrdinalIgnoreCase) ||
                                   line.Contains("giving up until", StringComparison.OrdinalIgnoreCase) ||
                                   line.Contains("stopping automatic launches", StringComparison.OrdinalIgnoreCase) ||
                                   line.Contains("safe recovery", StringComparison.OrdinalIgnoreCase))
                    .TakeLast(Math.Clamp(maximumEvents, 1, 8))
                    .Select(TrimLogTimestamp)
                    .Select(line => line.Length > 110 ? line[..107] + "…" : line)
                    .ToArray();
                return events.Length == 0 ? "No watchdog recovery events recorded." : "Recent recovery: " + string.Join("  •  ", events);
            }
            catch (Exception ex) { return $"Could not read recovery history: {ex.Message}"; }
        }

        private static string TrimLogTimestamp(string line)
        {
            int stampEnd = line.IndexOf("] ", StringComparison.Ordinal);
            return stampEnd >= 0 ? line[(stampEnd + 2)..] : line;
        }

        public static bool IsAdministrator()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------
        // Elevation helper (used by Settings when not running as admin)
        // ---------------------------------------------------------------

        /// <summary>
        /// Relaunches this exe elevated with the given mode argument
        /// (e.g. "--install-service"). Returns false when the user cancels UAC.
        /// </summary>
        public static bool RunElevatedMode(string modeArg) => StartElevatedMode(modeArg) != null;

        public static Process? StartElevatedMode(string modeArg)
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe) || string.IsNullOrWhiteSpace(modeArg)) return null;
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                psi.ArgumentList.Add(modeArg);
                psi.ArgumentList.Add("--smartde-roaming-appdata");
                psi.ArgumentList.Add(UserDataPaths.RoamingAppData);
                psi.ArgumentList.Add("--smartde-local-appdata");
                psi.ArgumentList.Add(UserDataPaths.LocalAppData);
                psi.ArgumentList.Add("--smartde-user-profile");
                psi.ArgumentList.Add(UserDataPaths.UserProfile);
                return Process.Start(psi);
            }
            catch { return null; } // UAC cancelled or denied
        }

        // ---------------------------------------------------------------
        // SCM operations
        // ---------------------------------------------------------------

        public static SmartDeServiceState GetState()
        {
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return SmartDeServiceState.Unknown;
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero)
                    return Marshal.GetLastWin32Error() == ERROR_SERVICE_DOES_NOT_EXIST
                        ? SmartDeServiceState.NotInstalled
                        : SmartDeServiceState.Unknown;
                try
                {
                    var status = new SERVICE_STATUS_PROCESS();
                    if (!QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, out status, Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _))
                        return SmartDeServiceState.Unknown;
                    return status.dwCurrentState switch
                    {
                        SERVICE_STOPPED => SmartDeServiceState.Stopped,
                        SERVICE_START_PENDING => SmartDeServiceState.StartPending,
                        SERVICE_STOP_PENDING => SmartDeServiceState.StopPending,
                        SERVICE_RUNNING => SmartDeServiceState.Running,
                        SERVICE_PAUSED => SmartDeServiceState.Paused,
                        _ => SmartDeServiceState.Unknown
                    };
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        public static bool IsInstalled()
        {
            var st = GetState();
            return st != SmartDeServiceState.NotInstalled && st != SmartDeServiceState.Unknown;
        }

        public static (bool Ok, string Error) Install()
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return (false, "Could not determine the Smart DE executable path.");
            var (safeImage, imageError) = ValidateServiceImagePath(exe);
            if (!safeImage)
            {
                // Also remove a watchdog registration left by an older release
                // that points at a user-writable image. Leaving that service in
                // place would preserve the LocalSystem execution risk. A healthy
                // watchdog that serves another, protected install is kept.
                if (GetState() == SmartDeServiceState.NotInstalled) return (false, imageError);
                string? registered = GetRegisteredImagePath();
                if (registered != null && !registered.Equals(Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase) &&
                    ValidateServiceImagePath(registered).Ok)
                    return (false, imageError);
                var (removed, removeError) = Uninstall();
                if (!removed)
                    return (false, $"{imageError} The existing watchdog could not be removed: {removeError}");
                Log("Removed existing watchdog because its executable path failed the LocalSystem safety check.");
                return (false, imageError);
            }

            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CREATE_SERVICE | SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return (false, ScmError("open the Service Control Manager"));
            try
            {
                string binPath = $"\"{exe}\" --service";
                IntPtr svc = CreateService(scm, ServiceName, ServiceDisplayName,
                    SERVICE_ALL_ACCESS, SERVICE_WIN32_OWN_PROCESS, SERVICE_AUTO_START,
                    SERVICE_ERROR_NORMAL, binPath, null, IntPtr.Zero, null, null, null);
                if (svc == IntPtr.Zero)
                {
                    if (Marshal.GetLastWin32Error() == ERROR_SERVICE_EXISTS)
                    {
                        // Update existing service binary path in case Smart DE was moved or upgraded
                        IntPtr existing = OpenService(scm, ServiceName, SERVICE_CHANGE_CONFIG | DELETE);
                        if (existing == IntPtr.Zero)
                            return (false, ScmError("open the existing watchdog service for a secure image-path update"));
                        try
                        {
                            var (stopped, stopError) = Stop();
                            if (!stopped)
                                return (false, $"Could not stop the existing watchdog before replacing its service image: {stopError}");

                            if (!ChangeServiceConfig(existing, SERVICE_NO_CHANGE, SERVICE_AUTO_START,
                                    SERVICE_NO_CHANGE, binPath, null, IntPtr.Zero, null, null, null, ServiceDisplayName))
                            {
                                int updateError = Marshal.GetLastWin32Error();
                                string message = ScmError("update the watchdog service image path", updateError);
                                if (!DeleteService(existing))
                                    message += $" The old service registration could not be removed either: {ScmError("remove the unsafe old watchdog registration")}";
                                else
                                    Log("Removed the old watchdog registration after its secure image-path update failed.");
                                return (false, message);
                            }

                            var descExisting = new SERVICE_DESCRIPTION { lpDescription = ServiceDescription };
                            if (!ChangeServiceConfig2(existing, SERVICE_CONFIG_DESCRIPTION, ref descExisting))
                                Log($"Service image path updated, but description update failed: {ScmError("update the watchdog service description")}");
                        }
                        finally { CloseServiceHandle(existing); }
                        return (true, "");
                    }
                    return (false, ScmError("create the service"));
                }
                try
                {
                    var desc = new SERVICE_DESCRIPTION { lpDescription = ServiceDescription };
                    ChangeServiceConfig2(svc, SERVICE_CONFIG_DESCRIPTION, ref desc);
                }
                finally { CloseServiceHandle(svc); }
                Log($"Service installed: {binPath}");
                return (true, "");
            }
            finally { CloseServiceHandle(scm); }
        }

        /// <summary>
        /// The watchdog runs as LocalSystem. Only register an image in the normal
        /// machine-wide Program Files roots, and fail closed if the executable or
        /// any directory from it up through that root can be changed by this user
        /// or a broad non-admin group. Reparse points are rejected to prevent a
        /// protected-looking path from resolving into a user-writable location.
        /// </summary>
        private static (bool Ok, string Error) ValidateServiceImagePath(string executablePath)
        {
            try
            {
                string fullExe = Path.GetFullPath(executablePath);
                if (!File.Exists(fullExe))
                    return (false, "The watchdog executable does not exist on disk.");

                string[] programFilesRoots =
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
                };
                string? protectedRoot = programFilesRoots
                    .Where(root => !string.IsNullOrWhiteSpace(root) && IsSameOrChildPath(fullExe, root))
                    .OrderByDescending(root => root.Length)
                    .FirstOrDefault();
                if (string.IsNullOrWhiteSpace(protectedRoot))
                    return (false, "Watchdog startup requires Smart DE to be installed under Program Files, where standard users cannot replace the service executable.");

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
                    SecurityIdentifier adminSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);
                    SecurityIdentifier systemSid = new(WellKnownSidType.LocalSystemSid, null);
                    if (identity.Groups != null)
                    {
                        foreach (IdentityReference group in identity.Groups)
                        {
                            if (group is SecurityIdentifier sid && !sid.Equals(adminSid) && !sid.Equals(systemSid))
                                writablePrincipals.Add(sid);
                        }
                    }
                }

                string? current = fullExe;
                while (current != null && IsSameOrChildPath(current, protectedRoot))
                {
                    FileAttributes attributes = File.GetAttributes(current);
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                        return (false, "The watchdog path contains a reparse point. Install Smart DE in a regular Program Files directory before enabling startup recovery.");

                    FileSystemSecurity security = Directory.Exists(current)
                        ? new DirectoryInfo(current).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
                        : new FileInfo(current).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
                    if (security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner && writablePrincipals.Contains(owner))
                        return (false, "The watchdog executable or one of its parent directories is owned by a non-admin user and may be replaceable.");

                    // Keep this mask to primitive write-capable rights. Composite
                    // values such as Modify and FullControl also contain read and
                    // execute bits; intersecting those composites with an RX ACE
                    // falsely classifies the normal Program Files Users:RX rule as
                    // writable. That made upgrades remove the existing service and
                    // then refuse to reinstall it. FullControl is still caught by
                    // its primitive write bits below.
                    const FileSystemRights writeRights = FileSystemRights.WriteData |
                        FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes |
                        FileSystemRights.WriteAttributes | FileSystemRights.Delete |
                        FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
                    AuthorizationRuleCollection rules = security.GetAccessRules(includeExplicit: true, includeInherited: true,
                        targetType: typeof(SecurityIdentifier));
                    foreach (FileSystemAccessRule rule in rules)
                    {
                        if (rule.AccessControlType == AccessControlType.Allow &&
                            rule.IdentityReference is SecurityIdentifier sid && writablePrincipals.Contains(sid) &&
                            (rule.FileSystemRights & writeRights) != 0)
                            return (false, "The watchdog executable or one of its parent directories grants write access to a non-admin user or group.");
                    }

                    if (string.Equals(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), protectedRoot,
                            StringComparison.OrdinalIgnoreCase))
                        break;
                    current = Path.GetDirectoryName(current);
                }

                return (true, "");
            }
            catch (Exception ex)
            {
                return (false, $"Could not verify that the watchdog executable is protected from standard-user changes: {ex.Message}");
            }
        }

        /// <summary>Executable the installed watchdog runs, or null when unknown.</summary>
        public static string? GetRegisteredImagePath()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceName}");
                return ParseImagePath(key?.GetValue("ImagePath") as string);
            }
            catch { return null; }
        }

        internal static string? ParseImagePath(string? command)
        {
            if (string.IsNullOrWhiteSpace(command)) return null;
            command = Environment.ExpandEnvironmentVariables(command.Trim());
            string path;
            if (command[0] == '"')
            {
                int end = command.IndexOf('"', 1);
                if (end < 0) return null;
                path = command[1..end];
            }
            else
            {
                int end = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                path = end < 0 ? command : command[..(end + 4)];
            }
            try { return Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : null; }
            catch { return null; }
        }

        /// <summary>False when the watchdog watches a different copy of Smart DE and so cannot recover this one.</summary>
        public static bool WatchesThisExecutable()
        {
            string? registered = GetRegisteredImagePath();
            string? own = Environment.ProcessPath;
            return registered == null || own == null || registered.Equals(Path.GetFullPath(own), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsSameOrChildPath(string path, string root)
        {
            string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return fullPath.Equals(fullRoot, StringComparison.OrdinalIgnoreCase) ||
                   fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        public static (bool Ok, string Error) Uninstall()
        {
            var (stopped, stopError) = Stop();
            if (!stopped) return (false, stopError);

            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return (false, ScmError("open the Service Control Manager"));
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, DELETE);
                if (svc == IntPtr.Zero)
                {
                    int error = Marshal.GetLastWin32Error();
                    return error == ERROR_SERVICE_DOES_NOT_EXIST || error == ERROR_SERVICE_MARKED_FOR_DELETE
                        ? (true, "")
                        : (false, ScmError("open the service", error));
                }
                try
                {
                    if (!DeleteService(svc))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error != ERROR_SERVICE_MARKED_FOR_DELETE)
                            return (false, ScmError("delete the service", error));
                    }
                }
                finally { CloseServiceHandle(svc); }
                Log("Service uninstalled.");
                return (true, "");
            }
            finally { CloseServiceHandle(scm); }
        }

        public static (bool Ok, string Error) Start()
        {
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return (false, ScmError("open the Service Control Manager"));
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, SERVICE_START | SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero) return (false, ScmError("open the service"));
                try
                {
                    var q = new SERVICE_STATUS_PROCESS();
                    if (QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, out q, Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _) &&
                        q.dwCurrentState == SERVICE_RUNNING)
                        return (true, "");
                    // Starting while a stop is in progress fails; let the stop finish first.
                    var stopWait = Stopwatch.StartNew();
                    while (q.dwCurrentState == SERVICE_STOP_PENDING && stopWait.Elapsed < TimeSpan.FromSeconds(10))
                    {
                        System.Threading.Thread.Sleep(200);
                        if (!QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, out q, Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _)) break;
                    }
                    if (!StartService(svc, 0, null))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error != ERROR_SERVICE_ALREADY_RUNNING)
                            return (false, ScmError("start the service", error));
                    }
                    Log("Service start requested.");
                    var timeout = Stopwatch.StartNew();
                    while (timeout.Elapsed < TimeSpan.FromSeconds(12))
                    {
                        var status = new SERVICE_STATUS_PROCESS();
                        if (!QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, out status,
                                Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _))
                            return (false, ScmError("query the service status while starting"));
                        if (status.dwCurrentState == SERVICE_RUNNING)
                            return (true, "");
                        if (status.dwCurrentState == SERVICE_STOPPED)
                            return (false, $"The Smart DE watchdog stopped during startup (Windows error {status.dwWin32ExitCode}).");
                        System.Threading.Thread.Sleep(200);
                    }
                    return (false, "Timed out waiting for the Smart DE watchdog to start.");
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        public static (bool Ok, string Error) Stop()
        {
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero) return (false, ScmError("open the Service Control Manager"));
            try
            {
                IntPtr svc = OpenService(scm, ServiceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
                if (svc == IntPtr.Zero)
                {
                    int openError = Marshal.GetLastWin32Error();
                    return openError is ERROR_SERVICE_DOES_NOT_EXIST or ERROR_SERVICE_MARKED_FOR_DELETE
                        ? (true, "")
                        : (false, ScmError("open the service", openError));
                }
                try
                {
                    var timeout = Stopwatch.StartNew();
                    bool stopRequested = false;
                    while (timeout.Elapsed < TimeSpan.FromSeconds(12))
                    {
                        var status = new SERVICE_STATUS_PROCESS();
                        if (!QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, out status,
                                Marshal.SizeOf<SERVICE_STATUS_PROCESS>(), out _))
                            return (false, ScmError("query the service status while stopping"));
                        if (status.dwCurrentState == SERVICE_STOPPED)
                            return (true, "");

                        if (!stopRequested && status.dwCurrentState != SERVICE_STOP_PENDING)
                        {
                            var st = new SERVICE_STATUS();
                            if (ControlService(svc, SERVICE_CONTROL_STOP, ref st))
                            {
                                stopRequested = true;
                                Log("Service stop requested.");
                            }
                            else
                            {
                                int error = Marshal.GetLastWin32Error();
                                if (error == ERROR_SERVICE_NOT_ACTIVE) return (true, "");
                                if (error != ERROR_SERVICE_CANNOT_ACCEPT_CTRL)
                                    return (false, ScmError("stop the service", error));
                            }
                        }

                        // ControlService acknowledges a request before the
                        // watchdog exits. Keep checking SCM state, retrying when
                        // startup is still pending and Windows cannot accept STOP.
                        System.Threading.Thread.Sleep(200);
                    }
                    return (false, "Timed out waiting for the Smart DE watchdog to stop.");
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        private static string ScmError(string action, int? errorCode = null)
        {
            int err = errorCode ?? Marshal.GetLastWin32Error();
            string hint = err == ERROR_ACCESS_DENIED
                ? " Access was denied — this action needs an administrator (elevated) process."
                : "";
            return $"Could not {action} (Windows error {err}).{hint}";
        }

        // ---------------------------------------------------------------
        // advapi32 P/Invoke
        // ---------------------------------------------------------------

        private const uint SC_MANAGER_CONNECT = 0x0001;
        private const uint SC_MANAGER_CREATE_SERVICE = 0x0002;
        private const uint SERVICE_QUERY_STATUS = 0x0004;
        private const uint SERVICE_START = 0x0010;
        private const uint SERVICE_STOP = 0x0020;
        private const uint DELETE = 0x00010000;
        private const uint SERVICE_ALL_ACCESS = 0xF01FF;
        private const uint SERVICE_WIN32_OWN_PROCESS = 0x00000010;
        private const uint SERVICE_AUTO_START = 0x00000002;
        private const uint SERVICE_ERROR_NORMAL = 0x00000001;
        private const uint SERVICE_CONTROL_STOP = 0x00000001;
        private const int SC_STATUS_PROCESS_INFO = 0;
        private const int SERVICE_CONFIG_DESCRIPTION = 1;

        private const int SERVICE_STOPPED = 1;
        private const int SERVICE_START_PENDING = 2;
        private const int SERVICE_STOP_PENDING = 3;
        private const int SERVICE_RUNNING = 4;
        private const int SERVICE_PAUSED = 7;

        private const int ERROR_ACCESS_DENIED = 5;
        private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;
        private const int ERROR_SERVICE_NOT_ACTIVE = 1062;
        private const int ERROR_SERVICE_CANNOT_ACCEPT_CTRL = 1061;
        private const int ERROR_SERVICE_MARKED_FOR_DELETE = 1072;
        private const int ERROR_SERVICE_ALREADY_RUNNING = 1056;
        private const int ERROR_SERVICE_EXISTS = 1073;

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS
        {
            public uint dwServiceType;
            public uint dwCurrentState;
            public uint dwControlsAccepted;
            public uint dwWin32ExitCode;
            public uint dwServiceSpecificExitCode;
            public uint dwCheckPoint;
            public uint dwWaitHint;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS_PROCESS
        {
            public uint dwServiceType;
            public uint dwCurrentState;
            public uint dwControlsAccepted;
            public uint dwWin32ExitCode;
            public uint dwServiceSpecificExitCode;
            public uint dwCheckPoint;
            public uint dwWaitHint;
            public uint dwProcessId;
            public uint dwServiceFlags;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SERVICE_DESCRIPTION
        {
            public string? lpDescription;
        }

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenSCManager(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenService(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateService(IntPtr hSCManager, string lpServiceName, string lpDisplayName,
            uint dwDesiredAccess, uint dwServiceType, uint dwStartType, uint dwErrorControl,
            string lpBinaryPathName, string? lpLoadOrderGroup, IntPtr lpdwTagId, string? lpDependencies,
            string? lpServiceStartName, string? lpPassword);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool DeleteService(IntPtr hService);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool StartService(IntPtr hService, int dwNumServiceArgs, string[]? lpServiceArgVectors);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool ControlService(IntPtr hService, uint dwControl, ref SERVICE_STATUS lpServiceStatus);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatusEx(IntPtr hService, int InfoLevel,
            out SERVICE_STATUS_PROCESS lpBuffer, int cbBufSize, out int pcbBytesNeeded);

        private const uint SERVICE_CHANGE_CONFIG = 0x0002;
        private const uint SERVICE_NO_CHANGE = 0xFFFFFFFF;

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool ChangeServiceConfig(IntPtr hService, uint dwServiceType, uint dwStartType,
            uint dwErrorControl, string? lpBinaryPathName, string? lpLoadOrderGroup, IntPtr lpdwTagId,
            string? lpDependencies, string? lpServiceStartName, string? lpPassword, string? lpDisplayName);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool ChangeServiceConfig2(IntPtr hService, int dwInfoLevel, ref SERVICE_DESCRIPTION lpInfo);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr hSCObject);
    }
}
