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
            var list = new List<PowerPlanInfo>();
            try
            {
                var psi = new ProcessStartInfo("powercfg.exe", "/list")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) return list;
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit(1500);

                foreach (Match m in PlanRegex.Matches(output))
                {
                    list.Add(new PowerPlanInfo
                    {
                        Guid = m.Groups[1].Value,
                        Name = m.Groups[2].Value.Trim(),
                        IsActive = m.Groups[3].Value == "*"
                    });
                }
            }
            catch { }
            return list;
        }

        public static void SetActivePlan(string guid)
        {
            if (string.IsNullOrWhiteSpace(guid)) return;
            try
            {
                using var _ = Process.Start(new ProcessStartInfo("powercfg.exe", $"/setactive {guid}")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch { }
        }

        public static bool ToggleGameMode()
        {
            IsGameModeActive = !IsGameModeActive;
            var plans = GetPowerPlans();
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
