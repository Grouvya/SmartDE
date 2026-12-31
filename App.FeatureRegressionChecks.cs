using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Text;
using GrouvyaDesktop.Services;
using GrouvyaDesktop.Views;
using FlipperBackend = FlipperLogin.Core.Services.FlipperLoginBackend;
using FlipperConfig = FlipperLogin.Core.Security.ConfigStore;
using FlipperRegistrar = FlipperLogin.Core.Security.CredentialProviderRegistrar;

namespace GrouvyaDesktop;

public partial class App
{
    private static void RunDesktopFeatureRegressionChecks()
    {
        static void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"Regression check failed: {name}");
        }

        static bool Throws(Action action)
        {
            try { action(); return false; } catch { return true; }
        }

        string dir = Path.Combine(Path.GetTempPath(), "smartde-features-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // Flipper Login
            Check(!FlipperRegistrar.GrantsWriteAccess(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize) &&
                  !FlipperRegistrar.GrantsWriteAccess((FileSystemRights)(-1610612736)), "read-only ACL accepted");
            Check(FlipperRegistrar.GrantsWriteAccess(FileSystemRights.Modify) &&
                  FlipperRegistrar.GrantsWriteAccess(FileSystemRights.FullControl) &&
                  FlipperRegistrar.GrantsWriteAccess((FileSystemRights)0x10000000), "writable ACL rejected");
            if (FlipperRegistrar.FindBundledProviderDll() is string providerDll)
                Check(FlipperRegistrar.ContainsProviderMarker(File.ReadAllBytes(providerDll)), "provider marker present");

            string keysPath = Path.Combine(dir, "keys.json"), settingsPath = Path.Combine(dir, "settings.json"),
                   bundlePath = Path.Combine(dir, "bundle.json");
            byte[] pub = new byte[65]; pub[0] = 4;
            FlipperConfig.AddKey("tester", "One", new byte[] { 1, 2, 3 }, pub, "k1", keysPath);
            FlipperConfig.ExportBackupBundle(bundlePath, "tester", keysPath, settingsPath);
            FlipperConfig.UpdateKeyCounter("tester", "k1", 9, keysPath);
            Check(FlipperConfig.ImportBackupBundle(bundlePath, "tester", keysPath, settingsPath) == 1 &&
                  FlipperConfig.LoadUserKeys("tester", keysPath).Single().Counter == 9, "import keeps newer counter");
            Check(FlipperBackend.WouldRemoveLastKey(FlipperConfig.LoadUserKeys("tester", keysPath), "k1"), "last key detected");
            File.WriteAllText(bundlePath, "{\"unrelated\":1}");
            Check(Throws(() => FlipperConfig.ImportBackupBundle(bundlePath, "tester", keysPath, settingsPath)), "foreign json rejected");
            File.WriteAllText(keysPath, "{ broken");
            Check(Throws(() => FlipperConfig.AddKey("tester", "Two", new byte[] { 4 }, pub, "k2", keysPath)) &&
                  File.ReadAllText(keysPath) == "{ broken", "unreadable keys file preserved");
            File.WriteAllText(keysPath, "{\"keys\":[null]}");
            Check(FlipperConfig.LoadUserKeys("tester", keysPath).Count == 0, "null key entries ignored");
            Check(FlipperBackend.ResolveTargetDomain(new FlipperLogin.Core.Models.SystemAuthConfig(), "tester", "CORP") == "CORP", "domain default");
            byte[] authResponse = new byte[20]; authResponse[0] = 1;
            Check(!FlipperLogin.Core.Fido.U2fProtocol.VerifyAuthenticationResponse(pub, new byte[32], new byte[32], authResponse, out _), "invalid public key");

            var now = new DateTime(2026, 1, 1);
            int lockTries = 0;
            var monitor = new FlipperLogin.Core.Services.UnplugLockMonitor(TimeSpan.FromSeconds(1), () => now, () => ++lockTries > 4) { Enabled = true };
            var gone = FlipperLogin.Core.Models.FlipperStatus.Disconnected;
            monitor.Update(gone, bleNearby: true);
            monitor.Update(gone);
            for (int i = 0; i < 6; i++) { now = now.AddSeconds(1); monitor.Update(gone); }
            Check(lockTries == 3 && monitor.IsCountingDown, "lock retries back off");
            now = now.AddSeconds(11); monitor.Update(gone);
            now = now.AddSeconds(11);
            Check(monitor.Update(gone), "lock eventually succeeds");
            Log("StressTest: flipper login checks passed.");

            // Power
            var plans = PowerPlanService.GetPowerPlans();
            Check(plans.Count > 0 && plans.Count(p => p.IsActive) == 1, "power plans enumerated");
            var sample = Enumerable.Range(0, 5).Select(i => new PowerPlanInfo { Guid = i.ToString(), Name = "Plan " + i, IsActive = i == 4 }).ToList();
            sample.Add(new PowerPlanInfo { Guid = PowerPlanService.HighPerformanceGuid, Name = "Höchstleistung" });
            Check(PowerPlanService.SelectQuickPlans(sample, 3).Any(p => p.IsActive), "active plan stays visible");
            Check(PowerPlanService.FindPerformancePlan(sample)?.Guid == PowerPlanService.HighPerformanceGuid &&
                  PowerPlanService.ShortName(sample[^1]) == "Perf" && PowerPlanService.ShortName(sample[0]) == "Plan 0", "localized plan names");
            Check(PowerPlanService.ToggleKeepAwake() && !System.Threading.Tasks.Task.Run(PowerPlanService.ToggleKeepAwake).Result &&
                  !PowerPlanService.IsKeepAwakeActive, "keep awake across threads");
            Check(PowerActionService.DescribeError(PowerActionService.ErrorNoShutdownInProgress).Contains("no scheduled"), "power error text");
            Log($"StressTest: power checks passed (privilege={PowerActionService.EnableShutdownPrivilege()}).");

            // Hotkeys
            Check(HotkeyService.Validate("Ctrl+Shift+V") == null && HotkeyService.Validate("None") == null &&
                  HotkeyService.Validate("Shift+F5") == null, "valid hotkeys");
            Check(HotkeyService.Validate("Shift+A") != null && HotkeyService.Validate("Ctrl+F+1") != null &&
                  !HotkeyService.ParseHotkey("Ctrl+F 2", out _, out _), "invalid hotkeys");
            Check(HotkeyService.ParseHotkey("Ctrl+NumPad5", out _, out uint pad) && pad == 0x65, "named hotkey");
            Log("StressTest: hotkey checks passed.");

            // Multiple monitors
            var leftMonitor = new System.Drawing.Rectangle(-2560, -200, 2560, 1440);
            Check(MonitorPlacement.EdgeStrip(leftMonitor, 48, 1.5, false) == new System.Drawing.Rectangle(-2560, -200, 2560, 72) &&
                  MonitorPlacement.EdgeStrip(leftMonitor, 80, 1.25, true) == new System.Drawing.Rectangle(-2560, 1140, 2560, 100), "edge strips");
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                var primary = System.Windows.Forms.Screen.PrimaryScreen!;
                var bar = new SecondaryBarWindow(primary, 2);
                var dock = new SecondaryDockWindow(primary);
                var overlay = new NightLightOverlayWindow();
                try
                {
                    foreach (System.Windows.Window w in new System.Windows.Window[] { bar, dock, overlay })
                        new System.Windows.Interop.WindowInteropHelper(w).EnsureHandle();
                    double scale = MonitorPlacement.GetScale(primary.Bounds);
                    Check(MonitorPlacement.GetBounds(bar) == MonitorPlacement.EdgeStrip(primary.Bounds, 48, scale, false), "bar placement");
                    Check(MonitorPlacement.GetBounds(dock)?.Bottom == primary.Bounds.Bottom, "dock placement");
                    Check(MonitorPlacement.GetBounds(overlay) == MonitorPlacement.VirtualScreen, "overlay placement");
                }
                finally { bar.CloseForDisplayChange(); dock.CloseForDisplayChange(); overlay.Close(); }
            });
            Log("StressTest: multi-monitor checks passed.");

            // Quick Look
            string textFile = Path.Combine(dir, "notes #1 50%.txt");
            File.WriteAllText(textFile, "one\ntwo\n");
            using (var writer = new FileStream(textFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                Check(QuickLookService.ReadTextPreview(textFile, true, out bool cut) == "one\ntwo\n" && !cut, "shared text read");
                Check(QuickLookService.ComputeSha256(textFile).Length == 64, "shared hash");
            }
            Check(QuickLookService.CountLines("one\ntwo\n") == 2 && QuickLookService.CountLines("one\ntwo") == 2, "line count");
            Check(QuickLookService.LooksBinary(new byte[] { 0x4D, 0x5A, 0, 1 }) &&
                  !QuickLookService.LooksBinary(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("hi")).ToArray()), "binary sniffing");
            Check(QuickLookService.ToFileUri(textFile).LocalPath == textFile, "escaped file uri");
            string ico = Directory.GetFiles(AppContext.BaseDirectory, "*.png", SearchOption.AllDirectories).FirstOrDefault() ?? "";
            if (ico.Length > 0) Check(QuickLookService.LoadImage(ico).IsFrozen, "image decode");
            using (var share = new LocalFileShare(textFile, System.Net.IPAddress.Loopback))
            using (var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                Check(http.GetStringAsync(share.Url).GetAwaiter().GetResult() == "one\ntwo\n", "share download");
                using var denied = http.GetAsync(new Uri(new Uri(share.Url), "/wrong/download")).GetAwaiter().GetResult();
                Check((int)denied.StatusCode == 403, "share rejects wrong token");
            }
            Check(LocalFileShare.BuildContentDisposition("é\".txt").StartsWith("attachment; filename=\"__.txt\""), "share file name");
            Log("StressTest: quick look checks passed.");

            // Emoji Folder Icon
            string folder = Directory.CreateDirectory(Path.Combine(dir, "folder")).FullName;
            string icon = Path.Combine(dir, "icône, one.ico");
            new EmojiFolderIcon.Core.EmojiConverter().ConvertMonogramToIcon(new EmojiFolderIcon.Core.MonogramOptions("A"), icon);
            Check(EmojiFolderIcon.Core.IconStorage.IsUsableIcon(icon), "generated icon valid");
            string partial = Path.Combine(dir, "partial.ico");
            File.WriteAllBytes(partial, File.ReadAllBytes(icon)[..100]);
            Check(!EmojiFolderIcon.Core.IconStorage.IsUsableIcon(partial), "truncated icon rejected");
            var shell = new EmojiFolderIcon.Core.ShellManager();
            shell.SetFolderIcon(folder, icon);
            shell.SetFolderIcon(folder, icon);
            byte[] ini = File.ReadAllBytes(Path.Combine(folder, "desktop.ini"));
            Check(ini[0] == 0xFF && ini[1] == 0xFE, "unicode desktop.ini");
            Check(shell.GetFolderIconStatus(folder).CurrentIconPath == icon, "icon path with comma");
            Check(shell.UndoFolderIcon(folder) && !shell.GetFolderIconStatus(folder).HasDesktopIni, "single undo after reapplying");
            string commaIcon = Path.Combine(dir, "a,b.ico");
            File.Copy(icon, commaIcon);
            shell.SetFolderIcon(folder, commaIcon);
            Check(shell.GetFolderIconStatus(folder).CurrentIconPath == commaIcon && shell.RemoveFolderIcon(folder), "ascii icon path with comma");

            string regRoot = @"Software\SmartDE-Test-" + Guid.NewGuid().ToString("N");
            var hkcu = Microsoft.Win32.Registry.CurrentUser;
            try
            {
                var icons = new EmojiFolderIcon.Core.DesktopIconManager(hkcu, regRoot + @"\clsid", regRoot + @"\backup",
                    regRoot + @"\shell", regRoot + @"\shellbackup", () => { });
                var bin = EmojiFolderIcon.Core.DesktopIconManager.Targets.First(t => t.RecycleBin);
                icons.Apply(bin, icon);
                using (var key = hkcu.OpenSubKey($@"{regRoot}\clsid\{bin.ClassId}\DefaultIcon", true)!)
                    key.SetValue("", $"{icon},0", Microsoft.Win32.RegistryValueKind.ExpandString);
                Check(icons.Restore(bin), "recycle bin restore after explorer rewrite");
                using (var key = hkcu.CreateSubKey(regRoot + @"\backup")) key.SetValue(bin.ClassId, "{broken");
                Check(icons.HasRestoreRecord(bin), "corrupt restore record tolerated");
            }
            finally { hkcu.DeleteSubKeyTree(regRoot, false); }
            Log("StressTest: emoji folder icon checks passed.");

            // Hardware Info
            Check(HardwareInfoApp.LiveTelemetrySampler.ComputeCpuPercent(120, 100, 10) == 0 &&
                  HardwareInfoApp.LiveTelemetrySampler.ComputeCpuPercent(50, 80, 20) == 50, "cpu percent");
            var netBefore = new System.Collections.Generic.Dictionary<string, long[]> { ["a"] = new long[] { 100, 0 } };
            var netAfter = new System.Collections.Generic.Dictionary<string, long[]> { ["a"] = new long[] { 150, 0 }, ["b"] = new long[] { 9_000_000, 0 } };
            Check(HardwareInfoApp.LiveTelemetrySampler.SumNetworkDelta(netBefore, netAfter, 0) == 50, "new adapter ignored");
            Check(HardwareInfoApp.LiveTelemetrySampler.ComputeGpuPercent(new System.Collections.Generic.KeyValuePair<string, float>[]
            {
                new("pid_1_luid_0x1_eng_0_engtype_3D", 30), new("pid_2_luid_0x1_eng_0_engtype_3D", 20),
                new("pid_1_luid_0x2_eng_0_engtype_3D", 40)
            }) == 50, "busiest gpu engine");
            Check(!string.IsNullOrEmpty(HardwareInfoApp.HardwareCollector.ReadActivePowerPlan()), "active power plan");
            var snap = new HardwareInfoApp.HardwareSnapshot
            {
                CollectedAt = new DateTime(2026, 1, 1), Cpu = new(), Memory = new(), Motherboard = new(), Os = new()
            };
            snap.NetworkAdapters.Add(new HardwareInfoApp.NetworkAdapterInfo { Name = "Wi-Fi", Status = "Up", IPv4Addresses = "10.9.8.7", MacAddress = "AA:BB" });
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("fi-FI");
                using var json = System.Text.Json.JsonDocument.Parse(HardwareInfoApp.ReportExporter.BuildJson(snap, true));
                Check(json.RootElement.GetProperty("generatedAt").GetString() == "2026-01-01T00:00:00", "invariant report date");
            }
            finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
            Check(HardwareInfoApp.ReportExporter.BuildHtml(snap, false).Contains("10.9.8.7") &&
                  !HardwareInfoApp.ReportExporter.BuildHtml(snap, true).Contains("10.9.8.7"), "html network redaction");
            using (var sampler = new HardwareInfoApp.LiveTelemetrySampler())
            {
                sampler.Sample();
                System.Threading.Thread.Sleep(1500);
                sampler.Sample();
                System.Threading.Thread.Sleep(500);
                var live = sampler.Sample();
                Check(live.RamPercent > 0 && live.GpuPercent >= 0 && live.GpuPercent <= 100, "live sample");
                Log($"StressTest: hardware info checks passed (gpu={live.GpuPercent:0.0}, vram={live.GpuVramUsedBytes}).");
            }

            // Focus tools and ambient sound
            foreach (string mode in new[] { "Brown", "Pink", "Rain" })
            {
                short[] pcm = AmbientSoundService.GenerateLoop(mode, 3, AmbientSoundService.SampleRate);
                double Rms(int from, int count) => Math.Sqrt(pcm.Skip(from).Take(count).Average(v => (double)v * v));
                Check(Rms(0, 400) > Rms(0, pcm.Length) * 0.3, $"{mode} loop keeps its level");
            }
            Check(AmbientSoundService.Normalize(" rain ") == "Rain" && !AmbientSoundService.Play("bogus") &&
                  AmbientSoundService.ActiveMode == "Off", "ambient modes");
            bool audio = AmbientSoundService.CanOpenDevice();
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                var clock = FocusTimerService.Clock;
                bool wasDnd = NotificationService.IsFocusMode, wasSync = ConfigService.Current.SyncDndWithPomodoro;
                long ms = 0;
                FocusTimerService.Clock = () => ms;
                try
                {
                    ConfigService.Current.SyncDndWithPomodoro = true;
                    NotificationService.IsFocusMode = true;
                    FocusTimerService.Reset();
                    FocusTimerService.StartOrResume();
                    FocusTimerService.Pause();
                    Check(NotificationService.IsFocusMode, "manual dnd kept");

                    NotificationService.IsFocusMode = false;
                    FocusTimerService.Configure(90, 5);
                    FocusTimerService.StartOrResume();
                    Check(NotificationService.IsFocusMode && FocusTimerService.FormatRemaining() == "1:30:00", "timer dnd");
                    ms += 90_500;
                    FocusTimerService.Tick();
                    Check(FocusTimerService.RemainingSeconds == 5310, "timer follows elapsed time");
                    FocusTimerService.Pause();
                    Check(!NotificationService.IsFocusMode, "timer dnd released");
                    ms += 60_000;
                    FocusTimerService.StartOrResume();
                    ms += 500;
                    FocusTimerService.Tick();
                    Check(FocusTimerService.RemainingSeconds == 5309, "pause keeps partial second");
                    ConfigService.Current.SyncDndWithPomodoro = false;
                    FocusTimerService.SyncDnd();
                    Check(!NotificationService.IsFocusMode, "disabling sync releases dnd");
                }
                finally
                {
                    FocusTimerService.Reset();
                    FocusTimerService.Configure(25, 5);
                    FocusTimerService.Clock = clock;
                    ConfigService.Current.SyncDndWithPomodoro = wasSync;
                    NotificationService.IsFocusMode = wasDnd;
                }

                var front = new System.Windows.Window
                {
                    Width = 200, Height = 150, Left = -30000, Top = -30000, ShowActivated = false, ShowInTaskbar = false,
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual
                };
                var dimmer = new FocusDimmerOverlayWindow();
                try
                {
                    front.Show();
                    dimmer.TestTarget = new System.Windows.Interop.WindowInteropHelper(front).Handle;
                    dimmer.Show();
                    dimmer.FollowActiveWindow();
                    Check(dimmer.IsDirectlyBehind(dimmer.TestTarget), "dimmer sits behind active window");
                }
                finally { dimmer.Close(); front.Close(); }
            });
            Log($"StressTest: focus checks passed (audio={audio}).");

            // UI and window sizes
            var fittedSmall = ContentAwareWindowHelper.FitInside(new System.Windows.Rect(0, 0, 900, 700), new System.Windows.Rect(0, 0, 640, 400));
            Check(fittedSmall.Width <= 640 && fittedSmall.Height <= 400 && fittedSmall.Left >= 0 && fittedSmall.Top >= 0, "fitted window stays on screen");
            var primary = System.Windows.Forms.Screen.PrimaryScreen!;
            Check(MonitorPlacement.GetScale(primary.Bounds) > 0, "monitor scale");
            double dipWidth = primary.Bounds.Width / MonitorPlacement.GetScale(primary.Bounds);
            int expectedBar = ((ConfigService.Current.CompactTopBar || dipWidth < 1440) ? 34 : 40) * 2;
            Check(Win32ShellService.CurrentTopBarHeightDip > 0
                ? Win32ShellService.EffectiveTopBarHeightDip == Win32ShellService.CurrentTopBarHeightDip && Win32ShellService.CurrentTopBarHeightDip == expectedBar
                : Win32ShellService.EffectiveTopBarHeightDip == expectedBar, "top bar height matches width");
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                var panel = new System.Windows.Window
                {
                    Width = 900, Height = 640, MinWidth = 200, MinHeight = 160,
                    MaxWidth = 1800, MaxHeight = 1200, ShowInTaskbar = false, ShowActivated = false
                };
                var area = ContentAwareWindowHelper.SizeBelowTopBar(panel, 4000, 4000, 16);
                Check(panel.MaxWidth == 1800 && panel.MaxHeight == 1200, "drop-down size leaves authored max");
                Check(panel.Width <= area.Width && panel.Height <= area.Height && panel.Width >= panel.MinWidth && panel.Height >= panel.MinHeight, "drop-down size fits below the top bar");
            });
            Log("StressTest: window size checks passed.");

            // next-check
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
