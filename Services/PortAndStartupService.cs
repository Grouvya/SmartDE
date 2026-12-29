using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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
    }

    public class StartupEntry
    {
        public string Name { get; set; } = "";
        public string Command { get; set; } = "";
        public string Source { get; set; } = "HKCU Run";
        public bool CanRemove { get; set; }
    }

    public static class PortAndStartupService
    {
        public static List<PortEntry> GetListeningPorts()
        {
            var result = new List<PortEntry>();
            try
            {
                var procMap = new Dictionary<int, string>();
                var allProcs = Process.GetProcesses();
                try
                {
                    foreach (var p in allProcs)
                    {
                        try { procMap[p.Id] = p.ProcessName; }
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

                var psi = new ProcessStartInfo("netstat", "-ano")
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
                    if (!proc.WaitForExit(3000))
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                    }
                    output = outTask.Wait(1000) ? outTask.Result : "";
                }

                var rx = new Regex(@"^\s*(TCP|UDP)\s+(\S+):(\d+)\s+\S+\s+(LISTENING)?\s*(\d+)\s*$", RegexOptions.IgnoreCase);
                foreach (var rawLine in output.Split('\n'))
                {
                    var m = rx.Match(rawLine.Trim());
                    if (!m.Success) continue;
                    string proto = m.Groups[1].Value.ToUpperInvariant();
                    if (proto == "TCP" && string.IsNullOrEmpty(m.Groups[4].Value)) continue;
                    if (!int.TryParse(m.Groups[3].Value, out int port)) continue;
                    if (!int.TryParse(m.Groups[5].Value, out int pid)) continue;

                    result.Add(new PortEntry
                    {
                        Protocol = proto,
                        LocalAddress = m.Groups[2].Value,
                        Port = port,
                        Pid = pid,
                        ProcessName = procMap.TryGetValue(pid, out var pname) ? pname : $"PID {pid}"
                    });
                }
            }
            catch { }

            return result
                .GroupBy(p => (p.Protocol, p.Port, p.Pid))
                .Select(g => g.First())
                .OrderBy(p => p.Port)
                .ToList();
        }

        private static readonly HashSet<string> ProtectedSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
        {
            "system", "idle", "registry", "smss", "csrss", "wininit", "winlogon",
            "services", "lsass", "lsaiso", "svchost", "dwm", "fontdrvhost",
            "memory compression", "explorer", "sihost", "taskhostw"
        };

        public static bool KillProcess(int pid)
        {
            if (pid <= 4 || pid == Environment.ProcessId) return false;
            try
            {
                using var p = Process.GetProcessById(pid);
                if (ProtectedSystemProcesses.Contains(p.ProcessName))
                    return false;
                p.Kill();
                return true;
            }
            catch { return false; }
        }

        public static List<StartupEntry> GetStartupEntries()
        {
            var list = new List<StartupEntry>();
            try
            {
                using var hkcu = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
                if (hkcu != null)
                {
                    foreach (var name in hkcu.GetValueNames())
                    {
                        list.Add(new StartupEntry
                        {
                            Name = name,
                            Command = hkcu.GetValue(name)?.ToString() ?? "",
                            Source = "HKCU Run",
                            CanRemove = true
                        });
                    }
                }
            }
            catch { }

            try
            {
                using var hklm = Registry.LocalMachine.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
                if (hklm != null)
                {
                    foreach (var name in hklm.GetValueNames())
                    {
                        list.Add(new StartupEntry
                        {
                            Name = name,
                            Command = hklm.GetValue(name)?.ToString() ?? "",
                            Source = "HKLM Run",
                            CanRemove = false
                        });
                    }
                }
            }
            catch { }

            try
            {
                string startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                if (Directory.Exists(startupDir))
                {
                    foreach (var f in Directory.GetFiles(startupDir))
                    {
                        string fileName = Path.GetFileName(f);
                        if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                            fileName.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
                            continue;
                        try
                        {
                            var attrs = File.GetAttributes(f);
                            if ((attrs & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                                continue;
                        }
                        catch { }

                        list.Add(new StartupEntry
                        {
                            Name = Path.GetFileNameWithoutExtension(f),
                            Command = f,
                            Source = "Startup Folder",
                            CanRemove = true
                        });
                    }
                }
            }
            catch { }

            return list.OrderBy(x => x.Name).ToList();
        }

        public static bool RemoveStartupEntry(StartupEntry entry)
        {
            try
            {
                if (entry.Source == "HKCU Run")
                {
                    using var hkcu = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                    hkcu?.DeleteValue(entry.Name, false);
                    return true;
                }
                if (entry.Source == "Startup Folder" && !string.IsNullOrWhiteSpace(entry.Command) && File.Exists(entry.Command))
                {
                    string startupDir = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.Startup));
                    string target = Path.GetFullPath(entry.Command);
                    string fileName = Path.GetFileName(target);
                    if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                        return false;
                    if (!target.StartsWith(startupDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        return false;
                    File.Delete(target);
                    return true;
                }
            }
            catch { }
            return false;
        }
    }
}
