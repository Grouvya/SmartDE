using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace GrouvyaDesktop.Services
{
    public class WslDistroInfo
    {
        public string Name { get; set; } = "";
        public string State { get; set; } = "";
        public string Version { get; set; } = "2";
        public bool IsDefault { get; set; }
        public override string ToString() => Name;
    }

    public class WslDesktopApp
    {
        public string Name { get; set; } = "";
        public string Comment { get; set; } = "";
        public string Exec { get; set; } = "";
        public string IconName { get; set; } = "";
        public string? IconPath { get; set; }
        public string Distro { get; set; } = "";
        public string Categories { get; set; } = "";
        public bool IsTerminal { get; set; }
    }

    public static class WslService
    {
        private const uint SC_MANAGER_CONNECT = 0x0001;
        private const uint SERVICE_QUERY_STATUS = 0x0004;
        private const uint SERVICE_START = 0x0010;
        private const uint SERVICE_RUNNING = 0x00000004;
        private const uint SERVICE_START_PENDING = 0x00000002;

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

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenSCManager(string? lpMachineName, string? lpDatabaseName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenService(IntPtr hSCManager, string lpServiceName, uint dwDesiredAccess);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool QueryServiceStatus(IntPtr hService, out SERVICE_STATUS lpServiceStatus);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool StartService(IntPtr hService, int dwNumServiceArgs, string[]? lpServiceArgVectors);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool CloseServiceHandle(IntPtr hSCObject);

        public static string GetWslExePath()
        {
            string msStoreWsl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WSL", "wsl.exe");
            if (File.Exists(msStoreWsl)) return msStoreWsl;

            string sysWsl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe");
            if (File.Exists(sysWsl)) return sysWsl;

            return "wsl.exe";
        }

        public static (bool Exists, bool IsRunning, string ServiceName, string StatusText) GetServiceStatus()
        {
            string[] candidates = { "WSLService", "LxssManager" };
            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm == IntPtr.Zero)
                return (false, false, "WSLService", "SCM Unavailable");

            try
            {
                foreach (var svcName in candidates)
                {
                    IntPtr svc = OpenService(scm, svcName, SERVICE_QUERY_STATUS);
                    if (svc != IntPtr.Zero)
                    {
                        try
                        {
                            if (QueryServiceStatus(svc, out var status))
                            {
                                bool running = status.dwCurrentState == SERVICE_RUNNING || status.dwCurrentState == SERVICE_START_PENDING;
                                return (true, running, svcName, running ? "Running" : "Stopped");
                            }
                        }
                        finally { CloseServiceHandle(svc); }
                    }
                }
                return (false, false, "WSLService", "Not Installed");
            }
            finally { CloseServiceHandle(scm); }
        }

        public static bool EnsureServiceRunning()
        {
            var (exists, isRunning, svcName, _) = GetServiceStatus();
            if (!exists) return false;
            if (isRunning) return true;

            IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
            if (scm != IntPtr.Zero)
            {
                try
                {
                    IntPtr svc = OpenService(scm, svcName, SERVICE_START | SERVICE_QUERY_STATUS);
                    if (svc != IntPtr.Zero)
                    {
                        try
                        {
                            if (StartService(svc, 0, null))
                                return true;
                        }
                        finally { CloseServiceHandle(svc); }
                    }
                }
                finally { CloseServiceHandle(scm); }
            }

            // Fallback: elevated sc start if standard user lacks SERVICE_START permission
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = $"start {svcName}",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using var p = Process.Start(psi);
                p?.WaitForExit(5000);
                return GetServiceStatus().IsRunning;
            }
            catch
            {
                return false;
            }
        }

        private static readonly object _distroCacheLock = new();
        private static List<WslDistroInfo>? _cachedDistros;
        private static DateTime _cachedDistrosAt = DateTime.MinValue;

        public static List<WslDistroInfo> GetDistros(bool forceRefresh = false)
        {
            lock (_distroCacheLock)
            {
                if (!forceRefresh && _cachedDistros != null && (DateTime.UtcNow - _cachedDistrosAt).TotalSeconds < 20)
                    return _cachedDistros;
            }
            var list = new List<WslDistroInfo>();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    Arguments = "--list --verbose",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.Unicode
                };
                using var proc = Process.Start(psi);
                if (proc == null) return list;
                _ = proc.StandardError.ReadToEndAsync();
                string output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(4000);

                var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var raw in lines.Skip(1)) // skip header "NAME STATE VERSION"
                {
                    string clean = new string(raw.Where(c => !char.IsControl(c) && c != '\uFEFF' && c != '\0').ToArray()).Trim();
                    if (string.IsNullOrWhiteSpace(clean)) continue;

                    bool isDefault = clean.StartsWith("*");
                    if (isDefault) clean = clean.TrimStart('*').Trim();

                    var parts = clean.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 1)
                    {
                        list.Add(new WslDistroInfo
                        {
                            Name = parts[0],
                            State = parts.Length >= 2 ? parts[1] : "Unknown",
                            Version = parts.Length >= 3 ? parts[2] : "2",
                            IsDefault = isDefault
                        });
                    }
                }
            }
            catch { }
            lock (_distroCacheLock)
            {
                if (list.Count > 0)
                {
                    _cachedDistros = list;
                    _cachedDistrosAt = DateTime.UtcNow;
                }
            }
            return list;
        }

        public static void ShutdownAll()
        {
            try
            {
                Win32ShellService.Launch(GetWslExePath(), "--shutdown");
            }
            catch { }
        }

        private static readonly object _wslAppLock = new();
        private static List<WslDesktopApp>? _cachedWslApps;
        private static DateTime _cachedWslAppsAt = DateTime.MinValue;

        public static void InvalidateAppCache()
        {
            lock (_wslAppLock)
            {
                _cachedWslApps = null;
                _cachedWslAppsAt = DateTime.MinValue;
            }
        }

        public static string GetWslUncRoot(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return @"\\wsl.localhost";
            string modern = $@"\\wsl.localhost\{distro}";
            try
            {
                if (Directory.Exists(modern)) return modern;
            }
            catch { }
            string legacy = $@"\\wsl$\{distro}";
            try
            {
                if (Directory.Exists(legacy)) return legacy;
            }
            catch { }
            return modern;
        }

        public static (string? Distro, string WslPath) WindowsPathToWsl(string winPath)
        {
            if (string.IsNullOrWhiteSpace(winPath)) return (null, "~");
            string p = winPath.Trim().Trim('"');

            // \\wsl.localhost\<distro>\... or \\wsl$\<distro>\...
            foreach (string prefix in new[] { @"\\wsl.localhost\", @"\\wsl$\" })
            {
                if (p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    string rest = p.Substring(prefix.Length);
                    int slash = rest.IndexOf('\\');
                    if (slash < 0)
                        return (rest, "/");
                    string distro = rest.Substring(0, slash);
                    string unix = "/" + rest.Substring(slash + 1).Replace('\\', '/').TrimStart('/');
                    return (distro, unix);
                }
            }

            // Drive letter path: C:\Users\... -> /mnt/c/Users/...
            if (p.Length >= 2 && char.IsLetter(p[0]) && p[1] == ':')
            {
                char drive = char.ToLowerInvariant(p[0]);
                string rest = p.Length > 2 ? p.Substring(2).Replace('\\', '/') : "";
                if (!rest.StartsWith("/")) rest = "/" + rest;
                return (null, $"/mnt/{drive}{rest}");
            }

            return (null, "~");
        }

        public static List<WslDesktopApp> GetAllWslApps(bool forceRefresh = false)
        {
            lock (_wslAppLock)
            {
                if (!forceRefresh && _cachedWslApps != null && (DateTime.UtcNow - _cachedWslAppsAt).TotalMinutes < 3)
                    return _cachedWslApps;
            }

            var result = new List<WslDesktopApp>();
            try
            {
                var distros = GetDistros();
                foreach (var d in distros)
                {
                    // Skip Docker internal helper distros
                    if (d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                        continue;

                    result.AddRange(GetDistroApps(d.Name));
                }
            }
            catch { }

            lock (_wslAppLock)
            {
                _cachedWslApps = result;
                _cachedWslAppsAt = DateTime.UtcNow;
            }
            return result;
        }

        public static List<WslDesktopApp> GetDistroApps(string distro)
        {
            var list = new List<WslDesktopApp>();
            if (string.IsNullOrWhiteSpace(distro)) return list;

            string root = GetWslUncRoot(distro);
            string[] appDirs =
            {
                Path.Combine(root, "usr", "share", "applications"),
                Path.Combine(root, "usr", "local", "share", "applications")
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in appDirs)
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var file in Directory.EnumerateFiles(dir, "*.desktop"))
                    {
                        var app = ParseDesktopFile(file, distro, root);
                        if (app == null) continue;
                        if (seen.Add(app.Name))
                            list.Add(app);
                    }
                }
                catch { }
            }

            return list;
        }

        private static WslDesktopApp? ParseDesktopFile(string filePath, string distro, string uncRoot)
        {
            try
            {
                bool inMainSection = false;
                string? type = null;
                string? name = null;
                string? comment = null;
                string? exec = null;
                string? icon = null;
                string? categories = null;
                bool noDisplay = false;
                bool hidden = false;
                bool terminal = false;

                foreach (var rawLine in File.ReadLines(filePath))
                {
                    string line = rawLine.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;

                    if (line.StartsWith("[") && line.EndsWith("]"))
                    {
                        inMainSection = line.Equals("[Desktop Entry]", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }
                    if (!inMainSection) continue;

                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    if (key == "Type") type = val;
                    else if (key == "Name" && name == null) name = val;
                    else if (key == "Comment" && comment == null) comment = val;
                    else if (key == "Exec") exec = val;
                    else if (key == "Icon") icon = val;
                    else if (key == "Categories") categories = val;
                    else if (key == "NoDisplay") noDisplay = val.Equals("true", StringComparison.OrdinalIgnoreCase);
                    else if (key == "Hidden") hidden = val.Equals("true", StringComparison.OrdinalIgnoreCase);
                    else if (key == "Terminal") terminal = val.Equals("true", StringComparison.OrdinalIgnoreCase);
                }

                if (noDisplay || hidden) return null;
                if (!string.Equals(type, "Application", StringComparison.OrdinalIgnoreCase)) return null;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(exec)) return null;

                // Strip freedesktop field codes (%u, %U, %f, %F, %i, %c, %k, etc.)
                string cleanExec = System.Text.RegularExpressions.Regex.Replace(exec, @"\s+%[fFuUdDnNickvm]", "").Trim();
                if (string.IsNullOrWhiteSpace(cleanExec)) return null;

                string? iconPath = ResolveWslIconPath(icon, uncRoot);

                return new WslDesktopApp
                {
                    Name = name,
                    Comment = comment ?? "",
                    Exec = cleanExec,
                    IconName = icon ?? "",
                    IconPath = iconPath,
                    Distro = distro,
                    Categories = categories ?? "",
                    IsTerminal = terminal
                };
            }
            catch
            {
                return null;
            }
        }

        private static string? ResolveWslIconPath(string? iconName, string uncRoot)
        {
            if (string.IsNullOrWhiteSpace(iconName)) return null;
            try
            {
                if (iconName.StartsWith("/"))
                {
                    string direct = uncRoot + iconName.Replace('/', '\\');
                    if (File.Exists(direct) && !direct.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                        return direct;
                    return null;
                }

                string[] candidates =
                {
                    Path.Combine(uncRoot, "usr", "share", "icons", "hicolor", "48x48", "apps", iconName + ".png"),
                    Path.Combine(uncRoot, "usr", "share", "icons", "hicolor", "64x64", "apps", iconName + ".png"),
                    Path.Combine(uncRoot, "usr", "share", "icons", "hicolor", "128x128", "apps", iconName + ".png"),
                    Path.Combine(uncRoot, "usr", "share", "icons", "hicolor", "256x256", "apps", iconName + ".png"),
                    Path.Combine(uncRoot, "usr", "share", "icons", "hicolor", "32x32", "apps", iconName + ".png"),
                    Path.Combine(uncRoot, "usr", "share", "pixmaps", iconName + ".png"),
                    Path.Combine(uncRoot, "usr", "share", "pixmaps", iconName + ".xpm")
                };

                foreach (var c in candidates)
                {
                    if (File.Exists(c) && !c.EndsWith(".xpm", StringComparison.OrdinalIgnoreCase))
                        return c;
                }
            }
            catch { }
            return null;
        }

        public static void LaunchWslApp(string distro, string execCommand, bool isTerminal = false)
        {
            try
            {
                EnsureServiceRunning();
                string wslExe = GetWslExePath();
                if (isTerminal)
                {
                    string escapedCmd = execCommand.Replace("\"", "\\\"");
                    string distroArg = string.IsNullOrWhiteSpace(distro) ? "" : $"-d {distro} ";
                    var psi = new ProcessStartInfo
                    {
                        FileName = wslExe,
                        Arguments = $"{distroArg}--cd ~ -- bash -lc \"{escapedCmd}; exec bash\"",
                        UseShellExecute = true
                    };
                    using var _ = Process.Start(psi);
                }
                else
                {
                    // Launch WSLg GUI app with exec (no nohup &), keeping wsl.exe hidden
                    // so the WSLg session/sockets stay alive until the app exits.
                    string envPrefix = ConfigService.Current.EnableWslSmartDeWindowChrome
                        ? "XDG_CURRENT_DESKTOP=SmartDE GTK_CSD=0 QT_WAYLAND_DISABLE_WINDOWDECORATION=1 _JAVA_AWT_WM_NONREPARENTING=1 "
                        : "";
                    string shellScript =
                        $"if command -v smartde-wsl-connector >/dev/null 2>&1; then " +
                        $"exec smartde-wsl-connector launch {execCommand}; " +
                        $"else exec {envPrefix}{execCommand}; fi";

                    var psi = new ProcessStartInfo
                    {
                        FileName = wslExe,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    if (!string.IsNullOrWhiteSpace(distro))
                    {
                        psi.ArgumentList.Add("-d");
                        psi.ArgumentList.Add(distro);
                    }
                    psi.ArgumentList.Add("--cd");
                    psi.ArgumentList.Add("~");
                    psi.ArgumentList.Add("--");
                    psi.ArgumentList.Add("bash");
                    psi.ArgumentList.Add("-lc");
                    psi.ArgumentList.Add(shellScript);
                    using var _ = Process.Start(psi);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"LaunchWslApp failed ({distro}): {execCommand} -> {ex.Message}");
            }
        }

        public static void LaunchWslTerminalInFolder(string winPath, string? preferredDistro = null)
        {
            try
            {
                EnsureServiceRunning();
                var (pathDistro, wslPath) = WindowsPathToWsl(winPath);
                string? distro = !string.IsNullOrWhiteSpace(pathDistro) ? pathDistro : preferredDistro;
                if (string.IsNullOrWhiteSpace(distro))
                    distro = ConfigService.Current.WslDefaultDistro;

                string distroArg = string.IsNullOrWhiteSpace(distro) ? "" : $"-d {distro} ";
                string wslExe = GetWslExePath();
                string safeWslPath = wslPath.Replace("\"", "\\\"");

                var psi = new ProcessStartInfo
                {
                    FileName = wslExe,
                    Arguments = $"{distroArg}--cd \"{safeWslPath}\"",
                    UseShellExecute = true
                };
                using var _ = Process.Start(psi);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"LaunchWslTerminalInFolder failed ({winPath}) -> {ex.Message}");
            }
        }

        public static void LaunchWslDesktopSession(string? distro = null)
        {
            try
            {
                EnsureServiceRunning();
                var distros = GetDistros();
                var target = !string.IsNullOrWhiteSpace(distro)
                    ? distros.FirstOrDefault(d => d.Name.Equals(distro, StringComparison.OrdinalIgnoreCase))
                    : distros.FirstOrDefault(d => d.IsDefault) ?? distros.FirstOrDefault(d => !d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase));

                string distroName = target?.Name ?? "";
                InvalidateAppCache();

                if (!string.IsNullOrWhiteSpace(distroName))
                {
                    // Open Smart DE Files directly to the distro's Linux root/home and open WSL terminal
                    string uncRoot = GetWslUncRoot(distroName);
                    string homeDir = Path.Combine(uncRoot, "home");
                    string openDir = Directory.Exists(homeDir) ? homeDir : uncRoot;
                    Win32ShellService.OpenFolder(openDir, forceBuiltIn: true);
                    LaunchWslTerminalInFolder(openDir, distroName);
                }
                else
                {
                    using var _ = Process.Start(new ProcessStartInfo { FileName = GetWslExePath(), UseShellExecute = true });
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"LaunchWslDesktopSession failed -> {ex.Message}");
            }
        }

        public const string ConnectorVersion = "19.9.85";

        public static string? GetInstalledConnectorVersion(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add("root");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("smartde-wsl-connector");
                psi.ArgumentList.Add("--version");
                using var p = Process.Start(psi);
                if (p == null) return null;
                _ = p.StandardError.ReadToEndAsync();
                string ver = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(3500);
                return p.ExitCode == 0 && !string.IsNullOrWhiteSpace(ver) ? ver : null;
            }
            catch { return null; }
        }

        public static void EnsureConnectorInstalledAndSyncedAll()
        {
            try
            {
                if (!ConfigService.Current.EnableWslDesktopIntegration) return;
                foreach (var d in GetDistros())
                {
                    if (d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                        continue;
                    string? ver = GetInstalledConnectorVersion(d.Name);
                    if (ver != ConnectorVersion)
                    {
                        InstallConnectorInDistro(d.Name);
                    }
                    else
                    {
                        ForceWslDefaultDesktopEnvironment(d.Name);
                        SyncThemeToWsl(d.Name);
                    }
                }
            }
            catch { }
        }

        public static bool IsConnectorInstalled(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return false;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add("root");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("command -v smartde-wsl-connector >/dev/null 2>&1");
                using var p = Process.Start(psi);
                p?.WaitForExit(3500);
                return p?.ExitCode == 0;
            }
            catch { return false; }
        }

        private static string? FindConnectorPackage(string fileName)
        {
            string? procDir = Path.GetDirectoryName(Environment.ProcessPath);
            string[] candidates =
            {
                Path.Combine(AppContext.BaseDirectory, "Assets", "WslConnector", fileName),
                procDir != null ? Path.Combine(procDir, "Assets", "WslConnector", fileName) : ""
            };
            foreach (var c in candidates)
            {
                if (!string.IsNullOrEmpty(c) && File.Exists(c)) return c;
            }
            return null;
        }

        public static (bool Success, string Message) InstallConnectorInDistro(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro))
                return (false, "No WSL distro selected.");

            try
            {
                EnsureServiceRunning();
                string? debWin = FindConnectorPackage("smartde-wsl-connector.deb");
                string? rpmWin = FindConnectorPackage("smartde-wsl-connector.rpm");

                if (debWin == null && rpmWin == null)
                {
                    AppLog.Write($"WslConnector: packages not found in BaseDirectory='{AppContext.BaseDirectory}' or ProcessDir='{Path.GetDirectoryName(Environment.ProcessPath)}'.");
                    return (false, "WSL Connector packages (.deb/.rpm) were not found.");
                }

                var (_, debWsl) = debWin != null ? WindowsPathToWsl(debWin) : (null, "");
                var (_, rpmWsl) = rpmWin != null ? WindowsPathToWsl(rpmWin) : (null, "");

                string installCmd =
                    $"if command -v dpkg >/dev/null 2>&1; then " +
                    $"dpkg -i '{debWsl}' || (apt-get update && apt-get install -f -y); " +
                    $"elif command -v rpm >/dev/null 2>&1; then " +
                    $"rpm -Uvh --force '{rpmWsl}' || (command -v dnf >/dev/null 2>&1 && dnf install -y '{rpmWsl}'); " +
                    $"else echo 'Unsupported package manager'; exit 2; fi";

                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add("root");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(installCmd);
                using var p = Process.Start(psi);
                if (p == null) return (false, "Failed to start wsl.exe.");

                var stderrTask = p.StandardError.ReadToEndAsync();
                string stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit(30000);
                string stderr = stderrTask.GetAwaiter().GetResult();

                if (p.ExitCode == 0 || IsConnectorInstalled(distro))
                {
                    AppLog.Write($"WslConnector: installed in '{distro}' (exit={p.ExitCode}).");
                    ForceWslDefaultDesktopEnvironment(distro);
                    SyncThemeToWsl(distro);
                    return (true, $"Installed Smart DE WSL Connector in {distro}.");
                }
                string err = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                AppLog.Write($"WslConnector: install failed in '{distro}' (exit={p.ExitCode}): {err.Trim()}");
                return (false, $"Install failed (exit {p.ExitCode}): {err.Trim()}");
            }
            catch (Exception ex)
            {
                AppLog.Write($"WslConnector: install exception in '{distro}': {ex.Message}");
                return (false, ex.Message);
            }
        }

        public static void ForceWslDefaultDesktopEnvironment(string? distro = null)
        {
            try
            {
                var targets = new List<string>();
                if (!string.IsNullOrWhiteSpace(distro))
                    targets.Add(distro);
                else
                {
                    foreach (var d in GetDistros())
                        if (!d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                            targets.Add(d.Name);
                }

                foreach (var d in targets)
                {
                    if (!IsConnectorInstalled(d)) continue;

                    // Run connector as root (writes system-wide /etc/environment + all /home/* users)
                    var psiRoot = new ProcessStartInfo
                    {
                        FileName = GetWslExePath(),
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    psiRoot.ArgumentList.Add("-d");
                    psiRoot.ArgumentList.Add(d);
                    psiRoot.ArgumentList.Add("-u");
                    psiRoot.ArgumentList.Add("root");
                    psiRoot.ArgumentList.Add("--");
                    psiRoot.ArgumentList.Add("smartde-wsl-connector");
                    psiRoot.ArgumentList.Add("force-default");
                    using (var pr = Process.Start(psiRoot)) { pr?.WaitForExit(5000); }

                    AppLog.Write($"WslConnector: forced SmartDE as default desktop environment in '{d}' (root).");
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"WslConnector: force-default error: {ex.Message}");
            }
        }

        public static void TerminateDistro(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("--terminate");
                psi.ArgumentList.Add(distro);
                using var p = Process.Start(psi);
                p?.WaitForExit(5000);
                InvalidateAppCache();
            }
            catch { }
        }

        public static List<(int Port, string Process)> GetWslListeningPorts(string distro)
        {
            var result = new List<(int Port, string Process)>();
            if (string.IsNullOrWhiteSpace(distro)) return result;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add("root");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("ss -tlnpH 2>/dev/null || ss -tlnH 2>/dev/null");
                using var p = Process.Start(psi);
                if (p == null) return result;
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                var seen = new HashSet<int>();
                foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 4) continue;
                    string local = parts[3];
                    int colon = local.LastIndexOf(':');
                    if (colon >= 0 && int.TryParse(local.Substring(colon + 1), out int port) && seen.Add(port))
                    {
                        string proc = parts.Length >= 6 ? parts[5] : "linux";
                        var m = System.Text.RegularExpressions.Regex.Match(proc, "\"([^\"]+)\"");
                        if (m.Success) proc = m.Groups[1].Value;
                        result.Add((port, proc));
                    }
                }
            }
            catch { }
            return result.OrderBy(x => x.Port).ToList();
        }

        public static List<(string Unit, string State, string Description)> GetWslSystemdUnits(string distro)
        {
            var result = new List<(string, string, string)>();
            if (string.IsNullOrWhiteSpace(distro)) return result;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add("root");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("systemctl list-units --type=service --state=running,failed --no-pager --plain --no-legend 2>/dev/null | head -n 25");
                using var p = Process.Start(psi);
                if (p == null) return result;
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split(new[] { ' ' }, 5, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 4)
                        result.Add((parts[0], parts[3], parts.Length >= 5 ? parts[4] : ""));
                }
            }
            catch { }
            return result;
        }

        public static bool SetWslSystemdUnitState(string distro, string unit, bool start)
        {
            if (string.IsNullOrWhiteSpace(distro) || string.IsNullOrWhiteSpace(unit)) return false;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add("root");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("systemctl");
                psi.ArgumentList.Add(start ? "restart" : "stop");
                psi.ArgumentList.Add(unit);
                using var p = Process.Start(psi);
                p?.WaitForExit(5000);
                return p?.ExitCode == 0;
            }
            catch { return false; }
        }

        public static List<(string BusId, string Device, string State)> GetUsbDevices()
        {
            var result = new List<(string, string, string)>();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "usbipd.exe",
                    Arguments = "list",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) return result;
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(line.Trim(), @"^(\d+-\d+)\s+\S+\s+(.+?)\s{2,}(.+)$");
                    if (m.Success)
                        result.Add((m.Groups[1].Value, m.Groups[2].Value.Trim(), m.Groups[3].Value.Trim()));
                }
            }
            catch { }
            return result;
        }

        public static (bool Success, string Message) SetUsbWslAttached(string busId, bool attach)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "usbipd.exe",
                    Arguments = attach ? $"attach --wsl --busid {busId}" : $"detach --busid {busId}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) return (false, "usbipd.exe not found.");
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit(6000);
                return p.ExitCode == 0 ? (true, "OK") : (false, err.Trim());
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static (bool Success, string Message) ExportDistroSnapshot(string distro, string tarPath)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("--export");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add(tarPath);
                using var p = Process.Start(psi);
                if (p == null) return (false, "Failed to start wsl.exe.");
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit(300000);
                return p.ExitCode == 0 ? (true, $"Exported {distro} to {tarPath}") : (false, err.Trim());
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static (bool Success, string Message) CloneDistro(string sourceDistro, string newName, string installDir)
        {
            string tmpTar = Path.Combine(Path.GetTempPath(), $"smartde_clone_{Guid.NewGuid():N}.tar");
            try
            {
                var exp = ExportDistroSnapshot(sourceDistro, tmpTar);
                if (!exp.Success) return exp;
                Directory.CreateDirectory(installDir);
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("--import");
                psi.ArgumentList.Add(newName);
                psi.ArgumentList.Add(installDir);
                psi.ArgumentList.Add(tmpTar);
                using var p = Process.Start(psi);
                if (p == null) return (false, "Failed to start wsl.exe.");
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit(300000);
                InvalidateAppCache();
                return p.ExitCode == 0 ? (true, $"Cloned {sourceDistro} as {newName}") : (false, err.Trim());
            }
            catch (Exception ex) { return (false, ex.Message); }
            finally
            {
                try { if (File.Exists(tmpTar)) File.Delete(tmpTar); } catch { }
            }
        }

        public static (int MemoryGb, int Processors, bool MirroredNet) LoadGlobalWslConfig()
        {
            int memGb = 8;
            int procs = Math.Max(2, Environment.ProcessorCount / 2);
            bool mirrored = false;
            try
            {
                string cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wslconfig");
                if (File.Exists(cfg))
                {
                    foreach (var raw in File.ReadAllLines(cfg))
                    {
                        string line = raw.Trim();
                        if (line.StartsWith("memory=", StringComparison.OrdinalIgnoreCase) &&
                            int.TryParse(new string(line.Substring(7).Where(char.IsDigit).ToArray()), out int m))
                            memGb = Math.Clamp(m, 1, 128);
                        else if (line.StartsWith("processors=", StringComparison.OrdinalIgnoreCase) &&
                            int.TryParse(line.Substring(11).Trim(), out int pr))
                            procs = Math.Clamp(pr, 1, Environment.ProcessorCount);
                        else if (line.StartsWith("networkingMode=", StringComparison.OrdinalIgnoreCase))
                            mirrored = line.IndexOf("mirrored", StringComparison.OrdinalIgnoreCase) >= 0;
                    }
                }
            }
            catch { }
            return (memGb, procs, mirrored);
        }

        public static void SaveGlobalWslConfig(int memoryGb, int processors, bool mirroredNet, string? distroForSystemd = null, bool systemdEnabled = true)
        {
            try
            {
                string cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wslconfig");
                var lines = new List<string>
                {
                    "[wsl2]",
                    $"memory={Math.Clamp(memoryGb, 1, 128)}GB",
                    $"processors={Math.Clamp(processors, 1, Environment.ProcessorCount)}",
                    "dnsTunneling=true",
                    "autoProxy=true"
                };
                if (mirroredNet) lines.Add("networkingMode=mirrored");
                File.WriteAllLines(cfg, lines);

                if (!string.IsNullOrWhiteSpace(distroForSystemd))
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = GetWslExePath(),
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    psi.ArgumentList.Add("-d");
                    psi.ArgumentList.Add(distroForSystemd);
                    psi.ArgumentList.Add("-u");
                    psi.ArgumentList.Add("root");
                    psi.ArgumentList.Add("--");
                    psi.ArgumentList.Add("sh");
                    psi.ArgumentList.Add("-c");
                    psi.ArgumentList.Add($"printf '[boot]\\nsystemd={(systemdEnabled ? "true" : "false")}\\n' > /etc/wsl.conf");
                    using var p = Process.Start(psi);
                    p?.WaitForExit(4000);
                }
            }
            catch { }
        }

        public static List<(string Engine, string Id, string Name, string Status)> GetWslContainers(string distro)
        {
            var list = new List<(string, string, string, string)>();
            if (string.IsNullOrWhiteSpace(distro)) return list;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("if command -v docker >/dev/null 2>&1; then docker ps -a --format 'docker|{{.ID}}|{{.Names}}|{{.Status}}' 2>/dev/null; elif command -v podman >/dev/null 2>&1; then podman ps -a --format 'podman|{{.ID}}|{{.Names}}|{{.Status}}' 2>/dev/null; fi");
                using var p = Process.Start(psi);
                if (p == null) return list;
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(4000);
                foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split('|');
                    if (parts.Length >= 4) list.Add((parts[0], parts[1], parts[2], parts[3]));
                }
            }
            catch { }
            return list;
        }

        public static bool ControlWslContainer(string distro, string engine, string id, string action)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add(engine);
                psi.ArgumentList.Add(action);
                psi.ArgumentList.Add(id);
                using var p = Process.Start(psi);
                p?.WaitForExit(10000);
                return p?.ExitCode == 0;
            }
            catch { return false; }
        }

        public static (string? VhdxPath, double SizeGb) GetDistroVhdxInfo(string distro)
        {
            try
            {
                using var lxss = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
                if (lxss == null) return (null, 0);
                foreach (var sub in lxss.GetSubKeyNames())
                {
                    using var k = lxss.OpenSubKey(sub);
                    string? name = k?.GetValue("DistributionName") as string;
                    if (!string.Equals(name, distro, StringComparison.OrdinalIgnoreCase)) continue;
                    string? basePath = k?.GetValue("BasePath") as string;
                    if (string.IsNullOrWhiteSpace(basePath)) continue;
                    string vhdx = Path.Combine(basePath, "ext4.vhdx");
                    if (File.Exists(vhdx))
                    {
                        double gb = new FileInfo(vhdx).Length / (1024.0 * 1024.0 * 1024.0);
                        return (vhdx, Math.Round(gb, 2));
                    }
                }
            }
            catch { }
            return (null, 0);
        }

        public static (bool Success, string Message) CompactDistroVhdx(string distro)
        {
            var (vhdx, beforeGb) = GetDistroVhdxInfo(distro);
            if (string.IsNullOrWhiteSpace(vhdx) || !File.Exists(vhdx))
                return (false, $"Could not locate ext4.vhdx for {distro}.");
            try
            {
                // Run fstrim inside WSL first, then terminate distro before compacting VHDX
                var psiTrim = new ProcessStartInfo { FileName = GetWslExePath(), UseShellExecute = false, CreateNoWindow = true };
                psiTrim.ArgumentList.Add("-d");
                psiTrim.ArgumentList.Add(distro);
                psiTrim.ArgumentList.Add("-u");
                psiTrim.ArgumentList.Add("root");
                psiTrim.ArgumentList.Add("--");
                psiTrim.ArgumentList.Add("fstrim");
                psiTrim.ArgumentList.Add("-av");
                using (var pt = Process.Start(psiTrim)) { pt?.WaitForExit(15000); }

                TerminateDistro(distro);

                string dpScript = Path.Combine(Path.GetTempPath(), $"smartde_compact_{Guid.NewGuid():N}.txt");
                File.WriteAllText(dpScript, $"select vdisk file=\"{vhdx}\"\r\nattach vdisk readonly\r\ncompact vdisk\r\ndetach vdisk\r\nexit\r\n");
                var psiDp = new ProcessStartInfo
                {
                    FileName = "diskpart.exe",
                    Arguments = $"/s \"{dpScript}\"",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var pd = Process.Start(psiDp);
                pd?.WaitForExit(120000);
                try { File.Delete(dpScript); } catch { }
                var (_, afterGb) = GetDistroVhdxInfo(distro);
                return (pd?.ExitCode == 0, $"Compacted {distro}: {beforeGb:F2} GB -> {afterGb:F2} GB");
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static string GetWslDiagnostics(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return "No distro";
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("GPU=$([ -e /dev/dxg ] && echo OK || echo Off); AUD=$([ -S /mnt/wslg/PulseServer ] && echo OK || echo Off); WLD=$([ -S /mnt/wslg/runtime-dir/wayland-0 ] && echo OK || echo Off); echo \"GPU:$GPU | Audio:$AUD | Wayland:$WLD\"");
                using var p = Process.Start(psi);
                if (p == null) return "Unavailable";
                string s = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(3500);
                return string.IsNullOrWhiteSpace(s) ? "Unavailable" : s;
            }
            catch { return "Unavailable"; }
        }

        public static (bool Success, string Message) EnableGitCredentialBridge(string distro)
        {
            try
            {
                string[] gcmCandidates =
                {
                    @"C:\Program Files\Git\mingw64\bin\git-credential-manager.exe",
                    @"C:\Program Files\Git\mingw64\libexec\git-core\git-credential-manager.exe"
                };
                string? winGcm = gcmCandidates.FirstOrDefault(File.Exists);
                if (winGcm == null) return (false, "Git for Windows Credential Manager not found.");
                var (_, wslGcm) = WindowsPathToWsl(winGcm);

                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("git");
                psi.ArgumentList.Add("config");
                psi.ArgumentList.Add("--global");
                psi.ArgumentList.Add("credential.helper");
                psi.ArgumentList.Add(wslGcm);
                using var p = Process.Start(psi);
                p?.WaitForExit(4000);
                return p?.ExitCode == 0 ? (true, $"Bridged Windows Git Credential Manager into {distro}.") : (false, "git config failed.");
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static (bool Success, string Message) InstallLinuxPackage(string distro, string pkgName)
        {
            if (string.IsNullOrWhiteSpace(distro) || string.IsNullOrWhiteSpace(pkgName))
                return (false, "Missing distro or package name.");
            string safePkg = System.Text.RegularExpressions.Regex.Replace(pkgName.Trim(), @"[^a-zA-Z0-9\.\-_+]", "");
            if (string.IsNullOrEmpty(safePkg)) return (false, "Invalid package name.");
            try
            {
                string cmd =
                    $"if command -v apt-get >/dev/null 2>&1; then DEBIAN_FRONTEND=noninteractive apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y {safePkg}; " +
                    $"elif command -v dnf >/dev/null 2>&1; then dnf install -y {safePkg}; " +
                    $"elif command -v pacman >/dev/null 2>&1; then pacman -Sy --noconfirm {safePkg}; " +
                    $"else echo 'No supported package manager'; exit 2; fi";
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add("root");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(cmd);
                using var p = Process.Start(psi);
                if (p == null) return (false, "Failed to start wsl.exe");
                var errTask = p.StandardError.ReadToEndAsync();
                string stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit(120000);
                string stderr = errTask.GetAwaiter().GetResult();
                InvalidateAppCache();
                if (p.ExitCode == 0) return (true, $"Installed {safePkg} in {distro}.");
                return (false, string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim());
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static (double UsedGb, double TotalGb, string Load) GetWslResourceUsage(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return (0, 0, "0.00");
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("awk '/MemTotal/{t=$2} /MemAvailable/{a=$2} END{printf \"%.2f|%.2f\", (t-a)/1048576, t/1048576}' /proc/meminfo; printf '|'; cut -d' ' -f1 /proc/loadavg");
                using var p = Process.Start(psi);
                if (p == null) return (0, 0, "0.00");
                string outp = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(3000);
                var parts = outp.Split('|');
                if (parts.Length >= 3 &&
                    double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double used) &&
                    double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double total))
                    return (used, total, parts[2]);
            }
            catch { }
            return (0, 0, "0.00");
        }

        public static List<string> GetOnlineDistros()
        {
            var list = new List<string>();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    Arguments = "--list --online",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.Unicode
                };
                using var p = Process.Start(psi);
                if (p == null) return list;
                string outp = p.StandardOutput.ReadToEnd();
                p.WaitForExit(6000);
                bool pastHeader = false;
                foreach (var raw in outp.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string clean = new string(raw.Where(c => !char.IsControl(c) && c != '\uFEFF' && c != '\0').ToArray()).Trim();
                    if (clean.StartsWith("NAME", StringComparison.OrdinalIgnoreCase)) { pastHeader = true; continue; }
                    if (!pastHeader || string.IsNullOrWhiteSpace(clean)) continue;
                    string name = clean.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)[0];
                    if (!string.IsNullOrWhiteSpace(name)) list.Add(name);
                }
            }
            catch { }
            return list;
        }

        public static (bool Success, string Message) InstallOnlineDistro(string distroName)
        {
            if (string.IsNullOrWhiteSpace(distroName)) return (false, "No distro selected.");
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    Arguments = $"--install -d {distroName}",
                    UseShellExecute = true
                };
                using var _ = Process.Start(psi);
                return (true, $"Started installing {distroName} in a WSL setup window.");
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static void RunWslStartupCommands()
        {
            try
            {
                var cmds = ConfigService.Current.WslStartupCommands;
                if (cmds == null || cmds.Count == 0) return;
                foreach (var entry in cmds.ToList())
                {
                    int sep = entry.IndexOf('|');
                    if (sep <= 0) continue;
                    string distro = entry.Substring(0, sep).Trim();
                    string cmd = entry.Substring(sep + 1).Trim();
                    if (!string.IsNullOrWhiteSpace(distro) && !string.IsNullOrWhiteSpace(cmd))
                        LaunchWslApp(distro, cmd, isTerminal: false);
                }
            }
            catch { }
        }

        public static void SyncSharedEnvToWsl(string? distro = null)
        {
            try
            {
                var env = ConfigService.Current.WslSharedEnvVars;
                if (env == null) return;
                var sb = new StringBuilder();
                foreach (var kv in env)
                {
                    string k = System.Text.RegularExpressions.Regex.Replace(kv.Key.Trim(), @"[^a-zA-Z0-9_]", "");
                    if (string.IsNullOrEmpty(k)) continue;
                    string v = kv.Value.Replace("'", "'\\''");
                    sb.Append($"{k}={v}\\n");
                }
                string content = sb.ToString();

                var targets = new List<string>();
                if (!string.IsNullOrWhiteSpace(distro)) targets.Add(distro);
                else
                {
                    foreach (var d in GetDistros())
                        if (!d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                            targets.Add(d.Name);
                }

                foreach (var d in targets)
                {
                    var psi = new ProcessStartInfo { FileName = GetWslExePath(), UseShellExecute = false, CreateNoWindow = true };
                    psi.ArgumentList.Add("-d");
                    psi.ArgumentList.Add(d);
                    psi.ArgumentList.Add("-u");
                    psi.ArgumentList.Add("root");
                    psi.ArgumentList.Add("--");
                    psi.ArgumentList.Add("sh");
                    psi.ArgumentList.Add("-c");
                    psi.ArgumentList.Add($"mkdir -p /etc/environment.d && printf '{content}' > /etc/environment.d/98-smartde-shared.conf");
                    using var p = Process.Start(psi);
                    p?.WaitForExit(4000);
                }
            }
            catch { }
        }

        public static string GetWslIpAddress(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return "";
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("hostname -I 2>/dev/null | awk '{print $1}'");
                using var p = Process.Start(psi);
                if (p == null) return "";
                string ip = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(3000);
                return ip;
            }
            catch { return ""; }
        }

        public static void LaunchWslRootTerminal(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    Arguments = $"-d {distro} -u root",
                    UseShellExecute = true
                };
                using var _ = Process.Start(psi);
            }
            catch { }
        }

        public static (bool Success, string Message) SetDefaultDistroUser(string distro, string username)
        {
            if (string.IsNullOrWhiteSpace(distro) || string.IsNullOrWhiteSpace(username))
                return (false, "Missing distro or username.");
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("--manage");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--set-default-user");
                psi.ArgumentList.Add(username.Trim());
                using var p = Process.Start(psi);
                if (p == null) return (false, "Failed to start wsl.exe.");
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit(5000);
                return p.ExitCode == 0 ? (true, $"Set default user of {distro} to {username.Trim()}.") : (false, err.Trim());
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static (bool Success, string Message) UpdateAndCleanPackages(string distro, bool cleanOnly)
        {
            if (string.IsNullOrWhiteSpace(distro)) return (false, "No distro selected.");
            try
            {
                string cmd = cleanOnly
                    ? "if command -v apt-get >/dev/null 2>&1; then apt-get autoremove -y && apt-get clean; elif command -v dnf >/dev/null 2>&1; then dnf autoremove -y && dnf clean all; fi"
                    : "if command -v apt-get >/dev/null 2>&1; then DEBIAN_FRONTEND=noninteractive apt-get update && DEBIAN_FRONTEND=noninteractive apt-get upgrade -y && apt-get autoremove -y; elif command -v dnf >/dev/null 2>&1; then dnf upgrade -y && dnf clean all; fi";
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add("root");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(cmd);
                using var p = Process.Start(psi);
                if (p == null) return (false, "Failed to start wsl.exe.");
                var errTask = p.StandardError.ReadToEndAsync();
                string stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit(180000);
                string stderr = errTask.GetAwaiter().GetResult();
                InvalidateAppCache();
                if (p.ExitCode == 0) return (true, cleanOnly ? $"Cleaned package cache in {distro}." : $"Updated all packages in {distro}.");
                return (false, string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim());
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static List<string> GetWslCronJobs(string distro)
        {
            var jobs = new List<string>();
            if (string.IsNullOrWhiteSpace(distro)) return jobs;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("crontab -l 2>/dev/null | grep -v '^#' | grep -v '^$'");
                using var p = Process.Start(psi);
                if (p == null) return jobs;
                string outp = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                foreach (var line in outp.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    jobs.Add(line.Trim());
            }
            catch { }
            return jobs;
        }

        public static List<(int Pid, string Cpu, string Mem, string Command)> GetWslProcesses(string distro)
        {
            var list = new List<(int, string, string, string)>();
            if (string.IsNullOrWhiteSpace(distro)) return list;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("ps -eo pid,pcpu,pmem,comm --no-headers --sort=-pcpu 2>/dev/null | head -n 10");
                using var p = Process.Start(psi);
                if (p == null) return list;
                string outp = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                foreach (var line in outp.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split(new[] { ' ', '\t' }, 4, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 4 && int.TryParse(parts[0], out int pid))
                        list.Add((pid, parts[1], parts[2], parts[3]));
                }
            }
            catch { }
            return list;
        }

        public static bool KillWslProcess(string distro, int pid)
        {
            try
            {
                var psi = new ProcessStartInfo { FileName = GetWslExePath(), UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add("root");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("kill");
                psi.ArgumentList.Add("-9");
                psi.ArgumentList.Add(pid.ToString());
                using var p = Process.Start(psi);
                p?.WaitForExit(3000);
                return p?.ExitCode == 0;
            }
            catch { return false; }
        }

        public static (bool Success, string Message) UnregisterDistro(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return (false, "No distro.");
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("--unregister");
                psi.ArgumentList.Add(distro);
                using var p = Process.Start(psi);
                if (p == null) return (false, "Failed to start wsl.exe.");
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit(30000);
                InvalidateAppCache();
                return p.ExitCode == 0 ? (true, $"Unregistered {distro}.") : (false, err.Trim());
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static (bool Success, string Message) MoveDistroToFolder(string distro, string targetDir)
        {
            string tmpTar = Path.Combine(Path.GetTempPath(), $"smartde_move_{Guid.NewGuid():N}.tar");
            try
            {
                var exp = ExportDistroSnapshot(distro, tmpTar);
                if (!exp.Success) return exp;
                var unreg = UnregisterDistro(distro);
                if (!unreg.Success) return unreg;
                Directory.CreateDirectory(targetDir);
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("--import");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add(targetDir);
                psi.ArgumentList.Add(tmpTar);
                using var p = Process.Start(psi);
                if (p == null) return (false, "Failed to start wsl.exe.");
                string err = p.StandardError.ReadToEnd();
                p.WaitForExit(300000);
                InvalidateAppCache();
                return p.ExitCode == 0 ? (true, $"Moved {distro} to {targetDir}.") : (false, err.Trim());
            }
            catch (Exception ex) { return (false, ex.Message); }
            finally
            {
                try { if (File.Exists(tmpTar)) File.Delete(tmpTar); } catch { }
            }
        }

        public static (bool Success, string Message) CreateWslSymlink(string distro, string winFolder)
        {
            try
            {
                var (_, wslPath) = WindowsPathToWsl(winFolder);
                string name = Path.GetFileName(winFolder.TrimEnd('\\'));
                if (string.IsNullOrWhiteSpace(name)) name = "winfolder";
                var psi = new ProcessStartInfo { FileName = GetWslExePath(), UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("ln");
                psi.ArgumentList.Add("-sfn");
                psi.ArgumentList.Add(wslPath);
                psi.ArgumentList.Add($"$HOME/{name}");
                // Use sh -c so $HOME expands cleanly
                psi.ArgumentList.Clear();
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add($"ln -sfn '{wslPath.Replace("'", "'\\''")}' \"$HOME/{name.Replace("\"", "")}\"");
                using var p = Process.Start(psi);
                p?.WaitForExit(4000);
                return p?.ExitCode == 0 ? (true, $"Linked ~/{name} -> {wslPath} in {distro}.") : (false, "ln failed.");
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static string GetWslSystemLogs(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return "";
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("-u");
                psi.ArgumentList.Add("root");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add("journalctl -n 25 --no-pager 2>/dev/null || tail -n 25 /var/log/syslog 2>/dev/null || dmesg 2>/dev/null | tail -n 25");
                using var p = Process.Start(psi);
                if (p == null) return "";
                string outp = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit(4000);
                return outp;
            }
            catch { return ""; }
        }

        private static readonly System.Threading.SemaphoreSlim _themeSyncLock = new(1, 1);

        public static void SyncThemeToWsl(string? distro = null)
        {
            if (!_themeSyncLock.Wait(0)) return;
            try
            {
                string mode = "dark";
                string bgHex = "#1E1E2E";
                string fgHex = "#FFFFFF";
                string accentHex = "#7C3AED";

                if (ThemeEngine.BgBrush is System.Windows.Media.SolidColorBrush sbBg)
                {
                    var c = sbBg.Color;
                    bgHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                    mode = (c.R * 0.299 + c.G * 0.587 + c.B * 0.114) < 140 ? "dark" : "light";
                }
                if (ThemeEngine.TextBrush is System.Windows.Media.SolidColorBrush sbFg)
                    fgHex = $"#{sbFg.Color.R:X2}{sbFg.Color.G:X2}{sbFg.Color.B:X2}";
                if (ThemeEngine.AccentBrush is System.Windows.Media.SolidColorBrush sbAcc)
                    accentHex = $"#{sbAcc.Color.R:X2}{sbAcc.Color.G:X2}{sbAcc.Color.B:X2}";

                var targets = new List<string>();
                if (!string.IsNullOrWhiteSpace(distro))
                    targets.Add(distro);
                else
                {
                    foreach (var d in GetDistros())
                        if (!d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                            targets.Add(d.Name);
                }

                foreach (var d in targets)
                {
                    if (!IsConnectorInstalled(d)) continue;
                    var psi = new ProcessStartInfo
                    {
                        FileName = GetWslExePath(),
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    psi.ArgumentList.Add("-d");
                    psi.ArgumentList.Add(d);
                    psi.ArgumentList.Add("-u");
                    psi.ArgumentList.Add("root");
                    psi.ArgumentList.Add("--");
                    psi.ArgumentList.Add("smartde-wsl-connector");
                    psi.ArgumentList.Add("sync-theme");
                    psi.ArgumentList.Add(mode);
                    psi.ArgumentList.Add(accentHex);
                    psi.ArgumentList.Add(bgHex);
                    psi.ArgumentList.Add(fgHex);
                    using var pSync = Process.Start(psi);
                }
            }
            catch { }
            finally
            {
                _themeSyncLock.Release();
            }
        }
    }
}
