using System;
using System.Text;
using GrouvyaDesktop.Services;
using GrouvyaDesktop.Views;

namespace GrouvyaDesktop;

public partial class App
{
    private static void RunRegressionChecks()
    {
        static void Check(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException($"Regression check failed: {name}");
        }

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
    }
}
