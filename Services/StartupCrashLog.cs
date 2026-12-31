using System;
using System.IO;
using System.Threading.Tasks;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Startup crash capture (19.8.5) — the app's last-resort black box.
    ///
    /// Why this exists: 19.8.4 could fail to start on a real machine with
    /// literally nothing happening — no window, no error dialog — and the
    /// only log (app.log, under %AppData%) gave no clue from the outside.
    /// This writer is deliberately primitive: plain System.IO, no
    /// GrouvyaDesktop types, no config, no JSON — so it works even when
    /// the failure is "half the app cannot load". Program.Main installs
    /// the handlers and writes a launch marker BEFORE anything else runs;
    /// every later breadcrumb (silent exits, OnStartup completion) and
    /// every captured exception lands in the same file, so a single file
    /// next to the exe tells the whole story of a launch:
    ///   • no file at all        → the process never reached managed code
    ///                             (host / bundle / packaging failure);
    ///   • LAUNCH, then CRASH    → managed startup died, exception inside;
    ///   • LAUNCH, then "SILENT EXIT" → a by-design exit path fired
    ///                             (e.g. the single-instance mutex);
    ///   • LAUNCH, then "OnStartup completed" → startup itself was fine.
    ///
    /// Targets (each written independently — one failing location can
    /// never break the other):
    ///   1. "startup-crash.txt" next to the exe;
    ///   2. "%TEMP%\GrouvyaDesktop-startup-crash.txt".
    /// </summary>
    public static class StartupCrashLog
    {
        private static readonly object _lock = new();

        /// <summary>Registers the process-wide handlers. Called as the
        /// very first statement of Program.Main, before any other code
        /// runs. Never throws.</summary>
        public static void InstallHandlers()
        {
            try
            {
                AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                    WriteCrash("AppDomain.UnhandledException", args.ExceptionObject);
            }
            catch { }
            try
            {
                TaskScheduler.UnobservedTaskException += (_, args) =>
                {
                    // These do not end the process, so keep them apart from real crashes.
                    Append("WARN", $"at TaskScheduler.UnobservedTaskException:{Environment.NewLine}{args.Exception}");
                    try { args.SetObserved(); } catch { }
                };
            }
            catch { }
        }

        /// <summary>Breadcrumb written by Program.Main on entry: proves
        /// managed code was reached, and records how the process was
        /// started (double-click = no arguments).</summary>
        public static void WriteLaunch(string[] args)
        {
            string argText = args == null || args.Length == 0 ? "(none)" : $"{args.Length} omitted";
            Append("LAUNCH",
                $"Smart DE process started (pid {Environment.ProcessId}, exe '{Environment.ProcessPath}', args: {argText})");
        }

        /// <summary>Breadcrumb for by-design exits and milestones.</summary>
        public static void WriteEvent(string message) => Append("EVENT", message);

        public static string GetLatestCrashSummary()
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "GrouvyaDesktop-startup-crash.txt");
                if (!File.Exists(path)) return "No startup exception logged.";
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                int tailLength = (int)Math.Min(file.Length, 64 * 1024);
                file.Seek(-tailLength, SeekOrigin.End);
                byte[] tail = new byte[tailLength];
                int read = file.Read(tail, 0, tail.Length);
                string text = System.Text.Encoding.UTF8.GetString(tail, 0, read);
                string? detail = FindLatestCrash(text);
                if (detail == null) return "No startup exception logged.";
                detail = string.Join(" ", detail.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                return detail.Length > 130 ? detail[..127] + "…" : detail;
            }
            catch (Exception ex) { return $"Startup log unavailable: {ex.Message}"; }
        }

        internal static string? FindLatestCrash(string text)
        {
            int crashAt = text.LastIndexOf("[CRASH]", StringComparison.OrdinalIgnoreCase);
            while (crashAt >= 0)
            {
                var lines = text[crashAt..].Split(new[] { "\r\n", "\n" }, 3, StringSplitOptions.RemoveEmptyEntries);
                if (!lines[0].Contains("UnobservedTaskException", StringComparison.Ordinal))
                    return lines.Length > 1 ? lines[1].Trim() : "Exception details were not recorded.";
                crashAt = crashAt == 0 ? -1 : text.LastIndexOf("[CRASH]", crashAt - 1, StringComparison.OrdinalIgnoreCase);
            }
            return null;
        }

        /// <summary>Full exception dump: type, message, stack trace and
        /// inner exceptions (Exception.ToString() includes all of them).</summary>
        public static void WriteCrash(string source, object? exceptionObject)
        {
            string dump = exceptionObject?.ToString() ?? "(no exception object)";
            Append("CRASH", $"at {source}:{Environment.NewLine}{dump}");
        }

        private static void Append(string kind, string text)
        {
            string line =
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{kind}] {text}{Environment.NewLine}";
            foreach (string path in TargetPaths())
            {
                if (path.Length == 0) continue;
                try
                {
                    lock (_lock)
                    {
                        if (kind == "LAUNCH" && new FileInfo(path) is { Exists: true, Length: > 1024 * 1024 })
                            File.Move(path, path + ".old", overwrite: true);
                        File.AppendAllText(path, line);
                    }
                }
                catch { /* one failing location must never break the other */ }
            }
        }

        private static string[] TargetPaths()
        {
            string exeDirFile = "";
            string tempFile = "";
            try
            {
                string dir = AppContext.BaseDirectory;
                if (string.IsNullOrWhiteSpace(dir))
                {
                    string? processPath = Environment.ProcessPath;
                    dir = string.IsNullOrWhiteSpace(processPath) ? "" : (Path.GetDirectoryName(processPath) ?? "");
                }
                if (!string.IsNullOrWhiteSpace(dir))
                    exeDirFile = Path.Combine(dir, "startup-crash.txt");
            }
            catch { }
            try
            {
                tempFile = Path.Combine(Path.GetTempPath(), "GrouvyaDesktop-startup-crash.txt");
            }
            catch { }
            return new[] { exeDirFile, tempFile };
        }
    }
}
