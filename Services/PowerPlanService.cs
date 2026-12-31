using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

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
        internal const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
        internal const string HighPerformanceGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
        internal const string PowerSaverGuid = "a1841308-3541-4fab-bc81-f71556f20b4a";
        internal const string UltimateGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";

        public static bool IsGameModeActive { get; private set; }
        public static bool IsKeepAwakeActive { get; private set; }
        private static string _prevPlanGuid = "";
        private static string _gamePlanGuid = "";
        private static bool _prevDnd;
        private static readonly object _gameLock = new();
        private static readonly object _awakeLock = new();
        private static ManualResetEventSlim? _awakeRelease;
        private static readonly object _plansLock = new();
        private static List<PowerPlanInfo> _cachedPlans = new();
        private static long? _plansCachedTicks;
        private static int _plansRefreshInFlight;

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint esFlags);
        private const uint ES_CONTINUOUS = 0x80000000;
        private const uint ES_SYSTEM_REQUIRED = 0x00000001;
        private const uint ES_DISPLAY_REQUIRED = 0x00000002;

        [DllImport("powrprof.dll")]
        private static extern uint PowerEnumerate(IntPtr root, IntPtr scheme, IntPtr subgroup, uint accessFlags, uint index, out Guid buffer, ref uint size);
        [DllImport("powrprof.dll")]
        private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr subgroup, IntPtr setting, byte[]? buffer, ref uint size);
        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr mem);
        private const uint ACCESS_SCHEME = 16;

        public static bool ToggleKeepAwake()
        {
            lock (_awakeLock)
            {
                if (_awakeRelease != null)
                {
                    _awakeRelease.Set();
                    _awakeRelease = null;
                    IsKeepAwakeActive = false;
                    return false;
                }

                // The execution state belongs to the calling thread, so one dedicated thread holds and releases it.
                var release = new ManualResetEventSlim(false);
                bool applied = false;
                using var ready = new ManualResetEventSlim(false);
                new Thread(() =>
                {
                    applied = SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED) != 0;
                    bool ok = applied;
                    ready.Set();
                    if (!ok) return;
                    release.Wait();
                    SetThreadExecutionState(ES_CONTINUOUS);
                }) { IsBackground = true, Name = "SmartDE Keep Awake" }.Start();
                ready.Wait();
                if (applied) _awakeRelease = release;
                IsKeepAwakeActive = applied;
                return applied;
            }
        }

        public static List<PowerPlanInfo> GetPowerPlans()
        {
            bool empty;
            lock (_plansLock) empty = _plansCachedTicks == null;
            if (empty) RefreshPowerPlansCore();

            bool stale;
            lock (_plansLock)
                stale = Environment.TickCount64 - (_plansCachedTicks ?? 0) > 10_000;
            // A menu opened after the cache ages should show the plan that is active now.
            if (stale) RefreshPowerPlansCore();

            lock (_plansLock)
            {
                return _cachedPlans.Select(p => new PowerPlanInfo
                {
                    Guid = p.Guid,
                    Name = p.Name,
                    IsActive = p.IsActive
                }).ToList();
            }
        }

        /// <summary>Plans for compact menus, always including the active one.</summary>
        public static List<PowerPlanInfo> GetQuickPlans(int count = 3) => SelectQuickPlans(GetPowerPlans(), count);

        internal static List<PowerPlanInfo> SelectQuickPlans(List<PowerPlanInfo> plans, int count)
        {
            var quick = plans.Take(count).ToList();
            var active = plans.FirstOrDefault(p => p.IsActive);
            if (active != null && quick.Count > 0 && !quick.Contains(active)) quick[^1] = active;
            return quick;
        }

        public static string ShortName(PowerPlanInfo plan)
        {
            switch (plan.Guid.ToLowerInvariant())
            {
                case BalancedGuid: return "Balanced";
                case HighPerformanceGuid: return "Perf";
                case PowerSaverGuid: return "Saver";
                case UltimateGuid: return "Ultimate";
            }
            string name = plan.Name.Trim();
            return name.Length <= 10 ? name : name[..9].TrimEnd() + "…";
        }

        public static void RefreshPowerPlans()
        {
            if (Interlocked.CompareExchange(ref _plansRefreshInFlight, 1, 0) == 0)
                _ = Task.Run(() =>
                {
                    try { RefreshPowerPlansCore(); }
                    finally { Interlocked.Exchange(ref _plansRefreshInFlight, 0); }
                });
        }

        private static string GetActivePlanGuid()
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) != 0 || ptr == IntPtr.Zero) return "";
            try { return Marshal.PtrToStructure<Guid>(ptr).ToString("D"); }
            finally { LocalFree(ptr); }
        }

        private static string ReadPlanName(Guid scheme)
        {
            uint size = 0;
            PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size);
            if (size == 0 || size > 8192) return "";
            var buffer = new byte[size];
            return PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buffer, ref size) == 0
                ? Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(size, (uint)buffer.Length)).TrimEnd('\0').Trim()
                : "";
        }

        // Native enumeration avoids parsing localized powercfg output.
        private static List<PowerPlanInfo> RefreshPowerPlansCore()
        {
            var list = new List<PowerPlanInfo>();
            try
            {
                string active = GetActivePlanGuid();
                for (uint i = 0; i < 64; i++)
                {
                    uint size = 16;
                    if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ACCESS_SCHEME, i, out Guid scheme, ref size) != 0) break;
                    string guid = scheme.ToString("D");
                    string name = ReadPlanName(scheme);
                    list.Add(new PowerPlanInfo
                    {
                        Guid = guid,
                        Name = name.Length > 0 ? name : $"Power plan {i + 1}",
                        IsActive = guid == active
                    });
                }
            }
            catch (Exception ex) { AppLog.Write($"PowerPlanService: {ex.Message}"); }

            lock (_plansLock)
            {
                if (list.Count > 0) _cachedPlans = list;
                _plansCachedTicks = Environment.TickCount64;
            }
            return list;
        }

        public static void SetActivePlan(string guid) => TrySetActivePlan(guid);

        private static bool TrySetActivePlan(string guid)
        {
            if (string.IsNullOrWhiteSpace(guid) || !Guid.TryParse(guid, out var parsed)) return false;
            string safeGuid = parsed.ToString("D");
            uint error = PowerSetActiveScheme(IntPtr.Zero, ref parsed);
            if (error != 0)
            {
                NotificationService.AddToast("Power", "Could Not Switch Power Plan", new Win32Exception((int)error).Message);
                RefreshPowerPlans();
                return false;
            }
            lock (_plansLock)
            {
                foreach (var plan in _cachedPlans)
                    plan.IsActive = plan.Guid.Equals(safeGuid, StringComparison.OrdinalIgnoreCase);
            }
            return true;
        }

        internal static PowerPlanInfo? FindPerformancePlan(IEnumerable<PowerPlanInfo> plans)
        {
            var all = plans.ToList();
            return all.FirstOrDefault(p => p.Guid.Equals(HighPerformanceGuid, StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(p => p.Guid.Equals(UltimateGuid, StringComparison.OrdinalIgnoreCase))
                ?? all.FirstOrDefault(p => p.Name.Contains("High performance", StringComparison.OrdinalIgnoreCase) ||
                                           p.Name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase));
        }

        public static bool ToggleGameMode()
        {
            lock (_gameLock) return SetGameMode(!IsGameModeActive);
        }

        public static bool SetGameMode(bool enabled)
        {
            lock (_gameLock)
            {
                if (enabled == IsGameModeActive) return IsGameModeActive;
                IsGameModeActive = enabled;
                if (enabled)
                {
                    var plans = RefreshPowerPlansCore();
                    _prevPlanGuid = GetActivePlanGuid();
                    _gamePlanGuid = "";
                    _prevDnd = NotificationService.IsFocusMode;
                    NotificationService.IsFocusMode = true;

                    var perf = FindPerformancePlan(plans);
                    if (perf != null && !perf.IsActive && TrySetActivePlan(perf.Guid))
                        _gamePlanGuid = perf.Guid;
                }
                else
                {
                    NotificationService.IsFocusMode = _prevDnd;
                    // Leave the plan alone when Game Mode didn't change it or the user picked another since.
                    if (_prevPlanGuid.Length > 0 && _gamePlanGuid.Length > 0 && GetActivePlanGuid() == _gamePlanGuid)
                        TrySetActivePlan(_prevPlanGuid);
                    _gamePlanGuid = "";
                }
                return IsGameModeActive;
            }
        }

        public static void SwitchDisplayMode(string switchArg)
        {
            if (switchArg is not ("/internal" or "/clone" or "/extend" or "/external")) return;
            try
            {
                using var _ = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "DisplaySwitch.exe"), switchArg)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch (Exception ex) { NotificationService.AddToast("Display", "Could Not Switch Display Mode", ex.Message); }
        }
    }
}
