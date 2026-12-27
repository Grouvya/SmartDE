using System;
using System.Collections.Generic;
using System.Windows.Threading;
using GrouvyaDesktop.Views;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Wraps WSLg RAIL_WINDOWs inside Smart DE's own styled WslAppHostWindow so Linux GUI apps
    /// render with Smart DE's window chrome, theme, and resize handles instead of Linux/GNOME frames.
    /// </summary>
    public static class WslAppHostService
    {
        private static readonly Dictionary<IntPtr, WslAppHostWindow> _hosts = new();
        private static readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(900) };
        private static bool _started;

        public static void Start()
        {
            if (_started) return;
            _started = true;
            _timer.Tick += (_, _) => ScanAndAttach();
            _timer.Start();
        }

        public static bool IsHosted(IntPtr hwnd) => _hosts.ContainsKey(hwnd);

        public static void SetEnabled(bool enabled)
        {
            ConfigService.Current.EnableWslSmartDeWindowChrome = enabled;
            ConfigService.Save();
            if (!enabled) DetachAll();
            else ScanAndAttach();
        }

        public static void DetachAll()
        {
            foreach (var host in new List<WslAppHostWindow>(_hosts.Values))
            {
                try { host.RestoreAndDetach(); } catch { }
            }
            _hosts.Clear();
        }

        private static void ScanAndAttach()
        {
            // Disabled duplicate WPF overlay frame: WSLg RAIL_WINDOWs are styled directly
            // via WindowStylingService (DWM border/caption/corner) and EnsureWslgWindowResizable
            // so apps render natively at full DPI without double titlebars.
            return;
        }
    }
}
