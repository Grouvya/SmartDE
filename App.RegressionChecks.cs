using System;
using System.Text;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Documents;
using GrouvyaDesktop.Services;
using GrouvyaDesktop.Views;

namespace GrouvyaDesktop;

public partial class App
{
    private static void ExerciseTopBarHitTesting()
    {
        var run = new Run("12:34");
        var label = new TextBlock(new Span(run));
        var icon = new Image();
        var panel = new StackPanel();
        panel.Children.Add(icon);
        panel.Children.Add(label);
        var button = new Button { Content = panel };
        button.ApplyTemplate();
        button.Measure(new System.Windows.Size(240, 60));
        var outside = new Run("status");
        var status = new TextBlock(outside);
        for (int i = 0; i < 100; i++)
        {
            if (TopBarWindow.FindBarButton(run) != button ||
                TopBarWindow.FindBarButton(icon) != button ||
                TopBarWindow.FindBarButton(button) != button ||
                TopBarWindow.FindBarButton(outside) != null ||
                TopBarWindow.FindBarButton(null) != null)
                throw new InvalidOperationException("Top bar click resolved to the wrong button.");
        }
        GC.KeepAlive(status);
        Log("StressTest: top bar inline text, icon and non-button hit testing passed.");
    }

    private static void ExerciseArchiveSafety(string dir)
    {
        string source = Directory.CreateDirectory(Path.Combine(dir, "source")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        File.WriteAllText(Path.Combine(source, "note.txt"), "hello");
        string zip = Path.Combine(dir, "test.zip");
        try
        {
            SafeArchiveHelper.CreateZip(zip, new[] { source, Path.Combine(dir, "missing") });
            throw new InvalidOperationException("Missing ZIP input was ignored.");
        }
        catch (FileNotFoundException) { }
        if (Directory.EnumerateFiles(dir).Any()) throw new IOException("Partial ZIP remained.");
        SafeArchiveHelper.CreateZip(zip, new[] { source });
        try
        {
            SafeArchiveHelper.CreateZip(zip, new[] { source }, includeRoot: false);
            throw new InvalidOperationException("Existing ZIP replaced.");
        }
        catch (IOException) { }
        string output = Path.Combine(dir, "output");
        SafeArchiveHelper.SafeExtractToDirectory(zip, output);
        if (!Directory.Exists(Path.Combine(output, "source", "empty")) ||
            File.ReadAllText(Path.Combine(output, "source", "note.txt")) != "hello")
            throw new IOException("ZIP round trip failed.");

        string dupZip = Path.Combine(dir, "dup.zip");
        SafeArchiveHelper.CreateZip(dupZip, new[] { Path.Combine(source, "note.txt"), Path.Combine(output, "source", "note.txt") });
        if (SafeArchiveHelper.Measure(dupZip) != (2, 10L)) throw new IOException("Same-named ZIP inputs were not kept.");

        string clash = Path.Combine(dir, "clash.zip"), clashOut = Path.Combine(dir, "clash");
        using (var z = System.IO.Compression.ZipFile.Open(clash, System.IO.Compression.ZipArchiveMode.Create))
            foreach (var n in new[] { "a", "a/b" })
                using (var s = z.CreateEntry(n).Open()) s.WriteByte(1);
        try
        {
            SafeArchiveHelper.SafeExtractToDirectory(clash, clashOut);
            throw new InvalidOperationException("Clashing ZIP entries were extracted.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
        if (Directory.Exists(clashOut)) throw new IOException("Partial extraction folder remained.");

        string competing = Path.Combine(dir, "competing");
        string marker = Path.Combine(competing, "other.txt");
        try
        {
            SafeArchiveHelper.PublishNewFolder(competing, stage =>
            {
                Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(source, stage, false);
                Directory.CreateDirectory(competing);
                File.WriteAllText(marker, "keep");
            });
            throw new InvalidOperationException("Folder collision was ignored.");
        }
        catch (IOException) { }
        if (File.ReadAllText(marker) != "keep" || Directory.EnumerateFileSystemEntries(competing).Count() != 1 ||
            Directory.EnumerateDirectories(dir, ".smartde-stage-*").Any())
            throw new IOException("Folder collision damaged unrelated data or left temporary files.");
        string copy = Path.Combine(dir, "copy");
        SafeArchiveHelper.PublishNewFolder(copy, stage =>
            Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(source, stage, false));
        if (File.ReadAllText(Path.Combine(copy, "note.txt")) != "hello")
            throw new IOException("Completed folder copy was not published.");
        Log("StressTest: folder transfer collision, cleanup and successful copy passed.");

        if (!HotkeyService.ParseHotkey("Ctrl+Alt+D1", out _, out uint vk) || vk != 0x31 ||
            !HotkeyService.ParseHotkey("Ctrl+Alt+Left", out _, out vk) || vk != 0x25 ||
            !HotkeyService.ParseHotkey("Ctrl+NumPad5", out _, out vk) || vk != 0x65 ||
            HotkeyService.ParseHotkey("Ctrl+65", out _, out _) || HotkeyService.ParseHotkey("Ctrl+LeftCtrl", out _, out _))
            throw new InvalidOperationException("Hotkey parsing check failed.");
        if (RecycleBinHelper.HasRecycleBin(@"\\wsl.localhost\Ubuntu\home\a") || !RecycleBinHelper.HasRecycleBin(dir))
            throw new InvalidOperationException("Recycle Bin detection check failed.");
        if (!StorageCleanupService.IsRecoveryExport("smartde_move_abc.tar"))
            throw new InvalidOperationException("WSL recovery export was not protected.");
    }

    private static void ExerciseRenameSafety(string dir)
    {
        string a = Path.Combine(dir, "A.txt"), b = Path.Combine(dir, "B.txt");
        File.WriteAllText(a, "first");
        File.WriteAllText(b, "second");
        var first = FileStamp.Read(a) ?? throw new IOException("No file ID for A.");
        var second = FileStamp.Read(b) ?? throw new IOException("No file ID for B.");
        FileOperationSafety.Rename[] swap = [new(a, b, first), new(b, a, second)];
        static void MustFail(Action action)
        {
            try { action(); }
            catch (IOException) { return; }
            throw new InvalidOperationException("Expected file conflict did not stop the rename.");
        }
        MustFail(() => FileOperationSafety.Apply([swap[0]]));
        using (File.Open(b, FileMode.Open, FileAccess.Read, FileShare.Read))
            MustFail(() => FileOperationSafety.Apply(swap));
        if (File.ReadAllText(a) != "first" || File.ReadAllText(b) != "second" ||
            Directory.EnumerateFiles(dir, ".smartde_ren_*").Any())
            throw new IOException("Failed batch rollback left files out of place.");
        FileOperationSafety.Apply(swap);
        if (File.ReadAllText(b) != "first" || File.ReadAllText(a) != "second")
            throw new IOException("Swap failed.");
        File.SetCreationTimeUtc(b, DateTime.UtcNow.AddDays(-1));
        if (!first.Matches(b, false) || !first.MatchesRename(b))
            throw new IOException("Creation time change blocked file identity.");
        FileOperationSafety.Apply([new(b, a, first), new(a, b, second)]);
        File.AppendAllText(a, " changed");
        if (first.Matches(a, true)) throw new IOException("Modified copy was accepted for undo.");
        File.Move(b, Path.Combine(dir, "old.txt"));
        File.WriteAllText(b, "second");
        MustFail(() => FileOperationSafety.Apply(swap));
        if (second.Matches(b, false) || FileOperationSafety.ValidName("CON.txt") ||
            FileOperationSafety.ValidName("report.") || !FileOperationSafety.ValidName("report.txt"))
            throw new IOException("File identity or name check failed.");
        Log("StressTest: batch swaps, locked rollback, occupied targets and copy identity passed.");
    }

    private static async System.Threading.Tasks.Task ExerciseConsoleAsync()
    {
        using var console = ConPtyTerminalSession.Start(
            System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/D /Q", Environment.SystemDirectory);
        console.Resize(90, 28);
        console.Write("set /a 72345+109\r");
        var output = new StringBuilder();
        var bytes = new byte[4096];
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!output.ToString().Contains("72454", StringComparison.Ordinal))
        {
            var remaining = TimeSpan.FromSeconds(8) - timer.Elapsed;
            if (remaining <= TimeSpan.Zero || output.Length > 65536)
                throw new InvalidOperationException("Embedded CMD did not return its calculation.");
            int count = await console.Output.ReadAsync(bytes.AsMemory()).AsTask().WaitAsync(remaining);
            if (count == 0) throw new InvalidOperationException("Embedded CMD closed before writing output.");
            output.Append(Encoding.UTF8.GetString(bytes, 0, count));
        }
        console.Write("exit\r");
        timer.Restart();
        while (true)
        {
            var remaining = TimeSpan.FromSeconds(5) - timer.Elapsed;
            if (remaining <= TimeSpan.Zero) throw new InvalidOperationException("Embedded CMD output stayed open after exit.");
            if (await console.Output.ReadAsync(bytes.AsMemory()).AsTask().WaitAsync(remaining) == 0) break;
        }
        Log("StressTest: embedded console startup, resize, input, output and exit passed.");
    }

    private static void RunRegressionChecks()
    {
        static void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"Regression check failed: {name}");
        }

        var area = new System.Windows.Rect(-1280, 80, 1280, 720);
        var fitted = ContentAwareWindowHelper.FitInside(new System.Windows.Rect(500, -300, 2000, 400), area);
        Check(area.Contains(fitted) && fitted.Height == 400, "oversized window fitted to work area");
        var kept = new System.Windows.Rect(-1000, 200, 500, 300);
        Check(ContentAwareWindowHelper.FitInside(kept, area) == kept, "visible window left in place");
        var tiny = new System.Windows.Rect(0, 0, 300, 200);
        Check(tiny.Contains(ContentAwareWindowHelper.FitInside(new System.Windows.Rect(50, 50, 800, 600), tiny)), "window fitted to tiny work area");

        Check(WslService.DistroArg("Ubuntu-24.04") == "-d Ubuntu-24.04 ", "wsl distro argument unquoted");
        Check(WslService.ParseWslMemoryGb("8192MB") == 8 && WslService.ParseWslMemoryGb("12GB") == 12 && WslService.ParseWslMemoryGb("lots") == null, "wslconfig memory units");
        var wslIni = WslService.ReadIniSection(new[] { "[wsl2]", "# memory=1GB", "memory = 6GB # note", "[experimental]", "memory=2GB" }, "wsl2");
        Check(wslIni["memory"] == "6GB", "wslconfig section parsing");
        Check(WslService.IsValidEnvName("MY_VAR1") && !WslService.IsValidEnvName("1BAD") && !WslService.IsValidEnvName("A B"), "wsl env names");
        Check(!WslService.InstallLinuxPackage("none", "foo-").Success && !WslService.InstallLinuxPackage("none", "--purge").Success, "wsl package name guard");

        var entry = new Models.SnapshotWindowEntry { ProcessName = "Editor", ExecutablePath = @"C:\Tools\Editor.exe" };
        var windows = new System.Collections.Generic.List<Models.RunningWindowInfo>
        {
            new() { Hwnd = 1, ProcessName = "Editor", ExecutablePath = @"D:\Other\Editor.exe" },
            new() { Hwnd = 2, ProcessName = "Editor", ExecutablePath = @"c:\tools\editor.exe" },
            new() { Hwnd = 3, ProcessName = "Editor", ExecutablePath = entry.ExecutablePath }
        };
        Check(WorkspaceLayoutService.TakeMatch(entry, windows)?.Hwnd == 2, "layout path match");
        Check(WorkspaceLayoutService.TakeMatch(entry, windows)?.Hwnd == 3, "distinct layout window");
        Check(WorkspaceLayoutService.TakeMatch(entry, windows) == null, "same name, different app");
        var storeEntry = new Models.SnapshotWindowEntry { ProcessName = "ApplicationFrameHost", ExecutablePath = @"C:\Windows\System32\ApplicationFrameHost.exe", Title = "Calculator" };
        List<Models.RunningWindowInfo> storeWindows = [new() { Hwnd = 4, ProcessName = "ApplicationFrameHost", ExecutablePath = storeEntry.ExecutablePath, Title = "Settings" }];
        Check(WorkspaceLayoutService.TakeMatch(storeEntry, storeWindows) == null, "store apps don't share a layout slot");
        Log("StressTest: workspace window matching passed.");

        static Models.PinnedApp Pin(string path, string args = "", string name = "Pin") => new() { Name = name, ExecutablePath = path, Arguments = args };
        static Models.RunningWindowInfo Win(int hwnd, string proc, string path) => new() { Hwnd = hwnd, ProcessName = proc, ExecutablePath = path, Title = proc };
        var dockPins = new[]
        {
            Pin("wt.exe"), Pin("ms-settings:"), Pin(@"shell:AppsFolder\Contoso.Notes_8wekyb3d8bbwe!App"),
            Pin(@"C:\Tools\Editor.exe", "--profile work"), Pin(@"C:\Tools\Editor.exe"),
            Pin(@"C:\Windows\System32\wsl.exe", "-d Ubuntu -- gimp", "GIMP")
        };
        var owned = DockAppMatcher.Assign(dockPins, new[]
        {
            Win(1, "WindowsTerminal", @"C:\Program Files\WindowsApps\Microsoft.WindowsTerminal_1.2.3.4_x64__8wekyb3d8bbwe\WindowsTerminal.exe"),
            Win(2, "SystemSettings", @"C:\Windows\ImmersiveControlPanel\SystemSettings.exe"),
            Win(3, "notes", @"C:\Program Files\WindowsApps\Contoso.Notes_1.0.0.0_x64__8wekyb3d8bbwe\notes.exe"),
            Win(4, "Editor", @"C:\Tools\Editor.exe"),
            Win(5, "wsl", @"C:\Windows\System32\wsl.exe")
        });
        Check(owned.Select(o => o.Count).SequenceEqual(new[] { 1, 1, 1, 0, 1, 0 }), "dock pin matching");
        Check(!DockAppMatcher.SamePin(dockPins[3], dockPins[4].ExecutablePath, ""), "dock pins keyed by arguments");
        Check(!DockAppMatcher.CanPin(new Models.DockItemViewModel { ExecutablePath = "Elevated" }), "bare process name pin");
        Check(!DockAppMatcher.AcceptsFileDrop(new Models.DockItemViewModel { IsPinned = true, ExecutablePath = "smartde://files" }), "URI pin drop");
        Log("StressTest: dock pin matching passed.");

        for (int r = 0; r < 256; r += 51)
        for (int g = 0; g < 256; g += 51)
        for (int b = 0; b < 256; b += 51)
        {
            var bg = System.Windows.Media.Color.FromRgb((byte)r, (byte)g, (byte)b);
            Check(ThemeEngine.ContrastRatio(bg, AdaptiveTextService.GetComplementaryTextColor(bg)) >= 4.5, $"text contrast on {bg}");
            Check(ThemeEngine.ContrastRatio(bg, AdaptiveTextService.EnsureContrast(System.Windows.Media.Colors.OrangeRed, bg, 4.5)) >= 4.5, $"status contrast on {bg}");
        }
        Log("StressTest: adaptive text contrast passed.");

        var edge = new VirtualTerminalScreen(20, 8);
        edge.Feed("top\u001b[8;20H#");
        Check(edge.Render().StartsWith("top") && edge.Render().EndsWith("#"), "bottom edge scrolled");
        edge.Feed("\u001b[?7lAAB");
        Check(edge.Render().EndsWith("B") && edge.CursorRow == 7, "disabled wrapping");
        edge.Feed("\u001b[?7h\u001b[1;20HX\u001b[0mY");
        Check(edge.CursorRow == 1 && edge.CursorColumn == 1, "delayed wrapping");
        edge.Feed("\u001b[1;20HX\r\nY");
        Check(edge.CursorRow == 1 && edge.CursorColumn == 1, "double newline after full row");
        for (int i = 0; i < 100; i++)
        {
            var screen = new VirtualTerminalScreen(40, 12);
            screen.Feed("prompt>\u001b[s\u001b[?104");
            screen.Feed("9h\u001b[?1h\u001b[?2004h\u001b[?1006h");
            Check(screen.InAlternateScreen && screen.ApplicationCursorKeys && screen.BracketedPaste && screen.SgrMouse, "terminal modes");
            screen.Resize(80 + i, 30);
            screen.Feed("\u001b[30;70H\u001b[s\u001b[2J");
            Check(screen.CursorRow == 29 && screen.CursorColumn == 69, "clear preserves cursor");
            screen.Resize(20, 8);
            screen.Feed("\u001b[uX\u001b[2147483647S\u001b[2147483647C");
            screen.Resize(90, 32);
            screen.Feed("\u001b[?1049l!");
            Check(!screen.InAlternateScreen && screen.Render().TrimEnd() == "prompt>!", "terminal resize and return");
            screen.Feed("\u001b[u?");
            Check(screen.Render().TrimEnd() == "prompt>?", "saved primary cursor");
        }
        foreach (string code in new[] { "47", "1047", "1049" })
        foreach (string suffix in new[] { "h", "l" })
        {
            string marker = "\u001b[?" + code + suffix;
            var buffer = new StringBuilder("prefix" + marker);
            for (int split = 1; split <= marker.Length; split++)
                Check(DropdownTerminalWindow.AlternateScreenChange(buffer, split) == (suffix == "h"), "fragmented screen switch");
            Check(DropdownTerminalWindow.AlternateScreenChange(buffer.Append("x"), 1) == null, "old screen switch replay");
        }
        Check(DropdownTerminalWindow.MouseSequence(true, 2, 7, 9, true) == "\u001b[<2;7;9m", "mouse release");
        Check(DropdownTerminalWindow.MouseSequence(true, 64, 7, 9, false) == "\u001b[<64;7;9M", "mouse wheel");
        static string Screen(string input) { var s = new VirtualTerminalScreen(40, 10); s.Feed(input); return s.Render().TrimEnd(); }
        Check(Screen("abc\u001b[>1u\u001b[?u\u001b[<u\u001b[?1rX") == "abcX", "keyboard protocol queries moved the cursor");
        Check(Screen("\u001b)0q\u000eq\u000fq") == "q─q", "alternate character set");
        Check(Screen("-\u001b[3b") == "----", "repeated character");
        var filtered = new StringBuilder();
        var filter = new TerminalLineFilter();
        filter.Apply(filtered, "10%\r", false, out _);
        filter.Apply(filtered, "90%\r", false, out _);
        filter.Apply(filtered, "\nabc\b\bX\u001b(B\u001b[3", false, out _);
        filter.Apply(filtered, "1mY", false, out _);
        Check(TerminalLineFilter.Strip(filtered.ToString()) == "90%\naXY", "terminal line editing");
        Check(DropdownTerminalWindow.IsShellPrompt("out\nuser@host:~$ ") && DropdownTerminalWindow.IsShellPrompt("~ ❯ ") &&
              !DropdownTerminalWindow.IsShellPrompt("out\nC#\n"), "shell prompt detection");
        Check(DropdownTerminalWindow.IsInteractiveInvocation("python", false) && !DropdownTerminalWindow.IsInteractiveInvocation("python --version", false) &&
              !DropdownTerminalWindow.IsInteractiveInvocation("ssh host uptime", false) && !DropdownTerminalWindow.IsInteractiveInvocation("less f | wc", true),
              "interactive command routing");
        Check(DropdownTerminalWindow.IsConsoleExecutable(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe")), "console executable detection");
        Log("StressTest: terminal resize, input modes and split control sequences passed.");

        foreach (var (process, label) in new[] {
            ("ShareX", "ShareX"), ("copilotapp", "Microsoft Copilot"), ("Discord", "Discord - online"),
            ("Muse.Root", "Muse Hub"), ("RadeonSoftware", "AMD Software"), ("SecurityHealthSystray", "Windows Security"),
            ("WhatsApp.Root", "WhatsApp"), ("Spotify", "Spotify"), ("steam", "Steam - synchronizing"),
            ("ChatGPT", "ChatGPT"), ("ASUS DriverHub", "ASUS DriverHub") })
        {
            var tokens = NativeTrayForwarderService.BuildMatchTokens(new Models.TrayAppItem { ProcessName = process });
            Check(NativeTrayForwarderService.ScoreMatch(label, tokens) >= 70, process);
            Check(NativeTrayForwarderService.ScoreMatch("Show Hidden Icons", tokens) < 70, "overflow false match");
        }
        Log("StressTest: 11 simulated tray label matches passed.");
        Check(QrCodeHelper.GenerateQr(new string('é', 53)) != null &&
              QrCodeHelper.GenerateQr(new string('é', 54)) == null, "QR byte limit");
        Check(SearchActionService.EvaluateQuickAction("-40°C to F")?.CopyValue == (-40d).ToString("F2"), "negative temperature");
        Check(SearchActionService.EvaluateQuickAction("port 65536") == null, "invalid port");
        var config = ConfigService.Current;
        var original = config.QuickScripts;
        try
        {
            config.QuickScripts = [new() { Name = "Example extended", Command = "partial" }, new() { Name = "Example", Command = "exact" }];
            Check(SearchActionService.EvaluateQuickAction("> example")?.ScriptCommand == "exact", "exact script selection");
        }
        finally { config.QuickScripts = original; }
        Log("StressTest: search and QR boundary checks passed.");

        var procs = new[] { "chrome", "chromedriver", "svchost", "explorer" };
        Check(SearchActionService.MatchKillTargets("chrome", procs).SetEquals(["chrome"]) &&
              SearchActionService.MatchKillTargets("e", procs).Count == 0 &&
              SearchActionService.MatchKillTargets("svchost", procs).Count == 0 &&
              SearchActionService.MatchKillTargets("chro", procs).Count == 2, "kill targets");
        Check(StartMenuWindow.MatchRank(new() { Name = "Paint" }, "paint") < StartMenuWindow.MatchRank(new() { Name = "Paint 3D" }, "paint") &&
              StartMenuWindow.MatchRank(new() { Name = "Visual Studio Code" }, "vsc") < StartMenuWindow.MatchRank(new() { Name = "X", Category = "vsc" }, "vsc"), "search ranking");
        Check(!AppDiscoveryService.IsAuxiliaryShortcut("Helper Tool") && AppDiscoveryService.IsAuxiliaryShortcut("App Help"), "shortcut filter");
        string notepad = System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe");
        Check(RunDialogWindow.ParseCommand(notepad + " a.txt") == (notepad, "a.txt"), "run dialog parsing");
        string verRoot = System.IO.Directory.CreateTempSubdirectory("smartde_ver_").FullName;
        try
        {
            foreach (var v in new[] { "1.9.0", "1.10.0" })
                System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Directory.CreateDirectory(System.IO.Path.Combine(verRoot, v)).FullName, "a.exe"), "");
            Check(Win32ShellService.FindUpdatedVersionPath(System.IO.Path.Combine(verRoot, "1.2.0", "a.exe")) == System.IO.Path.Combine(verRoot, "1.10.0", "a.exe"), "updated app path");
        }
        finally { System.IO.Directory.Delete(verRoot, true); }
        Log("StressTest: Start menu and launch checks passed.");

        var layoutArea = new System.Drawing.Rectangle(0, 80, 1920, 900);
        Check(Win32ShellService.IsGameWindow("UnrealWindow", "x") && !Win32ShellService.IsGameWindow("Chrome_WidgetWin_1", "chrome") &&
            WindowRulesService.NormalizeProcess(" chrome.EXE ") == "chrome" &&
            layoutArea.Contains(WorkspaceLayoutService.KeepOnScreen(new(4000, 100, 800, 600), [layoutArea])) &&
            WorkspaceLayoutService.KeepOnScreen(new(100, 100, 800, 600), [layoutArea]).X == 100, "window management");
        Log("StressTest: window management checks passed.");
        RunServiceRegressionChecks();
    }

    private static void RunServiceRegressionChecks()
    {
        static void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"Regression check failed: {name}");
        }

        ClipboardService.ClearHistory();
        string longText = new string('x', 20000) + "end";
        Check(ClipboardService.AddText(longText) && ClipboardService.GetHistory()[0].Text == longText, "long clipboard text kept whole");
        Check(!ClipboardService.AddText(new string('x', ClipboardService.MaxTextLength + 1)), "oversized clipboard text skipped");
        Check(!ClipboardService.AddText("token=ghp_" + new string('a', 36)) && !ClipboardService.AddText("-----BEGIN RSA PRIVATE KEY-----") &&
            !ClipboardService.LooksLikeSecret("sk-learn task-list bearer of news"), "clipboard secrets skipped");
        for (int i = 0; i < 40; i++) ClipboardService.AddText($"entry {i}");
        ClipboardService.AddText("entry 20");
        Check(ClipboardService.GetHistory().Count == 30 && ClipboardService.GetHistory().Count(e => e.Text == "entry 20") == 1, "clipboard history limit");
        Check(ClipboardService.Preview("  a\r\nb", 10) == "a b" && ClipboardService.Preview("abcdef", 3) == "abc…", "clipboard preview");
        ClipboardService.ClearHistory();
        var px = new byte[] { 10, 20, 30, 0, 40, 50, 60, 128 };
        var src = System.Windows.Media.Imaging.BitmapSource.Create(2, 1, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, px, 8);
        var back = new byte[8];
        ClipboardService.ReadPng(ClipboardService.BuildImageData(src))?.CopyPixels(back, 8, 0);
        Check(back[7] == 128 && back[3] == 0, "clipboard PNG keeps transparency");
        var blank = System.Windows.Media.Imaging.BitmapSource.Create(2, 1, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[8], 8);
        ClipboardService.NormalizeAlpha(blank).CopyPixels(back, 8, 0);
        Check(back[3] == 255, "clipboard bitmap without alpha made opaque");
        Log("StressTest: clipboard checks passed.");

        string hash = new string('a', 64);
        const string dl = "https://github.com/Grouvya/SmartDE/releases/download/v20.1.0/";
        string releases = $$"""
            [{"tag_name":"v20.0.9","html_url":"https://github.com/Grouvya/SmartDE/releases/tag/v20.0.9","assets":[]},
             {"tag_name":"v99.0.0","draft":true},
             {"tag_name":"nightly"},
             {"tag_name":"v20.1.0","html_url":"https://github.com/Grouvya/SmartDE/releases/tag/v20.1.0","assets":[
               {"name":"other.zip.sha256","browser_download_url":"{{dl}}other.zip.sha256"},
               {"name":"SmartDE-v20.1.0-Setup-Ember.exe","state":"uploaded","digest":"sha256:{{hash}}","browser_download_url":"{{dl}}SmartDE-v20.1.0-Setup-Ember.exe"}]}]
            """;
        var rel = UpdateCheckerService.ParseLatestRelease(releases);
        Check(rel is { Tag: "v20.1.0", ChecksumUrl: null } && rel.SetupUrl != null && rel.SetupSha256 == hash, "updater finds edition installer");
        Check(UpdateCheckerService.IsNewer(rel!, new Version(20, 0, 9), false) && !UpdateCheckerService.IsNewer(rel!, new Version(20, 1, 0, 0), false), "updater version comparison");
        Check(UpdateCheckerService.ParseLatestRelease("[]") == null, "updater empty release list");
        Check(UpdateCheckerService.ParseLatestRelease(releases.Replace("/Grouvya/SmartDE/releases/download", "/Evil/SmartDE/releases/download"))?.SetupUrl == null, "updater rejects foreign assets");
        Check(UpdateCheckerService.IsInstallerName("SmartDE-v1-Setup.exe") && UpdateCheckerService.IsInstallerName("SmartDE-v1-Setup-Ember-v8.exe") &&
            !UpdateCheckerService.IsInstallerName("SmartDE-Setup.exe.zip") && !UpdateCheckerService.IsInstallerName("tool.exe"), "updater installer names");
        Check(UpdateCheckerService.ChecksumMatches($"\uFEFF{hash} *a.exe\r\n", "a.exe", hash, false) &&
            !UpdateCheckerService.ChecksumMatches($"{hash}  b.exe", "a.exe", hash, false), "updater checksum parsing");
        Check(UpdateCheckerService.VerifyAuthenticodeIfSigned(Environment.ProcessPath!), "updater signature check runs");
        Log("StressTest: updater checks passed.");

        var desk = new System.Drawing.Rectangle(-1920, -200, 3840, 1280);
        Check(ScreenCaptureHelper.ToPixels(new System.Windows.Rect(100, 100, 200, 100), desk, 1.5, 1.5) == new System.Drawing.Rectangle(-1770, -50, 300, 150), "capture region mapping");
        Check(desk.Contains(ScreenCaptureHelper.ToPixels(new System.Windows.Rect(2500, 800, 500, 500), desk, 1.5, 1.5)), "capture region clamped");
        var mon = new System.Windows.Rect(0, 0, 1920, 1080);
        var barSize = new System.Windows.Size(800, 44);
        foreach (var s in new[] { mon, new System.Windows.Rect(1800, 1000, 100, 70), new System.Windows.Rect(0, 0, 50, 50) })
            Check(mon.Contains(new System.Windows.Rect(ScreenCaptureHelper.PlaceToolbar(s, barSize, mon), barSize)), "capture toolbar on screen");
        Check(ScreenshotOverlayWindow.BuildFfmpegArgs(new System.Drawing.Rectangle(-1280, 0, 801, 601), "o.mp4") is var ff && ff.Contains("-1280") && ff.Contains("800x600"), "recorder arguments");
        Check(OcrService.ChooseScale(20000, 1000, 10000) * 20000 <= 10000 && OcrService.ChooseScale(300, 40, 10000) == 2, "OCR scaling");
        if (OcrService.CreateEngine() != null)
        {
            using var ocrBmp = new System.Drawing.Bitmap(600, 120);
            using (var g = System.Drawing.Graphics.FromImage(ocrBmp))
            using (var font = new System.Drawing.Font("Arial", 40))
            {
                g.Clear(System.Drawing.Color.White);
                g.DrawString("HELLO 12345", font, System.Drawing.Brushes.Black, 10, 20);
            }
            using var ms = new MemoryStream();
            ocrBmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
            ms.Position = 0;
            var frame = System.Windows.Media.Imaging.BitmapFrame.Create(ms, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            frame.Freeze();
            string read = System.Threading.Tasks.Task.Run(() => OcrService.ExtractTextFromImageAsync(frame)).GetAwaiter().GetResult();
            Check(read.Contains("12345"), $"OCR reads text (got '{read}')");
        }
        Log("StressTest: capture checks passed.");

        var d1 = SmartDeServiceHost.DecideRecovery(18, 0, false);
        var d2 = SmartDeServiceHost.DecideRecovery(21, d1.FastExits, false);
        var d3 = SmartDeServiceHost.DecideRecovery(18, d2.FastExits, false);
        Check(d2.Action == SmartDeServiceHost.RecoveryAction.Restart && d3.Action == SmartDeServiceHost.RecoveryAction.SafeRecovery, "watchdog crash loop enters safe recovery");
        Check(SmartDeServiceHost.DecideRecovery(10, 1, true).Action == SmartDeServiceHost.RecoveryAction.GiveUp &&
            SmartDeServiceHost.DecideRecovery(900, 2, false) == (SmartDeServiceHost.RecoveryAction.Restart, 0), "watchdog gives up and resets");
        Check(SmartDeServiceHost.IsHelperCommandLine("\"C:\\Smart DE\\GrouvyaDesktop.exe\" --open-folder \"C:\\\"") &&
            !SmartDeServiceHost.IsHelperCommandLine("\"C:\\Smart DE\\GrouvyaDesktop.exe\" --replace --from-service"), "watchdog ignores helper processes");
        using (var self = System.Diagnostics.Process.GetCurrentProcess())
            Check(SmartDeServiceHost.ReadCommandLine(self.Handle).Contains("--stress-test"), "watchdog reads command lines");
        Check(ServiceManager.ParseImagePath("\"C:\\Program Files\\Smart DE\\G.exe\" --service") == "C:\\Program Files\\Smart DE\\G.exe" &&
            ServiceManager.ParseImagePath("C:\\Program Files\\G.exe --service") == "C:\\Program Files\\G.exe", "watchdog image path");
        Check(StartupCrashLog.FindLatestCrash("[CRASH] at A:\nBoom\n[CRASH] at TaskScheduler.UnobservedTaskException:\nNoise") == "Boom", "crash summary skips background noise");
        Log("StressTest: watchdog checks passed.");

        NotificationService.ClearAll();
        bool wasFocus = NotificationService.IsFocusMode;
        NotificationService.IsFocusMode = true;
        NotificationService.AddToast("Check", "one", "body");
        NotificationService.AddToast("Check", "one", "body");
        NotificationService.AddToast("Check", "two", null!);
        Check(NotificationService.GetNotifications().Count == 2 && NotificationService.UnreadCount == 2, "silenced notifications counted once");
        NotificationService.RemoveNotification(NotificationService.GetNotifications()[0]);
        Check(NotificationService.UnreadCount == 1, "removing a notification lowers unread count");
        int ran = 0;
        NotificationService.AddToast("Check", "act", "", "Go", () => ran++);
        var act = NotificationService.GetNotifications()[0];
        NotificationService.InvokeAction(act); NotificationService.InvokeAction(act);
        Check(ran == 1, "notification action runs once");
        NotificationService.ClearAll();
        NotificationService.IsFocusMode = wasFocus;
        Check(NotificationService.ResolveWslOpenTarget("https://example.com/a") == "https://example.com/a" &&
            NotificationService.ResolveWslOpenTarget(Environment.SystemDirectory) != null &&
            NotificationService.ResolveWslOpenTarget(Path.Combine(Environment.SystemDirectory, "cmd.exe")) == null &&
            NotificationService.ResolveWslOpenTarget("ms-settings:display") == null &&
            NotificationService.ResolveWslOpenTarget("\\\\server\\share\\a.txt") == null, "WSL open targets");
        Check(NotificationService.IsAllowedWslRoot("\\\\wsl.localhost\\Ubuntu\\home") && NotificationService.IsAllowedWslRoot("\\\\wsl$\\Ubuntu") &&
            !NotificationService.IsAllowedWslRoot("\\\\wsl.localhost.evil\\x") && !NotificationService.IsAllowedWslRoot("C:\\a.exe:s.txt"), "WSL share paths");
        Check(NotificationService.ParseToastXml("<toast><visual><binding><text>Hi</text><text>There</text><text placement=\"attribution\">via</text></binding></visual></toast>") == ("Hi", "There"), "toast XML parsing");
        Check(NotificationService.IsToastWindow("Windows.UI.Core.CoreWindow", "New notification") &&
            !NotificationService.IsToastWindow("Windows.UI.Core.CoreWindow", "Notification Center"), "toast window detection");
        Check(NotificationService.ToastSignature(42, "Chat", "First") != NotificationService.ToastSignature(42, "Chat", "Second"),
            "different notifications sharing a window");
        Check(WorkAreaGuardService.RetryPlacement(1460, 1) && WorkAreaGuardService.RetryPlacement(1460, 2) &&
            !WorkAreaGuardService.RetryPlacement(1460, 3) && !WorkAreaGuardService.RetryPlacement(5, 1) &&
            !WorkAreaGuardService.RetryPlacement(1400, 1), "window placement retry limits");
        Check(MediaService.LooksLikeMediaWindow("Spotify", "Artist - Song") && !MediaService.LooksLikeMediaWindow("Spotify", "Spotify Premium") &&
            MediaService.LooksLikeMediaWindow("chrome", "Clip - YouTube - Google Chrome") && !MediaService.LooksLikeMediaWindow("notepad", "YouTube notes"), "media window detection");
        Log("StressTest: notification and media checks passed.");
        var before = new System.Collections.Generic.Dictionary<string, (long Rx, long Tx)> { ["a"] = (0, 0) };
        var after = new System.Collections.Generic.Dictionary<string, (long Rx, long Tx)> { ["a"] = (1_000_000, 0), ["new"] = (9_000_000_000, 5) };
        var rates = SystemMonitorService.NetworkRates(before, after, 1);
        Check(Math.Abs(rates.Down - 8) < 0.01 && rates.Up == 0, "network rate ignores new adapters");
        Check(SystemMonitorService.GpuEngineKey("pid_12_luid_0x0_0x1_phys_0_eng_0_engtype_3D") == "luid_0x0_0x1_phys_0_eng_0_engtype_3D", "gpu engine key");
        Check(SystemMonitorService.IsVirtualSwitch("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter") && !SystemMonitorService.IsVirtualSwitch("Ethernet", "Intel I225"), "virtual switch detection");
        _ = SystemMonitorService.Capture();
        System.Threading.Thread.Sleep(550);
        var stats = SystemMonitorService.Capture();
        Check(stats.GpuPercent >= 0 && stats.GpuPercent <= 100 && stats.RamTotalGb > 0, "stats sample");
        Log($"StressTest: gpu counters={SystemMonitorService.GpuSampleCount}, gpu={stats.GpuPercent:F1}%, adapter={stats.NetworkAdapterName}");
        var tcp = PortAndStartupService.ParseNetstatLine("  TCP    0.0.0.0:8080           0.0.0.0:0              ABHÖREN         1234");
        Check(tcp is { Port: 8080, Pid: 1234 } && PortAndStartupService.ConnectableEndpoint(tcp) == "127.0.0.1:8080", "localized listening port");
        Check(PortAndStartupService.ParseNetstatLine("  TCP    [::]:445   [::]:0   LISTENING   4")?.LocalAddress == "[::]", "ipv6 listening port");
        Check(PortAndStartupService.ParseNetstatLine("  TCP    10.0.0.2:5000   1.1.1.1:443   ESTABLISHED   99") == null, "connected port skipped");
        Check(PortAndStartupService.ParseNetstatLine("  UDP    0.0.0.0:5353    *:*     77") is { Protocol: "UDP", Pid: 77 }, "udp port");
        Check(PortAndStartupService.GetListeningPorts().Any(p => p.Protocol == "TCP"), "live tcp ports");
        Check(PortAndStartupService.IsProtected(1234, "csrss") && !PortAndStartupService.TryEndProcess(Environment.ProcessId, null, out _), "protected processes");
        Check(PortAndStartupService.IsDisabledFlag(new byte[] { 3, 0 }) && !PortAndStartupService.IsDisabledFlag(new byte[] { 2, 0 }), "disabled startup flag");
        Log("StressTest: resource monitor checks passed.");
        var logText = new StringBuilder();
        for (int i = 0; i < 6000; i++) logText.AppendLine(i == 10 ? "line 10 FAILED early" : $"line {i} " + new string('x', 60));
        using (var logStream = new MemoryStream(Encoding.UTF8.GetBytes(logText.ToString())))
        {
            var tail = LogViewerWindow.ReadTail(logStream, "All", "", 250);
            Check(tail.Count == 250 && tail[0].StartsWith("line 5750 ") && tail[^1].StartsWith("line 5999 "), "log tail");
            Check(LogViewerWindow.ReadTail(logStream, "Errors", "", 250).Single() == "line 10 FAILED early", "log filter reaches old lines");
        }
        var iconA = IconHelper.GetListedFolderIcon(Path.Combine(Path.GetTempPath(), "smartde-none-a"), FileAttributes.Directory);
        var iconB = IconHelper.GetListedFolderIcon(Path.Combine(Path.GetTempPath(), "smartde-none-b"), FileAttributes.Directory);
        Check(iconA != null && ReferenceEquals(iconA, iconB) && iconA.IsFrozen, "shared folder icon");
        Log("StressTest: window startup checks passed.");
        RunDesktopFeatureRegressionChecks();
    }
}
