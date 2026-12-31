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
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private const int VK_LBUTTON = 0x01;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        private const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A;
        private const uint EVENT_SYSTEM_MOVESIZEEND = 0x000B;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

        private static WinEventDelegate? _hookDelegate;
        private static IntPtr _hookHandle;
        private static DispatcherTimer? _pollTimer;
        private static EventHandler? _pollTickHandler;
        private static IntPtr _draggingHwnd;
        private static int _startWidth;
        private static int _startHeight;
        private static bool _isResizeSession;
        private static bool _mayRestoreSize;
        private static string _startDevice = "";
        private static POINT _startCursor;
        private static bool _moved;

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);
        private static int _buttonUpTicks;
        private static SnapOverlayWindow? _overlay;
        private static (double X, double Y, double W, double H)? _pendingZone;
        private static System.Drawing.Rectangle? _pendingWorkArea;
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
            _pollTickHandler = (_, _) => UpdateSnapPreview();
            _pollTimer.Tick += _pollTickHandler;
        }

        public static void Stop()
        {
            if (_pollTimer != null)
            {
                try { _pollTimer.Stop(); } catch { }
                if (_pollTickHandler != null) _pollTimer.Tick -= _pollTickHandler;
                _pollTimer = null;
                _pollTickHandler = null;
            }
            if (_hookHandle != IntPtr.Zero)
            {
                try { UnhookWinEvent(_hookHandle); } catch { }
                _hookHandle = IntPtr.Zero;
            }
            if (_overlay != null)
            {
                try { _overlay.HideZone(); _overlay.Close(); } catch { }
                _overlay = null;
            }
            ResetDragState();
        }

        private static void ResetDragState()
        {
            _draggingHwnd = IntPtr.Zero;
            _startWidth = 0;
            _startHeight = 0;
            _isResizeSession = false;
            _buttonUpTicks = 0;
            _pendingZone = null;
            _pendingWorkArea = null;
            _pendingMaximize = false;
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
                ResetDragState();
                _overlay?.HideZone();
                _draggingHwnd = hwnd;
                _moved = false;
                GetCursorPos(out _startCursor);
                var startScreen = System.Windows.Forms.Screen.FromHandle(hwnd);
                _startDevice = startScreen.DeviceName;
                _mayRestoreSize = Win32ShellService.IsMaximizedWindow(hwnd);
                if (GetWindowRect(hwnd, out var r))
                {
                    _startWidth = r.Width;
                    _startHeight = r.Height;
                    // Dragging a maximized or snapped window restores its old size; that is still a move.
                    var wa = startScreen.WorkingArea;
                    bool fillsHeight = Math.Abs(r.Height - wa.Height) <= 24 || Math.Abs(r.Height - wa.Height / 2) <= 24;
                    bool onEdge = Math.Abs(r.Left - wa.Left) <= 24 || Math.Abs(r.Right - wa.Right) <= 24;
                    if (fillsHeight && onEdge && _startCursor.Y > r.Top + 8 && _startCursor.Y < r.Top + 80 &&
                        _startCursor.X > r.Left + 16 && _startCursor.X < r.Right - 16)
                        _mayRestoreSize = true;
                }
                _pollTimer?.Start();
            }
            else if (eventType == EVENT_SYSTEM_MOVESIZEEND && hwnd == _draggingHwnd)
            {
                _pollTimer?.Stop();
                _overlay?.HideZone();

                if (!_isResizeSession)
                {
                    if (_pendingMaximize)
                        Win32ShellService.MaximizeWindow(_draggingHwnd);
                    else if (_pendingZone is { } z)
                        Win32ShellService.SnapWindowZone(_draggingHwnd, z.X, z.Y, z.W, z.H, _pendingWorkArea);
                }

                ResetDragState();
            }
        }

        private static void UpdateSnapPreview()
        {
            if (_draggingHwnd == IntPtr.Zero) return;

            if (!IsWindow(_draggingHwnd) || !ConfigService.Current.EnableSnapAssist)
            {
                _pollTimer?.Stop();
                _overlay?.HideZone();
                ResetDragState();
                return;
            }

            // Wait 3 consecutive button-up ticks (~165ms) before auto-cancelling so async
            // EVENT_SYSTEM_MOVESIZEEND delivery never races and drops a valid snap on release.
            // GetAsyncKeyState reads physical buttons, so honor swapped mouse buttons.
            int primaryButton = GetSystemMetrics(23) != 0 ? 0x02 : VK_LBUTTON;
            if ((GetAsyncKeyState(primaryButton) & 0x8000) == 0)
            {
                if (++_buttonUpTicks >= 3)
                {
                    _pollTimer?.Stop();
                    _overlay?.HideZone();
                    ResetDragState();
                }
                return;
            }
            _buttonUpTicks = 0;

            // Detect window border resize (dimensions changed) and suppress snap overlay
            if (!_isResizeSession && _startWidth > 0 && GetWindowRect(_draggingHwnd, out var curRect))
            {
                if (Math.Abs(curRect.Width - _startWidth) > 2 || Math.Abs(curRect.Height - _startHeight) > 2)
                {
                    string device = System.Windows.Forms.Screen.FromHandle(_draggingHwnd).DeviceName;
                    // Crossing to a monitor with another scale also resizes a moving window.
                    if (device != _startDevice || _mayRestoreSize)
                    {
                        _mayRestoreSize = false;
                        _startDevice = device;
                        _startWidth = curRect.Width;
                        _startHeight = curRect.Height;
                        return;
                    }
                    _isResizeSession = true;
                    _pendingZone = null;
                    _pendingWorkArea = null;
                    _pendingMaximize = false;
                    _overlay?.HideZone();
                    return;
                }
            }
            if (_isResizeSession) return;

            if (!GetCursorPos(out var pt)) return;
            // A plain click on a title bar near an edge must not snap the window.
            if (!_moved && Math.Abs(pt.X - _startCursor.X) < 8 && Math.Abs(pt.Y - _startCursor.Y) < 8) return;
            _moved = true;
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
            var bounds = screen.Bounds;
            var workArea = screen.WorkingArea;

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
            {
                _pendingWorkArea = workArea;
                _overlay?.ShowZone(z.X, z.Y, z.W, z.H, workArea);
            }
            else
            {
                _pendingWorkArea = null;
                _overlay?.HideZone();
            }
        }
    }
}
