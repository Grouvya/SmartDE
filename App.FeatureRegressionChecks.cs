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
                    var probe = new System.Drawing.Point(primary.Bounds.Left + 48, primary.Bounds.Top + 220);
                    System.Drawing.Color Sample()
                    {
                        using var bmp = new System.Drawing.Bitmap(1, 1);
                        using var g = System.Drawing.Graphics.FromImage(bmp);
                        g.CopyFromScreen(probe, System.Drawing.Point.Empty, new System.Drawing.Size(1, 1));
                        return bmp.GetPixel(0, 0);
                    }
                    var before = Sample();
                    overlay.SetLevel(70);
                    overlay.Show();
                    ScreenCaptureHelper.Flush();
                    Check(ScreenCaptureHelper.IsExcludedFromCapture(overlay), "night light stays out of captures");
                    var after = Sample();
                    Check(Math.Abs(before.R - after.R) <= 6 && Math.Abs(before.G - after.G) <= 6 && Math.Abs(before.B - after.B) <= 6,
                        "night light does not tint captures");
                }
                finally { bar.CloseForDisplayChange(); dock.CloseForDisplayChange(); overlay.Close(); }

                var osd = new VolumeOsdWindow();
                try
                {
                    osd.ShowVolume(42, false);
                    var osdBounds = MonitorPlacement.GetBounds(osd);
                    var work = primary.WorkingArea;
                    Check(osdBounds is { } ob && ob.Left >= work.Left && ob.Right <= work.Right && ob.Top >= work.Top && ob.Bottom <= work.Bottom,
                        "volume popup stays in the work area");
                }
                finally { osd.Hide(); }

                var source = new System.Windows.Window
                {
                    Width = 220, Height = 140, Left = 80, Top = 140, ShowInTaskbar = false,
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual
                };
                PipWindow? pip = null;
                try
                {
                    source.Show();
                    pip = new PipWindow(new System.Windows.Interop.WindowInteropHelper(source).Handle, "probe");
                    pip.Show();
                    var pipBounds = MonitorPlacement.GetBounds(pip);
                    Check(pipBounds is { } pb && primary.WorkingArea.IntersectsWith(pb) && pb.Right <= primary.WorkingArea.Right + 2,
                        "pip opens on the source window monitor");
                }
                finally { try { pip?.Close(); } catch { } try { source.Close(); } catch { } }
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
                  !QuickLookService.LooksBinary(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("hi")).ToArray()) &&
                  !QuickLookService.LooksBinary(Encoding.Unicode.GetBytes("hello world")), "binary sniffing");
            string utf16File = Path.Combine(dir, "utf16-notes.txt");
            File.WriteAllBytes(utf16File, Encoding.Unicode.GetBytes("café"));
            Check(QuickLookService.ReadTextPreview(utf16File, true, out bool utf16Cut) == "café" && !utf16Cut, "utf16 text preview");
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
            Check(WindowRulesService.RuleMatches("chrome.exe", "chrome", "Chrome", false), "window rule matches exact process");
            Check(!WindowRulesService.RuleMatches("chrome", "chromedriver", "ChromeDriver", false), "window rule ignores partial process");
            Check(WindowRulesService.RuleMatches("ubuntu", "msrdc", "bash — Ubuntu", true), "wsl window rule matches title");
            Check(!WindowRulesService.RuleMatches("ubuntu", "notepad", "bash — Ubuntu", false), "title match stays on wsl windows");
            var desktopBytes = new byte[32];
            Guid.NewGuid().ToByteArray().CopyTo(desktopBytes, 0);
            Guid.NewGuid().ToByteArray().CopyTo(desktopBytes, 16);
            Check(VirtualDesktopService.ParseDesktopIds(desktopBytes).Count == 2, "virtual desktop id parse");
            Check(VirtualDesktopService.ParseDesktopIds(new byte[8]).Count == 0, "short desktop id blob");
            Check(!VirtualDesktopService.TryGetDesktopId(0, out _), "workspace 0 keeps the current desktop");
            var liveDesktops = VirtualDesktopService.GetDesktopIds();
            Check(liveDesktops.Count > 0 && VirtualDesktopService.GetCurrentDesktopIndex() is int currentDesktop && currentDesktop >= 1 && currentDesktop <= liveDesktops.Count, "current virtual desktop index");
            Check(!VirtualDesktopService.TryGetDesktopId(liveDesktops.Count + 1, out _), "missing workspace has no desktop id");
            Check(!VirtualDesktopService.MoveWindowToWorkspace(IntPtr.Zero, 1), "null window is not moved");
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
                Check(VirtualDesktopService.ManagerAvailable(), "virtual desktop manager"));
            Log("StressTest: window rule checks passed.");

            // next-check
            var captureBounds = new System.Drawing.Rectangle(-1920, -200, 3840, 1280);
            Check(ScreenCaptureHelper.FromScreenPoints(new System.Windows.Point(-100, 40), new System.Windows.Point(50, 180), captureBounds) == new System.Drawing.Rectangle(-100, 40, 150, 140), "capture points map to pixels");
            Check(captureBounds.Contains(ScreenCaptureHelper.FromScreenPoints(new System.Windows.Point(-4000, -800), new System.Windows.Point(4000, 2000), captureBounds)), "capture points stay on the desktop");
            Check(ScreenCaptureHelper.FromScreenPoints(new System.Windows.Point(10, 10), new System.Windows.Point(10, 40), captureBounds).Width == 0, "zero-width capture stays empty");
            Log("StressTest: capture mapping checks passed.");

            // next-check
            string shelfDir = Path.Combine(dir, "shelf");
            Directory.CreateDirectory(shelfDir);
            string firstNote = ScreenshotOverlayWindow.GetUniqueCapturePath(shelfDir, "Scratchpad-test", ".md");
            File.WriteAllText(firstNote, "one");
            string secondNote = ScreenshotOverlayWindow.GetUniqueCapturePath(shelfDir, "Scratchpad-test", ".md");
            Check(File.Exists(firstNote) && !File.Exists(secondNote) && secondNote.EndsWith("Scratchpad-test (2).md", StringComparison.OrdinalIgnoreCase), "scratchpad save keeps the earlier file");
            Check(!File.Exists(Path.Combine(shelfDir, "missing-shelf-item.txt")) && !Directory.Exists(Path.Combine(shelfDir, "missing-shelf-item.txt")), "missing shelf path is detectable");
            Log("StressTest: clipboard shelf and scratchpad checks passed.");

            // next-check
            string appVersion = typeof(App).Assembly.GetName().Version is Version parsed ? $"{parsed.Major}.{parsed.Minor}.{parsed.Build}" : "";
            Check(WslService.ConnectorVersion == appVersion && WslService.BundledConnectorVersion == WslService.ConnectorVersion, "connector version matches the app");
            Check(NotificationService.ResolveWslOpenTarget("https://localhost:8080/") == "https://localhost:8080/", "https notification action is allowed");
            Check(NotificationService.ResolveWslOpenTarget("javascript:alert(1)") == null, "script notification action is blocked");
            Check(!WslService.IsLocalPortOpen(1), "closed localhost port is not open");
            Check(WslService.KeyboardLayoutFromShortCode("DEU") == "de" && WslService.KeyboardLayoutFromShortCode("ENG") == "us", "keyboard layout maps from the Windows language");
            Check(WslService.DistroUncRoot("Ubuntu") == @"\\wsl.localhost\Ubuntu", "distro reveal uses the WSL share");
            Check(WslService.ReadBackupStamps() != null, "backup stamps can be read");
            Log("StressTest: WSL connector checks passed.");

            // next-check
            bool wasAnimations = ConfigService.Current.EnableWindowAnimations;
            try
            {
                ConfigService.Current.EnableWindowAnimations = true;
                Check(MotionSettings.Duration(140) == TimeSpan.Zero || MotionSettings.AnimationsEnabled, "animation duration follows the motion setting");
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    var toastProbe = new System.Windows.Window { ShowActivated = false };
                    Check(!GlobalWindowMotionService.HandlesWindow(toastProbe), "non-activating windows stay outside global motion");
                    var owned = new System.Windows.Window
                    {
                        Width = 220, Height = 140, Left = -24000, Top = -24000, ShowActivated = true, ShowInTaskbar = false,
                        WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                        Content = new System.Windows.Controls.Border()
                    };
                    bool closed = false;
                    bool allowClose = false;
                    owned.Closed += (_, _) => closed = true;
                    owned.Closing += (_, e) =>
                    {
                        if (allowClose) return;
                        e.Cancel = true;
                        owned.Hide();
                    };
                    owned.Show();
                    owned.UpdateLayout();
                    Check(GlobalWindowMotionService.HandlesWindow(owned), "activatable windows use global motion");
                    if (MotionSettings.AnimationsEnabled)
                        Check(owned.Content is System.Windows.FrameworkElement fe && fe.RenderTransform is System.Windows.Media.TransformGroup, "shown window receives the shared motion transform");
                    owned.Close();
                    Check(!closed && !owned.IsVisible, "hide-on-close is not forced shut by the close animation");

                    var toastLike = new System.Windows.Window
                    {
                        Width = 200, Height = 80, Left = -24000, Top = -24000, ShowActivated = false, ShowInTaskbar = false,
                        WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                        Content = new System.Windows.Controls.Border()
                    };
                    UiAnimationHelper.AnimatePopIn(toastLike, 125, slideY: -8);
                    toastLike.Show();
                    toastLike.UpdateLayout();
                    if (MotionSettings.AnimationsEnabled)
                        Check(toastLike.Content is System.Windows.FrameworkElement toastContent && toastContent.RenderTransform is System.Windows.Media.TranslateTransform, "excluded windows still play the helper entrance");
                    toastLike.Close();

                    ConfigService.Current.EnableWindowAnimations = false;
                    Check(MotionSettings.Duration(140) == TimeSpan.Zero, "disabled animations use a zero duration");
                    var still = new System.Windows.Window
                    {
                        Width = 180, Height = 80, Left = -24000, Top = -24000, ShowActivated = false, ShowInTaskbar = false,
                        Content = new System.Windows.Controls.Border()
                    };
                    UiAnimationHelper.AnimatePopIn(still, 125, slideY: 8);
                    still.Show();
                    still.UpdateLayout();
                    Check(still.Content is System.Windows.FrameworkElement stillContent && stillContent.RenderTransform is System.Windows.Media.TranslateTransform == false, "disabled animations leave helper windows untransformed");
                    still.Close();
                    allowClose = true;
                    owned.Close();
                });
            }
            finally
            {
                ConfigService.Current.EnableWindowAnimations = wasAnimations;
            }
            Log("StressTest: animation checks passed.");

            // next-check
            Check(!WslService.IsLocalPortOpen(0) && !WslService.IsLocalPortOpen(1), "closed or invalid localhost port stays closed");
            Check(DateTime.TryParse("2026-12-31", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var forecastDay) &&
                  forecastDay.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) == "2026-12-31", "forecast day parses invariantly");
            string shareFile = Path.Combine(dir, "share-dispose.txt");
            File.WriteAllText(shareFile, "share");
            var disposeShare = new LocalFileShare(shareFile, System.Net.IPAddress.Loopback);
            disposeShare.Dispose();
            disposeShare.Dispose();
            Check(true, "local share dispose is safe to repeat");
            var lan = QuickLookService.FindLanAddress();
            Check(lan == null || (lan.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(lan)), "LAN share address is a non-loopback IPv4");
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            string tempDir = Environment.GetEnvironmentVariable("TEMP") ?? Path.GetTempPath().TrimEnd('\\');
            Check(RunDialogWindow.ParseCommand("notepad %TEMP%\\clip.txt").Args.Contains(tempDir, StringComparison.OrdinalIgnoreCase), "run dialog expands argument variables");
            Check(DateTime.TryParseExact("2026-01-15", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _), "reminder date is invariant");
            string vaultPlain = Path.Combine(dir, "vault.txt");
            File.WriteAllText(vaultPlain, "secret");
            string vaultSde = FileCryptoService.EncryptFile(vaultPlain, "pw");
            string truncated = Path.Combine(dir, "short.sde");
            File.WriteAllBytes(truncated, File.ReadAllBytes(vaultSde).AsSpan(0, 20).ToArray());
            Check(Throws(() => FileCryptoService.DecryptFile(truncated, "pw")), "truncated v2 vault file is rejected");
            Check(NativeTrayForwarderService.ScoreMatch("Dropbox", NativeTrayForwarderService.BuildMatchTokens(new Models.TrayAppItem { ProcessName = "Box" })) < 70, "short tray token does not match a longer name");
            Check(SearchActionService.EvaluateQuickAction("555-1212")?.IsCopyAction != true, "hyphenated numbers are not calculator input");
            Check(SearchActionService.EvaluateQuickAction("apt:foo-")?.IsScriptAction != true, "apt package names cannot end with a hyphen");
            Check(FileManagerWindow.SplitZipVirtualPath(@"::ZIP::C:\a.zip|docs|one.txt") == (@"C:\a.zip", "docs|one.txt"), "zip inner path keeps extra separators");
            Check(ConfigService.NormalizeScheduledTime("9:00") == "09:00" && ConfigService.NormalizeScheduledTime("whenever") == "09:00", "scheduled task times normalize");
            Log("StressTest: network and weather checks passed.");

        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
