using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Shell Compatibility layer — RETIRED in 19.8.4.
    ///
    /// History: in 19.8.1–19.8.3 this service ran while Smart DE replaced
    /// the Windows shell: it activated the Windows experience hosts, kept
    /// a windowless "Explorer companion" resident, and processed the
    /// Run/RunOnce keys + Startup folders at sign-in. Shell replacement
    /// proved too glitchy on real hardware, and in 19.8.4 the feature was
    /// removed completely at the user's direction: Smart DE now ALWAYS
    /// runs alongside the Windows shell, never instead of it.
    ///
    /// What remains of this class, and why:
    ///   • <see cref="Start"/> performs the one-time SAFETY RESTORE (see
    ///     PerformStartupSafetyRestore): if an older version registered
    ///     Smart DE as the Winlogon shell, the registry value is put
    ///     back to explorer.exe and the legacy config flags are cleared,
    ///     so installing this build can never strand a machine without
    ///     a shell.
    ///   • The shell-mode behaviours are all DISABLED:
    ///     IsShellModeActive() always returns false, the experience-host
    ///     launcher / Explorer companion / startup-item processor are
    ///     inert no-ops (kept only so existing call sites compile and
    ///     log honestly), and the watchdog timer is never created.
    ///     Explorer is not auto-started for regular launches. The explicit
    ///     surface-replacement setting may ensure its desktop shell exists.
    ///   • The detection helpers (DetectShellMode,
    ///     RegistryShellPointsAtSmartDe, ExtractShellExeCandidate) are
    ///     kept: the safety restore uses them, and they remain useful
    ///     diagnostics in app.log.
    /// </summary>
    public static class ShellCompatService
    {
        // ---------------------------------------------------------------
        // Logging (same app.log the rest of the app uses)
        // ---------------------------------------------------------------

        private static void Log(string message)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "app.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ShellCompat: {message}{Environment.NewLine}");
            }
            catch { }
        }

        // ---------------------------------------------------------------
        // Shell-mode detection
        // ---------------------------------------------------------------

        /// <summary>Shell mode was REMOVED in 19.8.4 — this always
        /// returns false now. Every caller (launch fallbacks, Settings
        /// activation, the window guard's rules, …) therefore always
        /// takes its normal-mode path, which is the intent: Smart DE
        /// runs alongside the Windows shell, never instead of it. The
        /// real detection (<see cref="DetectShellMode"/>) survives only
        /// as a diagnostic for the startup safety restore.</summary>
        public static bool IsShellModeActive() => false;

        /// <summary>Runs the full shell-mode detection and reports WHICH
        /// source fired — or, when none did, a summary of everything that
        /// was checked, including the raw Winlogon values. Start() logs
        /// the outcome unmissably, so one app.log settles whether the
        /// compatibility layer was even running on a given machine.
        ///
        /// Sources, in order (19.8.4 — detection hardened after the
        /// "Class not registered" reports survived three fix passes; the
        /// old code trusted the settings flag and a HKCU-only registry
        /// check with a file-name substring match):
        ///   1. DesktopConfig.ShellReplacementEnabled — the explicit flag
        ///      the (now removed) shell toggle used to write.
        ///      Authoritative while it lasted.
        ///   2. DesktopConfig.RunAsWindowsShellService (the older flag).
        ///   3. App.LaunchedByService (watchdog service launch).
        ///   4. The Winlogon "Shell" value in HKCU, then HKLM (HKLM
        ///      overrides HKCU for Winlogon, and other tools write
        ///      there) — matched flexibly: the exe candidate is
        ///      extracted from quoted / unquoted-with-arguments values
        ///      and compared by full path AND by file name.</summary>
        public static bool DetectShellMode(out string source)
        {
            string hkcuRaw = "(not read)";
            string hklmRaw = "(not read)";
            try
            {
                if (ConfigService.Current.ShellReplacementEnabled)
                {
                    source = "DesktopConfig.ShellReplacementEnabled (written by the shell toggle itself)";
                    return true;
                }
                if (ConfigService.Current.RunAsWindowsShellService)
                {
                    source = "DesktopConfig.RunAsWindowsShellService";
                    return true;
                }
                if (App.LaunchedByService)
                {
                    source = "watchdog service launch (--from-service)";
                    return true;
                }
                if (RegistryShellPointsAtSmartDe(Registry.CurrentUser, out hkcuRaw))
                {
                    source = $"HKCU Winlogon Shell = '{hkcuRaw}'";
                    return true;
                }
                if (RegistryShellPointsAtSmartDe(Registry.LocalMachine, out hklmRaw))
                {
                    source = $"HKLM Winlogon Shell = '{hklmRaw}'";
                    return true;
                }
                source = $"no source fired (ShellReplacementEnabled=false, RunAsWindowsShellService=false, " +
                         $"LaunchedByService=false, HKCU Shell='{hkcuRaw}', HKLM Shell='{hklmRaw}')";
                return false;
            }
            catch (Exception ex)
            {
                source = $"detection failed: {ex.Message}";
                return false;
            }
        }

        private const string WinlogonKeyPath = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";

        /// <summary>Reads the Winlogon "Shell" value from one hive and
        /// decides whether it points at this exe. The raw value is
        /// returned (for the detection log line) even when it doesn't
        /// match. Matching is deliberately flexible: the candidate exe
        /// is extracted from the value first, then compared by full path
        /// and by file name against Environment.ProcessPath.</summary>
        private static bool RegistryShellPointsAtSmartDe(RegistryKey root, out string rawValue)
        {
            rawValue = "(absent)";
            try
            {
                using var key = root.OpenSubKey(WinlogonKeyPath);
                if (key?.GetValue("Shell") is not string shell || string.IsNullOrWhiteSpace(shell))
                    return false;
                rawValue = shell;

                string ownPath = Environment.ProcessPath ?? "";
                string ownName = Path.GetFileName(ownPath.Length > 0 ? ownPath : "GrouvyaDesktop.exe");
                string candidate = ExtractShellExeCandidate(shell);
                if (candidate.Length == 0) return false;
                if (ownPath.Length > 0 &&
                    candidate.Equals(ownPath, StringComparison.OrdinalIgnoreCase)) return true;
                return Path.GetFileName(candidate).Equals(ownName, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>Extracts the exe path from a Winlogon Shell value:
        /// "\"C:\…\app.exe\"" (quoted, what SetWindowsShellServiceMode
        /// writes), "C:\…\app.exe /argument" (unquoted with arguments —
        /// cut at the end of the .exe extension), or a bare path/name.</summary>
        private static string ExtractShellExeCandidate(string shellValue)
        {
            string s = shellValue.Trim();
            if (s.Length == 0) return "";
            if (s[0] == '"')
            {
                int close = s.IndexOf('"', 1);
                return close > 1 ? s.Substring(1, close - 1) : s.Trim('"');
            }
            int exeEnd = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exeEnd >= 0) return s.Substring(0, exeEnd + 4).Trim();
            int space = s.IndexOf(' ');
            return (space > 0 ? s.Substring(0, space) : s).Trim();
        }

        // ---------------------------------------------------------------
        // Packaged-app activation — centralised in PackagedAppActivator
        // (19.8.2). The activation manager used to be created right here,
        // on whatever thread called in — and the background callers of this
        // service (Task.Run start sequence, watchdog Timer) run on MTA
        // thread-pool threads, where creating the COM class can itself
        // fail with 0x80040154 / apartment errors. PackagedAppActivator
        // always activates on a dedicated STA thread and owns the
        // Explorer-companion retry + CreateProcess fallback chain.
        // ---------------------------------------------------------------

        /// <summary>Activates a packaged app by AppUserModelID through
        /// PackagedAppActivator. Returns true when a launch was started
        /// without an immediate error.</summary>
        public static bool ActivatePackage(string appUserModelId)
        {
            if (string.IsNullOrWhiteSpace(appUserModelId)) return false;
            var result = PackagedAppActivator.Activate(appUserModelId, null);
            if (result.Success) return true;
            Log($"ActivatePackage('{appUserModelId}') failed with HRESULT 0x{result.HResult:X8}.");
            return false;
        }

        // ---------------------------------------------------------------
        // Experience hosts
        // ---------------------------------------------------------------

        private sealed class ExperienceHost
        {
            public required string Key;
            public required string[] ProcessNames;
            public required string[] Aumids;
        }

        /// <summary>The Windows experience hosts explorer normally keeps
        /// alive. AUMIDs are the well-known package identities; hosts whose
        /// AUMID differs between Windows 10/11 list every known candidate —
        /// each activation is guarded, so a wrong candidate is just a log
        /// line, never a crash.</summary>
        private static readonly ExperienceHost[] Hosts =
        {
            // Hosts the WiFi / network / quick-settings flyouts and most
            // packaged-app activation UI.
            new ExperienceHost
            {
                Key = "ShellExperienceHost",
                ProcessNames = new[] { "ShellExperienceHost" },
                Aumids = new[] { "Microsoft.Windows.ShellExperienceHost_cw5n1h2txyewy!App" }
            },
            // Start menu experience (also part of packaged-app activation).
            new ExperienceHost
            {
                Key = "StartMenuExperienceHost",
                ProcessNames = new[] { "StartMenuExperienceHost" },
                Aumids = new[] { "Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy!App" }
            },
            // Search: Windows 11 ships SearchHost.exe inside the CBS client
            // package; Windows 10 used the Microsoft.Windows.Search package
            // (SearchApp/SearchUI). Process names cover all three.
            new ExperienceHost
            {
                Key = "SearchHost",
                ProcessNames = new[] { "SearchHost", "SearchApp", "SearchUI" },
                Aumids = new[]
                {
                    "MicrosoftWindows.Client.CBS_cw5n1h2txyewy!SearchHost",
                    "Microsoft.Windows.Search_cw5n1h2txyewy!SearchUI",
                    "Microsoft.Windows.Search_cw5n1h2txyewy!SearchApp"
                }
            },
            // Touch keyboard / emoji panel / clipboard-history UI host.
            new ExperienceHost
            {
                Key = "TextInputHost",
                ProcessNames = new[] { "TextInputHost" },
                Aumids = new[] { "MicrosoftWindows.Client.CBS_cw5n1h2txyewy!TextInputHost" }
            },
        };

        private static bool IsProcessRunning(string processName)
        {
            try
            {
                var procs = Process.GetProcessesByName(processName);
                foreach (var p in procs) p.Dispose();
                return procs.Length > 0;
            }
            catch { return false; }
        }

        private static bool IsHostRunning(ExperienceHost host) =>
            host.ProcessNames.Any(IsProcessRunning);

        /// <summary>RETIRED in 19.8.4 (shell mode removed): never
        /// launches anything. Kept as an inert no-op so existing call
        /// sites compile; IsShellModeActive() is always false now, so
        /// the early return below is unconditional. Explorer starts the
        /// experience hosts itself, as part of being the shell.</summary>
        public static void EnsureExperienceHostsRunning()
        {
            if (!IsShellModeActive()) return;
            foreach (var host in Hosts)
            {
                try
                {
                    if (IsHostRunning(host)) continue;
                    if (!CanLaunch(host.Key)) continue;
                    RecordLaunch(host.Key);
                    bool ok = false;
                    foreach (string aumid in host.Aumids)
                    {
                        if (ActivatePackage(aumid)) { ok = true; break; }
                    }
                    if (!ok)
                        Log($"experience host '{host.Key}' could not be activated with any known AUMID (it may not exist on this Windows build).");
                }
                catch (Exception ex)
                {
                    Log($"experience host '{host.Key}' launch failed: {ex.Message}");
                }
            }
        }

        // ---------------------------------------------------------------
        // Relaunch rate limiting (shared by hosts + Explorer companion)
        // ---------------------------------------------------------------

        private sealed class LaunchTrack
        {
            public int Count;
            public DateTime WindowStartUtc = DateTime.UtcNow;
        }

        private static readonly Dictionary<string, LaunchTrack> _launchTracks = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object _launchTrackLock = new();
        private const int MaxLaunchesPerWindow = 5;
        private static readonly TimeSpan LaunchWindow = TimeSpan.FromMinutes(10);

        private static bool CanLaunch(string key)
        {
            lock (_launchTrackLock)
            {
                if (!_launchTracks.TryGetValue(key, out var track)) return true;
                if (DateTime.UtcNow - track.WindowStartUtc > LaunchWindow) return true;
                if (track.Count < MaxLaunchesPerWindow) return true;
                Log($"'{key}' was already relaunched {track.Count} times in the last {(int)LaunchWindow.TotalMinutes} minutes — leaving it alone for now.");
                return false;
            }
        }

        private static void RecordLaunch(string key)
        {
            lock (_launchTrackLock)
            {
                if (!_launchTracks.TryGetValue(key, out var track) ||
                    DateTime.UtcNow - track.WindowStartUtc > LaunchWindow)
                {
                    _launchTracks[key] = new LaunchTrack { Count = 1, WindowStartUtc = DateTime.UtcNow };
                }
                else
                {
                    track.Count++;
                }
            }
        }

        // ---------------------------------------------------------------
        // Explorer companion — RETIRED in 19.8.4
        // ---------------------------------------------------------------

        private static bool _companionRetirementLogged;

        /// <summary>RETIRED in 19.8.4: the Explorer companion (an
        /// auto-started, windowless explorer.exe that Smart DE kept
        /// resident while it was the shell) no longer exists. Explorer
        /// is NEVER auto-started by Smart DE anymore — it starts when
        /// Windows or the user starts it, and the on-demand File
        /// Explorer entries (Start Menu system apps, desktop menu) open
        /// it through the normal, user-clicked launch path. This method
        /// remains only as an inert no-op so the launch code that used
        /// to call it compiles unchanged; it logs once so app.log is
        /// honest about the companion being gone. The 19.8.1–19.8.3
        /// companion start (factory /factory,{…} -Embedding route, the
        /// plain-launch fallback and the folder-window closing
        /// machinery) and the Shell.Application folder-open broker that
        /// depended on it were deleted with it.</summary>
        public static void StartExplorerCompanionIfNeeded()
        {
            if (_companionRetirementLogged) return;
            _companionRetirementLogged = true;
            Log("Explorer companion is retired (19.8.4) — Smart DE never auto-starts explorer.exe.");
        }

        // ---------------------------------------------------------------
        // Startup items (what explorer runs at sign-in)
        // ---------------------------------------------------------------

        private static bool _startupItemsProcessed;

        /// <summary>RETIRED in 19.8.4 (shell mode removed): never
        /// processes anything — IsShellModeActive() is always false, so
        /// the guard below returns immediately. Explorer processes the
        /// startup items itself again. Kept only so the historical call
        /// sites compile.
        ///
        /// Processes the Run / RunOnce registry keys and the
        /// Startup folders exactly once, the way explorer does at sign-in.
        /// Shell mode + setting only; every item is individually guarded
        /// and logged. RunOnce values are deleted per Windows semantics
        /// (before the command runs, or after it when the name carries the
        /// '!' prefix); a leading '*' (safe-mode marker) is stripped.
        /// Entries that would start explorer.exe itself or Smart DE are
        /// skipped — the shell is already running.</summary>
        public static void ProcessStartupItems()
        {
            if (_startupItemsProcessed) return;
            _startupItemsProcessed = true;

            if (!IsShellModeActive()) return;
            if (!ConfigService.Current.ProcessStartupItems)
            {
                Log("startup items skipped (setting is off).");
                return;
            }

            Log("processing startup items (Run / RunOnce keys + Startup folders)…");
            try
            {
                ProcessRunKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKCU Run", isRunOnce: false);
                ProcessRunKey(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKLM Run", isRunOnce: false);
                ProcessRunKey(Registry.LocalMachine, @"Software\Wow6432Node\Microsoft\Windows\CurrentVersion\Run", "HKLM Run (32-bit)", isRunOnce: false);
                ProcessRunKey(Registry.CurrentUser, @"Software\Wow6432Node\Microsoft\Windows\CurrentVersion\Run", "HKCU Run (32-bit)", isRunOnce: false);

                ProcessRunKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", "HKCU RunOnce", isRunOnce: true);
                ProcessRunKey(Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", "HKLM RunOnce", isRunOnce: true);
                ProcessRunKey(Registry.LocalMachine, @"Software\Wow6432Node\Microsoft\Windows\CurrentVersion\RunOnce", "HKLM RunOnce (32-bit)", isRunOnce: true);

                ProcessStartupFolder(Environment.SpecialFolder.Startup, "Startup folder (user)");
                ProcessStartupFolder(Environment.SpecialFolder.CommonStartup, "Startup folder (common)");
            }
            catch (Exception ex)
            {
                Log($"startup items processing failed: {ex.Message}");
            }
            Log("startup items done.");
        }

        private static void ProcessRunKey(RegistryKey root, string subPath, string sourceLabel, bool isRunOnce)
        {
            try
            {
                using var key = root.OpenSubKey(subPath, writable: isRunOnce);
                if (key == null) return;

                foreach (string valueName in key.GetValueNames())
                {
                    try
                    {
                        if (string.IsNullOrWhiteSpace(valueName)) continue; // (Default) value
                        if (key.GetValue(valueName) is not string command || string.IsNullOrWhiteSpace(command))
                            continue;

                        string name = valueName;
                        bool deleteAfterRun = false;
                        if (isRunOnce)
                        {
                            if (name.StartsWith("*")) name = name.Substring(1);      // safe-mode marker
                            if (name.StartsWith("!")) { deleteAfterRun = true; name = name.Substring(1); }
                            if (!deleteAfterRun)
                            {
                                // Standard RunOnce semantics: the value is
                                // removed BEFORE the command runs.
                                try { key.DeleteValue(valueName, throwOnMissingValue: false); }
                                catch (Exception ex) { Log($"RunOnce '{valueName}' ({sourceLabel}): could not delete value: {ex.Message}"); }
                            }
                        }

                        LaunchStartupCommand(command, $"{sourceLabel}: {name}");

                        if (isRunOnce && deleteAfterRun)
                        {
                            try { key.DeleteValue(valueName, throwOnMissingValue: false); }
                            catch { }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log($"startup item '{valueName}' ({sourceLabel}) failed: {ex.Message}");
                    }
                    Thread.Sleep(100); // small stagger, like a real sign-in
                }
            }
            catch (Exception ex)
            {
                Log($"reading {sourceLabel} failed: {ex.Message}");
            }
        }

        private static void ProcessStartupFolder(Environment.SpecialFolder folder, string sourceLabel)
        {
            try
            {
                string path = Environment.GetFolderPath(folder);
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;

                foreach (string file in Directory.GetFiles(path))
                {
                    try
                    {
                        string ext = Path.GetExtension(file);
                        if (ext.Equals(".ini", StringComparison.OrdinalIgnoreCase)) continue; // desktop.ini

                        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                        {
                            var (target, args) = IconHelper.ResolveShortcut(file);
                            if (string.IsNullOrWhiteSpace(target))
                            {
                                Log($"startup shortcut '{Path.GetFileName(file)}' ({sourceLabel}) has no resolvable target — skipped.");
                                continue;
                            }
                            if (IsShellExecutable(target)) continue;
                            Log($"startup item '{Path.GetFileName(file)}' ({sourceLabel}) → {target} {args}");
                            Win32ShellService.Launch(target, args);
                        }
                        else if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                                 ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
                                 ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
                                 ext.Equals(".com", StringComparison.OrdinalIgnoreCase) ||
                                 ext.Equals(".vbs", StringComparison.OrdinalIgnoreCase) ||
                                 ext.Equals(".js", StringComparison.OrdinalIgnoreCase) ||
                                 ext.Equals(".msc", StringComparison.OrdinalIgnoreCase))
                        {
                            if (IsShellExecutable(file)) continue;
                            Log($"startup item '{Path.GetFileName(file)}' ({sourceLabel}) → {file}");
                            Win32ShellService.Launch(file);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log($"startup folder item '{Path.GetFileName(file)}' ({sourceLabel}) failed: {ex.Message}");
                    }
                    Thread.Sleep(100);
                }
            }
            catch (Exception ex)
            {
                Log($"reading {sourceLabel} failed: {ex.Message}");
            }
        }

        /// <summary>True for explorer.exe and for Smart DE itself — neither
        /// may be (re)started as a "startup item".</summary>
        private static bool IsShellExecutable(string path)
        {
            try
            {
                string file = Path.GetFileName(path);
                if (file.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) return true;
                string own = Path.GetFileName(Environment.ProcessPath ?? "");
                return own.Length > 0 && file.Equals(own, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static void LaunchStartupCommand(string command, string label)
        {
            var (exe, args) = ParseCommandLine(command);
            if (string.IsNullOrWhiteSpace(exe))
            {
                Log($"startup item '{label}' has an unparseable command '{command}' — skipped.");
                return;
            }
            if (IsShellExecutable(exe))
            {
                Log($"startup item '{label}' targets the shell itself ({exe}) — skipped.");
                return;
            }
            Log($"startup item '{label}' → {exe} {args}");
            Win32ShellService.Launch(exe, args);
        }

        /// <summary>Splits a registry command line into exe + arguments:
        /// environment variables are expanded, a quoted exe path wins,
        /// otherwise the longest existing-file prefix is used (falling back
        /// to the first token).</summary>
        private static (string Exe, string Args) ParseCommandLine(string command)
        {
            string expanded = Environment.ExpandEnvironmentVariables(command.Trim());
            if (expanded.Length == 0) return ("", "");

            if (expanded[0] == '"')
            {
                int close = expanded.IndexOf('"', 1);
                if (close > 1)
                    return (expanded.Substring(1, close - 1), expanded.Substring(close + 1).Trim());
            }

            // Unquoted: try progressively longer prefixes ("C:\Program
            // Files\App\app.exe /flag" → the exe contains spaces).
            string[] parts = expanded.Split(' ');
            for (int take = parts.Length; take >= 1; take--)
            {
                string candidate = string.Join(" ", parts.Take(take));
                if (File.Exists(candidate))
                    return (candidate, string.Join(" ", parts.Skip(take)).Trim());
            }
            return (parts[0], string.Join(" ", parts.Skip(1)).Trim());
        }

        // ---------------------------------------------------------------
        // Lifecycle — safety restore only (19.8.4)
        // ---------------------------------------------------------------

        private static bool _started;

        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        /// <summary>
        /// Keeps the native Windows desktop shell available for the
        /// additive integration mode. This does not change Winlogon or
        /// replace Explorer; it only starts Explorer if Windows has no
        /// desktop shell window in the current session.
        /// </summary>
        public static void EnsureWindowsShellAvailable()
        {
            try
            {
                if (GetShellWindow() != IntPtr.Zero)
                {
                    Log("Windows shell integration: Explorer desktop shell is already available.");
                    return;
                }

                string explorer = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                if (!File.Exists(explorer))
                {
                    Log($"Windows shell integration: explorer.exe not found at '{explorer}'.");
                    return;
                }

                // Explorer is often still starting at sign-in; a second launch would open a stray folder window.
                if (DateTime.UtcNow - _explorerStartedUtc < TimeSpan.FromSeconds(30) || IsExplorerInThisSession())
                {
                    Log("Windows shell integration: Explorer is already starting in this session.");
                    return;
                }
                _explorerStartedUtc = DateTime.UtcNow;
                using var started = Process.Start(new ProcessStartInfo(explorer)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(explorer) ?? Environment.SystemDirectory
                });
                Log("Windows shell integration: started Explorer to keep native Windows shell features available.");
            }
            catch (Exception ex)
            {
                Log($"Windows shell integration: could not ensure Explorer is available: {ex.Message}");
            }
        }

        private static DateTime _explorerStartedUtc = DateTime.MinValue;

        private static bool IsExplorerInThisSession()
        {
            bool found = false;
            using var self = Process.GetCurrentProcess();
            foreach (var p in Process.GetProcessesByName("explorer"))
                using (p) { try { if (p.SessionId == self.SessionId) found = true; } catch { } }
            return found;
        }

        /// <summary>Called once, early in App.OnStartup (right after the
        /// config loads, and again — as a no-op — at the historical call
        /// site). Since 19.8.4 this does exactly ONE thing: the startup
        /// safety restore below. No watchdog timer is created, no
        /// experience hosts are launched, no Explorer companion is
        /// started, no startup items are processed — shell mode is gone.</summary>
        public static void Start()
        {
            if (_started) return;
            _started = true;

            PerformStartupSafetyRestore();
            Log($"Winlogon shell replacement is disabled; Smart DE taskbar/Start surface replacement is {(ConfigService.Current.UseWindowsShellIntegration ? "enabled" : "disabled")}. Explorer and Windows shell services remain available.");
        }

        /// <summary>Kept for the existing App.CleanupShell call. There is
        /// no watchdog anymore, so this is a no-op.</summary>
        public static void Stop()
        {
        }

        /// <summary>
        /// SAFETY RESTORE (19.8.4) — the critical migration step. Older
        /// versions could register Smart DE as the Winlogon shell; this
        /// build no longer has that feature, so a machine that still
        /// carries the registration must not be stranded without a
        /// shell. On every startup:
        ///   1. HKCU, then HKLM, Winlogon "Shell": if the value
        ///      CONFIDENTLY points at Smart DE (ClassifyShellValue —
        ///      exact path, or file name + corroboration), it is
        ///      restored to "explorer.exe" and the restore is logged
        ///      unmissably. An ambiguous value (same file name, other
        ///      folder, no corroboration) is logged and LEFT ALONE —
        ///      the restore never writes on a guess.
        ///      (HKLM writes need elevation; if one fails, the failure
        ///      is logged with instructions instead of being hidden.)
        ///   2. The legacy config flags (RunAsWindowsShellService,
        ///      ShellReplacementEnabled) are cleared and saved, so every
        ///      remaining shell/service-mode rule in the app (taskbar
        ///      guards, exit behaviour, menu states) is inert from the
        ///      first run of this build on.
        ///   3. If a value WAS restored and no explorer.exe is running
        ///      in this session, this session was booted with Smart DE
        ///      as the shell — explorer.exe is started ONCE so the
        ///      current session gets its Windows shell back immediately
        ///      (it reads the just-restored value and creates the
        ///      taskbar/desktop). This is a one-time rescue tied to the
        ///      restore, NOT an autostart: on any normal startup
        ///      (nothing restored) Smart DE starts nothing.
        ///   4. The watchdog service's presence is logged (it is only
        ///      an autostart mechanism now; it can be removed in
        ///      Settings → Tray &amp; Shell if it is still installed).
        /// Everything is individually guarded — a failure here must
        /// never block the app from starting.
        /// </summary>
        private static void PerformStartupSafetyRestore()
        {
            bool restoredAny = false;
            try
            {
                restoredAny |= TryRestoreShellValue(Registry.CurrentUser, "HKCU");
                restoredAny |= TryRestoreShellValue(Registry.LocalMachine, "HKLM");
            }
            catch (Exception ex)
            {
                Log($"SAFETY RESTORE: registry check failed: {ex.Message}");
            }

            try
            {
                if (ConfigService.Current.RunAsWindowsShellService ||
                    ConfigService.Current.ShellReplacementEnabled)
                {
                    ConfigService.Current.RunAsWindowsShellService = false;
                    ConfigService.Current.ShellReplacementEnabled = false;
                    ConfigService.Save();
                    Log("SAFETY RESTORE: legacy shell-mode config flags (RunAsWindowsShellService / ShellReplacementEnabled) were set — cleared. Smart DE cannot be the shell anymore (feature removed in 19.8.4).");
                }
            }
            catch (Exception ex)
            {
                Log($"SAFETY RESTORE: clearing legacy config flags failed: {ex.Message}");
            }

            if (restoredAny && !IsExplorerInThisSession())
            {
                try
                {
                    string explorer = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    using var _ = Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = false });
                    Log("SAFETY RESTORE: no explorer.exe was running in this session (it booted with Smart DE as the shell), so Explorer was started once to give this session its Windows shell back. This is a one-time rescue, not an autostart.");
                }
                catch (Exception ex)
                {
                    Log($"SAFETY RESTORE: starting Explorer for this session failed: {ex.Message} — sign out and back in; Windows will now boot into Explorer normally.");
                }
            }

            try
            {
                var state = ServiceManager.GetState();
                if (state != SmartDeServiceState.NotInstalled)
                    Log($"Watchdog service 'GrouvyaSmartDE' is present (state: {state}). Since 19.8.4 it is only an autostart mechanism — it sets no shell values. It can be removed in Settings → Tray & Shell.");
            }
            catch { }
        }

        private enum ShellMatch { None, Confident, Ambiguous }

        /// <summary>Classifies one hive's Winlogon "Shell" value for the
        /// SAFETY RESTORE (19.8.4 review tightening): the restore writes
        /// to the registry, so it must never act on a guess.
        ///   Confident — restore it: the value is exactly this exe's
        ///     full path; OR its file name is this exe's name AND (the
        ///     value is a bare file name, or the app's own config flags
        ///     corroborate that Smart DE registered itself as shell —
        ///     the realistic case when she unzips a new build into a
        ///     different folder than the registered old one).
        ///   Ambiguous — a full path to a DIFFERENT folder whose file
        ///     name happens to equal this exe's, with no config
        ///     corroboration: log it unmissably and LEAVE IT — it may
        ///     be another program, and writing a wrong Shell value is
        ///     worse than leaving a suspicious one.
        ///   None — no match / absent / unreadable.</summary>
        private static ShellMatch ClassifyShellValue(RegistryKey root, out string rawValue)
        {
            rawValue = "(absent)";
            try
            {
                using var key = root.OpenSubKey(WinlogonKeyPath);
                if (key?.GetValue("Shell") is not string shell || string.IsNullOrWhiteSpace(shell))
                    return ShellMatch.None;
                rawValue = shell;

                string ownPath = Environment.ProcessPath ?? "";
                string ownName = Path.GetFileName(ownPath.Length > 0 ? ownPath : "GrouvyaDesktop.exe");
                string candidate = ExtractShellExeCandidate(shell);
                if (candidate.Length == 0) return ShellMatch.None;
                if (ownPath.Length > 0 &&
                    candidate.Equals(ownPath, StringComparison.OrdinalIgnoreCase))
                    return ShellMatch.Confident;
                if (!Path.GetFileName(candidate).Equals(ownName, StringComparison.OrdinalIgnoreCase))
                    return ShellMatch.None;

                bool bareName = !candidate.Contains('\\') && !candidate.Contains('/');
                bool corroborated = ConfigService.Current.ShellReplacementEnabled ||
                                    ConfigService.Current.RunAsWindowsShellService;
                return (bareName || corroborated) ? ShellMatch.Confident : ShellMatch.Ambiguous;
            }
            catch { rawValue = "(unreadable)"; return ShellMatch.None; }
        }

        /// <summary>Restores one hive's Winlogon "Shell" value to
        /// "explorer.exe" when it CONFIDENTLY points at Smart DE (see
        /// ClassifyShellValue). Ambiguous values are logged and left
        /// untouched. Returns true when a value was actually restored.</summary>
        private static bool TryRestoreShellValue(RegistryKey root, string hiveName)
        {
            try
            {
                var match = ClassifyShellValue(root, out string raw);
                if (match == ShellMatch.None) return false;
                if (match == ShellMatch.Ambiguous)
                {
                    Log($"SAFETY RESTORE: {hiveName} Winlogon Shell = '{raw}' — the file name matches Smart DE's exe but the path is a different folder and nothing else confirms Smart DE registered it, so it was NOT changed automatically. If that path IS Smart DE, set the value to 'explorer.exe' manually (or run the build installed at that path once).");
                    return false;
                }

                using var key = root.OpenSubKey(WinlogonKeyPath, writable: true);
                if (key == null)
                {
                    Log($"SAFETY RESTORE: {hiveName} Winlogon Shell points at Smart DE ('{raw}') but the key could not be opened for writing.");
                    return false;
                }
                key.SetValue("Shell", "explorer.exe", RegistryValueKind.String);
                Log($"SAFETY RESTORE: {hiveName} Winlogon Shell pointed at Smart DE ('{raw}') — RESTORED to 'explorer.exe'. Windows will boot into the normal Explorer shell.");
                return true;
            }
            catch (Exception ex)
            {
                Log($"SAFETY RESTORE: {hiveName} Winlogon Shell could not be restored ({ex.GetType().Name}: {ex.Message}). If it points at Smart DE, run Smart DE once as administrator, or set HKLM/HKCU \\Software\\Microsoft\\Windows NT\\CurrentVersion\\Winlogon 'Shell' to 'explorer.exe' manually.");
                return false;
            }
        }
    }
}
