using System;
using System.Windows;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    public static class MotionSettings
    {
        private static readonly object _hookLock = new();
        private static volatile bool _windowsAnimations = true;
        private static volatile bool _hooked;
        private static UserPreferenceChangedEventHandler? _prefHandler;

        public static event Action? Changed;

        public static bool AnimationsEnabled
        {
            get
            {
                EnsureHooked();
                bool own = true;
                try { own = ConfigService.Current.EnableWindowAnimations; } catch { }
                return own && _windowsAnimations;
            }
        }

        public static TimeSpan Duration(double milliseconds)
            => AnimationsEnabled ? TimeSpan.FromMilliseconds(milliseconds) : TimeSpan.Zero;

        public static void NotifyChanged()
        {
            try { Changed?.Invoke(); } catch { }
        }

        private static void EnsureHooked()
        {
            if (_hooked) return;
            lock (_hookLock)
            {
                if (_hooked) return;
                _hooked = true;
                Refresh();
                try
                {
                    _prefHandler = (_, e) =>
                    {
                        if (e.Category == UserPreferenceCategory.General ||
                            e.Category == UserPreferenceCategory.Window ||
                            e.Category == UserPreferenceCategory.Accessibility)
                        {
                            Refresh();
                        }
                    };
                    SystemEvents.UserPreferenceChanged += _prefHandler;
                }
                catch { }
            }
        }

        public static void Shutdown()
        {
            lock (_hookLock)
            {
                if (_prefHandler != null)
                {
                    try { SystemEvents.UserPreferenceChanged -= _prefHandler; } catch { }
                    _prefHandler = null;
                }
                _hooked = false;
            }
        }

        private static void Refresh()
        {
            bool previous = _windowsAnimations;
            try { _windowsAnimations = SystemParameters.ClientAreaAnimation; }
            catch { _windowsAnimations = true; }
            if (previous != _windowsAnimations) NotifyChanged();
        }
    }
}
