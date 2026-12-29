using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;

namespace GrouvyaDesktop.Services
{
    public class PowerPlanInfo
    {
        public string Guid { get; set; } = "";
        public string Name { get; set; } = "";
        public bool IsActive { get; set; }
    }

    public static class PowerPlanService
    {
        private static readonly Regex PlanRegex = new(
            @"Power Scheme GUID:\s*([0-9a-fA-F\-]{36})\s*\(([^)]+)\)\s*(\*)?",
            RegexOptions.Compiled);

        public static bool IsGameModeActive { get; private set; }
        public static bool IsKeepAwakeActive { get; private set; }
        private static string _prevPlanGuid = "";
        private static bool _prevDnd;
        private static readonly object _plansLock = new();
        private static List<PowerPlanInfo> _cachedPlans = new();
        private static DateTime _plansCachedUtc = DateTime.MinValue;
        private static int _plansRefreshInFlight;

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint esFlags);
        private const uint ES_CONTINUOUS = 0x80000000;
        private const uint ES_SYSTEM_REQUIRED = 0x00000001;
        private const uint ES_DISPLAY_REQUIRED = 0x00000002;

        public static bool ToggleKeepAwake()
        {
            IsKeepAwakeActive = !IsKeepAwakeActive;
            SetThreadExecutionState(IsKeepAwakeActive
                ? (ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED)
                : ES_CONTINUOUS);
            return IsKeepAwakeActive;
        }

        public static List<PowerPlanInfo> GetPowerPlans()
        {
            List<PowerPlanInfo> snapshot;
            bool stale;
            lock (_plansLock)
            {
                snapshot = _cachedPlans.Select(p => new PowerPlanInfo
                {
                    Guid = p.Guid,
                    Name = p.Name,
                    IsActive = p.IsActive
                }).ToList();
                stale = (DateTime.UtcNow - _plansCachedUtc) > TimeSpan.FromMinutes(1);
            }

            // powercfg can stall while Windows is waking or enumerating policy
            // managed power schemes. UI callers get the last snapshot instantly;
            // a worker refreshes it when stale.
            if (stale && System.Threading.Interlocked.CompareExchange(ref _plansRefreshInFlight, 1, 0) == 0)
                _ = System.Threading.Tasks.Task.Run(RefreshPowerPlansCore);
            return snapshot;
        }

        public static void RefreshPowerPlans()
        {
            if (System.Threading.Interlocked.CompareExchange(ref _plansRefreshInFlight, 1, 0) == 0)
                _ = System.Threading.Tasks.Task.Run(RefreshPowerPlansCore);
        }

        private static void RefreshPowerPlansCore()
        {
            try
            {
                var psi = new ProcessStartInfo("powercfg.exe", "/list")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) return;
                // Drain stdout/stderr asynchronously BEFORE WaitForExit to prevent pipe-buffer deadlocks.
                var outTask = p.StandardOutput.ReadToEndAsync();
                _ = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(1500))
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                    return;
                }

                string output = outTask.Wait(500) ? outTask.Result : "";
                var list = PlanRegex.Matches(output).Cast<Match>().Select(m => new PowerPlanInfo
                {
                    Guid = m.Groups[1].Value,
                    Name = m.Groups[2].Value.Trim(),
                    IsActive = m.Groups[3].Value == "*"
                }).ToList();
                lock (_plansLock)
                {
                    _cachedPlans = list;
                    _plansCachedUtc = DateTime.UtcNow;
                }
            }
            catch { }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _plansRefreshInFlight, 0);
            }
        }

        public static void SetActivePlan(string guid)
        {
            if (string.IsNullOrWhiteSpace(guid) || !System.Guid.TryParse(guid, out var parsed)) return;
            string safeGuid = parsed.ToString("D");
            try
            {
                using var p = Process.Start(new ProcessStartInfo("powercfg.exe", $"/setactive {safeGuid}")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                lock (_plansLock)
                {
                    foreach (var plan in _cachedPlans)
                        plan.IsActive = plan.Guid.Equals(safeGuid, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { }
        }

        public static bool ToggleGameMode()
        {
            IsGameModeActive = !IsGameModeActive;
            var plans = GetPowerPlans();
            if (plans.Count == 0)
            {
                // Populate power plans synchronously on first toggle so Game Mode actually
                // switches plans and captures _prevPlanGuid instead of no-oping.
                RefreshPowerPlansCore();
                plans = GetPowerPlans();
            }
            if (IsGameModeActive)
            {
                _prevPlanGuid = plans.FirstOrDefault(p => p.IsActive)?.Guid ?? "";
                _prevDnd = NotificationService.IsFocusMode;
                NotificationService.IsFocusMode = true;

                var perf = plans.FirstOrDefault(p =>
                    p.Name.Contains("High performance", StringComparison.OrdinalIgnoreCase) ||
                    p.Name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase));
                if (perf != null) SetActivePlan(perf.Guid);
            }
            else
            {
                NotificationService.IsFocusMode = _prevDnd;
                if (!string.IsNullOrEmpty(_prevPlanGuid))
                    SetActivePlan(_prevPlanGuid);
            }
            return IsGameModeActive;
        }

        public static void SwitchDisplayMode(string switchArg)
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo("DisplaySwitch.exe", switchArg)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch { }
        }
    }
}
