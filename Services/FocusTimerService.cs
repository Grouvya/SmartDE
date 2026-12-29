using System;
using System.Windows.Threading;

namespace GrouvyaDesktop.Services
{
    public static class FocusTimerService
    {
        private static readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
        private static readonly DispatcherTimer _reminderTimer = new() { Interval = TimeSpan.FromSeconds(45) };
        private static readonly System.Collections.Generic.HashSet<string> _notifiedReminders = new();
        private static int _workMinutes = 25;
        private static int _breakMinutes = 5;

        public static bool IsRunning { get; private set; }
        public static bool IsBreak { get; private set; }
        public static int RemainingSeconds { get; private set; } = 25 * 60;
        public static int CompletedSessions { get; private set; }
        public static string StatusLabel => IsBreak ? "Break" : "Focus";

        public static event Action? Updated;
        public static event Action<bool>? FocusDndSyncRequested;

        static FocusTimerService()
        {
            _timer.Tick += OnTick;
            _reminderTimer.Tick += (_, _) => CheckDueReminders();
            _reminderTimer.Start();
        }

        public static void Stop()
        {
            try { _timer.Stop(); } catch { }
            try { _reminderTimer.Stop(); } catch { }
            IsRunning = false;
        }

        private static void CheckDueReminders()
        {
            try
            {
                string today = DateTime.Today.ToString("yyyy-MM-dd");
                foreach (var r in ConfigService.Current.Reminders)
                {
                    if (r.Done || !string.Equals(r.Date, today, StringComparison.OrdinalIgnoreCase)) continue;
                    string key = $"{r.Id}|{r.Date}";
                    if (_notifiedReminders.Add(key))
                    {
                        NotificationService.AddToast("Reminder", r.Title, $"Scheduled for today ({r.Date})",
                            "Mark Done", () => { r.Done = true; ConfigService.Save(); });
                    }
                }
            }
            catch { }
        }

        public static void Configure(int workMinutes, int breakMinutes)
        {
            _workMinutes = Math.Max(1, workMinutes);
            _breakMinutes = Math.Max(1, breakMinutes);
            IsBreak = false;
            RemainingSeconds = _workMinutes * 60;
            Updated?.Invoke();
        }

        public static void StartOrResume()
        {
            if (RemainingSeconds <= 0)
                RemainingSeconds = (IsBreak ? _breakMinutes : _workMinutes) * 60;

            IsRunning = true;
            _timer.Start();
            if (!IsBreak && ConfigService.Current.SyncDndWithPomodoro)
                FocusDndSyncRequested?.Invoke(true);
            Updated?.Invoke();
        }

        public static void Pause()
        {
            IsRunning = false;
            _timer.Stop();
            if (ConfigService.Current.SyncDndWithPomodoro)
                FocusDndSyncRequested?.Invoke(false);
            Updated?.Invoke();
        }

        public static void Reset()
        {
            IsRunning = false;
            _timer.Stop();
            IsBreak = false;
            RemainingSeconds = _workMinutes * 60;
            if (ConfigService.Current.SyncDndWithPomodoro)
                FocusDndSyncRequested?.Invoke(false);
            Updated?.Invoke();
        }

        public static string FormatRemaining()
        {
            var ts = TimeSpan.FromSeconds(Math.Max(0, RemainingSeconds));
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
        }

        private static void OnTick(object? sender, EventArgs e)
        {
            if (!IsRunning) return;
            RemainingSeconds--;
            if (RemainingSeconds <= 0)
            {
                if (!IsBreak) CompletedSessions++;
                IsBreak = !IsBreak;
                RemainingSeconds = (IsBreak ? _breakMinutes : _workMinutes) * 60;
                NotificationService.AddToast(
                    "Focus Timer",
                    IsBreak ? "Focus session complete!" : "Break finished!",
                    IsBreak ? $"Take a {_breakMinutes}-minute break." : $"Starting {_workMinutes}-minute focus session.",
                    IsBreak ? "Skip Break" : "Pause",
                    () =>
                    {
                        if (IsBreak)
                        {
                            IsBreak = false;
                            RemainingSeconds = _workMinutes * 60;
                            if (ConfigService.Current.SyncDndWithPomodoro)
                                FocusDndSyncRequested?.Invoke(true);
                            Updated?.Invoke();
                        }
                        else Pause();
                    });
                if (ConfigService.Current.SyncDndWithPomodoro)
                    FocusDndSyncRequested?.Invoke(!IsBreak);
            }
            Updated?.Invoke();
        }
    }
}
