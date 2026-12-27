using System;
using System.Windows;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// The one motion gate for the whole shell (19.9.0 design pass).
    /// Every animation in Smart DE must ask here first. Animations run only
    /// when BOTH are true:
    ///   1. Smart DE's own setting (<see cref="Models.DesktopConfig.EnableWindowAnimations"/>), and
    ///   2. Windows' own client-area animation setting
    ///      (<see cref="SystemParameters.ClientAreaAnimation"/>, i.e.
    ///      SPI_GETCLIENTAREANIMATION — the "Animate windows when minimizing
    ///      and maximizing" / accessibility "Animation effects" switch).
    /// The Windows value is cached and refreshed live via
    /// <see cref="SystemEvents.UserPreferenceChanged"/> (General category),
    /// so flipping the Windows setting takes effect without a restart.
    /// When animations are off, helpers in <see cref="UiAnimationHelper"/>
    /// snap elements straight to their final state — animations never delay
    /// or block input either way.
    /// </summary>
    public static class MotionSettings
    {
        private static bool _windowsAnimations = true;
        private static bool _hooked;

        /// <summary>True when animations may run right now.</summary>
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

        /// <summary>Scale a duration by the motion gate: 0 ms when disabled,
        /// so storyboards complete instantly instead of being skipped
        /// inconsistently by each caller.</summary>
        public static TimeSpan Duration(double milliseconds)
            => AnimationsEnabled ? TimeSpan.FromMilliseconds(milliseconds) : TimeSpan.Zero;

        private static void EnsureHooked()
        {
            if (_hooked) return;
            _hooked = true;
            Refresh();
            try
            {
                SystemEvents.UserPreferenceChanged += (_, e) =>
                {
                    if (e.Category == UserPreferenceCategory.General ||
                        e.Category == UserPreferenceCategory.Window ||
                        e.Category == UserPreferenceCategory.Accessibility)
                    {
                        Refresh();
                    }
                };
            }
            catch { /* if the hook fails we simply keep the startup value */ }
        }

        private static void Refresh()
        {
            try { _windowsAnimations = SystemParameters.ClientAreaAnimation; }
            catch { _windowsAnimations = true; }
        }
    }
}
