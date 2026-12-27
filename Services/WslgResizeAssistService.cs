using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Enables reliable mouse edge/corner resizing on WSLg RAIL_WINDOWs (msrdc.exe),
    /// whose RemoteApp WM_NCHITTEST and shadow margins often prevent normal mouse drag-resizing.
    /// Uses a pre-cached window map so WH_MOUSE_LL never blocks on Process/DWM calls.
    /// </summary>
    public static class WslgResizeAssistService
    {
        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT pt);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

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

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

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
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const uint GA_ROOT = 2;
        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const int BorderHitPx = 10;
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

        private static LowLevelMouseProc? _proc;
        private static IntPtr _hookId;
        private static DispatcherTimer? _applyTimer;
        private static DispatcherTimer? _cacheTimer;

        private static Dictionary<IntPtr, (RECT Vis, RECT Win)> _cachedWslgRects = new();
        private static bool _resizing;
        private static IntPtr _targetHwnd;
        private static ResizeEdges _edges;
        private static POINT _startPt;
        private static RECT _startWinRect;
        private static RECT? _pendingRect;
        private static readonly object _lock = new();

        public static void Start()
        {
            if (_hookId != IntPtr.Zero) return;
            RefreshWslgCache();

            _proc = HookCallback;
            using var curProc = System.Diagnostics.Process.GetCurrentProcess();
            using var curMod = curProc.MainModule;
            _hookId = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(curMod?.ModuleName), 0);

            _applyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _applyTimer.Tick += (_, _) => ApplyPendingResize();
            _applyTimer.Start();

            _cacheTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _cacheTimer.Tick += (_, _) => RefreshWslgCache();
            _cacheTimer.Start();
        }

        public static void Stop()
        {
            _applyTimer?.Stop();
            _cacheTimer?.Stop();
            if (_hookId != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(_hookId); } catch { }
                _hookId = IntPtr.Zero;
            }
            lock (_lock)
            {
                _resizing = false;
                _targetHwnd = IntPtr.Zero;
                _pendingRect = null;
                _cachedWslgRects.Clear();
            }
        }

        private static void RefreshWslgCache()
        {
            if (_resizing) return;
            try
            {
                var next = new Dictionary<IntPtr, (RECT Vis, RECT Win)>();
                foreach (var win in Win32ShellService.GetOpenWindows())
                {
                    if (win.Hwnd == IntPtr.Zero) continue;
                    if (!IsWindowVisible(win.Hwnd) || IsIconic(win.Hwnd) || IsZoomed(win.Hwnd)) continue;
                    if (!Win32ShellService.IsWslgWindow(win.Hwnd)) continue;

                    GetWindowRect(win.Hwnd, out RECT winRect);
                    RECT visRect = winRect;
                    if (DwmGetWindowAttribute(win.Hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT ext, Marshal.SizeOf<RECT>()) == 0
                        && ext.Width > 50 && ext.Height > 50)
                    {
                        visRect = ext;
                    }
                    next[win.Hwnd] = (visRect, winRect);
                }
                lock (_lock) _cachedWslgRects = next;
            }
            catch { }
        }

        private static void ApplyPendingResize()
        {
            IntPtr hwnd;
            RECT? rect;
            lock (_lock)
            {
                if (_resizing && (GetAsyncKeyState(0x01) & 0x8000) == 0)
                {
                    _resizing = false;
                    _targetHwnd = IntPtr.Zero;
                    _pendingRect = null;
                    return;
                }
                hwnd = _targetHwnd;
                rect = _pendingRect;
                _pendingRect = null;
            }
            if (hwnd != IntPtr.Zero && rect is { } r && !IsHungAppWindow(hwnd))
            {
                SetWindowPos(hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOZORDER | SWP_NOACTIVATE | 0x4000 /* SWP_ASYNCWINDOWPOS */);
            }
        }

        private static ResizeEdges HitTestEdges(RECT vis, POINT pt)
        {
            if (pt.X < vis.Left - BorderHitPx || pt.X > vis.Right + BorderHitPx ||
                pt.Y < vis.Top - BorderHitPx || pt.Y > vis.Bottom + BorderHitPx)
                return ResizeEdges.None;

            ResizeEdges edges = ResizeEdges.None;
            if (Math.Abs(pt.X - vis.Left) <= BorderHitPx) edges |= ResizeEdges.Left;
            else if (Math.Abs(pt.X - vis.Right) <= BorderHitPx) edges |= ResizeEdges.Right;

            if (Math.Abs(pt.Y - vis.Top) <= BorderHitPx) edges |= ResizeEdges.Top;
            else if (Math.Abs(pt.Y - vis.Bottom) <= BorderHitPx) edges |= ResizeEdges.Bottom;

            return edges;
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                var hookStruct = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);

                if (msg == WM_LBUTTONDOWN && !_resizing)
                {
                    Dictionary<IntPtr, (RECT Vis, RECT Win)> snap;
                    lock (_lock) snap = _cachedWslgRects;

                    if (snap.Count > 0)
                    {
                        bool nearAnyEdge = false;
                        foreach (var kv in snap)
                        {
                            if (HitTestEdges(kv.Value.Vis, hookStruct.pt) != ResizeEdges.None)
                            {
                                nearAnyEdge = true;
                                break;
                            }
                        }

                        if (nearAnyEdge)
                        {
                            IntPtr hit = WindowFromPoint(hookStruct.pt);
                            IntPtr root = hit != IntPtr.Zero ? GetAncestor(hit, GA_ROOT) : IntPtr.Zero;
                            if (root != IntPtr.Zero && snap.TryGetValue(root, out var rects))
                            {
                                ResizeEdges edges = HitTestEdges(rects.Vis, hookStruct.pt);
                                if (edges != ResizeEdges.None)
                                {
                                    lock (_lock)
                                    {
                                        _resizing = true;
                                        _targetHwnd = root;
                                        _edges = edges;
                                        _startPt = hookStruct.pt;
                                        _startWinRect = rects.Win;
                                        _pendingRect = null;
                                    }
                                    return (IntPtr)1;
                                }
                            }
                        }
                    }
                }
                else if (msg == WM_MOUSEMOVE && _resizing)
                {
                    lock (_lock)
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
                else if (msg == WM_LBUTTONUP && _resizing)
                {
                    lock (_lock)
                    {
                        _resizing = false;
                        _targetHwnd = IntPtr.Zero;
                    }
                    return (IntPtr)1;
                }
            }
            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }
    }
}
