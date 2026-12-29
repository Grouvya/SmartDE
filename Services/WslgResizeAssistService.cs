using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Optional Alt + Right-Drag window resize assist for WSLg RAIL_WINDOWs (msrdc.exe).
    /// Runs WH_MOUSE_LL on a dedicated background Win32 message-loop thread so WPF UI hitches
    /// can never freeze OS-wide mouse movement or cause Windows to evict the hook.
    /// </summary>
    public static class WslgResizeAssistService
    {
        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostThreadMessage(uint idThread, uint Msg, UIntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT pt);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool IsHungAppWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public UIntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public POINT pt;
            public uint lPrivate;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private const int WH_MOUSE_LL = 14;
        private const uint WM_QUIT = 0x0012;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const int VK_RBUTTON = 0x02;
        private const int VK_MENU = 0x12; // Alt
        private const uint GA_ROOT = 2;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_ASYNCWINDOWPOS = 0x4000;
        private const int MinWidth = 260;
        private const int MinHeight = 160;

        [Flags]
        private enum ResizeEdges
        {
            None = 0,
            Left = 1,
            Right = 2,
            Top = 4,
            Bottom = 8
        }

        private static readonly object _lifecycleLock = new();
        private static readonly object _lock = new();
        private static LowLevelMouseProc? _proc;
        private static IntPtr _hookId;
        private static Thread? _hookThread;
        private static uint _hookThreadId;
        private static Timer? _applyTimer;

        private static volatile bool _resizing;
        private static IntPtr _targetHwnd;
        private static ResizeEdges _edges;
        private static POINT _startPt;
        private static RECT _startWinRect;
        private static RECT? _pendingRect;

        public static void Start()
        {
            lock (_lifecycleLock)
            {
                if (_hookThread != null) return;
                _applyTimer = new Timer(_ => ApplyPendingResize(), null, Timeout.Infinite, Timeout.Infinite);
                var ready = new ManualResetEventSlim(false);
                _hookThread = new Thread(() => HookThreadMain(ready))
                {
                    IsBackground = true,
                    Name = "SmartDE-WslgResizeAssist"
                };
                _hookThread.Start();
                ready.Wait(TimeSpan.FromSeconds(2));
                ready.Dispose();
            }
        }

        public static void Stop()
        {
            Thread? threadToJoin;
            uint tid;
            lock (_lifecycleLock)
            {
                threadToJoin = _hookThread;
                tid = _hookThreadId;
                _hookThread = null;
                _hookThreadId = 0;
                try { _applyTimer?.Dispose(); } catch { }
                _applyTimer = null;
            }

            lock (_lock)
            {
                _resizing = false;
                _targetHwnd = IntPtr.Zero;
                _pendingRect = null;
            }

            if (tid != 0)
            {
                try { PostThreadMessage(tid, WM_QUIT, UIntPtr.Zero, IntPtr.Zero); } catch { }
            }
            if (threadToJoin != null && threadToJoin.IsAlive)
            {
                try { threadToJoin.Join(1500); } catch { }
            }
        }

        private static void HookThreadMain(ManualResetEventSlim ready)
        {
            // Force Win32 message queue creation BEFORE publishing thread ID
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            _hookThreadId = GetCurrentThreadId();

            _proc = HookCallback;
            using (var curProc = System.Diagnostics.Process.GetCurrentProcess())
            using (var curMod = curProc.MainModule)
            {
                _hookId = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(curMod?.ModuleName), 0);
            }

            ready.Set();

            try
            {
                while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            finally
            {
                if (_hookId != IntPtr.Zero)
                {
                    try { UnhookWindowsHookEx(_hookId); } catch { }
                    _hookId = IntPtr.Zero;
                }
            }
        }

        private static bool IsRailWindowFast(IntPtr hwnd)
        {
            var sb = new StringBuilder(32);
            return GetClassName(hwnd, sb, sb.Capacity) > 0 &&
                   sb.ToString().Equals("RAIL_WINDOW", StringComparison.OrdinalIgnoreCase);
        }

        private static void ApplyRectNow(IntPtr hwnd, RECT r)
        {
            if (hwnd != IntPtr.Zero && !IsHungAppWindow(hwnd))
            {
                SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
            }
        }

        private static void ApplyPendingResize()
        {
            IntPtr hwnd;
            RECT? rect;
            lock (_lock)
            {
                if (!_resizing || (GetAsyncKeyState(VK_RBUTTON) & 0x8000) == 0)
                {
                    hwnd = _targetHwnd;
                    rect = _pendingRect;
                    _resizing = false;
                    _targetHwnd = IntPtr.Zero;
                    _pendingRect = null;
                    try { _applyTimer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                }
                else
                {
                    hwnd = _targetHwnd;
                    rect = _pendingRect;
                    _pendingRect = null;
                }
            }
            if (rect is { } r) ApplyRectNow(hwnd, r);
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();

                if (msg == WM_RBUTTONDOWN && !_resizing && (GetAsyncKeyState(VK_MENU) & 0x8000) != 0)
                {
                    var hookStruct = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    IntPtr hit = WindowFromPoint(hookStruct.pt);
                    IntPtr root = hit != IntPtr.Zero ? GetAncestor(hit, GA_ROOT) : IntPtr.Zero;
                    if (root != IntPtr.Zero && IsWindowVisible(root) && !IsIconic(root) && !IsZoomed(root) &&
                        IsRailWindowFast(root) && GetWindowRect(root, out RECT winRect) &&
                        winRect.Width >= MinWidth && winRect.Height >= MinHeight)
                    {
                        int midX = winRect.Left + winRect.Width / 2;
                        int midY = winRect.Top + winRect.Height / 2;
                        ResizeEdges edges = (hookStruct.pt.X < midX ? ResizeEdges.Left : ResizeEdges.Right)
                                          | (hookStruct.pt.Y < midY ? ResizeEdges.Top : ResizeEdges.Bottom);
                        lock (_lock)
                        {
                            _resizing = true;
                            _targetHwnd = root;
                            _edges = edges;
                            _startPt = hookStruct.pt;
                            _startWinRect = winRect;
                            _pendingRect = null;
                        }
                        try { _applyTimer?.Change(25, 25); } catch { }
                        return (IntPtr)1;
                    }
                }
                else if (msg == WM_MOUSEMOVE && _resizing)
                {
                    var hookStruct = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    lock (_lock)
                    {
                        if (_resizing)
                        {
                            int dx = hookStruct.pt.X - _startPt.X;
                            int dy = hookStruct.pt.Y - _startPt.Y;
                            int left = _startWinRect.Left;
                            int top = _startWinRect.Top;
                            int right = _startWinRect.Right;
                            int bottom = _startWinRect.Bottom;

                            if ((_edges & ResizeEdges.Left) != 0)
                                left = Math.Min(right - MinWidth, _startWinRect.Left + dx);
                            else if ((_edges & ResizeEdges.Right) != 0)
                                right = Math.Max(left + MinWidth, _startWinRect.Right + dx);

                            if ((_edges & ResizeEdges.Top) != 0)
                                top = Math.Min(bottom - MinHeight, _startWinRect.Top + dy);
                            else if ((_edges & ResizeEdges.Bottom) != 0)
                                bottom = Math.Max(top + MinHeight, _startWinRect.Bottom + dy);

                            _pendingRect = new RECT { Left = left, Top = top, Right = right, Bottom = bottom };
                        }
                    }
                }
                else if (msg == WM_RBUTTONUP && _resizing)
                {
                    IntPtr finalHwnd;
                    RECT? finalRect;
                    lock (_lock)
                    {
                        finalHwnd = _targetHwnd;
                        finalRect = _pendingRect;
                        _resizing = false;
                        _targetHwnd = IntPtr.Zero;
                        _pendingRect = null;
                    }
                    try { _applyTimer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                    if (finalHwnd != IntPtr.Zero && finalRect is { } fr)
                    {
                        ThreadPool.QueueUserWorkItem(_ => ApplyRectNow(finalHwnd, fr));
                    }
                    return (IntPtr)1;
                }
            }
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }
    }
}
