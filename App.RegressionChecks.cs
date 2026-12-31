using System;
using System.Text;
using System.IO;
using System.Linq;
using GrouvyaDesktop.Services;
using GrouvyaDesktop.Views;

namespace GrouvyaDesktop;

public partial class App
{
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
    }
}
