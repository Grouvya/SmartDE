using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;

namespace GrouvyaDesktop
{
    /// <summary>
    /// Custom entry point (the csproj sets StartupObject to this class and
    /// includes App.xaml as a Page instead of an ApplicationDefinition).
    ///
    /// Command-line modes handled BEFORE any WPF window exists:
    ///   --service            run the watchdog Windows service host (Session 0,
    ///                        no UI — started by the Service Control Manager)
    ///   --install-service    install the service   (needs elevation)
    ///   --uninstall-service  stop + remove the service (needs elevation)
    ///   --start-service      start the service     (needs elevation)
    ///   --stop-service       stop the service      (needs elevation)
    /// With no mode argument the normal Smart DE shell UI starts.
    /// The service modes also write their result to the service log
    /// (%ProgramData%\GrouvyaDesktop\service.log) because a WinExe has no console.
    /// </summary>
    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            ApplyUserDataContextArgs(args);
            // 19.8.5: crash capture FIRST — before any other code runs.
            // 19.8.4 could die at startup with no window, no error and
            // nothing readable left behind; from now on every launch
            // writes a marker to startup-crash.txt (next to the exe and
            // in %TEMP%), and every unhandled exception is dumped there
            // before the process goes down. The writer is plain
            // System.IO and each target is written independently.
            Services.StartupCrashLog.InstallHandlers();
            Services.StartupCrashLog.WriteLaunch(args);
            try
            {
                RunMain(args);
            }
            catch (Exception ex)
            {
                Services.StartupCrashLog.WriteCrash("Program.Main", ex);
                throw;
            }
        }

        private static void RunMain(string[] args)
        {
            string? mode = args.FirstOrDefault(a => a.StartsWith("--", StringComparison.Ordinal) &&
                !a.Equals("--smartde-roaming-appdata", StringComparison.OrdinalIgnoreCase) &&
                !a.Equals("--smartde-local-appdata", StringComparison.OrdinalIgnoreCase) &&
                !a.Equals("--smartde-user-profile", StringComparison.OrdinalIgnoreCase))?.ToLowerInvariant();

            switch (mode)
            {
                case "--enable-desktop-replacement":
                    Services.ConfigService.Load();
                    Services.ConfigService.Current.UseWindowsShellIntegration = true;
                    Services.ConfigService.Save();
                    Services.ServiceManager.WriteSharedConfig();
                    Services.StartupCrashLog.WriteEvent("Installer enabled Smart DE desktop, taskbar, and Start menu integration for this user.");
                    return;
                case "--restore-native-shell":
                    Services.ConfigService.Load();
                    Services.ConfigService.Current.UseWindowsShellIntegration = false;
                    Services.ConfigService.Current.ReplaceWindowsExplorer = false;
                    Services.ConfigService.Save();
                    Services.WindowsShellSurfaceService.Stop();
                    Services.Win32ShellService.SetWindowsTaskbarVisible(true);
                    Services.Win32ShellService.SetAsDefaultFileManager(false);
                    Services.ShellCompatService.Start();
                    Services.StartupCrashLog.WriteEvent("Uninstaller restored native Windows taskbar, file manager, and shell settings.");
                    return;
                case "--clean-user-data":
                    CleanUserCustomizationData();
                    return;
                case "--service":
                    Services.SmartDeServiceHost.Run();
                    Services.StartupCrashLog.WriteEvent("Main: '--service' watchdog host exited — by design (no UI in this mode).");
                    return;
                case "--install-service":
                    // The Settings UI already wrote service.json with the user's
                    // real choices; only create it here when it's missing (the
                    // elevated process may run under a different admin account,
                    // whose %AppData% config is not the user's).
                    if (!System.IO.File.Exists(Services.ServiceManager.SharedConfigPath))
                    {
                        Services.ConfigService.Load();
                        Services.ServiceManager.WriteSharedConfig();
                    }
                    var (okI, errI) = Services.ServiceManager.Install();
                    Services.ServiceManager.Log(okI ? "--install-service: OK" : $"--install-service: FAILED — {errI}");
                    if (okI)
                    {
                        var (okS, errS) = Services.ServiceManager.Start();
                        Services.ServiceManager.Log(okS ? "--install-service: service started" : $"--install-service: start failed — {errS}");
                        Environment.ExitCode = okS ? 0 : 1;
                    }
                    else Environment.ExitCode = 1;
                    Services.StartupCrashLog.WriteEvent("Main: '--install-service' branch completed — exiting by design (no UI in this mode).");
                    return;
                case "--uninstall-service":
                    var (okU, errU) = Services.ServiceManager.Uninstall();
                    Services.ServiceManager.Log(okU ? "--uninstall-service: OK" : $"--uninstall-service: FAILED — {errU}");
                    Environment.ExitCode = okU ? 0 : 1;
                    Services.StartupCrashLog.WriteEvent("Main: '--uninstall-service' branch completed — exiting by design (no UI in this mode).");
                    return;
                case "--start-service":
                    var (okSt, errSt) = Services.ServiceManager.Start();
                    Services.ServiceManager.Log(okSt ? "--start-service: OK" : $"--start-service: FAILED — {errSt}");
                    Environment.ExitCode = okSt ? 0 : 1;
                    Services.StartupCrashLog.WriteEvent("Main: '--start-service' branch completed — exiting by design (no UI in this mode).");
                    return;
                case "--stop-service":
                    var (okSp, errSp) = Services.ServiceManager.Stop();
                    Services.ServiceManager.Log(okSp ? "--stop-service: OK" : $"--stop-service: FAILED — {errSp}");
                    Services.StartupCrashLog.WriteEvent("Main: '--stop-service' branch completed — exiting by design (no UI in this mode).");
                    Environment.ExitCode = okSp ? 0 : 1;
                    return;
            }

            // No mode argument (a normal double-click passes NO arguments
            // at all): the Smart DE shell UI starts. Traced line by line
            // for 19.8.5 — with mode == null the switch above matches
            // nothing and control reaches this point; the only exits on
            // the UI path are inside App.OnStartup, and since 19.8.5
            // they all leave a marker in startup-crash.txt.
            var app = new App();
            app.InitializeComponent();
            int exitCode = app.Run();
            Services.StartupCrashLog.WriteEvent($"Main: UI exited (app.Run returned {exitCode}).");
        }

        private static void ApplyUserDataContextArgs(string[] args)
        {
            for (int i = 0; i + 1 < args.Length; i++)
            {
                string? variable = args[i].ToLowerInvariant() switch
                {
                    "--smartde-roaming-appdata" => Services.UserDataPaths.RoamingOverrideVariable,
                    "--smartde-local-appdata" => Services.UserDataPaths.LocalOverrideVariable,
                    "--smartde-user-profile" => Services.UserDataPaths.ProfileOverrideVariable,
                    _ => null
                };
                if (variable == null) continue;
                string path = args[++i];
                try
                {
                    if (Path.IsPathFullyQualified(path) && Directory.Exists(path))
                        Environment.SetEnvironmentVariable(variable, Path.GetFullPath(path));
                }
                catch { }
            }
        }

        private static void CleanUserCustomizationData()
        {
            StopRunningSmartDeInstances();

            string roamingRoot = Path.GetFullPath(Services.UserDataPaths.RoamingAppData)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string dataDir = Path.GetFullPath(Path.Combine(roamingRoot, "GrouvyaDesktop"));
            string prefix = roamingRoot + Path.DirectorySeparatorChar;
            if (!dataDir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Smart DE data path resolved outside the selected user's roaming profile.");

            if (!Directory.Exists(dataDir)) return;
            if ((File.GetAttributes(dataDir) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The Smart DE settings directory is a reparse point; cleanup was stopped to protect the target data.");

            Directory.Delete(dataDir, recursive: true);
        }

        private static void StopRunningSmartDeInstances()
        {
            string? currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe)) return;
            string currentPath = Path.GetFullPath(currentExe);
            int currentPid = Environment.ProcessId;
            int currentSession = Process.GetCurrentProcess().SessionId;

            foreach (var process in Process.GetProcessesByName("GrouvyaDesktop"))
            {
                using (process)
                {
                    try
                    {
                        if (process.Id == currentPid || process.SessionId != currentSession) continue;
                        string? processPath = process.MainModule?.FileName;
                        if (string.IsNullOrWhiteSpace(processPath) ||
                            !Path.GetFullPath(processPath).Equals(currentPath, StringComparison.OrdinalIgnoreCase))
                            continue;

                        process.CloseMainWindow();
                        if (!process.WaitForExit(2500))
                        {
                            process.Kill(entireProcessTree: true);
                            process.WaitForExit(5000);
                        }
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
        }
    }
}
