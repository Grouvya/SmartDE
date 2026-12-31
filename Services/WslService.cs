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
        public bool IsNew { get; set; }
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
            if (string.IsNullOrWhiteSpace(svcName) || !System.Text.RegularExpressions.Regex.IsMatch(svcName, "^[A-Za-z0-9._-]+$"))
                return false;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe"),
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

        private static (bool Exited, int ExitCode, string StdOut, string StdErr) RunProcessCapture(
            ProcessStartInfo psi, int timeoutMs, string? stdinText = null, bool appendStdinNewline = true)
        {
            PrepareWslProcess(psi);
            using var p = Process.Start(psi);
            if (p == null) return (false, -1, "", "Failed to start process.");

            var outTask = psi.RedirectStandardOutput
                ? p.StandardOutput.ReadToEndAsync()
                : System.Threading.Tasks.Task.FromResult("");
            var errTask = psi.RedirectStandardError
                ? p.StandardError.ReadToEndAsync()
                : System.Threading.Tasks.Task.FromResult("");

            if (psi.RedirectStandardInput)
            {
                try
                {
                    if (!string.IsNullOrEmpty(stdinText))
                        p.StandardInput.Write(appendStdinNewline ? stdinText + "\n" : stdinText);
                    p.StandardInput.Close();
                }
                catch { }
            }

            bool exited = p.WaitForExit(timeoutMs);
            if (!exited)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                try { p.WaitForExit(1000); } catch { }
                string partialOut = outTask.Wait(250) ? outTask.Result : "";
                string partialErr = errTask.Wait(250) ? errTask.Result : "";
                if (string.IsNullOrWhiteSpace(partialErr)) partialErr = "Process timed out.";
                return (false, -1, partialOut, partialErr);
            }

            string stdOut = outTask.Wait(1000) ? outTask.Result : "";
            string stdErr = errTask.Wait(1000) ? errTask.Result : "";
            int code = -1;
            try { code = p.ExitCode; } catch { }
            return (true, code, stdOut, stdErr);
        }

        private static void PrepareWslProcess(ProcessStartInfo psi)
        {
            if (psi.UseShellExecute || !Path.GetFileName(psi.FileName).Equals("wsl.exe", StringComparison.OrdinalIgnoreCase)) return;
            // wsl.exe reports its own errors as UTF-16 on stdout unless told otherwise.
            psi.Environment["WSL_UTF8"] = "1";
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = psi.StandardErrorEncoding = Encoding.UTF8;
            if (psi.RedirectStandardInput) psi.StandardInputEncoding = new UTF8Encoding(false);

            // "--" passes the command through the login shell, which expands $variables and
            // treats '#' as a comment. "--exec" hands the arguments over unchanged.
            for (int i = 0; i < psi.ArgumentList.Count; i++)
            {
                string a = psi.ArgumentList[i];
                if (a is "-d" or "-u" or "--cd") { i++; continue; }
                if (a == "--") psi.ArgumentList[i] = "--exec";
                break;
            }
        }

        private static string WslError(string? stdout, string? stderr, string fallback)
        {
            string text = ((string.IsNullOrWhiteSpace(stderr) ? stdout : stderr) ?? "").Replace("\0", "").Trim();
            if (text.Length == 0) return fallback;
            return text.Length > 600 ? "…" + text[^600..] : text;
        }

        private static ProcessStartInfo WslCommand(params string[] args)
        {
            var psi = new ProcessStartInfo { FileName = GetWslExePath(), UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            return psi;
        }

        private static ProcessStartInfo WslExec(string distro, bool asRoot, params string[] args)
        {
            var psi = WslCommand("-d", distro);
            if (asRoot) { psi.ArgumentList.Add("-u"); psi.ArgumentList.Add("root"); }
            psi.ArgumentList.Add("--exec");
            foreach (var a in args) psi.ArgumentList.Add(a);
            return psi;
        }

        private const int LongOperationMs = 60 * 60 * 1000;
        private const int QueryMs = 10000; // Cold-booting a distro can take several seconds.

        private static bool SupportsManageOption(string option)
        {
            try
            {
                var (exited, _, stdout, stderr) = RunProcessCapture(WslCommand("--help"), QueryMs);
                string help = stdout + stderr;
                int manage = help.IndexOf("--manage", StringComparison.Ordinal);
                return exited && manage >= 0 && help.IndexOf(option, manage, StringComparison.Ordinal) >= 0;
            }
            catch { return false; }
        }

        private static void InvalidateDistroCache()
        {
            lock (_distroCacheLock) _cachedDistros = null;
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
            bool querySucceeded = false;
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
                    StandardOutputEncoding = Environment.GetEnvironmentVariable("WSL_UTF8") == "1" ? Encoding.UTF8 : Encoding.Unicode
                };
                var (exited, exitCode, output, _) = RunProcessCapture(psi, QueryMs);
                if (exited && (exitCode == 0 || output.Contains("no installed distributions", StringComparison.OrdinalIgnoreCase)))
                    querySucceeded = true;

                var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                // On failure wsl.exe prints an error message here, which must not become distro names.
                foreach (var raw in exited && exitCode == 0 ? lines.Skip(1) : Enumerable.Empty<string>()) // skip header "NAME STATE VERSION"
                {
                    string clean = new string(raw.Where(c => !char.IsControl(c) && c != '\uFEFF' && c != '\0').ToArray()).Trim();
                    if (string.IsNullOrWhiteSpace(clean)) continue;

                    bool isDefault = clean.StartsWith("*");
                    if (isDefault) clean = clean.TrimStart('*').Trim();

                    var parts = clean.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3 && parts[^1] is "1" or "2")
                    {
                        list.Add(new WslDistroInfo
                        {
                            Name = string.Join(" ", parts[..^2]),
                            State = parts[^2],
                            Version = parts[^1],
                            IsDefault = isDefault
                        });
                    }
                }
            }
            catch { }
            lock (_distroCacheLock)
            {
                if (list.Count > 0 || querySucceeded)
                {
                    _cachedDistros = list;
                    _cachedDistrosAt = DateTime.UtcNow;
                }
                else if (_cachedDistros != null)
                {
                    return new List<WslDistroInfo>(_cachedDistros);
                }
            }
            return list;
        }

        public static bool ShutdownAll()
        {
            try
            {
                var (exited, exitCode, _, _) = RunProcessCapture(WslCommand("--shutdown"), 30000);
                InvalidateDistroCache();
                InvalidateAppCache();
                return exited && exitCode == 0;
            }
            catch { return false; }
        }

        private static readonly object _wslAppLock = new();
        private static List<WslDesktopApp>? _cachedWslApps;
        private static readonly Dictionary<string, List<WslDesktopApp>> _cachedPerDistroApps = new(StringComparer.OrdinalIgnoreCase);
        private static DateTime _cachedWslAppsAt = DateTime.MinValue;

        public static void InvalidateAppCache(bool clearStoppedDistros = false)
        {
            lock (_wslAppLock)
            {
                _cachedWslApps = null;
                _cachedWslAppsAt = DateTime.MinValue;
                if (clearStoppedDistros)
                    _cachedPerDistroApps.Clear();
            }
        }

        public static string GetWslUncRoot(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return @"\\wsl.localhost";
            return $@"\\wsl.localhost\{distro}";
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

        private static int _wslAppWarmInFlight;

        /// <summary>Returns cached WSL desktop apps without blocking the UI thread.
        /// If the cache is empty or stale, kicks off a background refresh.</summary>
        public static List<WslDesktopApp> GetCachedWslAppsNonBlocking()
        {
            List<WslDesktopApp>? snap;
            bool needRefresh;
            lock (_wslAppLock)
            {
                snap = _cachedWslApps != null ? new List<WslDesktopApp>(_cachedWslApps) : null;
                needRefresh = _cachedWslApps == null || (DateTime.UtcNow - _cachedWslAppsAt).TotalMinutes >= 3;
            }
            if (needRefresh && System.Threading.Interlocked.CompareExchange(ref _wslAppWarmInFlight, 1, 0) == 0)
            {
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try { GetAllWslApps(); }
                    finally { System.Threading.Interlocked.Exchange(ref _wslAppWarmInFlight, 0); }
                });
            }
            return snap ?? new List<WslDesktopApp>();
        }

        public static List<WslDesktopApp> GetAllWslApps(bool forceRefresh = false, bool rescanStopped = false)
        {
            lock (_wslAppLock)
            {
                if (!forceRefresh && _cachedWslApps != null && (DateTime.UtcNow - _cachedWslAppsAt).TotalMinutes < 3)
                    return _cachedWslApps;
            }

            var result = new List<WslDesktopApp>();
            try
            {
                var distros = GetDistros(forceRefresh);
                foreach (var d in distros)
                {
                    // Skip Docker internal helper distros
                    if (d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                        continue;

                    bool isRunning = d.State.Equals("Running", StringComparison.OrdinalIgnoreCase);
                    List<WslDesktopApp>? existing;
                    lock (_wslAppLock)
                        _cachedPerDistroApps.TryGetValue(d.Name, out existing);

                    // Never wake a stopped distro just to list desktop apps.
                    if (!isRunning)
                    {
                        if (existing != null) result.AddRange(existing);
                        continue;
                    }

                    var distroApps = GetDistroApps(d.Name);
                    lock (_wslAppLock)
                        _cachedPerDistroApps[d.Name] = distroApps;
                    result.AddRange(distroApps);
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

        public static List<string> GetRunningDistros()
        {
            var running = new List<string>();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    Arguments = "--list --running --quiet",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Environment.GetEnvironmentVariable("WSL_UTF8") == "1" ? Encoding.UTF8 : Encoding.Unicode
                };
                var (exited, exitCode, output, _) = RunProcessCapture(psi, QueryMs);
                if (!exited || exitCode != 0) return running;
                foreach (var raw in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string clean = new string(raw.Where(c => !char.IsControl(c) && c != '\uFEFF' && c != '\0').ToArray()).Trim();
                    if (!string.IsNullOrWhiteSpace(clean) &&
                        !clean.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                    {
                        running.Add(clean);
                    }
                }
            }
            catch { }
            return running;
        }

        private static List<string> GetDistroApplicationDirs(string uncRoot)
        {
            var dirs = new List<string>
            {
                Path.Combine(uncRoot, "usr", "share", "applications"),
                Path.Combine(uncRoot, "usr", "local", "share", "applications"),
                Path.Combine(uncRoot, "var", "lib", "snapd", "desktop", "applications"),
                Path.Combine(uncRoot, "var", "lib", "flatpak", "exports", "share", "applications")
            };
            try
            {
                string homeRoot = Path.Combine(uncRoot, "home");
                if (Directory.Exists(homeRoot))
                {
                    foreach (var userDir in Directory.EnumerateDirectories(homeRoot))
                    {
                        dirs.Add(Path.Combine(userDir, ".local", "share", "applications"));
                    }
                }
            }
            catch { }
            return dirs;
        }

        /// <summary>
        /// Lightweight signature of .desktop files across currently RUNNING WSL distros
        /// using direct wsl.exe exec (avoids 20s \\wsl.localhost Plan9 stalls when elevated
        /// and never wakes stopped distros) so newly installed Linux apps are auto-detected.
        /// </summary>
        public static string GetRunningWslDesktopSignature()
        {
            var sb = new StringBuilder();
            try
            {
                const string sigScript =
                    "for d in /usr/share/applications /usr/local/share/applications /var/lib/snapd/desktop/applications /var/lib/flatpak/exports/share/applications /home/*/.local/share/applications; do " +
                    "[ -d \"$d\" ] && printf '%s@%s;' \"$(ls -1 \"$d\"/*.desktop 2>/dev/null | wc -l)\" \"$(stat -c '%Y' \"$d\" 2>/dev/null)\"; done";

                foreach (var distro in GetRunningDistros().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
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
                    psi.ArgumentList.Add(sigScript);
                    var (exited, _, outp, _) = RunProcessCapture(psi, QueryMs);
                    if (exited && !string.IsNullOrWhiteSpace(outp))
                        sb.Append(distro).Append(':').Append(outp.Trim()).Append('|');
                }
            }
            catch { }
            return sb.ToString();
        }

        private static string GetWslIconCacheDir(string distro)
        {
            string safeDistro = System.Text.RegularExpressions.Regex.Replace(distro, @"[^a-zA-Z0-9._-]", "_");
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GrouvyaDesktop", "WslIcons", safeDistro);
            try { Directory.CreateDirectory(dir); } catch { }
            return dir;
        }

        public static List<WslDesktopApp> GetDistroApps(string distro)
        {
            var list = new List<WslDesktopApp>();
            if (string.IsNullOrWhiteSpace(distro)) return list;

            string winIconDir = GetWslIconCacheDir(distro);
            var (_, wslIconDir) = WindowsPathToWsl(winIconDir);

            // Single-shot Python3 scanner inside WSL (~80ms vs 20,000ms+ \\wsl.localhost Plan9 timeout).
            // Copies resolved .png icons once into the local Windows cache via /mnt/<drive> so WPF
            // renders crisp Linux icons instantaneously without touching \\wsl.localhost.
            const string pyScanner = @"
import os, glob, re, shutil, time, sys
cache_dir = sys.argv[1] if len(sys.argv) > 1 else ''
dirs = ['/usr/share/applications', '/usr/local/share/applications', '/var/lib/snapd/desktop/applications', '/var/lib/flatpak/exports/share/applications']
dirs += glob.glob('/home/*/.local/share/applications')
seen = set()
now = time.time()
fc_rx = re.compile(r'\s+%[fFuUdDnNickvm]')
def find_icon(icon):
    if not icon: return ''
    if icon.startswith('/'):
        return icon if (os.path.isfile(icon) and icon.lower().endswith('.png')) else ''
    for base in (
        '/usr/share/icons/hicolor/48x48/apps',
        '/usr/share/icons/hicolor/64x64/apps',
        '/usr/share/icons/hicolor/128x128/apps',
        '/usr/share/icons/hicolor/256x256/apps',
        '/usr/share/icons/hicolor/32x32/apps',
        '/usr/share/pixmaps',
    ):
        p = os.path.join(base, icon + '.png')
        if os.path.isfile(p): return p
    return ''
for d in dirs:
    if not os.path.isdir(d): continue
    for fp in glob.glob(os.path.join(d, '*.desktop')):
        try:
            in_main = False
            typ = name = comment = exe = icon = cats = ''
            nodisp = hidden = term = False
            with open(fp, 'r', encoding='utf-8', errors='ignore') as f:
                for raw in f:
                    s = raw.strip()
                    if not s or s.startswith('#'): continue
                    if s.startswith('[') and s.endswith(']'):
                        in_main = (s.lower() == '[desktop entry]')
                        continue
                    if not in_main or '=' not in s: continue
                    k, v = s.split('=', 1)
                    k, v = k.strip(), v.strip()
                    if k == 'Type': typ = v
                    elif k == 'Name' and not name: name = v
                    elif k == 'Comment' and not comment: comment = v
                    elif k == 'Exec': exe = v
                    elif k == 'Icon': icon = v
                    elif k == 'Categories': cats = v
                    elif k == 'NoDisplay': nodisp = (v.lower() == 'true')
                    elif k == 'Hidden': hidden = (v.lower() == 'true')
                    elif k == 'Terminal': term = (v.lower() == 'true')
            if nodisp or hidden or typ.lower() != 'application' or not name or not exe: continue
            clean_exe = fc_rx.sub('', exe).strip()
            if not clean_exe: continue
            key = name.lower()
            if key in seen: continue
            seen.add(key)
            cached_name = ''
            src_icon = find_icon(icon)
            if src_icon and cache_dir:
                safe = re.sub(r'[^a-zA-Z0-9._-]', '_', icon.lstrip('/')) + '.png'
                dst = os.path.join(cache_dir, safe)
                try:
                    if not os.path.isfile(dst):
                        shutil.copyfile(src_icon, dst)
                    cached_name = safe
                except Exception:
                    cached_name = ''
            is_new = '1' if (now - os.path.getmtime(fp)) <= 7*86400 else '0'
            vals = [name, comment, clean_exe, icon, cached_name, cats, '1' if term else '0', is_new]
            print('\t'.join(v.replace('\t', ' ').replace('\r', ' ').replace('\n', ' ') for v in vals))
        except Exception:
            pass
";

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("python3");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(pyScanner);
                psi.ArgumentList.Add(wslIconDir);

                var (exited, exitCode, output, _) = RunProcessCapture(psi, 10000);
                if (exited && exitCode == 0)
                {
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var parts = line.Split('\t');
                        if (parts.Length < 8) continue;
                        string name = parts[0].Trim();
                        string exec = parts[2].Trim();
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(exec) || !seen.Add(name))
                            continue;

                        string iconFile = parts[4].Trim();
                        string? iconPath = !string.IsNullOrEmpty(iconFile) ? Path.Combine(winIconDir, iconFile) : null;
                        if (iconPath != null && !File.Exists(iconPath)) iconPath = null;

                        list.Add(new WslDesktopApp
                        {
                            Name = name,
                            Comment = parts[1].Trim(),
                            Exec = exec,
                            IconName = parts[3].Trim(),
                            IconPath = iconPath,
                            Distro = distro,
                            Categories = parts[5].Trim(),
                            IsTerminal = parts[6] == "1",
                            IsNew = parts[7] == "1"
                        });
                    }
                    return list;
                }
            }
            catch { }

            if (list.Count == 0)
                list.AddRange(ScanDistroAppsFromUnc(distro));
            return list;
        }

        private static List<WslDesktopApp> ScanDistroAppsFromUnc(string distro)
        {
            var list = new List<WslDesktopApp>();
            try
            {
                string uncRoot = GetWslUncRoot(distro);
                if (!Directory.Exists(uncRoot)) return list;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var dir in GetDistroApplicationDirs(uncRoot))
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var file in Directory.EnumerateFiles(dir, "*.desktop"))
                    {
                        var app = ParseDesktopFile(file, distro, uncRoot);
                        if (app == null || !seen.Add(app.Name)) continue;
                        list.Add(app);
                    }
                }
            }
            catch { }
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

        private static readonly HashSet<string> KnownSudoBinaries = new(StringComparer.OrdinalIgnoreCase)
        {
            "synaptic", "synaptic-pkexec", "gparted", "gparted-pkexec",
            "timeshift", "timeshift-gtk", "timeshift-launcher",
            "gufw", "gufw-pkexec", "grub-customizer", "bleachbit-root",
            "wireshark", "zenmap", "unetbootin", "mintstick"
        };

        public static string StripElevationWrapper(string execCommand)
        {
            return TryPrepareWslExec(execCommand, out string safeCommand, out _) ? safeCommand : "";
        }

        internal static bool TryPrepareWslExec(string execCommand, out string safeCommand, out bool requestsSudo, bool preserveWrapper = false)
        {
            safeCommand = "";
            requestsSudo = false;
            if (string.IsNullOrWhiteSpace(execCommand) || execCommand.Length > 32768) return false;

            var args = new List<string>();
            var token = new StringBuilder();
            char quote = '\0';
            bool escaped = false;
            bool tokenStarted = false;
            foreach (char c in execCommand)
            {
                if (c == '\0' || (char.IsControl(c) && c is not '\t')) return false;
                if (escaped)
                {
                    token.Append(c);
                    escaped = false;
                    tokenStarted = true;
                }
                else if (c == '\\')
                {
                    escaped = true;
                    tokenStarted = true;
                }
                else if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                    else token.Append(c);
                }
                else if (c is '\'' or '"')
                {
                    quote = c;
                    tokenStarted = true;
                }
                else if (char.IsWhiteSpace(c))
                {
                    if (tokenStarted)
                    {
                        args.Add(token.ToString());
                        token.Clear();
                        tokenStarted = false;
                        if (args.Count > 128) return false;
                    }
                }
                else
                {
                    token.Append(c);
                    tokenStarted = true;
                }
                if (token.Length > 8192) return false;
            }
            if (escaped || quote != '\0') return false;
            if (tokenStarted) args.Add(token.ToString());
            if (args.Count == 0 || args.Count > 128 || args.Any(string.IsNullOrWhiteSpace)) return false;

            static string BaseCommand(string value) =>
                Path.GetFileName(value.Replace('\\', '/')).Trim().ToLowerInvariant();

            string first = BaseCommand(args[0]);
            if (!preserveWrapper && first is ("sudo" or "pkexec" or "gksudo" or "kdesudo" or "gksu"))
            {
                requestsSudo = true;
                args.RemoveAt(0);
                var valueOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "-u", "--user", "-g", "--group", "-p", "--prompt", "-c", "--close-from",
                    "-r", "--role", "-t", "--type", "-T", "--command-timeout"
                };
                while (args.Count > 0 && args[0].StartsWith("-", StringComparison.Ordinal))
                {
                    string option = args[0];
                    args.RemoveAt(0);
                    if (option == "--") break;
                    if (valueOptions.Contains(option))
                    {
                        if (args.Count == 0) return false;
                        args.RemoveAt(0);
                    }
                }
                if (args.Count == 0) return false;
            }
            else if (!preserveWrapper && first.EndsWith("-pkexec", StringComparison.OrdinalIgnoreCase))
            {
                requestsSudo = true;
                string baseCommand = args[0][..^"-pkexec".Length];
                if (string.IsNullOrWhiteSpace(baseCommand)) return false;
                args[0] = baseCommand;
            }

            // Only the executable can imply elevation. Arguments may include arbitrary file names.
            if (args[0].StartsWith('-') || args[0].Contains('=')) return false;
            requestsSudo |= first == "su-to-root" || KnownSudoBinaries.Contains(first) ||
                args[0].StartsWith("/sbin/", StringComparison.Ordinal) ||
                args[0].StartsWith("/usr/sbin/", StringComparison.Ordinal);
            safeCommand = string.Join(" ", args.Select(QuotePosixArgument));
            return safeCommand.Length > 0;
        }

        private static string QuotePosixArgument(string value) =>
            "'" + value.Replace("'", "'\\''") + "'";

        public static (bool Success, string Error) VerifySudoPassword(string distro, string password)
        {
            try
            {
                EnsureServiceRunning();
                string wslExe = GetWslExePath();
                var psi = new ProcessStartInfo
                {
                    FileName = wslExe,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                if (!string.IsNullOrWhiteSpace(distro))
                {
                    psi.ArgumentList.Add("-d");
                    psi.ArgumentList.Add(distro);
                }
                psi.ArgumentList.Add("--");

                if (string.IsNullOrEmpty(password))
                {
                    // Allow empty password only if user already has NOPASSWD sudo or is root
                    psi.ArgumentList.Add("sh");
                    psi.ArgumentList.Add("-c");
                    psi.ArgumentList.Add("([ \"$(id -u)\" = \"0\" ] || sudo -n true) 2>/dev/null");
                }
                else
                {
                    psi.ArgumentList.Add("sudo");
                    psi.ArgumentList.Add("-S");
                    psi.ArgumentList.Add("-k");
                    psi.ArgumentList.Add("-p");
                    psi.ArgumentList.Add("");
                    psi.ArgumentList.Add("-v");
                }

                var (exited, exitCode, _, _) = RunProcessCapture(psi, 8000, string.IsNullOrEmpty(password) ? null : password);
                if (!exited)
                    return (false, "Timed out verifying sudo password in WSL.");
                if (exitCode == 0) return (true, "");
                return (false, string.IsNullOrEmpty(password)
                    ? $"Password required for sudo in {distro}."
                    : $"Incorrect sudo password for {distro}.");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        private static string BuildWslGpuEnvPrefix()
        {
            if (!ConfigService.Current.EnableWslGpuAcceleration)
                return "LIBGL_ALWAYS_SOFTWARE=1 ";
            string? adapter = GpuAccelerationService.GetPreferredWslMesaAdapterName();
            return !string.IsNullOrWhiteSpace(adapter)
                ? $"MESA_D3D12_DEFAULT_ADAPTER_NAME={QuotePosixArgument(adapter)} "
                : "";
        }

        // wsl.exe treats quotes around a distro name as part of the name.
        internal static string DistroArg(string? distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return "";
            return System.Text.RegularExpressions.Regex.IsMatch(distro, @"^[A-Za-z0-9._-]+$") ? $"-d {distro} " : $"-d {QuoteWinArg(distro)} ";
        }

        private static string QuoteWinArg(string value)
        {
            var sb = new StringBuilder(value.Length + 4);
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in value)
            {
                if (c is '\r' or '\n' or '\0') continue;
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }


        public static bool LaunchWslAppWithSudo(string distro, string execCommand, string password, bool isTerminal = false)
        {
            try
            {
                EnsureServiceRunning();
                string wslExe = GetWslExePath();
                string innerCmd = StripElevationWrapper(execCommand);
                if (string.IsNullOrWhiteSpace(innerCmd))
                {
                    AppLog.Write($"LaunchWslAppWithSudo refused invalid WSL Exec command for '{distro}'.");
                    return false;
                }

                if (isTerminal)
                {
                    string distroArg = DistroArg(distro);
                    string terminalSudo = string.IsNullOrEmpty(password) ? "sudo -n -E" : "sudo -S -p '' -E";
                    var psi = new ProcessStartInfo
                    {
                        FileName = wslExe,
                        Arguments = $"{distroArg}--cd ~ --exec bash -lc {QuoteWinArg($"{terminalSudo} {innerCmd}; exec bash")}",
                        UseShellExecute = false,
                        RedirectStandardInput = true,
                        CreateNoWindow = false
                    };
                    var terminalProc = Process.Start(psi);
                    if (terminalProc == null) return false;
                    if (!string.IsNullOrEmpty(password))
                        terminalProc.StandardInput.Write(password + "\n");
                    terminalProc.StandardInput.Close();
                    return true;
                }

                // Allow local root X11 connections (needed for GTK/X11 admin tools like synaptic/gparted),
                // authenticate sudo via stdin, then exec the app with clean /dev/null stdio & WSLg sockets.
                string gpuEnv = BuildWslGpuEnvPrefix();
                // Authenticate and launch in a single sudo call; a separate "sudo -v" is not
                // remembered across processes when there is no terminal.
                string sudo = string.IsNullOrEmpty(password) ? "sudo -n" : "sudo -S -p ''";
                string rootEnv = $"env {gpuEnv}DISPLAY=\"${{DISPLAY:-:0}}\" WAYLAND_DISPLAY=\"${{WAYLAND_DISPLAY:-wayland-0}}\" XDG_RUNTIME_DIR=/mnt/wslg/runtime-dir PULSE_SERVER=unix:/mnt/wslg/PulseServer";
                const string detach = "sh -c 'exec \"$@\" </dev/null >/dev/null 2>&1' sh";
                string launchBody =
                    $"if command -v smartde-wsl-connector >/dev/null 2>&1; then " +
                    $"exec {sudo} {rootEnv} {detach} smartde-wsl-connector launch {innerCmd} >/dev/null 2>&1; " +
                    $"else exec {sudo} {rootEnv} XDG_CURRENT_DESKTOP=SmartDE _JAVA_AWT_WM_NONREPARENTING=1 {detach} {innerCmd} >/dev/null 2>&1; fi";

                string shellScript =
                    $"export PATH=\"$PATH:/usr/sbin:/sbin\"; " +
                    $"command -v xhost >/dev/null 2>&1 && xhost +SI:localuser:root </dev/null >/dev/null 2>&1 || true; " +
                    launchBody;

                var psiGui = new ProcessStartInfo
                {
                    FileName = wslExe,
                    RedirectStandardInput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardInputEncoding = new UTF8Encoding(false)
                };
                if (!string.IsNullOrWhiteSpace(distro))
                {
                    psiGui.ArgumentList.Add("-d");
                    psiGui.ArgumentList.Add(distro);
                }
                psiGui.ArgumentList.Add("--cd");
                psiGui.ArgumentList.Add("~");
                psiGui.ArgumentList.Add("--exec");
                psiGui.ArgumentList.Add("bash");
                psiGui.ArgumentList.Add("-lc");
                psiGui.ArgumentList.Add(shellScript);

                using var proc = Process.Start(psiGui);
                if (proc == null) return false;
                if (!string.IsNullOrEmpty(password))
                    proc.StandardInput.Write(password + "\n");
                proc.StandardInput.Close();
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Write($"WSL administrator launch failed ({ex.GetType().Name}, 0x{ex.HResult:X8}).");
                return false;
            }
        }

        public static void LaunchWslApp(string distro, string execCommand, bool isTerminal = false, bool forceSudo = false, string? displayName = null)
        {
            try
            {
                EnsureServiceRunning();
                if (!TryPrepareWslExec(execCommand, out string safeCommand, out bool requestsElevation))
                {
                    AppLog.Write($"LaunchWslApp refused malformed or oversized WSL Exec command for '{displayName ?? distro}'.");
                    NotificationService.AddToast("WSL App", "Invalid app command", "The WSL desktop entry contains malformed or unsupported command text.");
                    return;
                }
                string targetDistro = !string.IsNullOrWhiteSpace(distro)
                    ? distro
                    : (GetDistros().FirstOrDefault(d => d.IsDefault)?.Name ?? "Ubuntu");

                if (forceSudo || requestsElevation)
                {
                    var dispatcher = System.Windows.Application.Current?.Dispatcher;
                    if (dispatcher == null)
                    {
                        AppLog.Write($"LaunchWslApp refused elevation-required command without a UI dispatcher for '{displayName ?? distro}'.");
                        return;
                    }
                    dispatcher.BeginInvoke(() =>
                    {
                        try
                        {
                            var prompt = new Views.WslSudoPromptWindow(targetDistro, execCommand, isTerminal, displayName);
                            prompt.Show();
                            prompt.Activate();
                        }
                        catch (Exception ex)
                        {
                            AppLog.Write($"WslSudoPromptWindow failed: {ex.Message}");
                        }
                    });
                    return;
                }

                string wslExe = GetWslExePath();
                if (isTerminal)
                {
                    string distroArg = DistroArg(distro);
                    var psi = new ProcessStartInfo
                    {
                        FileName = wslExe,
                        Arguments = $"{distroArg}--cd ~ --exec bash -lc {QuoteWinArg($"{safeCommand}; exec bash")}",
                        UseShellExecute = true
                    };
                    using var _ = Process.Start(psi);
                }
                else
                {
                    // Launch WSLg GUI app with exec (no nohup &), keeping wsl.exe hidden
                    // so the WSLg session/sockets stay alive until the app exits.
                    // Redirect stdio to /dev/null so GUI apps launched from WinExe never
                    // block on stdin or exit with SIGPIPE when writing log output.
                    string gpuEnv = BuildWslGpuEnvPrefix();
                    string envPrefix = $"{gpuEnv}XDG_CURRENT_DESKTOP=SmartDE _JAVA_AWT_WM_NONREPARENTING=1 ";
                    string shellScript =
                        $"if command -v smartde-wsl-connector >/dev/null 2>&1; then " +
                        $"exec env {gpuEnv}smartde-wsl-connector launch {safeCommand} </dev/null >/dev/null 2>&1; " +
                        $"else exec env {envPrefix}{safeCommand} </dev/null >/dev/null 2>&1; fi";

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
                    psi.ArgumentList.Add("--exec");
                    psi.ArgumentList.Add("bash");
                    psi.ArgumentList.Add("-lc");
                    psi.ArgumentList.Add(shellScript);
                    using var _ = Process.Start(psi);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"WSL launch failed ({ex.GetType().Name}, 0x{ex.HResult:X8}).");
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

                string distroArg = DistroArg(distro);
                string wslExe = GetWslExePath();

                var psi = new ProcessStartInfo
                {
                    FileName = wslExe,
                    Arguments = $"{distroArg}--cd {QuoteWinArg(wslPath)}",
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
                    // Open Smart DE Files directly to the distro's Linux root and open WSL terminal
                    string uncRoot = GetWslUncRoot(distroName);
                    Win32ShellService.OpenFolder(uncRoot, forceBuiltIn: true);
                    LaunchWslTerminalInFolder(uncRoot, distroName);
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

        public const string ConnectorVersion = "19.9.249";

        private static (bool Exited, string? Version) ProbeInstalledConnectorVersion(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return (false, null);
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
                var (exited, exitCode, stdout, _) = RunProcessCapture(psi, 8000);
                if (!exited) return (false, null);
                string ver = stdout.Trim();
                return (true, exitCode == 0 && !string.IsNullOrWhiteSpace(ver) ? ver : null);
            }
            catch { return (false, null); }
        }

        public static string? GetInstalledConnectorVersion(string distro) => ProbeInstalledConnectorVersion(distro).Version;

        public static void EnsureConnectorInstalledAndSyncedAll()
        {
            try
            {
                if (!ConfigService.Current.EnableWslDesktopIntegration) return;
                foreach (var d in GetDistros())
                {
                    if (d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!d.State.Equals("Running", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var (exited, ver) = ProbeInstalledConnectorVersion(d.Name);
                    if (!exited)
                        continue; // Distro busy / cold-booting — do not spuriously reinstall
                    if (ver == null || (Version.TryParse(ver, out var installed) && installed < Version.Parse(ConnectorVersion)))
                    {
                        InstallConnectorInDistro(d.Name);
                    }
                    else
                    {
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
                var (exited, exitCode, _, _) = RunProcessCapture(psi, QueryMs);
                return exited && exitCode == 0;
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

                // Pass the script over stdin (sh -s) with paths as $1/$2 to avoid wsl.exe
                // re-quoting spaces, parentheses, and case patterns in dash/sh -c.
                const string installScript =
                    "deb=\"$1\"\n" +
                    "rpm=\"$2\"\n" +
                    "export DEBIAN_FRONTEND=noninteractive\n" +
                    "if command -v dpkg >/dev/null 2>&1 && [ -s /var/lib/dpkg/status ]; then\n" +
                    "  [ -f \"$deb\" ] || { echo \"Package not found: $deb\" >&2; exit 2; }\n" +
                    "  i=0\n" +
                    "  while :; do\n" +
                    "    dpkg_out=$(dpkg -i \"$deb\" 2>&1)\n" +
                    "    dpkg_rc=$?\n" +
                    "    if [ \"$dpkg_rc\" -eq 0 ]; then\n" +
                    "      printf '%s\\n' \"$dpkg_out\"\n" +
                    "      exit 0\n" +
                    "    fi\n" +
                    "    if printf '%s\\n' \"$dpkg_out\" | grep -qE '/var/lib/dpkg/lock-frontend|dpkg frontend lock'; then\n" +
                    "      i=$((i+1))\n" +
                    "      if [ \"$i\" -lt 30 ]; then\n" +
                    "        sleep 4\n" +
                    "        continue\n" +
                    "      fi\n" +
                    "      printf '%s\\n' \"$dpkg_out\" >&2\n" +
                    "      exit \"$dpkg_rc\"\n" +
                    "    fi\n" +
                    "    printf '%s\\n' \"$dpkg_out\" >&2\n" +
                    "    apt-get -o DPkg::Lock::Timeout=15 update\n" +
                    "    apt-get -o DPkg::Lock::Timeout=15 install -y --allow-downgrades \"$deb\"\n" +
                    "    exit $?\n" +
                    "  done\n" +
                    "elif command -v rpm >/dev/null 2>&1; then\n" +
                    "  rpm -Uvh --force \"$rpm\" || (command -v dnf >/dev/null 2>&1 && dnf install -y \"$rpm\") || (command -v zypper >/dev/null 2>&1 && zypper --non-interactive install --allow-unsigned-rpm \"$rpm\")\n" +
                    "else\n" +
                    "  echo 'Unsupported package manager' >&2\n" +
                    "  exit 2\n" +
                    "fi\n" +
                    "#";

                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    RedirectStandardInput = true,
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
                psi.ArgumentList.Add("-s");
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add(debWsl);
                psi.ArgumentList.Add(rpmWsl);
                // A running distro may still be completing first-boot apt setup, which
                // can legitimately hold dpkg's lock for over a minute. Wait up to two
                // minutes for that owner instead of removing lock files or giving up
                // before a normal package transaction has time to finish.
                var (exited, exitCode, stdout, stderr) = RunProcessCapture(psi, 300000, installScript);

                bool connectorPresent = exited && exitCode == 0 && IsConnectorInstalled(distro);
                if (connectorPresent)
                {
                    AppLog.Write($"WslConnector: installed in '{distro}' (exit={exitCode}).");
                    SyncThemeToWsl(distro);
                    InstallConnectorHandlers(distro);
                    RunConnectorCommand(distro, 4000, "daemon-start");
                    RunConnectorCommand(distro, 4000, "portal-start");
                    return (true, $"Installed Smart DE WSL Connector in {distro}.");
                }
                string err = !exited
                    ? "Timed out installing connector."
                    : exitCode == 0
                        ? "The package command completed, but smartde-wsl-connector was not found afterward. Check the package path and distro install log."
                        : (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr);
                AppLog.Write($"WslConnector: install failed in '{distro}' (exit={exitCode}): {err.Trim()}");
                return (false, $"Install failed (exit {exitCode}): {err.Trim()}");
            }
            catch (Exception ex)
            {
                AppLog.Write($"WslConnector: install exception in '{distro}': {ex.Message}");
                return (false, ex.Message);
            }
        }

        public static bool ForceWslDefaultDesktopEnvironment(string d)
        {
            if (string.IsNullOrWhiteSpace(d) || !IsConnectorInstalled(d)) return false;
            try
            {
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
                psiRoot.RedirectStandardOutput = true;
                psiRoot.RedirectStandardError = true;
                var (exited, exitCode, _, stderr) = RunProcessCapture(psiRoot, 30000);

                if (exited && exitCode == 0) return true;
                AppLog.Write($"WslConnector: force-default failed in '{d}' (exited={exited}, exit={exitCode}): {stderr.Trim()}");
            }
            catch (Exception ex) { AppLog.Write($"WslConnector: force-default error: {ex.Message}"); }
            return false;
        }

        public static bool TerminateDistro(string distro)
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
                psi.ArgumentList.Add("--terminate");
                psi.ArgumentList.Add(distro);
                var (exited, exitCode, _, _) = RunProcessCapture(psi, 15000);
                InvalidateDistroCache();
                InvalidateAppCache();
                return exited && exitCode == 0;
            }
            catch { return false; }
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
                var (exited, _, output, _) = RunProcessCapture(psi, QueryMs);
                if (!exited) return result;
                var seen = new HashSet<int>();
                foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 4) continue;
                    string local = parts[3];
                    int colon = local.LastIndexOf(':');
                    if (colon >= 0 && int.TryParse(local.Substring(colon + 1), out int port))
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(line, "users:\\(\\(\"([^\"]+)\"");
                        if (seen.Add(port)) result.Add((port, m.Success ? m.Groups[1].Value : "linux"));
                        else if (m.Success) result[result.FindIndex(x => x.Port == port)] = (port, m.Groups[1].Value);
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
                psi.ArgumentList.Add("systemctl list-units --type=service --state=running,failed --no-pager --plain --no-legend 2>/dev/null");
                var (exited, _, output, _) = RunProcessCapture(psi, QueryMs);
                if (!exited) return result;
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
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add(unit);
                var (exited, exitCode, _, _) = RunProcessCapture(psi, 30000);
                return exited && exitCode == 0;
            }
            catch { return false; }
        }

        private static string GetUsbipdPath()
        {
            string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "usbipd-win", "usbipd.exe");
            return File.Exists(installed) ? installed : "usbipd.exe";
        }

        public static List<(string BusId, string Device, string State)> GetUsbDevices()
        {
            var result = new List<(string, string, string)>();
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetUsbipdPath(),
                    Arguments = "list",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                var (exited, _, output, _) = RunProcessCapture(psi, QueryMs);
                if (!exited) return result;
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
                    FileName = GetUsbipdPath(),
                    Arguments = attach ? $"attach --wsl --busid {busId}" : $"detach --busid {busId}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                var (exited, exitCode, stdout, stderr) = RunProcessCapture(psi, 20000);
                if (!exited) return (false, "usbipd timed out.");
                return exitCode == 0 ? (true, "OK") : (false, string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim());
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
                // wsl.exe refuses to overwrite, so export beside the target and swap on success.
                string staging = $"{tarPath}.{Guid.NewGuid():N}.partial";
                psi.ArgumentList.Add(staging);
                try
                {
                    var (exited, exitCode, stdout, err) = RunProcessCapture(psi, LongOperationMs);
                    if (!exited) return (false, $"Export timed out for {distro}.");
                    if (exitCode != 0) return (false, WslError(stdout, err, $"Export failed for {distro}."));
                    File.Move(staging, tarPath, overwrite: true);
                    RememberDistroBackup(distro);
                    return (true, $"Exported {distro} to {tarPath}");
                }
                finally { try { if (File.Exists(staging)) File.Delete(staging); } catch { } }
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static (bool Success, string Message) CloneDistro(string sourceDistro, string newName, string installDir)
        {
            string tmpTar = Path.Combine(Path.GetTempPath(), $"smartde_clone_{Guid.NewGuid():N}.tar");
            try
            {
                var source = GetDistros(forceRefresh: true)
                    .FirstOrDefault(d => d.Name.Equals(sourceDistro, StringComparison.OrdinalIgnoreCase));
                if (source == null) return (false, $"Could not find source distro {sourceDistro}.");
                if (GetDistros(forceRefresh: true).Any(d => d.Name.Equals(newName, StringComparison.OrdinalIgnoreCase)))
                    return (false, $"A distro named {newName} is already registered.");

                string target = Path.GetFullPath(installDir);
                if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
                    return (false, "Choose an empty install folder so existing files are not overwritten.");
                Directory.CreateDirectory(target);

                string sourceUser = GetWslDefaultUser(sourceDistro);
                var exp = ExportDistroSnapshot(sourceDistro, tmpTar);
                if (!exp.Success) return exp;
                var imported = ImportDistroSnapshot(newName, target, tmpTar, source.Version == "1" ? "1" : "2");
                InvalidateAppCache();
                if (imported.Exited && imported.ExitCode == 0)
                {
                    RestoreDefaultUser(newName, sourceUser);
                    return (true, $"Cloned {sourceDistro} as {newName}");
                }

                string failure = imported.Exited
                    ? (string.IsNullOrWhiteSpace(imported.Error) ? "WSL import failed." : imported.Error.Trim())
                    : $"Clone timed out for {sourceDistro}.";
                if (GetDistros(forceRefresh: true).Any(d => d.Name.Equals(newName, StringComparison.OrdinalIgnoreCase)))
                {
                    var cleanup = UnregisterDistro(newName);
                    if (!cleanup.Success) failure += $" Partial clone cleanup failed: {cleanup.Message}";
                }
                return (false, failure);
            }
            catch (Exception ex) { return (false, ex.Message); }
            finally
            {
                try { if (File.Exists(tmpTar)) File.Delete(tmpTar); } catch { }
            }
        }

        internal static Dictionary<string, string> ReadIniSection(IEnumerable<string> lines, string section)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            bool inside = false;
            foreach (var raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] is '#' or ';') continue;
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line[..hash].Trim();
                if (line.Length >= 2 && line[0] == '[' && line[^1] == ']')
                {
                    inside = line[1..^1].Trim().Equals(section, StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                int eq = line.IndexOf('=');
                if (inside && eq > 0) values[line[..eq].Trim()] = line[(eq + 1)..].Trim().Trim('"');
            }
            return values;
        }

        internal static int? ParseWslMemoryGb(string value)
        {
            var m = System.Text.RegularExpressions.Regex.Match(value.Trim(), @"^([0-9]+(?:\.[0-9]+)?)\s*([KMGT]?)B?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            double n = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            double gb = m.Groups[2].Value.ToUpperInvariant() switch
            {
                "T" => n * 1024, "G" => n, "M" => n / 1024, "K" => n / 1048576, _ => n / 1073741824
            };
            return (int)Math.Clamp(Math.Round(gb), 1, 1024);
        }

        // WSL's own default when .wslconfig sets no limit is half of the host's memory.
        private static int DefaultWslMemoryGb()
        {
            double hostGb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024 * 1024);
            return hostGb > 0 ? Math.Clamp((int)Math.Round(hostGb / 2), 1, 1024) : 8;
        }

        public static (int MemoryGb, int Processors, bool MirroredNet) LoadGlobalWslConfig()
        {
            int memGb = DefaultWslMemoryGb();
            int procs = Environment.ProcessorCount;
            bool mirrored = false;
            try
            {
                string cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wslconfig");
                if (File.Exists(cfg))
                {
                    var lines = File.ReadAllLines(cfg);
                    var wsl2 = ReadIniSection(lines, "wsl2");
                    if (wsl2.TryGetValue("memory", out var mem) && ParseWslMemoryGb(mem) is int m) memGb = m;
                    if (wsl2.TryGetValue("processors", out var cpu) && int.TryParse(cpu, out int pr))
                        procs = Math.Clamp(pr, 1, Environment.ProcessorCount);
                    if (!wsl2.TryGetValue("networkingMode", out var net))
                        ReadIniSection(lines, "experimental").TryGetValue("networkingMode", out net);
                    mirrored = string.Equals(net, "mirrored", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { }
            return (memGb, procs, mirrored);
        }

        public static (bool Success, string Message) SaveGlobalWslConfig(int memoryGb, int processors, bool mirroredNet, string? distroForSystemd = null, bool systemdEnabled = true)
        {
            try
            {
                string cfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wslconfig");
                var lines = File.Exists(cfg) ? File.ReadAllLines(cfg).ToList() : new List<string>();
                var existing = ReadIniSection(lines, "wsl2");
                int memGb = Math.Clamp(memoryGb, 1, 1024);
                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                int procs = Math.Clamp(processors, 1, Environment.ProcessorCount);
                // Keep values the user did not change here, such as 6144MB, networkingMode=virtioproxy,
                // or WSL's built-in defaults when a limit was never set.
                if (existing.ContainsKey("processors") || procs != Environment.ProcessorCount)
                    values["processors"] = procs.ToString();
                if (existing.TryGetValue("memory", out var oldMem) ? ParseWslMemoryGb(oldMem) != memGb : memGb != DefaultWslMemoryGb())
                    values["memory"] = $"{memGb}GB";
                if (!existing.ContainsKey("dnsTunneling")) values["dnsTunneling"] = "true";
                if (!existing.ContainsKey("autoProxy")) values["autoProxy"] = "true";
                existing.TryGetValue("networkingMode", out var oldNet);
                if (mirroredNet) values["networkingMode"] = "mirrored";
                else if (oldNet == null || oldNet.Equals("mirrored", StringComparison.OrdinalIgnoreCase)) values["networkingMode"] = "nat";
                UpdateIniSection(lines, "wsl2", values);
                string tmp = $"{cfg}.{Guid.NewGuid():N}.tmp";
                try
                {
                    File.WriteAllText(tmp, string.Join(Environment.NewLine, lines) + Environment.NewLine, new UTF8Encoding(false));
                    File.Move(tmp, cfg, overwrite: true);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }

                if (!string.IsNullOrWhiteSpace(distroForSystemd))
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = GetWslExePath(),
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    psi.ArgumentList.Add("-d");
                    psi.ArgumentList.Add(distroForSystemd);
                    psi.ArgumentList.Add("-u");
                    psi.ArgumentList.Add("root");
                    psi.ArgumentList.Add("--");
                    psi.ArgumentList.Add("sh");
                    psi.ArgumentList.Add("-s");
                    psi.ArgumentList.Add("--");
                    string enabled = systemdEnabled ? "true" : "false";
                    psi.ArgumentList.Add(enabled);
                    const string script = """
                        set -e
                        value="$1"
                        cfg=/etc/wsl.conf
                        touch "$cfg"
                        tmp=$(mktemp /etc/wsl.conf.smartde.XXXXXX)
                        trap 'rm -f "$tmp"' EXIT
                        awk -v value="$value" '
                        BEGIN { inBoot=0; seen=0 }
                        {
                            line=$0
                            if (line ~ /^[[:space:]]*\[/) {
                                if (inBoot && !seen) { print "systemd=" value; seen=1 }
                                inBoot=(tolower(line) ~ /^[[:space:]]*\[boot\][[:space:]]*$/)
                            }
                            if (inBoot && line ~ /^[[:space:]]*systemd[[:space:]]*=/) {
                                if (!seen) { print "systemd=" value; seen=1 }
                                next
                            }
                            print line
                        }
                        END {
                            if (inBoot && !seen) { print "systemd=" value; seen=1 }
                            if (!seen) { print ""; print "[boot]"; print "systemd=" value }
                        }
                        ' "$cfg" > "$tmp"
                        chmod 644 "$tmp"
                        mv "$tmp" "$cfg"
                        #
                        """;
                    var (exited, exitCode, _, stderr) = RunProcessCapture(psi, 15000, script.Replace("\r\n", "\n"));
                    if (!exited || exitCode != 0)
                        return (false, $"Saved global .wslconfig, but failed to update /etc/wsl.conf in {distroForSystemd}: {stderr.Trim()}");
                }
                return (true, "Saved WSL settings while preserving other .wslconfig and /etc/wsl.conf entries.");
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        private static void UpdateIniSection(List<string> lines, string section, IReadOnlyDictionary<string, string> values)
        {
            int start = -1;
            int end = lines.Count;
            for (int i = 0; i < lines.Count; i++)
            {
                string heading = lines[i].Trim();
                if (heading.Length < 2 || heading[0] != '[' || heading[^1] != ']') continue;
                string name = heading[1..^1].Trim();
                if (start < 0 && name.Equals(section, StringComparison.OrdinalIgnoreCase)) start = i;
                else if (start >= 0) { end = i; break; }
            }
            if (start < 0)
            {
                if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1])) lines.Add("");
                lines.Add($"[{section}]");
                start = lines.Count - 1;
                end = lines.Count;
            }

            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = start + 1; i < end; i++)
            {
                int equals = lines[i].IndexOf('=');
                if (equals < 0) continue;
                string key = lines[i][..equals].Trim();
                if (!values.TryGetValue(key, out string? value)) continue;
                if (written.Add(key)) lines[i] = lines[i][..(equals + 1)] + value;
                else { lines.RemoveAt(i); i--; end--; }
            }

            foreach (var pair in values)
                if (!written.Contains(pair.Key)) lines.Insert(end++, $"{pair.Key}={pair.Value}");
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
                psi.ArgumentList.Add("if command -v docker >/dev/null 2>&1 && docker ps -a --format 'docker|{{.ID}}|{{.Names}}|{{.Status}}' 2>/dev/null; then :; elif command -v podman >/dev/null 2>&1; then podman ps -a --format 'podman|{{.ID}}|{{.Names}}|{{.Status}}' 2>/dev/null; fi");
                var (exited, _, output, _) = RunProcessCapture(psi, QueryMs);
                if (!exited) return list;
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
                var (exited, exitCode, _, _) = RunProcessCapture(psi, 30000);
                return exited && exitCode == 0;
            }
            catch { return false; }
        }

        public static (string? VhdxPath, double SizeGb) GetDistroVhdxInfo(string distro)
        {
            try
            {
                string? basePath = GetDistroInstallPath(distro);
                if (string.IsNullOrWhiteSpace(basePath)) return (null, 0);
                string vhdx = Path.Combine(basePath, "ext4.vhdx");
                if (!File.Exists(vhdx) && Directory.Exists(basePath))
                    vhdx = Directory.EnumerateFiles(basePath, "*.vhdx").FirstOrDefault() ?? vhdx;
                if (File.Exists(vhdx))
                {
                    double gb = new FileInfo(vhdx).Length / (1024.0 * 1024.0 * 1024.0);
                    return (vhdx, Math.Round(gb, 2));
                }
            }
            catch { }
            return (null, 0);
        }

        private static string? GetDistroInstallPath(string distro)
        {
            try
            {
                using var lxss = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
                if (lxss == null) return null;
                foreach (var sub in lxss.GetSubKeyNames())
                {
                    using var key = lxss.OpenSubKey(sub);
                    if (!string.Equals(key?.GetValue("DistributionName") as string, distro, StringComparison.OrdinalIgnoreCase)) continue;
                    string? basePath = key?.GetValue("BasePath") as string;
                    if (string.IsNullOrWhiteSpace(basePath)) continue;
                    if (basePath.StartsWith(@"\\?\", StringComparison.Ordinal) && basePath.Length > 6 && basePath[5] == ':') basePath = basePath[4..];
                    return Path.GetFullPath(basePath);
                }
            }
            catch { }
            return null;
        }

        public static (bool Success, string Message) CompactDistroVhdx(string distro)
        {
            var (vhdx, beforeGb) = GetDistroVhdxInfo(distro);
            if (string.IsNullOrWhiteSpace(vhdx) || !File.Exists(vhdx))
                return (false, $"Could not locate ext4.vhdx for {distro}.");
            string dpScript = Path.Combine(Path.GetTempPath(), $"smartde_compact_{Guid.NewGuid():N}.txt");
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
                RunProcessCapture(psiTrim, 120000);

                TerminateDistro(distro);

                // Newer WSL builds compact natively without elevation.
                if (SupportsManageOption("--compact"))
                {
                    var native = RunProcessCapture(WslCommand("--manage", distro, "--compact"), LongOperationMs);
                    if (!native.Exited) return (false, $"Compacting {distro} timed out.");
                    return native.ExitCode == 0
                        ? (true, $"Compacted {distro}: {beforeGb:F2} GB -> {GetDistroVhdxInfo(distro).SizeGb:F2} GB")
                        : (false, WslError(native.StdOut, native.StdErr, $"Could not compact {distro}."));
                }

                // diskpart needs the disk released by the WSL VM.
                for (int i = 0; i < 20 && IsFileLocked(vhdx); i++) System.Threading.Thread.Sleep(1000);
                if (IsFileLocked(vhdx))
                    return (false, "WSL is still using the disk. Stop all distros, wait a few seconds, and try again.");

                File.WriteAllText(dpScript, $"select vdisk file=\"{vhdx}\"\r\nattach vdisk readonly\r\ncompact vdisk\r\ndetach vdisk\r\nexit\r\n");

                bool isAdmin = false;
                try
                {
                    using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                    isAdmin = new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
                }
                catch { }

                bool dpExited;
                int dpCode;
                if (isAdmin)
                {
                    var psiDp = new ProcessStartInfo
                    {
                        FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "diskpart.exe"),
                        Arguments = $"/s {QuoteWinArg(dpScript)}",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    (dpExited, dpCode, _, _) = RunProcessCapture(psiDp, LongOperationMs);
                }
                else
                {
                    var psiDp = new ProcessStartInfo
                    {
                        FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "diskpart.exe"),
                        Arguments = $"/s {QuoteWinArg(dpScript)}",
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    try
                    {
                        using var p = Process.Start(psiDp);
                        if (p == null) return (false, "Could not start elevated diskpart.exe.");
                        dpExited = p.WaitForExit(LongOperationMs);
                        if (!dpExited) { try { p.Kill(); } catch { } }
                        dpCode = dpExited ? p.ExitCode : -1;
                    }
                    catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
                    {
                        return (false, "Administrator permission was cancelled — diskpart requires elevation to compact VHDX.");
                    }
                }

                var (_, afterGb) = GetDistroVhdxInfo(distro);
                return (dpExited && dpCode == 0, dpExited && dpCode == 0
                    ? $"Compacted {distro}: {beforeGb:F2} GB -> {afterGb:F2} GB"
                    : $"Compact failed (diskpart exit {dpCode}).");
            }
            catch (Exception ex) { return (false, ex.Message); }
            finally
            {
                try { if (File.Exists(dpScript)) File.Delete(dpScript); } catch { }
            }
        }

        private static bool IsFileLocked(string path)
        {
            try { using var _ = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None); return false; }
            catch (IOException) { return true; }
            catch { return false; }
        }

        public static bool IsDistroSystemdEnabled(string distro) => TryGetDistroSystemdEnabled(distro) ?? false;

        /// <summary>Returns null when the setting could not be read.</summary>
        public static bool? TryGetDistroSystemdEnabled(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return null;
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
                psi.ArgumentList.Add("grep -Eis '^[[:space:]]*systemd[[:space:]]*=[[:space:]]*true' /etc/wsl.conf >/dev/null 2>&1 && echo 1 || echo 0");
                var (exited, _, outp, _) = RunProcessCapture(psi, QueryMs);
                return !exited ? null : outp.Trim() switch { "1" => true, "0" => false, _ => (bool?)null };
            }
            catch { return null; }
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
                var (exited, _, outp, _) = RunProcessCapture(psi, QueryMs);
                string s = exited ? outp.Trim() : "";
                return string.IsNullOrWhiteSpace(s) ? "Unavailable" : s;
            }
            catch { return "Unavailable"; }
        }

        public static (bool Success, string Message) EnableGitCredentialBridge(string distro)
        {
            try
            {
                string[] gitRoots =
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git")
                };
                string[] gcmRelative =
                {
                    @"ucrt64\bin\git-credential-manager.exe",
                    @"mingw64\bin\git-credential-manager.exe",
                    @"clangarm64\bin\git-credential-manager.exe",
                    @"mingw64\libexec\git-core\git-credential-manager.exe"
                };
                string? winGcm = gitRoots.SelectMany(g => gcmRelative.Select(r => Path.Combine(g, r))).FirstOrDefault(File.Exists);
                if (winGcm == null) return (false, "Git for Windows Credential Manager not found.");
                var (_, wslGcm) = WindowsPathToWsl(winGcm);
                // Git runs the helper through a shell, so spaces in the path must be escaped.
                wslGcm = wslGcm.Replace(" ", "\\ ");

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
                var (exited, exitCode, stdout, stderr) = RunProcessCapture(psi, QueryMs);
                return exited && exitCode == 0 ? (true, $"Bridged Windows Git Credential Manager into {distro}.") : (false, WslError(stdout, stderr, "git config failed."));
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static (bool Success, string Message) InstallLinuxPackage(string distro, string pkgName)
        {
            if (string.IsNullOrWhiteSpace(distro) || string.IsNullOrWhiteSpace(pkgName))
                return (false, "Missing distro or package name.");
            var pkgs = pkgName.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
            // A leading '-' is an option, and a trailing '-' tells apt-get to remove the package.
            if (pkgs.Length == 0 || pkgs.Any(p => !System.Text.RegularExpressions.Regex.IsMatch(p, @"^[a-zA-Z0-9@][a-zA-Z0-9._+@:-]*\z") || p.EndsWith('-')))
                return (false, "Invalid package name.");
            string safePkg = string.Join(" ", pkgs);
            try
            {
                string cmd =
                    $"if command -v apt-get >/dev/null 2>&1; then DEBIAN_FRONTEND=noninteractive apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y {safePkg}; " +
                    $"elif command -v dnf >/dev/null 2>&1; then dnf install -y {safePkg}; " +
                    $"elif command -v zypper >/dev/null 2>&1; then zypper --non-interactive install {safePkg}; " +
                    $"elif command -v pacman >/dev/null 2>&1; then pacman -S --needed --noconfirm {safePkg}; " +
                    $"elif command -v apk >/dev/null 2>&1; then apk add {safePkg}; " +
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
                var (exited, exitCode, stdout, stderr) = RunProcessCapture(psi, LongOperationMs);
                InvalidateAppCache();
                if (exited && exitCode == 0)
                {
                    AppDiscoveryService.NotifyExternalAppsChanged(includeStoreApps: false, includeWslApps: true);
                    return (true, $"Installed {safePkg} in {distro}.");
                }
                if (!exited) return (false, $"Timed out installing {safePkg} in {distro}.");
                return (false, WslError(stdout, stderr, "The package manager reported an error."));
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
                var (exited, _, rawOut, _) = RunProcessCapture(psi, QueryMs);
                if (!exited) return (0, 0, "0.00");
                string outp = rawOut.Trim();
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
                    StandardOutputEncoding = Environment.GetEnvironmentVariable("WSL_UTF8") == "1" ? Encoding.UTF8 : Encoding.Unicode
                };
                var (exited, exitCode, outp, _) = RunProcessCapture(psi, 15000);
                if (!exited || exitCode != 0) return list;
                // The header is localized, so collect table rows (name, gap, description) and drop the first.
                foreach (var raw in outp.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string clean = new string(raw.Where(c => !char.IsControl(c) && c != '\uFEFF' && c != '\0').ToArray()).Trim();
                    var m = System.Text.RegularExpressions.Regex.Match(clean, @"^(\S+)\s{2,}\S");
                    if (m.Success) list.Add(m.Groups[1].Value);
                }
                if (list.Count > 0) list.RemoveAt(0);
            }
            catch { }
            return list;
        }

        public static (bool Success, string Message) InstallOnlineDistro(string distroName)
        {
            if (string.IsNullOrWhiteSpace(distroName)) return (false, "No distro selected.");
            string safeDistro = distroName.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(safeDistro, @"^[a-zA-Z0-9._-]+$"))
                return (false, "Invalid distro name.");
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = GetWslExePath(),
                    Arguments = $"--install -d {safeDistro}",
                    UseShellExecute = true
                };
                using var _ = Process.Start(psi);
                return (true, $"Started installing {safeDistro} in a WSL setup window.");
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
                        LaunchWslStartupCommand(distro, cmd);
                }
            }
            catch { }
        }

        private static void LaunchWslStartupCommand(string distro, string cmd)
        {
            try
            {
                // Commands that ask for elevation still go through the sudo prompt.
                if (TryPrepareWslExec(cmd, out _, out bool sudo) && sudo) { LaunchWslApp(distro, cmd); return; }
                if (System.Text.RegularExpressions.Regex.IsMatch(cmd, @"(^|[;&|(]\s*)(sudo|pkexec)\s"))
                {
                    AppLog.Write($"WSL startup command in '{distro}' skipped: sudo cannot be combined with shell operators.");
                    return;
                }
                var psi = WslCommand("-d", distro, "--cd", "~", "--exec", "bash", "-lc",
                    $"exec </dev/null >/dev/null 2>&1; export PATH=\"$PATH:/usr/sbin:/sbin\"; {cmd}");
                using var proc = Process.Start(psi);
            }
            catch (Exception ex) { AppLog.Write($"WSL startup command failed in '{distro}': {ex.Message}"); }
        }

        public static bool IsValidEnvName(string name) =>
            System.Text.RegularExpressions.Regex.IsMatch(name ?? "", @"^[A-Za-z_][A-Za-z0-9_]*\z");

        private static readonly object _envSyncLock = new();

        internal static string BuildSharedEnvScript(IEnumerable<KeyValuePair<string, string>> env)
        {
            var conf = new StringBuilder();
            var profile = new StringBuilder();
            foreach (var kv in env)
            {
                string k = kv.Key.Trim();
                if (!IsValidEnvName(k)) continue;
                string v = (kv.Value ?? "").Replace("\r", "").Replace("\n", "");
                conf.Append(k).Append("=\"").Append(v.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("$", "\\$")).Append("\"\n");
                profile.Append("export ").Append(k).Append('=').Append(QuotePosixArgument(v)).Append('\n');
            }
            // environment.d only reaches systemd user services; profile.d covers login shells.
            return conf.Length == 0
                ? "rm -f /etc/environment.d/98-smartde-shared.conf /etc/profile.d/smartde-shared-env.sh"
                : $"mkdir -p /etc/environment.d /etc/profile.d && printf '%s' {QuotePosixArgument(conf.ToString())} > /etc/environment.d/98-smartde-shared.conf && printf '%s' {QuotePosixArgument(profile.ToString())} > /etc/profile.d/smartde-shared-env.sh";
        }

        /// <summary>Writes the shared variables to one distro, or to every running one.
        /// Returns how many distros were updated.</summary>
        public static int SyncSharedEnvToWsl(string? distro = null, bool includeRunning = false)
        {
            int synced = 0;
            lock (_envSyncLock)
            {
                try
                {
                    var env = ConfigService.Current.WslSharedEnvVars?.ToList();
                    if (env == null) return 0;
                    string script = BuildSharedEnvScript(env);
                    var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (!string.IsNullOrWhiteSpace(distro)) targets.Add(distro);
                    if (string.IsNullOrWhiteSpace(distro) || includeRunning) targets.UnionWith(GetRunningDistros());
                    foreach (var d in targets)
                    {
                        var (exited, exitCode, _, _) = RunProcessCapture(WslExec(d, true, "sh", "-c", script), QueryMs);
                        if (exited && exitCode == 0) synced++;
                    }
                }
                catch (Exception ex) { AppLog.Write($"WSL env sync failed: {ex.Message}"); }
            }
            return synced;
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
                psi.ArgumentList.Add("ip -4 -o route get 1.1.1.1 2>/dev/null | awk '{for(i=1;i<NF;i++) if($i==\"src\") print $(i+1)}' | grep . || hostname -I 2>/dev/null | awk '{print $1}'");
                var (exited, _, outp, _) = RunProcessCapture(psi, QueryMs);
                return exited ? outp.Trim() : "";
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
                    Arguments = $"{DistroArg(distro)}-u root --cd ~",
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
                var (exited, exitCode, stdout, err) = RunProcessCapture(psi, 20000);
                if (!exited) return (false, "Timed out updating default user.");
                return exitCode == 0 ? (true, $"Set default user of {distro} to {username.Trim()}.") : (false, WslError(stdout, err, "Could not update the default user."));
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static (bool Success, string Message) UpdateAndCleanPackages(string distro, bool cleanOnly)
        {
            if (string.IsNullOrWhiteSpace(distro)) return (false, "No distro selected.");
            try
            {
                string cmd = cleanOnly
                    ? "if command -v apt-get >/dev/null 2>&1; then apt-get autoremove -y && apt-get clean; elif command -v dnf >/dev/null 2>&1; then dnf autoremove -y && dnf clean all; elif command -v zypper >/dev/null 2>&1; then zypper clean --all; elif command -v pacman >/dev/null 2>&1; then pacman -Sc --noconfirm; elif command -v apk >/dev/null 2>&1; then apk cache clean; else echo 'No supported package manager'; exit 2; fi"
                    : "if command -v apt-get >/dev/null 2>&1; then DEBIAN_FRONTEND=noninteractive apt-get update && DEBIAN_FRONTEND=noninteractive apt-get -o Dpkg::Options::=--force-confdef -o Dpkg::Options::=--force-confold upgrade -y && DEBIAN_FRONTEND=noninteractive apt-get autoremove -y; elif command -v dnf >/dev/null 2>&1; then dnf upgrade -y && dnf clean all; elif command -v zypper >/dev/null 2>&1; then zypper --non-interactive update; rc=$?; [ $rc -eq 102 ] || [ $rc -eq 103 ] || exit $rc; elif command -v pacman >/dev/null 2>&1; then pacman -Syu --noconfirm; elif command -v apk >/dev/null 2>&1; then apk upgrade; else echo 'No supported package manager'; exit 2; fi";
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
                var (exited, exitCode, stdout, stderr) = RunProcessCapture(psi, LongOperationMs);
                InvalidateAppCache();
                if (exited && exitCode == 0)
                {
                    AppDiscoveryService.NotifyExternalAppsChanged(includeStoreApps: false, includeWslApps: true);
                    return (true, cleanOnly ? $"Cleaned package cache in {distro}." : $"Updated all packages in {distro}.");
                }
                if (!exited) return (false, $"Timed out updating packages in {distro}.");
                return (false, WslError(stdout, stderr, "The package manager reported an error."));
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
                var (exited, _, outp, _) = RunProcessCapture(psi, QueryMs);
                if (!exited) return jobs;
                foreach (var line in outp.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    jobs.Add(line.Trim());
            }
            catch { }
            return jobs;
        }

        public static string GetWslDefaultUser(string distro)
        {
            if (string.IsNullOrWhiteSpace(distro)) return "";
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
                psi.ArgumentList.Add("id");
                psi.ArgumentList.Add("-un");
                var (exited, exitCode, output, _) = RunProcessCapture(psi, QueryMs);
                return exited && exitCode == 0 ? output.Trim() : "";
            }
            catch { return ""; }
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
                psi.ArgumentList.Add("ps -eo pid,pcpu,pmem,comm --no-headers --sort=-pcpu 2>/dev/null | awk '$1 > 2 && $4 !~ /^(ps|awk|head|sh|init|init-watcher|SessionLeader|[(]udev-worker[)])$/ && $4 !~ /^Relay/' | head -n 15");
                var (exited, _, outp, _) = RunProcessCapture(psi, QueryMs);
                if (!exited) return list;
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
                if (pid <= 1) return false;
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add($"kill -9 {pid}");
                var (exited, exitCode, _, _) = RunProcessCapture(psi, QueryMs);
                return exited && exitCode == 0;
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
                var (exited, exitCode, stdout, err) = RunProcessCapture(psi, 300000);
                InvalidateAppCache(clearStoppedDistros: true);
                InvalidateDistroCache();
                if (!exited) return (false, $"Timed out unregistering {distro}.");
                return exitCode == 0 ? (true, $"Unregistered {distro}.") : (false, WslError(stdout, err, $"Could not unregister {distro}."));
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        private static (bool Exited, int ExitCode, string Error) ImportDistroSnapshot(string distro, string installDir, string tarPath, string version)
        {
            var psi = new ProcessStartInfo
            {
                FileName = GetWslExePath(),
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--import");
            psi.ArgumentList.Add(distro);
            psi.ArgumentList.Add(installDir);
            psi.ArgumentList.Add(tarPath);
            psi.ArgumentList.Add("--version");
            psi.ArgumentList.Add(version);
            var (exited, exitCode, stdout, error) = RunProcessCapture(psi, LongOperationMs);
            InvalidateDistroCache();
            return (exited, exitCode, exitCode == 0 ? "" : WslError(stdout, error, "WSL import failed."));
        }

        // Imported distros start as root unless the default user is restored.
        private static void RestoreDefaultUser(string distro, string user, bool makeDefault = false)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(user) && user != "root") SetDefaultDistroUser(distro, user);
                if (makeDefault) RunProcessCapture(WslCommand("--set-default", distro), QueryMs);
            }
            catch { }
        }

        private static bool IsSameOrDescendantPath(string parentPath, string candidatePath)
        {
            string parent = Path.GetFullPath(parentPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string candidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(parent, candidate, StringComparison.OrdinalIgnoreCase) ||
                   candidate.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        public static (bool Success, string Message) MoveDistroToFolder(string distro, string targetDir)
        {
            string tmpTar = Path.Combine(Path.GetTempPath(), $"smartde_move_{Guid.NewGuid():N}.tar");
            bool preserveBackup = false;
            try
            {
                var distroInfo = GetDistros(forceRefresh: true)
                    .FirstOrDefault(d => d.Name.Equals(distro, StringComparison.OrdinalIgnoreCase));
                string? originalDir = GetDistroInstallPath(distro);
                if (distroInfo == null || string.IsNullOrWhiteSpace(originalDir))
                    return (false, $"Could not locate the registered install path for {distro}.");

                string target = Path.GetFullPath(targetDir);
                if (IsSameOrDescendantPath(originalDir, target) || IsSameOrDescendantPath(target, originalDir))
                    return (false, "The destination cannot overlap the current WSL distro folder.");
                if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
                    return (false, "Choose an empty destination folder so existing files are not overwritten.");
                Directory.CreateDirectory(target);

                // A native move keeps the registration, default user and shortcuts intact.
                if (SupportsManageOption("--move"))
                {
                    var native = RunProcessCapture(WslCommand("--manage", distro, "--move", target), LongOperationMs);
                    if (!native.Exited) return (false, $"Moving {distro} timed out.");
                    if (native.ExitCode != 0) return (false, WslError(native.StdOut, native.StdErr, $"Could not move {distro}."));
                    InvalidateAppCache(clearStoppedDistros: true);
                    return (true, $"Moved {distro} to {target}.");
                }

                string defaultUser = GetWslDefaultUser(distro);
                // Keep the export out of Temp, where cleanup tools would remove it.
                string recoveryDir = Path.Combine(UserDataPaths.LocalAppData, "GrouvyaDesktop", "WslRecovery");
                Directory.CreateDirectory(recoveryDir);
                tmpTar = Path.Combine(recoveryDir, Path.GetFileName(tmpTar));
                var exp = ExportDistroSnapshot(distro, tmpTar);
                if (!exp.Success) return exp;
                preserveBackup = true; // From here on this export may be the only copy.
                var unreg = UnregisterDistro(distro);
                if (!unreg.Success)
                {
                    // A timed-out unregister can have an uncertain outcome.
                    // Keep the completed export so the distro is recoverable
                    // even if WSL removed it before the timeout was reported.
                    preserveBackup = true;
                    return (false, $"{unreg.Message} Recovery export preserved at {tmpTar}.");
                }

                string version = distroInfo.Version == "1" ? "1" : "2";
                var moved = ImportDistroSnapshot(distro, target, tmpTar, version);
                if (moved.Exited && moved.ExitCode == 0)
                {
                    preserveBackup = false;
                    RestoreDefaultUser(distro, defaultUser, distroInfo.IsDefault);
                    InvalidateAppCache(clearStoppedDistros: true);
                    return (true, $"Moved {distro} to {target}.");
                }

                string importError = moved.Exited
                    ? (string.IsNullOrWhiteSpace(moved.Error) ? "WSL import failed." : moved.Error.Trim())
                    : "WSL import timed out.";
                if (GetDistros(forceRefresh: true).Any(d => d.Name.Equals(distro, StringComparison.OrdinalIgnoreCase)))
                {
                    var cleanup = UnregisterDistro(distro);
                    if (!cleanup.Success)
                    {
                        preserveBackup = true;
                        return (false, $"Move failed ({importError}); WSL could not remove the partial import. Recovery export preserved at {tmpTar}.");
                    }
                }

                var restored = ImportDistroSnapshot(distro, originalDir, tmpTar, version);
                if (restored.Exited && restored.ExitCode == 0)
                {
                    preserveBackup = false;
                    RestoreDefaultUser(distro, defaultUser, distroInfo.IsDefault);
                    InvalidateAppCache(clearStoppedDistros: true);
                    return (false, $"Move failed ({importError}), but the original distro was restored to {originalDir}.");
                }

                preserveBackup = true;
                string restoreError = restored.Exited ? restored.Error.Trim() : "restore import timed out";
                return (false, $"Move failed ({importError}) and automatic restore failed ({restoreError}). Recovery export preserved at {tmpTar}.");
            }
            catch (Exception ex) { return (false, preserveBackup ? $"{ex.Message} Recovery export preserved at {tmpTar}." : ex.Message); }
            finally
            {
                if (!preserveBackup)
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
                // Use sh -c so $HOME expands cleanly
                psi.ArgumentList.Add("-d");
                psi.ArgumentList.Add(distro);
                psi.ArgumentList.Add("--");
                psi.ArgumentList.Add("sh");
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add($"ln -sfn '{wslPath.Replace("'", "'\\''")}' \"$HOME/\"'{name.Replace("'", "'\\''")}'");
                var (exited, exitCode, _, _) = RunProcessCapture(psi, QueryMs);
                return exited && exitCode == 0 ? (true, $"Linked ~/{name} -> {wslPath} in {distro}.") : (false, "ln failed.");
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
                psi.ArgumentList.Add("out=$(journalctl -n 60 --no-pager -q 2>/dev/null); [ -n \"$out\" ] || out=$(tail -n 60 /var/log/syslog 2>/dev/null); [ -n \"$out\" ] || out=$(dmesg 2>/dev/null | tail -n 60); printf '%s\\n' \"$out\"");
                var (exited, _, outp, _) = RunProcessCapture(psi, QueryMs);
                return exited ? outp.Trim() : "";
            }
            catch { return ""; }
        }

        private static readonly System.Threading.SemaphoreSlim _themeSyncLock = new(1, 1);
        private static readonly object _themeSyncStateLock = new();
        private static bool _themeSyncPending;
        private static string? _themeSyncPendingDistro;

        public static void SyncThemeToWsl(string? distro = null)
        {
            lock (_themeSyncStateLock)
            {
                // If any coalesced request targets all distros (null), keep null so none are skipped.
                if (!_themeSyncPending) _themeSyncPendingDistro = distro;
                else if (distro == null || !string.Equals(_themeSyncPendingDistro, distro, StringComparison.OrdinalIgnoreCase))
                    _themeSyncPendingDistro = null;
                _themeSyncPending = true;
            }
            DrainThemeSync();
        }

        private static void DrainThemeSync()
        {
            if (!_themeSyncLock.Wait(0)) return;
            try
            {
                while (true)
                {
                    string? runDistro;
                    lock (_themeSyncStateLock)
                    {
                        if (!_themeSyncPending) break;
                        _themeSyncPending = false;
                        runDistro = _themeSyncPendingDistro;
                        _themeSyncPendingDistro = null;
                    }

                    // Use pure value-type Color calculations (thread-safe across background Task.Run
                    // and accurate for gradient/picture-blended/Light/Pastel/Classic Retro themes too).
                    var bgCol = ThemeEngine.GetEffectiveBackgroundColor();
                    bool isLight = ThemeEngine.IsClassicRetroMode
                        ? !ThemeEngine.IsClassicRetroDark
                        : (ThemeEngine.RelativeLuminance(bgCol) > 0.34);
                    string mode = isLight ? "light" : "dark";
                    string bgHex = $"#{bgCol.R:X2}{bgCol.G:X2}{bgCol.B:X2}";
                    string fgHex = isLight ? "#000000" : "#FFFFFF";
                    var accCol = ThemeEngine.IsClassicRetroMode
                        ? System.Windows.Media.Color.FromRgb(0x74, 0xB9, 0xDA)
                        : ThemeEngine.ParseColor(ThemeEngine.AccentHex);
                    string accentHex = $"#{accCol.R:X2}{accCol.G:X2}{accCol.B:X2}";

                    var targets = new List<string>();
                    if (!string.IsNullOrWhiteSpace(runDistro))
                        targets.Add(runDistro);
                    else
                    {
                        targets.AddRange(GetRunningDistros());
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
                        RunProcessCapture(psi, 20000);
                    }
                }
            }
            catch { }
            finally
            {
                _themeSyncLock.Release();
                bool retry;
                lock (_themeSyncStateLock) retry = _themeSyncPending;
                if (retry) _ = System.Threading.Tasks.Task.Run(DrainThemeSync);
            }
        }

        /// <summary>Executes a smartde-wsl-connector subcommand using ArgumentList (no shell injection).</summary>
        public static (bool Ok, string Output, string Error) RunConnectorCommand(string distro, int timeoutMs = 8000, params string[] args)
            => RunConnector(distro, false, timeoutMs, args);

        private static (bool Ok, string Output, string Error) RunConnector(string distro, bool asRoot, int timeoutMs, params string[] args)
        {
            if (string.IsNullOrWhiteSpace(distro) || args == null || args.Length == 0)
                return (false, "", "Invalid distro or arguments.");
            try
            {
                var psi = WslExec(distro, asRoot, new[] { "smartde-wsl-connector" }.Concat(args).ToArray());
                timeoutMs = Math.Max(timeoutMs, QueryMs);
                var (exited, exitCode, stdout, stderr) = RunProcessCapture(psi, timeoutMs);
                if (!exited) return (false, stdout, $"Timed out after {timeoutMs / 1000} seconds.");
                if (exitCode == 0) return (true, stdout, stderr);
                string err = WslError(stdout, stderr, $"Exited with code {exitCode}.");
                if (err.Contains("smartde-wsl-connector") && (err.Contains("No such file") || err.Contains("not found")))
                    err = "The connector is not installed in this distro. Click Upgrade Connector to install it.";
                return (false, stdout, err);
            }
            catch (Exception ex)
            {
                return (false, "", ex.Message);
            }
        }

        public const string BundledConnectorVersion = ConnectorVersion;

        public static string GetConnectorVersion(string distro)
        {
            var (ok, output, _) = RunConnectorCommand(distro, 3500, "--version");
            return ok ? output.Trim() : "";
        }

        public static bool IsConnectorOutdated(string distro)
        {
            string installed = GetConnectorVersion(distro);
            if (string.IsNullOrWhiteSpace(installed)) return false;
            if (Version.TryParse(installed, out var iv) && Version.TryParse(BundledConnectorVersion, out var bv))
                return iv < bv;
            return !installed.Equals(BundledConnectorVersion, StringComparison.OrdinalIgnoreCase);
        }

        public static (bool Ok, string Json, string Error) GetConnectorDoctorJson(string distro)
            => RunConnectorCommand(distro, 15000, "doctor");

        public static (bool Ok, string Json, string Error) RepairConnectorDoctor(string distro)
            => RunConnectorCommand(distro, 20000, "doctor-repair");

        public static (bool Ok, string Json, string Error) GetConnectorCapabilitiesJson(string distro)
            => RunConnectorCommand(distro, 5000, "capabilities");

        public static (bool Ok, string Output, string Error) SyncAppearanceToWsl(string distro, string layout, int scale)
            => RunConnectorCommand(distro, 8000, "sync-appearance", "--layout", layout ?? "", "--scale", Math.Clamp(scale, 1, 4).ToString());

        public static (bool Ok, string Output, string Error) ReadLinuxClipboard(string distro)
            => RunConnectorCommand(distro, 5000, "clipboard", "get");

        public static (bool Ok, string Output, string Error) WriteLinuxClipboard(string distro, string text)
        {
            if (string.IsNullOrWhiteSpace(distro)) return (false, "", "Invalid distro.");
            try
            {
                var psi = WslExec(distro, false, "smartde-wsl-connector", "clipboard", "set");
                psi.RedirectStandardInput = true;
                var (exited, exitCode, stdout, stderr) = RunProcessCapture(psi, Math.Max(5000, QueryMs), text ?? "", appendStdinNewline: false);
                if (!exited) return (false, stdout, "Timed out writing the Linux clipboard.");
                if (exitCode == 0) return (true, stdout, stderr);
                return (false, stdout, WslError(stdout, stderr, $"Exited with code {exitCode}."));
            }
            catch (Exception ex) { return (false, "", ex.Message); }
        }

        public static (bool Ok, string Json, string Error) FollowConnectorLogs(string distro, string unit = "", int lines = 40)
            => GetConnectorLogsJson(distro, unit, lines);

        public static string DistroUncRoot(string distro)
            => string.IsNullOrWhiteSpace(distro) ? "" : @"\\wsl.localhost\" + distro.Trim();

        public static (bool Ok, string Message) RevealDistroPath(string distro, string linuxPath = "/")
        {
            string root = DistroUncRoot(distro);
            if (root.Length == 0) return (false, "Select a WSL distribution first.");
            string rel = (linuxPath ?? "/").Replace('/', '\\').TrimStart('\\');
            string win = string.IsNullOrEmpty(rel) ? root + "\\" : Path.Combine(root, rel);
            try
            {
                if (!Directory.Exists(win) && !File.Exists(win)) return (false, $"Path not found: {win}");
                Win32ShellService.Launch(Directory.Exists(win) ? win : Path.GetDirectoryName(win) ?? win);
                return (true, win);
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        public static (bool Ok, string Message) CopyDroppedFilesToDistro(string distro, IEnumerable<string> paths)
        {
            string root = DistroUncRoot(distro);
            if (root.Length == 0) return (false, "Select a WSL distribution first.");
            string dest = Path.Combine(root, "tmp", "smartde-drop");
            try
            {
                Directory.CreateDirectory(dest);
                int copied = 0;
                foreach (var path in paths)
                {
                    if (string.IsNullOrWhiteSpace(path)) continue;
                    string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.IsNullOrEmpty(name) || name is "." or "..") continue;
                    string target = Path.Combine(dest, name);
                    if (Directory.Exists(path))
                    {
                        CopyDirectory(path, target);
                        copied++;
                    }
                    else if (File.Exists(path))
                    {
                        File.Copy(path, target, overwrite: true);
                        copied++;
                    }
                }
                if (copied == 0) return (false, "No files were dropped.");
                Win32ShellService.Launch(dest);
                return (true, $"Copied {copied} item(s) to {dest}");
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        private static void CopyDirectory(string source, string dest)
        {
            Directory.CreateDirectory(dest);
            foreach (var file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), overwrite: true);
            foreach (var dir in Directory.GetDirectories(source))
                CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)));
        }

        public static string KeyboardLayoutFromShortCode(string? shortCode) => (shortCode ?? "").ToUpperInvariant() switch
        {
            "DEU" => "de", "FRA" => "fr", "SPA" => "es", "ITA" => "it", "POR" => "pt",
            "NLD" => "nl", "POL" => "pl", "RUS" => "ru", "UKR" => "uk", "TUR" => "tr",
            "SWE" => "se", "NOR" => "no", "DAN" => "dk", "FIN" => "fi", "CES" => "cz",
            "HUN" => "hu", "RON" => "ro", "ELL" => "gr", "JPN" => "jp", "KOR" => "kr",
            "ZHO" => "cn", "ARA" => "ara", "HEB" => "il", _ => "us",
        };

        private static string BackupStampPath => Path.Combine(ConfigService.SettingsDirectory, "wsl_backups.json");

        private static void RememberDistroBackup(string distro)
        {
            try
            {
                var map = ReadBackupStamps();
                map[distro] = DateTime.UtcNow;
                File.WriteAllText(BackupStampPath, System.Text.Json.JsonSerializer.Serialize(map));
            }
            catch { }
        }

        internal static Dictionary<string, DateTime> ReadBackupStamps()
        {
            try
            {
                if (!File.Exists(BackupStampPath)) return new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(BackupStampPath))
                    ?? new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            }
            catch { return new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase); }
        }

        public static bool IsLocalPortOpen(int port)
        {
            if (port is < 1 or > 65535) return false;
            try
            {
                // Probe off the caller thread so a UI click cannot deadlock on ConnectAsync's captured context,
                // and observe the connect so a timed-out attempt cannot surface later as an unobserved socket abort.
                return System.Threading.Tasks.Task.Run(async () =>
                {
                    using var client = new System.Net.Sockets.TcpClient();
                    using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                    try
                    {
                        await client.ConnectAsync(System.Net.IPAddress.Loopback, port, cts.Token).ConfigureAwait(false);
                        return client.Connected;
                    }
                    catch { return false; }
                }).GetAwaiter().GetResult();
            }
            catch { return false; }
        }

        public static (bool Ok, string Json, string Error) GetConnectorMetricsJson(string distro)
            => RunConnectorCommand(distro, 4000, "metrics");

        public static (bool Ok, string Json, string Error) GetConnectorPortsJson(string distro)
            => RunConnector(distro, true, 10000, "ports");

        public static (bool Ok, string Json, string Error) GetConnectorServicesJson(string distro)
            => RunConnectorCommand(distro, 5000, "services");

        public static (bool Ok, string Output, string Error) ControlConnectorService(string distro, string action, string unit)
            => RunConnector(distro, true, 30000, "service-ctl", action, unit);

        public static (bool Ok, string Json, string Error) GetConnectorEnvCheckJson(string distro)
            => RunConnectorCommand(distro, 20000, "env-check");

        public static (bool Ok, string Json, string Error) GetConnectorUpdatesJson(string distro)
            => RunConnectorCommand(distro, 60000, "updates");

        public static (bool Ok, string Json, string Error) RunConnectorClean(string distro, bool dryRun = true)
            => dryRun
                ? RunConnector(distro, true, 15000, "clean", "--dry-run")
                : RunConnector(distro, true, 120000, "clean");

        public static (bool Ok, string Json, string Error) GetConnectorGpuInfoJson(string distro)
            => RunConnectorCommand(distro, 15000, "gpu-info");

        public static (bool Ok, string Json, string Error) GetConnectorBackupInfoJson(string distro)
            => RunConnectorCommand(distro, 30000, "backup-info");

        public static (bool Ok, string Json, string Error) GetConnectorLogsJson(string distro, string unit = "", int lines = 50)
            => RunConnector(distro, true, 12000, "logs", unit ?? "", Math.Clamp(lines, 1, 500).ToString());

        public static (bool Ok, string Json, string Error) ResolveConnectorIconJson(string distro, string iconName)
            => RunConnectorCommand(distro, 5000, "resolve-icon", iconName);

        public static (bool Ok, string Json, string Error) GetConnectorExposeJson(string distro, int port)
            => RunConnectorCommand(distro, 5000, "expose", Math.Clamp(port, 1, 65535).ToString());

        public static (bool Ok, string Json, string Error) GetConnectorAudioJson(string distro)
            => RunConnectorCommand(distro, 4000, "audio", "status");

        public static (bool Ok, string Output, string Error) SetConnectorAudioVolume(string distro, int percent)
            => RunConnectorCommand(distro, 4000, "audio", "set-volume", Math.Clamp(percent, 0, 150).ToString());

        public static (bool Ok, string Output, string Error) ToggleConnectorAudioMute(string distro)
            => RunConnectorCommand(distro, 4000, "audio", "mute");

        public static (bool Ok, string Output, string Error) SyncFontsToWsl(string distro, int dpi, string bodyFont = "Segoe UI", string monoFont = "Cascadia Code")
            => RunConnectorCommand(distro, 6000, "sync-fonts", Math.Clamp(dpi, 72, 384).ToString(), bodyFont, monoFont);

        public static (bool Ok, string Output, string Error) SyncGitToWsl(string distro, string name = "", string email = "")
        {
            if (string.IsNullOrWhiteSpace(name)) name = ReadWindowsGitConfig("user.name");
            if (string.IsNullOrWhiteSpace(email)) email = ReadWindowsGitConfig("user.email");
            return RunConnectorCommand(distro, 15000, "sync-git", name, email);
        }

        private static string ReadWindowsGitConfig(string key)
        {
            try
            {
                var psi = new ProcessStartInfo("git.exe")
                {
                    RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                foreach (var a in new[] { "config", "--global", "--get", key }) psi.ArgumentList.Add(a);
                var (exited, code, stdout, _) = RunProcessCapture(psi, 5000);
                return exited && code == 0 ? stdout.Trim() : "";
            }
            catch { return ""; }
        }

        public static (bool Ok, string Output, string Error) InstallConnectorHandlers(string distro)
            => RunConnectorCommand(distro, 6000, "install-handlers");

        /// <summary>Queries the connector's local command endpoint (falling back cleanly to
        /// direct invocation when the Unix socket daemon is not running).</summary>
        public static (bool Ok, string Json, string Error) QueryConnectorFast(string distro, string command)
        {
            if (string.IsNullOrWhiteSpace(distro) || string.IsNullOrWhiteSpace(command))
                return (false, "", "Invalid distro or command.");
            var queried = RunConnectorCommand(distro, 4500, "query", command);
            if (queried.Ok) return queried;
            return RunConnectorCommand(distro, 4500, command);
        }
    }
}
