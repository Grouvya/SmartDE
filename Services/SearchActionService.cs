using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    public class SpotlightResult
    {
        public string Title { get; set; } = "";
        public string Subtitle { get; set; } = "";
        public string ActionTarget { get; set; } = "";
        public bool IsCopyAction { get; set; }
        public string CopyValue { get; set; } = "";
        public bool IsScriptAction { get; set; }
        public string ScriptShell { get; set; } = "PowerShell";
        public string ScriptCommand { get; set; } = "";
        public bool IsKillProcess { get; set; }
        public string TargetProcessName { get; set; } = "";
        public bool IsQrAction { get; set; }
        public HashSet<string> KillProcessNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static class SearchActionService
    {
        private static readonly Regex MathLike = new(@"^[0-9\s\+\-\*\/\(\)\.%]+$", RegexOptions.Compiled);
        private static readonly Regex ConvertLike = new(@"^([+-]?\d+(?:\.\d+)?)\s*(°?[a-zA-Z]+)\s+(?:to|in)\s+(°?[a-zA-Z]+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Dictionary<string, double> CurrencyUsdRates = new(StringComparer.OrdinalIgnoreCase)
        {
            ["USD"] = 1.0, ["EUR"] = 0.92, ["GBP"] = 0.79, ["JPY"] = 154.0, ["CAD"] = 1.39,
            ["AUD"] = 1.53, ["CHF"] = 0.88, ["CNY"] = 7.24, ["PLN"] = 4.05, ["UAH"] = 41.2,
            ["GEL"] = 2.75, ["TRY"] = 34.5, ["INR"] = 84.4, ["BRL"] = 5.75, ["SEK"] = 10.8,
            ["NOK"] = 11.0, ["DKK"] = 6.86, ["CZK"] = 23.4, ["KRW"] = 1395.0
        };

        public static SpotlightResult? EvaluateQuickAction(string rawQuery)
        {
            if (string.IsNullOrWhiteSpace(rawQuery)) return null;
            string q = rawQuery.Trim();

            if (q.StartsWith("wslfind:", StringComparison.OrdinalIgnoreCase))
            {
                string term = q.Substring(8).Trim();
                if (!string.IsNullOrEmpty(term))
                {
                    string safeTerm = term.Replace("'", "'\\''").Replace("\r", "").Replace("\n", "");
                    return new SpotlightResult
                    {
                        Title = $"Search WSL Home: {term}",
                        Subtitle = "Find matching files inside your default WSL distro",
                        IsScriptAction = true,
                        ScriptShell = "WSL",
                        ScriptCommand = $"find ~ -iname '*{safeTerm}*' 2>/dev/null | head -n 40"
                    };
                }
            }

            // 0. WSL Quick Actions ("wsl: <cmd>", "apt: <pkg>", "dnf: <pkg>")
            if (q.StartsWith("wsl:", StringComparison.OrdinalIgnoreCase))
            {
                string wslCmd = q.Substring(4).Trim();
                if (!string.IsNullOrEmpty(wslCmd))
                {
                    return new SpotlightResult
                    {
                        Title = $"Run in WSL: {wslCmd}",
                        Subtitle = "Execute command in your default WSL Linux distro",
                        IsScriptAction = true,
                        ScriptShell = "WSL",
                        ScriptCommand = wslCmd
                    };
                }
            }
            if (q.StartsWith("apt:", StringComparison.OrdinalIgnoreCase) || q.StartsWith("dnf:", StringComparison.OrdinalIgnoreCase))
            {
                string rawPkgs = q.Substring(4).Trim();
                string mgr = q.StartsWith("apt:", StringComparison.OrdinalIgnoreCase) ? "sudo apt-get update && sudo apt-get install -y" : "sudo dnf install -y";
                var tokens = rawPkgs.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length > 0 && tokens.All(t => Regex.IsMatch(t, @"^[a-zA-Z0-9][a-zA-Z0-9.+\-:_]*$") && !t.EndsWith('-')))
                {
                    string safePkgs = string.Join(" ", tokens);
                    return new SpotlightResult
                    {
                        Title = $"Install Linux Package: {safePkgs}",
                        Subtitle = $"Run '{mgr} {safePkgs}' in WSL",
                        IsScriptAction = true,
                        ScriptShell = "WSL",
                        ScriptCommand = $"{mgr} -- {safePkgs}"
                    };
                }
            }

            // 0. Quick Text Snippets (";alias")
            if (q.StartsWith(";") && ConfigService.Current.TextSnippets.TryGetValue(q, out var rawSnippet))
            {
                string expanded = ClipboardService.ExpandSnippetVariables(rawSnippet);
                return new SpotlightResult
                {
                    Title = $"Snippet {q}: {expanded}",
                    Subtitle = "Click or Enter to copy expanded snippet",
                    IsCopyAction = true,
                    CopyValue = expanded
                };
            }

            // 0. Quick Scripts ("> scriptname" or "> powershell cmd" or matching configured script name)
            if (q.StartsWith(">"))
            {
                string cmdPart = q.Substring(1).Trim();
                if (!string.IsNullOrEmpty(cmdPart))
                {
                    var scripts = ConfigService.Current.QuickScripts;
                    var matched = scripts.FirstOrDefault(s => string.Equals(s.Name, cmdPart, StringComparison.OrdinalIgnoreCase))
                        ?? scripts.FirstOrDefault(s => s.Name?.Contains(cmdPart, StringComparison.OrdinalIgnoreCase) == true);
                    if (matched != null)
                    {
                        return new SpotlightResult
                        {
                            Title = $"Run Script: {matched.Name}",
                            Subtitle = $"[{matched.Shell}] {matched.Command}",
                            IsScriptAction = true,
                            ScriptShell = matched.Shell,
                            ScriptCommand = matched.Command
                        };
                    }

                    return new SpotlightResult
                    {
                        Title = $"Run PowerShell: {cmdPart}",
                        Subtitle = "Execute command in PowerShell",
                        IsScriptAction = true,
                        ScriptShell = "PowerShell",
                        ScriptCommand = cmdPart
                    };
                }
            }

            var exactScript = ConfigService.Current.QuickScripts.FirstOrDefault(s =>
                !string.IsNullOrWhiteSpace(s.Name) && s.Name.Equals(q, StringComparison.OrdinalIgnoreCase));
            if (exactScript != null)
            {
                return new SpotlightResult
                {
                    Title = $"Run Script: {exactScript.Name}",
                    Subtitle = $"[{exactScript.Shell}] {exactScript.Command}",
                    IsScriptAction = true,
                    ScriptShell = exactScript.Shell,
                    ScriptCommand = exactScript.Command
                };
            }

            // 0b. Unit & Currency Conversion (e.g. "100 km to mi", "50 USD to EUR", "72 F to C")
            var conv = TryConvertUnitOrCurrency(q);
            if (conv != null) return conv;

            // 1. Calculator: "= 2+2" or pure math expression containing an operator
            string expr = q.StartsWith("=") ? q.Substring(1).Trim() : q;
            bool explicitCalc = q.StartsWith("=");
            bool hyphenOnly = expr.Contains('-') && !expr.Any(c => c is '+' or '*' or '/' or '%') && !explicitCalc;
            if ((explicitCalc || (!hyphenOnly && expr.Any(c => c is '+' or '-' or '*' or '/' or '%'))) &&
                MathLike.IsMatch(expr) && expr.Any(char.IsDigit))
            {
                try
                {
                    using var dt = new DataTable { Locale = System.Globalization.CultureInfo.InvariantCulture };
                    object? res = dt.Compute(expr, null);
                    if (res != null && res != DBNull.Value && (res is not double number || double.IsFinite(number)))
                    {
                        string val = Convert.ToString(res, System.Globalization.CultureInfo.InvariantCulture) ?? "";
                        return new SpotlightResult
                        {
                            Title = $"= {val}",
                            Subtitle = $"Calculator ({expr}) — Click or press Enter to copy",
                            IsCopyAction = true,
                            CopyValue = val
                        };
                    }
                }
                catch { }
            }

            // 2. Web Search: "g <query>" or "yt <query>"
            if (q.StartsWith("g ", StringComparison.OrdinalIgnoreCase) && q.Length > 2)
            {
                string term = q.Substring(2).Trim();
                return new SpotlightResult
                {
                    Title = $"Search Google for \"{term}\"",
                    Subtitle = "Open in default browser",
                    ActionTarget = $"https://www.google.com/search?q={Uri.EscapeDataString(term)}"
                };
            }
            if (q.StartsWith("yt ", StringComparison.OrdinalIgnoreCase) && q.Length > 3)
            {
                string term = q.Substring(3).Trim();
                return new SpotlightResult
                {
                    Title = $"Search YouTube for \"{term}\"",
                    Subtitle = "Open in default browser",
                    ActionTarget = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(term)}"
                };
            }

            // 3. Direct URL
            if (q.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                q.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return new SpotlightResult
                {
                    Title = $"Open URL: {q}",
                    Subtitle = "Launch in browser",
                    ActionTarget = q
                };
            }

            // 4. Dev & System Quick Commands
            if (q.Equals("uuid", StringComparison.OrdinalIgnoreCase) || q.Equals("guid", StringComparison.OrdinalIgnoreCase))
            {
                string g = Guid.NewGuid().ToString();
                return new SpotlightResult
                {
                    Title = g,
                    Subtitle = "Generated GUID / UUID — Click or Enter to copy",
                    IsCopyAction = true,
                    CopyValue = g
                };
            }

            if (q.Equals("ip", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var ips = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                        .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up &&
                                    n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                        .Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        .Select(a => a.Address.ToString())
                        .Distinct()
                        .ToList();
                    string joined = ips.Count > 0 ? string.Join(", ", ips) : "127.0.0.1";
                    return new SpotlightResult
                    {
                        Title = $"Local IP: {joined}",
                        Subtitle = "Click or Enter to copy IPv4 address",
                        IsCopyAction = true,
                        CopyValue = ips.FirstOrDefault() ?? "127.0.0.1"
                    };
                }
                catch { }
            }

            if (q.Equals("utc", StringComparison.OrdinalIgnoreCase) || q.Equals("time", StringComparison.OrdinalIgnoreCase))
            {
                string iso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
                return new SpotlightResult
                {
                    Title = $"UTC: {iso}",
                    Subtitle = $"Local: {DateTime.Now:HH:mm:ss} — Click or Enter to copy ISO",
                    IsCopyAction = true,
                    CopyValue = iso
                };
            }

            if (Regex.IsMatch(q, @"^#[0-9a-fA-F]{6}$"))
            {
                int r = Convert.ToInt32(q.Substring(1, 2), 16);
                int g = Convert.ToInt32(q.Substring(3, 2), 16);
                int b = Convert.ToInt32(q.Substring(5, 2), 16);
                string rgb = $"rgb({r}, {g}, {b})";
                return new SpotlightResult
                {
                    Title = $"{q.ToUpperInvariant()} → {rgb}",
                    Subtitle = "Click or Enter to copy RGB color",
                    IsCopyAction = true,
                    CopyValue = rgb
                };
            }

            if (q.StartsWith("b64 ", StringComparison.OrdinalIgnoreCase) && q.Length > 4)
            {
                string raw = q.Substring(4);
                string encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(raw));
                return new SpotlightResult
                {
                    Title = $"Base64: {encoded}",
                    Subtitle = "Click or Enter to copy Base64",
                    IsCopyAction = true,
                    CopyValue = encoded
                };
            }

            if (q.StartsWith("kill ", StringComparison.OrdinalIgnoreCase) && q.Length > 5)
            {
                string proc = q.Substring(5).Trim();
                if (proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) proc = proc[..^4];
                var running = new List<string>();
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    using (p)
                    {
                        try
                        {
                            if (p.Id != Environment.ProcessId && p.Id > 4 && p.SessionId != 0) running.Add(p.ProcessName);
                        }
                        catch { }
                    }
                }
                var names = MatchKillTargets(proc, running);
                int count = running.Count(names.Contains);
                string shown = string.Join(", ", names.OrderBy(n => n).Take(4)) + (names.Count > 4 ? ", ..." : "");
                return new SpotlightResult
                {
                    Title = count > 0 ? $"Kill Process: {shown} ({count} running)" : $"Kill Process: {proc} (not found)",
                    Subtitle = count > 0 ? "Terminate these processes immediately"
                        : "Type the full process name, or at least 3 letters of its start",
                    IsKillProcess = true,
                    TargetProcessName = proc,
                    KillProcessNames = names
                };
            }

            if (q.StartsWith("port ", StringComparison.OrdinalIgnoreCase) && int.TryParse(q.Substring(5).Trim(), out int portNum) && portNum is >= 1 and <= 65535)
            {
                bool inUse = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties()
                    .GetActiveTcpListeners().Any(ep => ep.Port == portNum);
                return new SpotlightResult
                {
                    Title = inUse ? $"Port {portNum}: LISTENING" : $"Port {portNum}: Free",
                    Subtitle = inUse ? "TCP listener active — Click or Enter to copy localhost URL" : "No active TCP listener on this port",
                    IsCopyAction = true,
                    CopyValue = $"http://localhost:{portNum}"
                };
            }

            if (q.StartsWith("qr ", StringComparison.OrdinalIgnoreCase) && q.Length > 3)
            {
                string payload = q.Substring(3).Trim();
                return new SpotlightResult
                {
                    Title = $"Generate QR Code: {payload}",
                    Subtitle = "Click or Enter to generate & copy QR image to clipboard",
                    IsQrAction = true,
                    CopyValue = payload
                };
            }

            if (q.Equals("json", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string clip = System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : "";
                    if (!string.IsNullOrWhiteSpace(clip))
                    {
                        using var doc = System.Text.Json.JsonDocument.Parse(clip);
                        string pretty = System.Text.Json.JsonSerializer.Serialize(doc, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                        return new SpotlightResult
                        {
                            Title = "Format Clipboard JSON",
                            Subtitle = "Valid JSON detected — Click or Enter to copy pretty-printed JSON",
                            IsCopyAction = true,
                            CopyValue = pretty
                        };
                    }
                }
                catch { }
            }

            return null;
        }

        private static readonly HashSet<string> ProtectedProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "csrss", "winlogon", "wininit", "lsass", "services", "smss", "svchost", "dwm", "fontdrvhost", "sihost", "GrouvyaDesktop"
        };

        /// <summary>Exact name matches win; otherwise a prefix of at least three characters.</summary>
        internal static HashSet<string> MatchKillTargets(string query, IEnumerable<string> running)
        {
            var candidates = running.Where(n => !ProtectedProcesses.Contains(n)).ToList();
            var exact = new HashSet<string>(candidates.Where(n => n.Equals(query, StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
            if (exact.Count > 0 || query.Length < 3) return exact;
            return new HashSet<string>(candidates.Where(n => n.StartsWith(query, StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
        }

        private static string QuoteWinArg(string value)
        {
            var sb = new System.Text.StringBuilder(value.Length + 4);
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

        public static void RunQuickScript(string shell, string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return;
            try
            {
                var (exe, args) = shell.ToUpperInvariant() switch
                {
                    "CMD" => ("cmd.exe", $"/k {command}"),
                    "WSL" => ("wsl.exe", $"--exec bash -lc {QuoteWinArg($"{command}; exec bash")}"),
                    _ => ("powershell.exe", $"-NoExit -Command {QuoteWinArg(command)}")
                };
                using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = args,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Quick Script", "Couldn't run script", ex.Message);
            }
        }

        private static SpotlightResult? TryConvertUnitOrCurrency(string q)
        {
            var m = ConvertLike.Match(q);
            if (!m.Success) return null;

            if (!double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double val))
                return null;

            if (!double.IsFinite(val)) return null;
            string from = m.Groups[2].Value.TrimStart('°').ToUpperInvariant();
            string to = m.Groups[3].Value.TrimStart('°').ToUpperInvariant();

            // Currency
            if (CurrencyUsdRates.TryGetValue(from, out double fromRate) &&
                CurrencyUsdRates.TryGetValue(to, out double toRate))
            {
                double converted = (val / fromRate) * toRate;
                string ans = $"{converted:F2} {to}";
                return new SpotlightResult
                {
                    Title = $"= {ans}",
                    Subtitle = $"Currency ({val} {from} → {to}) — Click or Enter to copy",
                    IsCopyAction = true,
                    CopyValue = $"{converted:F2}"
                };
            }

            // Temperature
            double? tempOut = (from, to) switch
            {
                ("C", "F") => val * 9.0 / 5.0 + 32.0,
                ("F", "C") => (val - 32.0) * 5.0 / 9.0,
                ("K", "F") => (val - 273.15) * 1.8 + 32,
                ("F", "K") => (val - 32) / 1.8 + 273.15,
                ("C", "K") => val + 273.15,
                ("K", "C") => val - 273.15,
                _ => null
            };
            if (tempOut.HasValue)
            {
                string ans = $"{tempOut.Value:F2} {to}";
                return new SpotlightResult
                {
                    Title = $"= {ans}",
                    Subtitle = $"Temperature ({val} {from} → {to}) — Click or Enter to copy",
                    IsCopyAction = true,
                    CopyValue = $"{tempOut.Value:F2}"
                };
            }

            // Length (base: meters)
            double? lenFrom = from switch { "M" => 1.0, "KM" => 1000.0, "CM" => 0.01, "MM" => 0.001, "MI" or "MILES" => 1609.344, "FT" => 0.3048, "IN" => 0.0254, _ => null };
            double? lenTo = to switch { "M" => 1.0, "KM" => 1000.0, "CM" => 0.01, "MM" => 0.001, "MI" or "MILES" => 1609.344, "FT" => 0.3048, "IN" => 0.0254, _ => null };
            if (lenFrom.HasValue && lenTo.HasValue)
            {
                double res = (val * lenFrom.Value) / lenTo.Value;
                return new SpotlightResult
                {
                    Title = $"= {res:G6} {to}",
                    Subtitle = $"Length ({val} {from} → {to}) — Click or Enter to copy",
                    IsCopyAction = true,
                    CopyValue = $"{res:G6}"
                };
            }

            // Weight (base: grams)
            double? wtFrom = from switch { "G" => 1.0, "KG" => 1000.0, "LB" or "LBS" => 453.59237, "OZ" => 28.3495, _ => null };
            double? wtTo = to switch { "G" => 1.0, "KG" => 1000.0, "LB" or "LBS" => 453.59237, "OZ" => 28.3495, _ => null };
            if (wtFrom.HasValue && wtTo.HasValue)
            {
                double res = (val * wtFrom.Value) / wtTo.Value;
                return new SpotlightResult
                {
                    Title = $"= {res:G6} {to}",
                    Subtitle = $"Weight ({val} {from} → {to}) — Click or Enter to copy",
                    IsCopyAction = true,
                    CopyValue = $"{res:G6}"
                };
            }

            // Data (base: KB)
            double? dataFrom = from switch { "KB" => 1.0, "MB" => 1024.0, "GB" => 1024.0 * 1024.0, "TB" => 1024.0 * 1024.0 * 1024.0, _ => null };
            double? dataTo = to switch { "KB" => 1.0, "MB" => 1024.0, "GB" => 1024.0 * 1024.0, "TB" => 1024.0 * 1024.0 * 1024.0, _ => null };
            if (dataFrom.HasValue && dataTo.HasValue)
            {
                double res = (val * dataFrom.Value) / dataTo.Value;
                return new SpotlightResult
                {
                    Title = $"= {res:G6} {to}",
                    Subtitle = $"Data ({val} {from} → {to}) — Click or Enter to copy",
                    IsCopyAction = true,
                    CopyValue = $"{res:G6}"
                };
            }

            return null;
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid id,
            uint flags, IntPtr token, out IntPtr path);

        /// <summary>The user's Downloads folder, including when it was moved to another drive.</summary>
        internal static string GetDownloadsFolder()
        {
            IntPtr ptr = IntPtr.Zero;
            try
            {
                if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out ptr) == 0 &&
                    System.Runtime.InteropServices.Marshal.PtrToStringUni(ptr) is { Length: > 0 } path)
                    return path;
            }
            catch { }
            finally { if (ptr != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(ptr); }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        public static List<AppEntry> SearchLocalFiles(string query, int maxResults = 12)
        {
            var results = new List<AppEntry>();
            if (string.IsNullOrWhiteSpace(query) || query.Trim().Length < 2) return results;

            string q = query.Trim();
            string[] dirs =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                GetDownloadsFolder(),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            };

            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir)) continue;
                try
                {
                    foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
                    {
                        string name = Path.GetFileName(entry);
                        if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!name.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                        try { if ((File.GetAttributes(entry) & FileAttributes.Hidden) != 0) continue; }
                        catch { continue; }

                        bool isDir = Directory.Exists(entry);
                        results.Add(new AppEntry
                        {
                            Name = name,
                            TargetPath = entry,
                            Category = isDir ? "Folders" : "Local Files",
                            Icon = IconHelper.GetIconForPath(entry, isDir)
                        });
                        if (results.Count >= maxResults) return results;
                    }
                }
                catch { }
            }
            return results;
        }
    }
}
