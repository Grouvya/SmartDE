using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Threading;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Applies Smart DE's visual layout & theme styling (rounded corners, themed titlebar caption,
    /// text color, and active accent / inactive border colors) to all open Windows application windows
    /// via Windows 11 DwmSetWindowAttribute.
    /// </summary>
    public static class WindowStylingService
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_TEXT_COLOR = 36;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

        private const int DWMWCP_DEFAULT = 0;
        private const int DWMWCP_ROUND = 2;
        private const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);

        private static readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
        private static bool _started = false;
        private static bool _stopped = false;
        private static Action? _themeChangedHandler;
        private static EventHandler? _timerTickHandler;
        private static readonly HashSet<IntPtr> _styledHandles = new();
        private static IntPtr _lastActiveHwnd = IntPtr.Zero;

        public static void Start()
        {
            if (_started) return;
            _started = true;
            _stopped = false;
            _themeChangedHandler = () => System.Windows.Application.Current?.Dispatcher?.BeginInvoke(() => { if (!_stopped) ApplyToAllWindows(force: true); });
            ThemeEngine.ThemeChanged += _themeChangedHandler;
            _timerTickHandler = (_, _) =>
            {
                if (!_stopped && ConfigService.Current.StyleWindowsWithTheme)
                    ApplyToAllWindows(force: false);
            };
            _timer.Tick += _timerTickHandler;
            _timer.Start();
            if (ConfigService.Current.StyleWindowsWithTheme)
                ApplyToAllWindows(force: true);
        }

        public static void Stop()
        {
            _stopped = true;
            _started = false;
            try { _timer.Stop(); } catch { }
            if (_timerTickHandler != null)
            {
                _timer.Tick -= _timerTickHandler;
                _timerTickHandler = null;
            }
            if (_themeChangedHandler != null)
            {
                ThemeEngine.ThemeChanged -= _themeChangedHandler;
                _themeChangedHandler = null;
            }
        }

        public static void SetEnabled(bool enabled)
        {
            ConfigService.Current.StyleWindowsWithTheme = enabled;
            ConfigService.Save();
            if (enabled) ApplyToAllWindows(force: true);
            else ResetAllWindowsToDefault();
        }

        private static bool _scanning, _forcePending;
        private static int _resetGeneration;

        public static async void ApplyToAllWindows(bool force)
        {
            if (_stopped || !ConfigService.Current.StyleWindowsWithTheme) return;
            if (_scanning) { _forcePending |= force; return; }
            _scanning = true;
            int generation = _resetGeneration;

            try
            {
                var open = await System.Threading.Tasks.Task.Run(() => Win32ShellService.GetOpenWindows(includeIcons: false));
                if (_stopped || App.IsShuttingDown || generation != _resetGeneration ||
                    !ConfigService.Current.StyleWindowsWithTheme) return;
                Color bgCol = ThemeEngine.BgBrush is SolidColorBrush sbBg ? sbBg.Color : Color.FromRgb(25, 27, 30);
                Color textCol = ThemeEngine.TextBrush is SolidColorBrush sbTxt ? sbTxt.Color : Color.FromRgb(250, 247, 239);
                Color borderCol = ThemeEngine.BorderBrush is SolidColorBrush sbBdr ? sbBdr.Color : Color.FromRgb(55, 59, 63);
                Color accentCol = ThemeEngine.AccentBrush is SolidColorBrush sbAcc ? sbAcc.Color : Color.FromRgb(255, 173, 117);

                // Blend UI Picture tint into window titlebar & border when Picture Blend is active
                var picTint = ThemeEngine.GetPictureTintColor();
                if (picTint.HasValue && ThemeEngine.BackgroundImageBlendPercent > 0)
                {
                    double t = Math.Clamp(ThemeEngine.BackgroundImageBlendPercent / 100.0, 0.0, 0.85);
                    bgCol = BlendColor(bgCol, picTint.Value, t * 0.65);
                    borderCol = BlendColor(borderCol, picTint.Value, t * 0.5);
                }

                int captionRef = ToColorRef(bgCol);
                int textRef = ToColorRef(textCol);
                int borderRef = ToColorRef(borderCol);
                int accentRef = ToColorRef(accentCol);
                int darkMode = (bgCol.R * 0.299 + bgCol.G * 0.587 + bgCol.B * 0.114) < 140 ? 1 : 0;
                int cornerPref = DWMWCP_ROUND;

                int backdrop = ResolveBackdropType(darkMode);

                var openSet = new HashSet<IntPtr>(open.Count);
                foreach (var w in open) openSet.Add(w.Hwnd);
                _styledHandles.RemoveWhere(h => !openSet.Contains(h));

                IntPtr currentActive = IntPtr.Zero;
                foreach (var win in open)
                {
                    if (!Win32ShellService.IsUserFacingWindow(win.Hwnd, (uint)win.ProcessId)) continue;
                    if (Win32ShellService.IsWindowHung(win.Hwnd)) continue;
                    if (win.IsActive) currentActive = win.Hwnd;

                    bool isWslg = Win32ShellService.IsWslgWindow(win.Hwnd);
                    if (isWslg)
                    {
                        // WSLg RAIL_WINDOWs are WS_POPUP | WS_EX_LAYERED surfaces rendered by Weston/GTK/Qt;
                        // mutating Win32 styles or DWM caption/border/corner attributes interferes with msrdc.exe
                        // hit-testing and clips CSD shadows/resize grips. Linux apps receive Smart DE theming via
                        // smartde-wsl-connector sync-theme instead.
                        continue;
                    }

                    bool wasLastActive = win.Hwnd == _lastActiveHwnd && !win.IsActive;
                    if (!force && !win.IsActive && !wasLastActive && _styledHandles.Contains(win.Hwnd)) continue;

                    _styledHandles.Add(win.Hwnd);
                    int bColor = win.IsActive ? ResolveWindowBorderRef(win.Title, isWslg, accentRef) : borderRef;

                    DwmSetWindowAttribute(win.Hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));
                    DwmSetWindowAttribute(win.Hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
                    if (!isWslg)
                        DwmSetWindowAttribute(win.Hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
                    DwmSetWindowAttribute(win.Hwnd, DWMWA_CAPTION_COLOR, ref captionRef, sizeof(int));
                    DwmSetWindowAttribute(win.Hwnd, DWMWA_TEXT_COLOR, ref textRef, sizeof(int));
                    DwmSetWindowAttribute(win.Hwnd, DWMWA_BORDER_COLOR, ref bColor, sizeof(int));
                }
                _lastActiveHwnd = currentActive;
            }
            catch { }
            finally
            {
                _scanning = false;
                if (_forcePending)
                {
                    _forcePending = false;
                    if (!App.IsShuttingDown) ApplyToAllWindows(true);
                }
            }
        }

        public static void ResetAllWindowsToDefault()
        {
            ++_resetGeneration;
            _forcePending = false;
            try
            {
                int defColor = DWMWA_COLOR_DEFAULT;
                int defCorner = DWMWCP_DEFAULT;
                int defBackdrop = 0; // DWMSBT_AUTO
                int systemDarkMode = 0;
                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                    if (key?.GetValue("AppsUseLightTheme") is int v)
                        systemDarkMode = v == 0 ? 1 : 0;
                }
                catch { }
                foreach (var win in Win32ShellService.GetOpenWindows(includeIcons: false))
                {
                    if (win.Hwnd == IntPtr.Zero) continue;
                    if (Win32ShellService.IsWindowHung(win.Hwnd)) continue;
                    if (Win32ShellService.IsWslgWindow(win.Hwnd)) continue;
                    DwmSetWindowAttribute(win.Hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref systemDarkMode, sizeof(int));
                    DwmSetWindowAttribute(win.Hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref defCorner, sizeof(int));
                    DwmSetWindowAttribute(win.Hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref defBackdrop, sizeof(int));
                    DwmSetWindowAttribute(win.Hwnd, DWMWA_CAPTION_COLOR, ref defColor, sizeof(int));
                    DwmSetWindowAttribute(win.Hwnd, DWMWA_TEXT_COLOR, ref defColor, sizeof(int));
                    DwmSetWindowAttribute(win.Hwnd, DWMWA_BORDER_COLOR, ref defColor, sizeof(int));
                }
                _styledHandles.Clear();
            }
            catch { }
        }

        private static int ResolveBackdropType(int darkMode)
        {
            string style = ConfigService.Current.WindowBackdropStyle;
            if (style.Equals("Mica", StringComparison.OrdinalIgnoreCase)) return 2;
            if (style.Equals("Acrylic Glass", StringComparison.OrdinalIgnoreCase)) return 3;
            if (style.Equals("Tabbed Mica", StringComparison.OrdinalIgnoreCase)) return 4;
            if (style.Equals("Solid Theme", StringComparison.OrdinalIgnoreCase)) return 1;

            // Auto (By Theme): map Billtracker themes & custom colours
            if (ThemeEngine.UseCustomColors)
                return darkMode == 1 ? 3 : 2;

            return ThemeEngine.CurrentTheme switch
            {
                "Light" => 2,                               // Mica
                "Neon Night" or "Cyberpunk" or "Sunset" => 4, // Tabbed Mica
                _ => 3                                      // Acrylic Glass
            };
        }

        private static Color BlendColor(Color a, Color b, double t) => Color.FromRgb(
            (byte)Math.Clamp(a.R + (b.R - a.R) * t, 0, 255),
            (byte)Math.Clamp(a.G + (b.G - a.G) * t, 0, 255),
            (byte)Math.Clamp(a.B + (b.B - a.B) * t, 0, 255));

        private static int ResolveWindowBorderRef(string? title, bool isWslg, int defaultAccentRef)
        {
            if (!isWslg) return defaultAccentRef;
            string t = title ?? "";
            if (t.Contains("ubuntu", StringComparison.OrdinalIgnoreCase)) return ToColorRef(Color.FromRgb(233, 84, 32));
            if (t.Contains("fedora", StringComparison.OrdinalIgnoreCase)) return ToColorRef(Color.FromRgb(60, 110, 180));
            if (t.Contains("debian", StringComparison.OrdinalIgnoreCase)) return ToColorRef(Color.FromRgb(168, 0, 48));
            if (t.Contains("kali", StringComparison.OrdinalIgnoreCase)) return ToColorRef(Color.FromRgb(38, 139, 238));
            if (t.Contains("arch", StringComparison.OrdinalIgnoreCase)) return ToColorRef(Color.FromRgb(23, 147, 209));
            return defaultAccentRef;
        }

        private static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);
    }
}
