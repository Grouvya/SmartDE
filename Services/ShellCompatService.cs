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
    /// Shell Compatibility layer — active only when Smart DE replaces the
    /// Windows shell (Winlogon "Shell" points at Smart DE, the Shell Service
    /// Mode setting, or this UI was launched by the watchdog service).
    ///
    /// Why it exists: when explorer.exe is not the shell it never runs, and
    /// explorer is what normally (a) starts the Windows "experience hosts"
    /// that packaged apps — Windows Settings (ImmersiveControlPanel), the
    /// Search UI, the WiFi/network flyouts (ShellExperienceHost) — need for
    /// activation, (b) processes the Run/RunOnce registry keys and the
    /// Startup folders at sign-in, and (c) simply EXISTS for the many apps
    /// and shell features that look for an explorer.exe process. Without it,
    /// Settings won't open, most Store apps fail to activate, the Windows
    /// WiFi UI breaks and startup programs never run. This service restores
    /// those three jobs inside Smart DE:
    ///
    ///   1. Experience hosts are activated at shell start through
    ///      IApplicationActivationManager (the packaged-app activation API)
    ///      and a light 30 s watchdog relaunches them if they exit
    ///      (rate-limited: max 5 relaunches per host per 10 minutes).
    ///   2. An "Explorer companion": explorer.exe is started once as a COM
    ///      server (/factory,{…} -Embedding) so it stays resident as a file
    ///      manager WITHOUT becoming the shell — when explorer is not the
    ///      registered shell it creates no taskbar, so Smart DE stays in
    ///      charge (and the service-mode taskbar rules are untouched).
    ///      Controlled by DesktopConfig.KeepExplorerForCompatibility.
    ///   3. Startup items: HKCU/HKLM Run + RunOnce keys and both Startup
    ///      folders are processed once at shell start, like explorer does.
    ///      Controlled by DesktopConfig.ProcessStartupItems.
    ///
    /// Everything is guarded with try/catch and logged to app.log; a host
    /// that doesn't exist on a given Windows build must never break Smart DE.
    /// Stopping the layer (App exit) stops the watchdog only — the hosts and
    /// the Explorer companion belong to the Windows session and are left
    /// running, exactly as explorer would leave them.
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

        /// <summary>True when Smart DE is acting as the Windows shell:
        /// the Shell Service Mode setting is on, the watchdog service
        /// launched this UI, or the per-user Winlogon "Shell" value in the
        /// registry points at this exe.</summary>
        public static bool IsShellModeActive()
        {
            try
            {
                if (ConfigService.Current.RunAsWindowsShellService) return true;
                if (App.LaunchedByService) return true;
                return RegistryShellIsSmartDe();
            }
            catch { return false; }
        }

        private static bool RegistryShellIsSmartDe()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon");
                if (key?.GetValue("Shell") is not string shell || string.IsNullOrWhiteSpace(shell))
                    return false;
                string exeName = Path.GetFileName(Environment.ProcessPath ?? "GrouvyaDesktop.exe");
                return shell.IndexOf(exeName, StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------
        // Packaged-app activation (IApplicationActivationManager)
        // ---------------------------------------------------------------

        private enum ActivateOptions : uint
        {
            None = 0,
            NoErrorUI = 0x00000002,
        }

        [ComImport]
        [Guid("2e941141-7f97-4756-ba1d-9decde894a3d")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationActivationManager
        {
            // Only the first vtable slot is declared — that is all we call.
            [PreserveSig]
            int ActivateApplication(
                [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
                [MarshalAs(UnmanagedType.LPWStr)] string? arguments,
                ActivateOptions options,
                out uint processId);
        }

        private static readonly Guid ApplicationActivationManagerClsid = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");

        /// <summary>Activates a packaged app by AppUserModelID. Tries the
        /// activation manager first; falls back to Explorer activating the
        /// AppsFolder parsing name. Returns true when a launch was started
        /// without an immediate error.</summary>
        public static bool ActivatePackage(string appUserModelId)
        {
            if (string.IsNullOrWhiteSpace(appUserModelId)) return false;
            try
            {
                var type = Type.GetTypeFromCLSID(ApplicationActivationManagerClsid);
                if (type != null &&
                    Activator.CreateInstance(type) is IApplicationActivationManager manager)
                {
                    int hr = manager.ActivateApplication(appUserModelId, null, ActivateOptions.NoErrorUI, out uint pid);
                    Marshal.FinalReleaseComObject(manager);
                    if (hr >= 0)
                    {
                        Log($"activated '{appUserModelId}' (pid {pid}).");
                        return true;
                    }
                    Log($"ActivateApplication('{appUserModelId}') returned HRESULT 0x{hr:X8} — trying Explorer fallback.");
                }
            }
            catch (Exception ex)
            {
                Log($"ActivateApplication('{appUserModelId}') failed: {ex.Message} — trying Explorer fallback.");
            }

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"shell:AppsFolder\\{appUserModelId}\"")
                {
                    UseShellExecute = true
                });
                Log($"activated '{appUserModelId}' via Explorer fallback.");
                return true;
            }
            catch (Exception ex)
            {
                Log($"Explorer fallback activation of '{appUserModelId}' failed: {ex.Message}");
                return false;
            }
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

        /// <summary>Launches every experience host that isn't running.
        /// Safe to call any time (also from the launch-retry path in
        /// Win32ShellService.Launch); a no-op outside shell mode and for
        /// hosts that are already alive.</summary>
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
        // Explorer companion
        // ---------------------------------------------------------------

        private const string ExplorerFactoryArgs = "/factory,{75dff2b7-6936-4c06-a8bb-676a7b00b24b} -Embedding";

        /// <summary>Keeps one explorer.exe process resident in shell mode
        /// (setting permitting). Explorer is started as a COM server
        /// (/factory … -Embedding): that instance hosts file-manager COM
        /// objects and stays alive without opening a window and — because
        /// explorer is not the registered shell — without creating the
        /// Windows taskbar. If the factory start doesn't leave a process
        /// behind, a plain explorer.exe is started and its initial folder
        /// window is closed again right away.</summary>
        public static void StartExplorerCompanionIfNeeded()
        {
            try
            {
                if (!IsShellModeActive()) return;
                if (!ConfigService.Current.KeepExplorerForCompatibility) return;
                if (IsProcessRunning("explorer")) return;
                if (!CanLaunch("explorer-companion")) return;
                RecordLaunch("explorer-companion");

                try
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", ExplorerFactoryArgs)
                    {
                        UseShellExecute = true
                    });
                    Log("Explorer companion started as COM server (/factory … -Embedding).");
                }
                catch (Exception ex)
                {
                    Log($"Explorer companion factory start failed: {ex.Message}");
                }

                // Verify asynchronously: if no explorer process survived,
                // fall back to a plain launch + close the folder window it
                // opens (the process stays the session's file manager).
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(2500);
                        if (IsProcessRunning("explorer")) return;
                        Log("Explorer companion (factory mode) did not stay resident — falling back to a plain explorer.exe launch.");
                        Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
                        await CloseInitialExplorerWindowAsync();
                    }
                    catch (Exception ex)
                    {
                        Log($"Explorer companion fallback failed: {ex.Message}");
                    }
                });
            }
            catch (Exception ex)
            {
                Log($"Explorer companion start failed: {ex.Message}");
            }
        }

        // -- close the one folder window a plain explorer.exe opens ---------

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const uint WM_CLOSE = 0x0010;

        private static async Task CloseInitialExplorerWindowAsync()
        {
            // Poll briefly for the CabinetWClass (Explorer folder) window
            // owned by an explorer.exe process and close just that window.
            for (int attempt = 0; attempt < 10; attempt++)
            {
                await Task.Delay(500);
                IntPtr found = IntPtr.Zero;
                EnumWindows((hWnd, _) =>
                {
                    if (!IsWindowVisible(hWnd)) return true;
                    var cls = new StringBuilder(256);
                    if (GetClassName(hWnd, cls, cls.Capacity) == 0) return true;
                    if (!cls.ToString().Equals("CabinetWClass", StringComparison.OrdinalIgnoreCase)) return true;
                    GetWindowThreadProcessId(hWnd, out uint pid);
                    try
                    {
                        using var p = Process.GetProcessById((int)pid);
                        if (!p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch { return true; }
                    found = hWnd;
                    return false;
                }, IntPtr.Zero);
                if (found != IntPtr.Zero)
                {
                    PostMessage(found, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    Log("Closed the Explorer companion's initial folder window (process stays resident).");
                    return;
                }
            }
        }

        // ---------------------------------------------------------------
        // Startup items (what explorer runs at sign-in)
        // ---------------------------------------------------------------

        private static bool _startupItemsProcessed;

        /// <summary>Processes the Run / RunOnce registry keys and the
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
        // Lifecycle + watchdog
        // ---------------------------------------------------------------

        private static Timer? _watchdog;
        private static bool _started;
        private static int _watchdogTickRunning;

        /// <summary>Starts the compatibility layer (called once from
        /// App.OnStartup). Outside shell-replacement mode this logs one
        /// line and stays idle — explorer is handling everything.</summary>
        public static void Start()
        {
            if (_started) return;
            _started = true;

            if (!IsShellModeActive())
            {
                Log("not in shell-replacement mode — compatibility layer idle (Explorer is the shell).");
                return;
            }

            Log("shell-replacement mode detected — starting compatibility layer.");
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1200); // let the Smart DE windows come up first
                    EnsureExperienceHostsRunning();
                    StartExplorerCompanionIfNeeded();
                    await Task.Delay(2000); // session plumbing before user apps
                    ProcessStartupItems();
                }
                catch (Exception ex)
                {
                    Log($"start sequence failed: {ex.Message}");
                }
            });

            _watchdog = new Timer(WatchdogTick, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        }

        /// <summary>Stops the watchdog. The experience hosts and the
        /// Explorer companion are session processes and are deliberately
        /// left running (explorer would leave them running too).</summary>
        public static void Stop()
        {
            try { _watchdog?.Dispose(); } catch { }
            _watchdog = null;
        }

        private static void WatchdogTick(object? state)
        {
            if (Interlocked.Exchange(ref _watchdogTickRunning, 1) == 1) return;
            try
            {
                if (!IsShellModeActive()) return;
                EnsureExperienceHostsRunning();
                StartExplorerCompanionIfNeeded();
            }
            catch (Exception ex)
            {
                Log($"watchdog tick failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _watchdogTickRunning, 0);
            }
        }
    }
}
