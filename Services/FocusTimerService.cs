using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Threading;

namespace GrouvyaDesktop.Services
{
    public static class FocusTimerService
    {
        // Dispatcher ticks run late under load, so time comes from a deadline.
        private static readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private static readonly DispatcherTimer _reminderTimer = new() { Interval = TimeSpan.FromSeconds(45) };
        private static readonly HashSet<string> _notifiedReminders = new();
        private static int _workMinutes = 25;
        private static int _breakMinutes = 5;
        private static long _remainingMs = 25 * 60_000L;
        private static long _deadlineMs;
        private static int _phase;
        private static bool _ownsDnd;
        private static bool _forceDnd;

        internal static Func<long> Clock = () => Environment.TickCount64;

        public static bool IsRunning { get; private set; }
        public static bool IsBreak { get; private set; }
        public static int RemainingSeconds { get; private set; } = 25 * 60;
        public static int SessionSeconds => (IsBreak ? _breakMinutes : _workMinutes) * 60;
        public static int CompletedSessions { get; private set; }
        public static string StatusLabel => IsBreak ? "Break" : "Focus";

        public static event Action? Updated;
        public static event Action<bool>? FocusDndSyncRequested;

        static FocusTimerService()
        {
            _timer.Tick += (_, _) => Tick();
            _reminderTimer.Tick += (_, _) => CheckDueReminders();
            _reminderTimer.Start();
        }

        public static void Stop()
        {
            try { _timer.Stop(); } catch { }
            try { _reminderTimer.Stop(); } catch { }
            IsRunning = false;
        }

        public static string DateKey(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        /// <summary>Reminders added for today are already in front of the user.</summary>
        public static void MarkReminderSeen(Models.ReminderItem r) => _notifiedReminders.Add($"{r.Id}|{r.Date}");

        private static void CheckDueReminders()
        {
            try
            {
                // Wait for quiet mode to end so the banner is actually seen.
                if (NotificationService.IsFocusMode) return;
                string today = DateKey(DateTime.Today);
                foreach (var r in ConfigService.Current.Reminders.ToList())
                {
                    if (r.Done || !string.Equals(r.Date, today, StringComparison.OrdinalIgnoreCase)) continue;
                    if (_notifiedReminders.Add($"{r.Id}|{r.Date}"))
                    {
                        string id = r.Id;
                        NotificationService.AddToast("Reminder", r.Title, $"Scheduled for today ({r.Date})",
                            "Mark Done", () =>
                            {
                                var current = ConfigService.Current.Reminders.FirstOrDefault(x => x.Id == id);
                                if (current == null) return;
                                current.Done = true;
                                ConfigService.Save();
                            });
                    }
                }
            }
            catch { }
        }

        private static void SetRemaining(long ms)
        {
            _remainingMs = Math.Max(0, ms);
            _deadlineMs = Clock() + _remainingMs;
            RemainingSeconds = (int)((_remainingMs + 999) / 1000);
        }

        private static void BeginPhase(bool isBreak)
        {
            IsBreak = isBreak;
            _phase++;
            SetRemaining(SessionSeconds * 1000L);
            SyncDnd();
        }

        /// <summary>Turns Do Not Disturb on for focus time and only undoes what the timer turned on.</summary>
        public static void SyncDnd()
        {
            bool want = IsRunning && !IsBreak && (_forceDnd || ConfigService.Current.SyncDndWithPomodoro);
            if (want && !_ownsDnd)
            {
                if (NotificationService.IsFocusMode) return;
                _ownsDnd = true;
                NotificationService.IsFocusMode = true;
                FocusDndSyncRequested?.Invoke(true);
            }
            else if (!want && _ownsDnd)
            {
                _ownsDnd = false;
                if (!NotificationService.IsFocusMode) return;
                NotificationService.IsFocusMode = false;
                FocusDndSyncRequested?.Invoke(false);
            }
        }

        /// <summary>A manual change hands control of Do Not Disturb back to the user.</summary>
        public static void ReleaseDnd() => _ownsDnd = false;

        public static void Configure(int workMinutes, int breakMinutes)
        {
            _workMinutes = Math.Clamp(workMinutes, 1, 600);
            _breakMinutes = Math.Clamp(breakMinutes, 1, 600);
            BeginPhase(false);
            Updated?.Invoke();
        }

        public static void StartSession(int workMinutes, int breakMinutes)
        {
            _forceDnd = true;
            Configure(workMinutes, breakMinutes);
            StartOrResume();
        }

        public static void StartOrResume()
        {
            if (IsRunning) return;
            SetRemaining(_remainingMs > 0 ? _remainingMs : SessionSeconds * 1000L);
            IsRunning = true;
            _timer.Start();
            SyncDnd();
            Updated?.Invoke();
        }

        public static void Pause()
        {
            if (IsRunning) SetRemaining(Math.Max(1, _deadlineMs - Clock()));
            IsRunning = false;
            _timer.Stop();
            SyncDnd();
            Updated?.Invoke();
        }

        public static void Reset()
        {
            IsRunning = false;
            _forceDnd = false;
            _timer.Stop();
            BeginPhase(false);
            Updated?.Invoke();
        }

        public static string FormatRemaining() => Format(RemainingSeconds);

        public static string Format(int seconds)
        {
            var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
        }

        internal static void Tick()
        {
            if (!IsRunning) return;
            int before = RemainingSeconds;
            _remainingMs = Math.Max(0, _deadlineMs - Clock());
            RemainingSeconds = (int)((_remainingMs + 999) / 1000);
            if (_remainingMs > 0)
            {
                if (before != RemainingSeconds) Updated?.Invoke();
                return;
            }

            if (!IsBreak) CompletedSessions++;
            BeginPhase(!IsBreak);
            int phase = _phase;
            NotificationService.AddPriorityToast(
                "Focus Timer",
                IsBreak ? "Focus session complete!" : "Break finished!",
                IsBreak ? $"Take a {_breakMinutes}-minute break." : $"Starting {_workMinutes}-minute focus session.",
                IsBreak ? "Skip Break" : "Pause",
                () =>
                {
                    // An old notification must not act on a later phase.
                    if (phase != _phase) return;
                    if (IsBreak)
                    {
                        BeginPhase(false);
                        Updated?.Invoke();
                    }
                    else if (IsRunning) Pause();
                });
            Updated?.Invoke();
        }
    }
}
