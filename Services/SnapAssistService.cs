using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using GrouvyaDesktop.Views;

namespace GrouvyaDesktop.Services
{
    public static class SnapAssistService
    {
        private delegate void WinEventDelegate(
            IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(
            uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        private const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A;
        private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

        private static WinEventDelegate? _hookDelegate;
        private static IntPtr _hookHandle;
        private static DispatcherTimer? _pollTimer;
        private static IntPtr _draggingHwnd;
        private static SnapOverlayWindow? _overlay;
        private static (double X, double Y, double W, double H)? _pendingZone;
        private static bool _pendingMaximize;

        public static void Start()
        {
            if (_hookHandle != IntPtr.Zero) return;
            _overlay = new SnapOverlayWindow();
            _hookDelegate = WinEventCallback;
            _hookHandle = SetWinEventHook(
                EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND,
                IntPtr.Zero, _hookDelegate, 0, 0, WINEVENT_OUTOFCONTEXT);

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
            _pollTimer.Tick += (_, _) => UpdateSnapPreview();
        }

        public static void Stop()
        {
            _pollTimer?.Stop();
            if (_hookHandle != IntPtr.Zero)
            {
                try { UnhookWinEvent(_hookHandle); } catch { }
                _hookHandle = IntPtr.Zero;
            }
            _overlay?.HideZone();
        }

        private static void WinEventCallback(
            IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (!ConfigService.Current.EnableSnapAssist || hwnd == IntPtr.Zero) return;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == (uint)Environment.ProcessId) return;

            if (eventType == EVENT_SYSTEM_MOVESIZESTART)
            {
                _draggingHwnd = hwnd;
                _pendingZone = null;
                _pendingMaximize = false;
                _pollTimer?.Start();
            }
            else if (eventType == EVENT_SYSTEM_MOVESIZEEND && hwnd == _draggingHwnd)
            {
                _pollTimer?.Stop();
                _overlay?.HideZone();

                if (_pendingMaximize)
                    Win32ShellService.MaximizeOrRestoreWindow(_draggingHwnd);
                else if (_pendingZone is { } z)
                    Win32ShellService.SnapWindowZone(_draggingHwnd, z.X, z.Y, z.W, z.H);

                _draggingHwnd = IntPtr.Zero;
                _pendingZone = null;
                _pendingMaximize = false;
            }
        }

        private static void UpdateSnapPreview()
        {
            if (_draggingHwnd == IntPtr.Zero || !GetCursorPos(out var pt)) return;
            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);

            int edge = 18;
            int corner = 90;
            bool left = pt.X <= bounds.Left + edge;
            bool right = pt.X >= bounds.Right - edge;
            bool top = pt.Y <= bounds.Top + 46;
            bool bottom = pt.Y >= bounds.Bottom - edge;
            bool nearTopCorner = pt.Y <= bounds.Top + corner;
            bool nearBottomCorner = pt.Y >= bounds.Bottom - corner;

            _pendingMaximize = false;
            if (left && nearTopCorner) _pendingZone = (0, 0, 0.5, 0.5);
            else if (left && nearBottomCorner) _pendingZone = (0, 0.5, 0.5, 0.5);
            else if (right && nearTopCorner) _pendingZone = (0.5, 0, 0.5, 0.5);
            else if (right && nearBottomCorner) _pendingZone = (0.5, 0.5, 0.5, 0.5);
            else if (left) _pendingZone = (0, 0, 0.5, 1.0);
            else if (right) _pendingZone = (0.5, 0, 0.5, 1.0);
            else if (bottom && pt.X < bounds.Left + bounds.Width / 3) _pendingZone = (0, 0, 0.333, 1.0);
            else if (bottom && pt.X > bounds.Left + (bounds.Width * 2) / 3) _pendingZone = (0.667, 0, 0.333, 1.0);
            else if (bottom) _pendingZone = (0.333, 0, 0.334, 1.0);
            else if (top) { _pendingZone = (0, 0, 1.0, 1.0); _pendingMaximize = true; }
            else _pendingZone = null;

            if (_pendingZone is { } z)
                _overlay?.ShowZone(z.X, z.Y, z.W, z.H);
            else
                _overlay?.HideZone();
        }
    }
}
