using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    public class PortEntry
    {
        public string Protocol { get; set; } = "TCP";
        public string LocalAddress { get; set; } = "";
        public int Port { get; set; }
        public int Pid { get; set; }
        public string ProcessName { get; set; } = "";
        public long StartTimeTicks { get; set; }
    }

    public class StartupEntry
    {
        public string Name { get; set; } = "";
        public string Command { get; set; } = "";
        public string Source { get; set; } = "HKCU Run";
        public bool CanRemove { get; set; }
        public bool DisabledInWindows { get; set; }
    }

    public static class PortAndStartupService
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        public static string? LastPortScanError { get; private set; }

        public static List<PortEntry> GetListeningPorts()
        {
            var result = new List<PortEntry>();
            LastPortScanError = null;
            try
            {
                var procMap = new Dictionary<int, (string Name, long Start)>();
                var allProcs = Process.GetProcesses();
                try
                {
                    foreach (var p in allProcs)
                    {
                        try
                        {
                            long start = 0;
                            try { start = p.StartTime.ToUniversalTime().Ticks; } catch { }
                            procMap[p.Id] = (p.ProcessName, start);
                        }
                        catch { }
                    }
                }
                finally
                {
                    foreach (var p in allProcs)
                    {
                        try { p.Dispose(); } catch { }
                    }
                }

                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netstat.exe"), "-ano")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi);
                string output = "";
                if (proc != null)
                {
                    var outTask = proc.StandardOutput.ReadToEndAsync();
                    _ = proc.StandardError.ReadToEndAsync();
                    if (!proc.WaitForExit(8000))
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                        LastPortScanError = "The port scan timed out.";
                    }
                    output = outTask.Wait(1000) ? outTask.Result : "";
                    if (LastPortScanError == null && string.IsNullOrWhiteSpace(output))
                        LastPortScanError = "The port scan returned no output.";
                }
                else LastPortScanError = "Windows could not start the port scan.";

                foreach (var rawLine in output.Split('\n'))
                {
                    var entry = ParseNetstatLine(rawLine);
                    if (entry == null) continue;
                    if (procMap.TryGetValue(entry.Pid, out var procInfo))
                    {
                        entry.ProcessName = procInfo.Name;
                        entry.StartTimeTicks = procInfo.Start;
                    }
                    else entry.ProcessName = $"PID {entry.Pid}";
                    result.Add(entry);
                }
            }
            catch (Exception ex)
            {
                LastPortScanError = ex.Message;
                AppLog.Write($"Port scan failed: {ex.Message}");
            }

            return result
                .GroupBy(p => (p.Protocol, p.Port, p.Pid))
                // Prefer the address that shows the widest exposure.
                .Select(g => g.OrderBy(p => IsLoopback(p.LocalAddress) ? 1 : 0).First())
                .OrderBy(p => p.Port)
                .ThenBy(p => p.Protocol)
                .ToList();
        }

        private static bool IsLoopback(string address) =>
            address.StartsWith("127.", StringComparison.Ordinal) || address == "[::1]";

        /// <summary>Windows translates the state column, so a listening TCP socket is recognized by its empty remote address.</summary>
        internal static PortEntry? ParseNetstatLine(string line)
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4) return null;
            string proto = parts[0].ToUpperInvariant();
            if (proto == "TCP")
            {
                if (parts.Length < 5 || parts[2] is not ("0.0.0.0:0" or "[::]:0")) return null;
            }
            else if (proto != "UDP" || parts.Length != 4) return null;

            int colon = parts[1].LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(parts[1][(colon + 1)..], out int port) || !int.TryParse(parts[^1], out int pid)) return null;
            return new PortEntry { Protocol = proto, LocalAddress = parts[1][..colon], Port = port, Pid = pid };
        }

        /// <summary>A wildcard bind address can't be connected to, so offer the loopback address.</summary>
        internal static string ConnectableEndpoint(PortEntry p) => p.LocalAddress switch
        {
            "0.0.0.0" => $"127.0.0.1:{p.Port}",
            "[::]" => $"[::1]:{p.Port}",
            _ => $"{p.LocalAddress}:{p.Port}"
        };

        private static readonly HashSet<string> ProtectedSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "system", "idle", "registry", "secure system", "smss", "csrss", "wininit", "winlogon",
            "services", "lsass", "lsaiso", "svchost", "dwm", "fontdrvhost",
            "memory compression", "explorer", "sihost", "taskhostw"
        };

        public static bool IsProtected(int pid, string name) =>
            pid <= 4 || pid == Environment.ProcessId || ProtectedSystemProcesses.Contains(name);

        public static bool KillProcess(int pid) => TryEndProcess(pid, null, out _);

        /// <summary>Ends a process and waits briefly for it to exit. Blocks, so call it off the UI thread.</summary>
        public static bool TryEndProcess(int pid, string? expectedName, out string error) =>
            TryEndProcess(pid, expectedName, 0, out error);

        public static bool TryEndProcess(int pid, string? expectedName, long expectedStartTicks, out string error)
        {
            error = "";
            if (pid == Environment.ProcessId) { error = "Smart DE can't end itself from here."; return false; }
            if (pid <= 4) { error = "This is a protected Windows process."; return false; }
            try
            {
                using var p = Process.GetProcessById(pid);
                string name = p.ProcessName;
                // Windows reuses process IDs, so make sure this is still the process the user picked.
                if (expectedName != null && !name.Equals(expectedName, StringComparison.OrdinalIgnoreCase))
                {
                    error = $"{expectedName} has already exited.";
                    return false;
                }
                if (expectedStartTicks != 0)
                {
                    try
                    {
                        if (p.StartTime.ToUniversalTime().Ticks != expectedStartTicks)
                        {
                            error = $"{expectedName ?? name} has already exited.";
                            return false;
                        }
                    }
                    catch
                    {
                        error = $"Could not verify that {expectedName ?? name} is still the same process.";
                        return false;
                    }
                }
                if (ProtectedSystemProcesses.Contains(name))
                {
                    error = $"{name} is a protected Windows process.";
                    return false;
                }
                p.Kill();
                if (!p.WaitForExit(3000))
                {
                    error = $"{name} is still running.";
                    return false;
                }
                return true;
            }
            catch (ArgumentException) { error = $"{expectedName ?? "The process"} has already exited."; }
            catch (InvalidOperationException) { error = $"{expectedName ?? "The process"} has already exited."; }
            catch (System.ComponentModel.Win32Exception) { error = $"Windows denied access to {expectedName ?? "the process"}. It may be running as administrator."; }
            catch (Exception ex) { error = ex.Message; }
            return false;
        }

        public static List<StartupEntry> GetStartupEntries()
        {
            var list = new List<StartupEntry>();
            AddRunEntries(list, Registry.CurrentUser, RunKey, "Run", "HKCU Run", true);
            AddRunEntries(list, Registry.LocalMachine, RunKey, "Run", "HKLM Run", false);
            AddRunEntries(list, Registry.LocalMachine, Run32Key, "Run32", "HKLM Run (32-bit)", false);
            AddFolderEntries(list, Environment.SpecialFolder.Startup, Registry.CurrentUser, "Startup Folder", true);
            AddFolderEntries(list, Environment.SpecialFolder.CommonStartup, Registry.LocalMachine, "Startup Folder (all users)", false);
            return list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Task Manager marks a disabled startup item with an odd first byte.</summary>
        internal static bool IsDisabledFlag(object? value) => value is byte[] { Length: > 0 } b && (b[0] & 1) == 1;

        private static bool IsDisabled(RegistryKey hive, string approved, string name)
        {
            try
            {
                using var key = hive.OpenSubKey(ApprovedKey + approved, false);
                return IsDisabledFlag(key?.GetValue(name));
            }
            catch { return false; }
        }

        private static void AddRunEntries(List<StartupEntry> list, RegistryKey hive, string path, string approved, string source, bool canRemove)
        {
            try
            {
                using var key = hive.OpenSubKey(path, false);
                if (key == null) return;
                foreach (var name in key.GetValueNames())
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    list.Add(new StartupEntry
                    {
                        Name = name,
                        Command = key.GetValue(name)?.ToString() ?? "",
                        Source = source,
                        CanRemove = canRemove,
                        DisabledInWindows = IsDisabled(hive, approved, name)
                    });
                }
            }
            catch { }
        }

        private static void AddFolderEntries(List<StartupEntry> list, Environment.SpecialFolder folder, RegistryKey hive, string source, bool canRemove)
        {
            try
            {
                string startupDir = Environment.GetFolderPath(folder);
                if (string.IsNullOrEmpty(startupDir) || !Directory.Exists(startupDir)) return;
                foreach (var f in Directory.GetFiles(startupDir))
                {
                    string fileName = Path.GetFileName(f);
                    if (fileName.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        if ((File.GetAttributes(f) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    }
                    catch { }

                    list.Add(new StartupEntry
                    {
                        Name = Path.GetFileNameWithoutExtension(f),
                        Command = f,
                        Source = source,
                        CanRemove = canRemove,
                        DisabledInWindows = IsDisabled(hive, "StartupFolder", fileName)
                    });
                }
            }
            catch { }
        }

        public static bool RemoveStartupEntry(StartupEntry entry)
        {
            try
            {
                if (entry.Source == "HKCU Run" && !string.IsNullOrEmpty(entry.Name))
                {
                    using var hkcu = Registry.CurrentUser.OpenSubKey(RunKey, true);
                    if (hkcu == null) return false;
                    hkcu.DeleteValue(entry.Name, false);
                    return true;
                }
                if (entry.Source == "Startup Folder" && !string.IsNullOrWhiteSpace(entry.Command))
                {
                    string startupDir = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.Startup));
                    string target = Path.GetFullPath(entry.Command);
                    if (Path.GetFileName(target).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                        return false;
                    if (!string.Equals(Path.GetDirectoryName(target), startupDir.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                        return false;
                    File.Delete(target);
                    return true;
                }
            }
            catch (Exception ex) { AppLog.Write($"Removing startup entry failed: {ex.Message}"); }
            return false;
        }
    }
}
