using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    public static class Win32ShellService
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> PendingPackagedActivations =
            new(StringComparer.OrdinalIgnoreCase);

        #region Win32 Declarations

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern void SwitchToThisWindow(IntPtr hWnd, [MarshalAs(UnmanagedType.Bool)] bool fAltTab);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool IsHungAppWindow(IntPtr hwnd);

        public static bool IsWindowHung(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            try { return IsHungAppWindow(hwnd); } catch { return false; }
        }

        private const uint SWP_ASYNCWINDOWPOS = 0x4000;

        [DllImport("user32.dll")]
        private static extern IntPtr PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern int GetKeyboardLayoutList(int nBuff, [Out] IntPtr[]? lpList);

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("user32.dll")]
        private static extern IntPtr ActivateKeyboardLayout(IntPtr hkl, uint Flags);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        [DllImport("user32.dll")]
        private static extern bool LockWorkStation();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ExitWindowsEx(uint uFlags, uint dwReason);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct APPBARDATA
        {
            public int cbSize;
            public IntPtr hWnd;
            public uint uCallbackMessage;
            public uint uEdge;
            public RECT rc;
            public IntPtr lParam;
        }

        [DllImport("shell32.dll")]
        private static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

        private const int GWL_STYLE = -16;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const int WS_EX_LAYERED = 0x00080000;
        private const uint GW_OWNER = 4;
        private const int DWMWA_CLOAKED = 14;
        private const int SW_HIDE = 0;
        private const int SW_SHOWNORMAL = 1;
        private const int SW_SHOWMINIMIZED = 2;
        private const int SW_MAXIMIZE = 3;
        private const int SW_SHOW = 5;
        private const int SW_MINIMIZE = 6;
        private const int SW_RESTORE = 9;
        private const uint WM_CLOSE = 0x0010;
        private const uint WM_INPUTLANGCHANGEREQUEST = 0x0050;
        private const int WS_THICKFRAME = 0x00040000;
        private const int WS_MINIMIZEBOX = 0x00020000;
        private const int WS_MAXIMIZEBOX = 0x00010000;
        private const int WS_SYSMENU = 0x00080000;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_CHILD = 0x40000000;
        private const int WS_POPUP = unchecked((int)0x80000000);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_FRAMECHANGED = 0x0020;
        private const uint SWP_SHOWWINDOW = 0x0040;

        /// <summary>The callback message both bars register with ABM_NEW. Windows
        /// sends it with wParam = an ABN_* notification (ABN_POSCHANGED when the
        /// AppBar layout changed and positions must be re-asserted).</summary>
        public const int AppBarCallbackMessage = 0x0400 + 42;
        public const int ABN_STATECHANGE = 0;
        public const int ABN_POSCHANGED = 1;
        public const int ABN_FULLSCREENAPP = 2;

        private static int _taskbarCreatedMsgId;
        /// <summary>The registered "TaskbarCreated" broadcast message id. Explorer
        /// sends it after it (re)starts — all AppBar registrations are lost at
        /// that point and must be redone.</summary>
        public static int TaskbarCreatedMessageId =>
            _taskbarCreatedMsgId != 0 ? _taskbarCreatedMsgId
                : (_taskbarCreatedMsgId = RegisterWindowMessage("TaskbarCreated"));

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string lpString);

        // ShellExecuteEx — used by the launch path instead of
        // Process.Start(UseShellExecute = true) so failures come back as
        // error codes: SEE_MASK_FLAG_NO_UI stops Windows from showing its
        // own raw error dialogs (the "Class not registered" popup of
        // 19.8.1), SEE_MASK_NOCLOSEPROCESS + SEE_MASK_NOASYNC are the
        // recommended flags for ShellExecuteEx callers.
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpVerb;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpFile;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpParameters;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectory;
            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;
            [MarshalAs(UnmanagedType.LPWStr)] public string? lpClass;
            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIconOrMonitor;
            public IntPtr hProcess;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;
        private const uint SEE_MASK_NOCLOSEPROCESS = 0x00000040;
        private const uint SEE_MASK_NOASYNC = 0x00000100;
        private const uint SEE_MASK_FLAG_NO_UI = 0x00000400;

        /// <summary>The Top Bar's CURRENT reserved height in DIPs. Since
        /// 19.8.3 the bar is ALWAYS two rows, so this is the base height
        /// (34 compact / 40 normal) × 2. TopBarWindow keeps this in sync on
        /// every AppBar (re)registration; WorkAreaGuardService and the
        /// desktop icon layout read it so their top offsets always match
        /// the real reservation.</summary>
        public static int CurrentTopBarHeightDip { get; set; }

        /// <summary>The effective Top Bar height in DIPs: the value the bar
        /// published, or — before the bar first publishes (startup ordering)
        /// — the always-two-rows default computed from the config, so early
        /// consumers (desktop icons, the window guard) still offset by the
        /// full two-row height.</summary>
        public static int EffectiveTopBarHeightDip
        {
            get
            {
                if (CurrentTopBarHeightDip > 0) return CurrentTopBarHeightDip;
                try
                {
                    bool compact = ConfigService.Current.CompactTopBar;
                    var screen = System.Windows.Forms.Screen.PrimaryScreen;
                    if (!compact && screen != null)
                        compact = screen.Bounds.Width / MonitorPlacement.GetScale(screen.Bounds) < 1440;
                    return (compact ? 34 : 40) * 2;
                }
                catch { return 80; }
            }
        }

        /// <summary>Raised (throttled by the caller) when something detects
        /// that maximized windows are landing outside the work area — the
        /// correct response is to re-assert the Top Bar / Dock AppBar
        /// positions (ABM_SETPOS) so FUTURE maximizes land correctly, never
        /// to move the maximized window itself (19.8.3: moving a maximized
        /// window de-maximizes it, the app re-maximizes, and the two fight
        /// in a visible flicker loop). App.xaml.cs subscribes and dispatches
        /// to the bar windows on the UI thread.</summary>
        public static event Action? AppBarReassertRequested;

        public static void RequestAppBarReassert()
        {
            try { AppBarReassertRequested?.Invoke(); } catch { }
        }

        private const uint ABM_NEW = 0x00000000;
        private const uint ABM_REMOVE = 0x00000001;
        private const uint ABM_QUERYPOS = 0x00000002;
        private const uint ABM_SETPOS = 0x00000003;
        private const uint ABM_SETAUTOHIDEBAR = 0x00000008;
        public const uint ABE_TOP = 1;
        public const uint ABE_BOTTOM = 3;

        #endregion

        private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
            "Windows.UI.Core.CoreWindow"
        };

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, (string ProcName, string ExePath, long StartTicks)> _procCache = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<IntPtr, CancellationTokenSource> _moveAnimations = new();
        private static readonly HashSet<IntPtr> _layeredByUs = new();
        private static readonly object _layeredLock = new();
        private static readonly object _openWindowsLock = new();
        private static List<RunningWindowInfo> _cachedWindows = new();
        private static DateTime _lastWindowsScanUtc = DateTime.MinValue;
        private static bool _taskbarHiddenByUs = false;

        public static void SetWindowsTaskbarVisible(bool visible)
        {
            try
            {
                int cmd = visible ? SW_SHOW : SW_HIDE;
                IntPtr main = FindWindow("Shell_TrayWnd", null);
                if (main != IntPtr.Zero) ShowWindow(main, cmd);

                // Enumerate ALL secondary taskbars on 2, 3, 4+ monitor setups
                EnumWindows((hwnd, _) =>
                {
                    var sb = new StringBuilder(64);
                    if (GetClassName(hwnd, sb, sb.Capacity) > 0 &&
                        sb.ToString().Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
                    {
                        ShowWindow(hwnd, cmd);
                    }
                    return true;
                }, IntPtr.Zero);

                _taskbarHiddenByUs = !visible;
            }
            catch { }
        }

        public static void PinToAllWorkspaces(Window window)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                exStyle = (exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
                SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
            }
            catch { }
        }

        public static void EnsureTaskbarRestored()
        {
            // 19.8.4: the old shell-mode early return is gone — exiting
            // Smart DE ALWAYS restores the Windows taskbar again, in
            // every mode (there is no shell/service mode anymore).
            if (_taskbarHiddenByUs)
            {
                SetWindowsTaskbarVisible(true);
            }
        }

        // 19.8.4 — SetWindowsShellServiceMode was DELETED here. It was the
        // one method that wrote the Winlogon "Shell" registry value to
        // register Smart DE as the Windows shell (and deleted it on
        // rollback). Shell replacement was removed completely: NO code
        // path in the app writes the Winlogon Shell value anymore. The
        // one remaining registry interaction with that value is the
        // read-and-restore safety check in
        // ShellCompatService.PerformStartupSafetyRestore, which puts
        // "explorer.exe" back if an older version left Smart DE there.

        /// <summary>
        /// Registers the window as an AppBar on the given edge, reserving
        /// <paramref name="thicknessDip"/> of work area. When
        /// <paramref name="sizeWindow"/> is true (the TopBar's historical
        /// behaviour) the window is also moved/resized to the rect the shell
        /// returns after ABM_SETPOS. Pass false when the window owns its own
        /// geometry (the Dock): the shell is free to shrink the returned rect
        /// around other appbars on the same edge (e.g. the Windows taskbar's
        /// bottom-edge appbar), and adopting it as the window height visibly
        /// squashed the Dock whenever auto-hide was off (19.8.7 fix) — the
        /// reservation is unaffected, only the window sizing is skipped.
        /// </summary>
        public static void RegisterAppBar(Window window, uint edge, int thicknessDip, bool sizeWindow = true)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                var screen = System.Windows.Forms.Screen.PrimaryScreen;
                if (screen == null) return;

                var source = PresentationSource.FromVisual(window);
                double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

                int thicknessPx = (int)Math.Round(thicknessDip * scaleY);
                var bounds = screen.Bounds;

                var abd = new APPBARDATA
                {
                    cbSize = Marshal.SizeOf<APPBARDATA>(),
                    hWnd = hwnd,
                    uCallbackMessage = 0x0400 + 42,
                    uEdge = edge,
                    rc = new RECT
                    {
                        Left = bounds.Left,
                        Right = bounds.Right,
                        Top = edge == ABE_TOP ? bounds.Top : bounds.Bottom - thicknessPx,
                        Bottom = edge == ABE_TOP ? bounds.Top + thicknessPx : bounds.Bottom
                    }
                };

                SHAppBarMessage(ABM_NEW, ref abd);
                SHAppBarMessage(ABM_QUERYPOS, ref abd);

                // Respect the shell's ABM_QUERYPOS-adjusted anchor edge so multiple AppBars stack cleanly
                if (edge == ABE_TOP)
                {
                    abd.rc.Bottom = abd.rc.Top + thicknessPx;
                }
                else if (edge == ABE_BOTTOM)
                {
                    abd.rc.Top = abd.rc.Bottom - thicknessPx;
                }

                SHAppBarMessage(ABM_SETPOS, ref abd);

                if (sizeWindow)
                {
                    window.Left = abd.rc.Left / scaleX;
                    window.Top = abd.rc.Top / scaleY;
                    window.Width = (abd.rc.Right - abd.rc.Left) / scaleX;
                    window.Height = (abd.rc.Bottom - abd.rc.Top) / scaleY;

                    SetWindowPos(hwnd, new IntPtr(-1) /* HWND_TOPMOST */,
                        abd.rc.Left, abd.rc.Top,
                        abd.rc.Right - abd.rc.Left, abd.rc.Bottom - abd.rc.Top,
                        0x0010 /* SWP_NOACTIVATE */ | SWP_SHOWWINDOW);
                }
            }
            catch { }
        }

        public static void UnregisterAppBar(Window window)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                var abd = new APPBARDATA
                {
                    cbSize = Marshal.SizeOf<APPBARDATA>(),
                    hWnd = hwnd
                };
                SHAppBarMessage(ABM_REMOVE, ref abd);
            }
            catch { }
        }

        /// <summary>
        /// Re-asserts the reserved space of an already-registered AppBar
        /// (ABM_QUERYPOS + ABM_SETPOS, no ABM_NEW) and repositions the window to
        /// match. Used when a bar's thickness changes at runtime (e.g. the TopBar's
        /// compact mode) so the work area follows the bar's real height.
        /// No-ops before the window handle exists.
        /// <paramref name="sizeWindow"/> (19.9.0): pass false for a pure
        /// re-assert — the ABM_SETPOS still happens, but the window's own
        /// geometry is NOT overwritten from the shell-returned rect.
        /// The bars own their geometry (the Dock since 19.8.7, the Top
        /// Bar by its fixed two-row height); adopting the returned rect
        /// on every re-assert could nudge the bar itself, and a
        /// re-assert with an unchanged rect must be a work-area no-op.
        /// </summary>
        public static void UpdateAppBarPosition(Window window, uint edge, int thicknessDip, bool sizeWindow = true)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                var screen = System.Windows.Forms.Screen.PrimaryScreen;
                if (screen == null) return;

                var source = PresentationSource.FromVisual(window);
                double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

                int thicknessPx = (int)Math.Round(thicknessDip * scaleY);
                var bounds = screen.Bounds;

                var abd = new APPBARDATA
                {
                    cbSize = Marshal.SizeOf<APPBARDATA>(),
                    hWnd = hwnd,
                    uCallbackMessage = 0x0400 + 42,
                    uEdge = edge,
                    rc = new RECT
                    {
                        Left = bounds.Left,
                        Right = bounds.Right,
                        Top = edge == ABE_TOP ? bounds.Top : bounds.Bottom - thicknessPx,
                        Bottom = edge == ABE_TOP ? bounds.Top + thicknessPx : bounds.Bottom
                    }
                };

                SHAppBarMessage(ABM_QUERYPOS, ref abd);

                // Respect the shell's ABM_QUERYPOS-adjusted anchor edge so multiple AppBars stack cleanly
                if (edge == ABE_TOP)
                {
                    abd.rc.Bottom = abd.rc.Top + thicknessPx;
                }
                else if (edge == ABE_BOTTOM)
                {
                    abd.rc.Top = abd.rc.Bottom - thicknessPx;
                }

                SHAppBarMessage(ABM_SETPOS, ref abd);

                if (sizeWindow)
                {
                    window.Left = abd.rc.Left / scaleX;
                    window.Top = abd.rc.Top / scaleY;
                    window.Width = (abd.rc.Right - abd.rc.Left) / scaleX;
                    window.Height = (abd.rc.Bottom - abd.rc.Top) / scaleY;
                }
            }
            catch { }
        }

        /// <summary>
        /// Registers the window as an auto-hide AppBar on the given edge: Windows
        /// then reserves only a ~2px sliver of work area and the bar slides over
        /// maximized windows — exactly how an auto-hidden Windows taskbar behaves.
        /// Returns false when another auto-hide AppBar already owns that edge
        /// (for example an auto-hidden Windows taskbar on the same edge).
        /// </summary>
        public static bool RegisterAutoHideAppBar(Window window, uint edge)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return false;
                var reg = new APPBARDATA
                {
                    cbSize = Marshal.SizeOf<APPBARDATA>(),
                    hWnd = hwnd,
                    uCallbackMessage = AppBarCallbackMessage,
                    uEdge = edge
                };
                SHAppBarMessage(ABM_NEW, ref reg);
                var abd = new APPBARDATA
                {
                    cbSize = Marshal.SizeOf<APPBARDATA>(),
                    hWnd = hwnd,
                    uEdge = edge,
                    lParam = 1 // TRUE
                };
                return SHAppBarMessage(ABM_SETAUTOHIDEBAR, ref abd) != 0;
            }
            catch { return false; }
        }

        public static void UnregisterAutoHideAppBar(Window window, uint edge)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                var abd = new APPBARDATA
                {
                    cbSize = Marshal.SizeOf<APPBARDATA>(),
                    hWnd = hwnd,
                    uEdge = edge,
                    lParam = 0 // FALSE
                };
                SHAppBarMessage(ABM_SETAUTOHIDEBAR, ref abd);
            }
            catch { }
        }

        public static List<RunningWindowInfo> GetOpenWindows(bool forceRefresh = false, bool includeIcons = true)
        {
            if (includeIcons && !forceRefresh)
            {
                lock (_openWindowsLock)
                {
                    if ((DateTime.UtcNow - _lastWindowsScanUtc).TotalMilliseconds < 350 && _cachedWindows.Count > 0)
                        return _cachedWindows.ToList();
                }
            }

            // Never hold the cache lock while enumerating windows or asking each app
            // for its icon. A single hung/slow app can take seconds to answer
            // WM_GETICON, and used to block dock activation's forced refresh behind
            // the same lock.
            var result = new List<RunningWindowInfo>();
            IntPtr fg = GetForegroundWindow();
            uint currentPid = (uint)Environment.ProcessId;

            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;

                // Same-process caption queries synchronously message the owning
                // thread. Never wait on our own UI for windows we exclude.
                if (GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid == currentPid)
                    return true;

                int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0)
                    return true;

                if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero && (exStyle & WS_EX_APPWINDOW) == 0)
                    return true;

                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                var cls = new StringBuilder(128);
                GetClassName(hwnd, cls, cls.Capacity);
                string clsName = cls.ToString();
                if (IgnoredClasses.Contains(clsName))
                    return true;

                int len = Math.Min(GetWindowTextLength(hwnd), 32767);
                if (len <= 0) return true;
                var sb = new StringBuilder(len + 1);
                GetWindowText(hwnd, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                if (string.IsNullOrEmpty(title)) return true;

                var procInfo = ResolveProcessInfo(pid);

                result.Add(new RunningWindowInfo
                {
                    Hwnd = hwnd,
                    Title = title,
                    ProcessName = procInfo.ProcName,
                    ExecutablePath = procInfo.ExePath,
                    ProcessId = pid,
                    IsMinimized = IsIconic(hwnd),
                    IsMaximized = IsZoomed(hwnd),
                    IsActive = hwnd == fg,
                    Icon = includeIcons ? IconHelper.GetWindowIcon(hwnd, procInfo.ExePath) : null
                });

                return true;
            }, IntPtr.Zero);

            if (includeIcons)
            {
                lock (_openWindowsLock)
                {
                    _cachedWindows = result;
                    _lastWindowsScanUtc = DateTime.UtcNow;
                }
            }
            return result;
        }

        /// <summary>True when a window belongs to Windows UAC or Credential UI
        /// (consent.exe, CredentialUIBroker.exe, or Credential Dialog Xaml Host).
        /// Windows UIPI prevents non-elevated shells from restoring or focusing these directly.</summary>
        public static bool IsUacOrCredentialWindow(IntPtr hwnd, string? processName = null)
        {
            if (!string.IsNullOrWhiteSpace(processName))
            {
                string pn = processName.Trim();
                if (pn.Equals("consent", StringComparison.OrdinalIgnoreCase) ||
                    pn.Equals("CredentialUIBroker", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                var cls = new StringBuilder(128);
                if (GetClassName(hwnd, cls, cls.Capacity) > 0 &&
                    cls.ToString().Equals("Credential Dialog Xaml Host", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
            return false;
        }

        public static void FocusOrToggleWindow(IntPtr hwnd) => TryFocusOrToggleWindow(hwnd);

        /// <summary>Attempts to restore/focus or minimize-toggle a window. Uses ShowWindowAsync
        /// and SwitchToThisWindow as fallbacks when SetForegroundWindow is blocked. Returns false
        /// if Windows UIPI/foreground-lock prevented restoring or focusing the window.</summary>
        public static bool TryFocusOrToggleWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            IntPtr fg = GetForegroundWindow();
            if (IsIconic(hwnd))
            {
                ShowWindow(hwnd, SW_RESTORE);
                SetForegroundWindow(hwnd);
                if (IsIconic(hwnd) || GetForegroundWindow() != hwnd)
                {
                    ShowWindowAsync(hwnd, SW_RESTORE);
                    try { SwitchToThisWindow(hwnd, true); } catch { }
                }
                return !IsIconic(hwnd) && GetForegroundWindow() == hwnd;
            }
            else if (fg == hwnd)
            {
                ShowWindow(hwnd, SW_MINIMIZE);
                return true;
            }
            else
            {
                ShowWindow(hwnd, SW_SHOW);
                SetForegroundWindow(hwnd);
                if (GetForegroundWindow() != hwnd)
                {
                    try { SwitchToThisWindow(hwnd, true); } catch { }
                }
                return GetForegroundWindow() == hwnd;
            }
        }

        public static bool IsValidWindow(IntPtr hwnd) => hwnd != IntPtr.Zero && IsWindow(hwnd);

        /// <summary>
        /// True only for a visible, titled, normal-sized top-level app window.
        /// Tray processes often expose a hidden helper or tiny notification
        /// host as MainWindowHandle; showing that handle creates the blank
        /// utility windows users reported from tray clicks.
        /// </summary>
        private static (string ProcName, string ExePath, long StartTicks) ResolveProcessInfo(uint pid)
        {
            if (pid == 0) return ("", "", 0);
            try
            {
                using var p = Process.GetProcessById((int)pid);
                long startTicks = 0;
                try { startTicks = p.StartTime.ToUniversalTime().Ticks; } catch { }
                if (_procCache.TryGetValue(pid, out var cached) &&
                    ((startTicks != 0 && cached.StartTicks == startTicks) ||
                     (startTicks == 0 && cached.ProcName.Equals(p.ProcessName, StringComparison.OrdinalIgnoreCase))))
                {
                    return cached;
                }
                string procName = p.ProcessName;
                string exePath = "";
                try { exePath = p.MainModule?.FileName ?? ""; } catch { }
                // MainModule is denied for elevated apps; a limited query still returns the path.
                if (exePath.Length == 0)
                    exePath = TrayIconService.QueryProcessPathAndStartTime(p).ExePath ?? "";
                var fresh = (procName, exePath, startTicks);
                if (_procCache.Count > 256) _procCache.Clear();
                _procCache[pid] = fresh;
                return fresh;
            }
            catch
            {
                _procCache.TryRemove(pid, out _);
                return ("", "", 0);
            }
        }

        public static bool IsUserFacingWindow(IntPtr hwnd, uint expectedProcessId = 0)
        {
            try
            {
                if (!IsValidWindow(hwnd) || !IsWindowVisible(hwnd) || GetWindowTextLength(hwnd) <= 0)
                    return false;

                int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0)
                    return false;
                if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero && (exStyle & WS_EX_APPWINDOW) == 0)
                    return false;

                GetWindowThreadProcessId(hwnd, out uint ownerPid);
                if (expectedProcessId != 0 && ownerPid != expectedProcessId)
                    return false;

                // Minimized windows live at (-32000, -32000) with a 160x28 compact rect;
                // a visible, titled, non-tool, non-owned minimized window IS user-facing.
                if (IsIconic(hwnd)) return true;

                if (!GetWindowRect(hwnd, out var rect)) return false;
                return rect.Right - rect.Left >= 160 && rect.Bottom - rect.Top >= 100;
            }
            catch { return false; }
        }

        public static void FocusWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            if (!IsWindowVisible(hwnd)) ShowWindow(hwnd, SW_SHOW);
            if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
            SetForegroundWindow(hwnd);
            if (IsIconic(hwnd) || GetForegroundWindow() != hwnd)
            {
                ShowWindowAsync(hwnd, IsIconic(hwnd) ? SW_RESTORE : SW_SHOW);
                try { SwitchToThisWindow(hwnd, true); } catch { }
            }
        }

        public static IntPtr FindBestWindowForProcess(string processName, int preferredPid = 0)
        {
            if (string.IsNullOrWhiteSpace(processName) && preferredPid <= 0) return IntPtr.Zero;
            try
            {
                var open = GetOpenWindows(forceRefresh: true);
                if (preferredPid > 0)
                {
                    var byPid = open.FirstOrDefault(w => w.ProcessId == (uint)preferredPid && IsValidWindow(w.Hwnd));
                    if (byPid != null) return byPid.Hwnd;
                }
                if (!string.IsNullOrWhiteSpace(processName))
                {
                    var byName = open.FirstOrDefault(w =>
                        w.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase) && IsValidWindow(w.Hwnd));
                    if (byName != null) return byName.Hwnd;
                }

                var pids = new HashSet<uint>();
                if (preferredPid > 0) pids.Add((uint)preferredPid);
                if (!string.IsNullOrWhiteSpace(processName))
                {
                    var procs = Process.GetProcessesByName(processName);
                    try
                    {
                        foreach (var p in procs)
                        {
                            try
                            {
                                pids.Add((uint)p.Id);
                                IntPtr mh = p.MainWindowHandle;
                                if (IsValidWindow(mh)) return mh;
                            }
                            catch { }
                        }
                    }
                    finally
                    {
                        foreach (var p in procs) try { p.Dispose(); } catch { }
                    }
                }

                if (pids.Count == 0) return IntPtr.Zero;

                IntPtr visibleFallback = IntPtr.Zero;
                IntPtr hiddenFallback = IntPtr.Zero;
                EnumWindows((hwnd, _) =>
                {
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    if (!pids.Contains(pid)) return true;

                    int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                    if ((exStyle & WS_EX_TOOLWINDOW) != 0 && (exStyle & WS_EX_APPWINDOW) == 0)
                        return true;
                    if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero && (exStyle & WS_EX_APPWINDOW) == 0)
                        return true;

                    int len = GetWindowTextLength(hwnd);
                    if (len <= 0) return true;

                    if (IsWindowVisible(hwnd))
                    {
                        visibleFallback = hwnd;
                        return false;
                    }
                    if (hiddenFallback == IntPtr.Zero)
                        hiddenFallback = hwnd;
                    return true;
                }, IntPtr.Zero);

                return visibleFallback != IntPtr.Zero ? visibleFallback : hiddenFallback;
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        public static void MinimizeWindow(IntPtr hwnd)
        {
            CancelMove(hwnd);
            ShowWindowAsync(hwnd, SW_MINIMIZE);
        }

        public static void MaximizeWindow(IntPtr hwnd)
        {
            if (!IsValidWindow(hwnd)) return;
            CancelMove(hwnd);
            if (!IsZoomed(hwnd) || IsIconic(hwnd)) ShowWindowAsync(hwnd, SW_MAXIMIZE);
        }

        public static void MaximizeOrRestoreWindow(IntPtr hwnd)
        {
            if (!IsValidWindow(hwnd)) return;
            CancelMove(hwnd);
            bool wasMaximized = IsZoomed(hwnd);
            if (wasMaximized && !IsIconic(hwnd))
                ShowWindow(hwnd, SW_RESTORE);
            else
                ShowWindow(hwnd, SW_MAXIMIZE);
            SetForegroundWindow(hwnd);
        }

        public static void CloseWindow(IntPtr hwnd) => PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

        public static void MinimizeAllWindows()
        {
            foreach (var w in GetOpenWindows(includeIcons: false))
            {
                if (!w.IsMinimized)
                    MinimizeWindow(w.Hwnd);
            }
        }

        private static System.Drawing.Rectangle GetWorkArea(IntPtr hwnd = default)
        {
            if (hwnd != IntPtr.Zero)
            {
                try { return System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea; }
                catch { }
            }
            var wa = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                ?? new System.Drawing.Rectangle(0, 42, 1920, 960);
            return wa;
        }

        public static void SnapWindowLeft(IntPtr hwnd)
        {
            var wa = GetWorkArea(hwnd);
            PlaceVisibleFrame(hwnd, wa.Left, wa.Top, wa.Width / 2, wa.Height, animate: true);
            SetForegroundWindow(hwnd);
        }

        public static void SnapWindowRight(IntPtr hwnd)
        {
            var wa = GetWorkArea(hwnd);
            PlaceVisibleFrame(hwnd, wa.Left + wa.Width / 2, wa.Top, wa.Width - wa.Width / 2, wa.Height, animate: true);
            SetForegroundWindow(hwnd);
        }

        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int DwmGetFrameBounds(IntPtr hwnd, int attribute, out RECT rect, int size);

        /// <summary>Invisible resize borders around a window's visible frame.</summary>
        private static (int L, int T, int R, int B) GetFramePadding(IntPtr hwnd)
        {
            if (IsWslgWindow(hwnd) || !GetWindowRect(hwnd, out var r) ||
                DwmGetFrameBounds(hwnd, 9, out var v, Marshal.SizeOf<RECT>()) != 0 || v.Right <= v.Left)
                return (0, 0, 0, 0);
            static int Pad(int n) => n is > 0 and <= 40 ? n : 0;
            return (Pad(v.Left - r.Left), Pad(v.Top - r.Top), Pad(r.Right - v.Right), Pad(r.Bottom - v.Bottom));
        }

        /// <summary>Places a window so its visible edges, without the invisible borders, fill the rectangle.</summary>
        internal static void PlaceVisibleFrame(IntPtr hwnd, int x, int y, int width, int height, bool animate, uint flags = 0x0004 | 0x0040)
        {
            if (hwnd == IntPtr.Zero || IsWindowHung(hwnd)) return;
            if (IsIconic(hwnd) || IsZoomed(hwnd)) ShowWindow(hwnd, SW_RESTORE);
            var (l, t, r, b) = GetFramePadding(hwnd);
            if (animate) { MoveResizeWindow(hwnd, x - l, y - t, width + l + r, height + t + b); return; }
            CancelMove(hwnd);
            SetWindowPos(hwnd, IntPtr.Zero, x - l, y - t, width + l + r, height + t + b, flags | SWP_ASYNCWINDOWPOS);
        }

        private static readonly HashSet<string> GameWindowClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "UnrealWindow", "UnityWndClass", "SDL_app", "GLFW30", "Valve001", "grcWindow", "CryENGINE", "RiotWindowClass", "LaunchUnrealUWindowsClient"
        };

        internal static bool IsGameWindow(string className, string processName) =>
            GameWindowClasses.Contains(className) ||
            processName.Contains("-Win64-Shipping", StringComparison.OrdinalIgnoreCase) ||
            processName.Contains("-WinGDK-Shipping", StringComparison.OrdinalIgnoreCase);

        /// <summary>A window covering its monitor that is a game or has no resize frame
        /// (borderless games, fullscreen video, F11 mode). Windows reports these as
        /// merely "busy", and they often keep a system menu.</summary>
        internal static bool IsGameOrFixedFullscreen(IntPtr hwnd)
        {
            try
            {
                int style = GetWindowLong(hwnd, GWL_STYLE);
                if ((style & WS_CAPTION) == WS_CAPTION || !GetWindowRect(hwnd, out var r)) return false;
                var m = System.Windows.Forms.Screen.FromHandle(hwnd).Bounds;
                if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom) return false;
                if ((style & WS_THICKFRAME) == 0) return true;
                var cls = new StringBuilder(128);
                GetClassName(hwnd, cls, cls.Capacity);
                GetWindowThreadProcessId(hwnd, out uint pid);
                return IsGameWindow(cls.ToString(), ResolveProcessInfo(pid).ProcName);
            }
            catch { return false; }
        }

        internal static bool IsArrangeable(RunningWindowInfo w) =>
            w.Hwnd != IntPtr.Zero && !IsWindowHung(w.Hwnd) && !WslAppHostService.IsHosted(w.Hwnd) &&
            !IsUacOrCredentialWindow(w.Hwnd, w.ProcessName) && (w.IsMinimized || !IsGameOrFixedFullscreen(w.Hwnd));
        internal static bool IsMaximizedWindow(IntPtr hwnd) => IsZoomed(hwnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        public static (int X, int Y, int Width, int Height)? GetWindowBounds(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return null;
            return (r.Left, r.Top, Math.Max(100, r.Right - r.Left), Math.Max(100, r.Bottom - r.Top));
        }

        public static bool IsWslgWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            var cls = new StringBuilder(64);
            GetClassName(hwnd, cls, cls.Capacity);
            if (cls.ToString().Equals("RAIL_WINDOW", StringComparison.OrdinalIgnoreCase))
                return true;
            try
            {
                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != 0)
                {
                    var info = ResolveProcessInfo(pid);
                    return info.ProcName.Equals("msrdc", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { }
            return false;
        }

        public static void EnsureWslgWindowResizable(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWslgWindow(hwnd)) return;
            try
            {
                int style = GetWindowLong(hwnd, GWL_STYLE);
                int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                // WSLg RAIL_WINDOWs are WS_POPUP | WS_EX_LAYERED per-pixel alpha surfaces managed by msrdc.exe + Weston.
                // Injecting WS_THICKFRAME / SWP_FRAMECHANGED on layered or popup RAIL_WINDOWs corrupts WM_NCCALCSIZE
                // and desyncs RDP RAIL hit-testing/geometry.
                if ((style & WS_CHILD) != 0 || (style & WS_POPUP) != 0 || (exStyle & WS_EX_LAYERED) != 0)
                    return;
                if ((style & WS_CAPTION) != WS_CAPTION)
                    return;

                int desired = style | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU;
                if (desired != style)
                {
                    SetWindowLong(hwnd, GWL_STYLE, desired);
                    SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED | SWP_ASYNCWINDOWPOS);
                }
            }
            catch { }
        }

        private static void CancelMove(IntPtr hwnd)
        {
            if (_moveAnimations.TryRemove(hwnd, out var previous))
                try { previous.Cancel(); } catch (ObjectDisposedException) { }
        }

        public static void MoveResizeWindow(IntPtr hwnd, int x, int y, int width, int height)
        {
            if (hwnd == IntPtr.Zero || GetWindowThreadProcessId(hwnd, out uint owner) == 0 || IsWindowHung(hwnd)) return;
            CancelMove(hwnd);

            if (IsIconic(hwnd) || IsZoomed(hwnd)) ShowWindow(hwnd, SW_RESTORE);

            bool isWslg = IsWslgWindow(hwnd);
            if (isWslg) EnsureWslgWindowResizable(hwnd);

            var cur = (!isWslg && MotionSettings.AnimationsEnabled) ? GetWindowBounds(hwnd) : null;
            if (cur == null)
            {
                SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, SWP_NOZORDER | SWP_SHOWWINDOW | SWP_ASYNCWINDOWPOS);
                return;
            }

            var cts = new CancellationTokenSource();
            _moveAnimations[hwnd] = cts;
            var token = cts.Token;
            var start = cur.Value;
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    const int steps = 9;
                    for (int i = 1; i <= steps; i++)
                    {
                        if (token.IsCancellationRequested || !_moveAnimations.TryGetValue(hwnd, out var current) ||
                            !ReferenceEquals(current, cts) || GetWindowThreadProcessId(hwnd, out uint pid) == 0 || pid != owner) return;
                        double t = (double)i / steps;
                        double ease = 1.0 - Math.Pow(1.0 - t, 3);
                        int ix = start.X + (int)Math.Round((x - start.X) * ease);
                        int iy = start.Y + (int)Math.Round((y - start.Y) * ease);
                        int iw = start.Width + (int)Math.Round((width - start.Width) * ease);
                        int ih = start.Height + (int)Math.Round((height - start.Height) * ease);
                        SetWindowPos(hwnd, IntPtr.Zero, ix, iy, iw, ih, SWP_NOZORDER | 0x0010 | SWP_SHOWWINDOW | SWP_ASYNCWINDOWPOS);
                        if (i < steps) await System.Threading.Tasks.Task.Delay(14, token);
                    }
                }
                catch (OperationCanceledException) { }
                finally
                {
                    _moveAnimations.TryRemove(new KeyValuePair<IntPtr, CancellationTokenSource>(hwnd, cts));
                    try { cts.Dispose(); } catch { }
                }
            });
        }

        public static void SnapWindowZone(IntPtr hwnd, double xRatio, double yRatio, double wRatio, double hRatio, System.Drawing.Rectangle? targetWorkArea = null)
        {
            var wa = targetWorkArea ?? GetWorkArea(hwnd);
            int x = wa.Left + (int)Math.Round(wa.Width * xRatio);
            int y = wa.Top + (int)Math.Round(wa.Height * yRatio);
            int w = wa.Left + (int)Math.Round(wa.Width * (xRatio + wRatio)) - x;
            int h = wa.Top + (int)Math.Round(wa.Height * (yRatio + hRatio)) - y;
            PlaceVisibleFrame(hwnd, x, y, w, h, animate: true);
            SetForegroundWindow(hwnd);
        }

        public static bool HasLegacyStartWithWindows()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run");
                return key?.GetValue("GrouvyaDesktop") is string value && !string.IsNullOrWhiteSpace(value);
            }
            catch { return false; }
        }

        public static void ClearLegacyStartWithWindows()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
                key?.DeleteValue("GrouvyaDesktop", throwOnMissingValue: false);
            }
            catch { }
        }

        private static readonly List<(IntPtr Hwnd, uint Pid, int X, int Y, int W, int H, bool WasMinimized, bool WasMaximized)> _lastArrangementSnapshot = new();
        public static bool HasSavedArrangement => _lastArrangementSnapshot.Count > 0;

        public static void SaveWindowBoundsSnapshot(IEnumerable<RunningWindowInfo> windows)
        {
            _lastArrangementSnapshot.Clear();
            foreach (var w in windows)
            {
                if (w.Hwnd == IntPtr.Zero) continue;
                var b = GetWindowBounds(w.Hwnd);
                if (b.HasValue)
                {
                    _lastArrangementSnapshot.Add((w.Hwnd, w.ProcessId, b.Value.X, b.Value.Y, b.Value.Width, b.Value.Height, w.IsMinimized, w.IsMaximized));
                }
            }
        }

        public static int UndoLastArrangement()
        {
            if (_lastArrangementSnapshot.Count == 0) return 0;
            int restored = 0;
            foreach (var snap in _lastArrangementSnapshot)
            {
                if (GetWindowThreadProcessId(snap.Hwnd, out uint pid) == 0 || pid != snap.Pid || IsWindowHung(snap.Hwnd)) continue;
                CancelMove(snap.Hwnd);
                if (snap.WasMinimized)
                {
                    MinimizeWindow(snap.Hwnd);
                }
                else if (snap.WasMaximized) MaximizeWindow(snap.Hwnd);
                else
                {
                    ShowWindow(snap.Hwnd, SW_RESTORE);
                    SetWindowPos(snap.Hwnd, IntPtr.Zero, snap.X, snap.Y, snap.W, snap.H, SWP_NOZORDER | SWP_SHOWWINDOW | SWP_ASYNCWINDOWPOS);
                }
                restored++;
            }
            _lastArrangementSnapshot.Clear();
            return restored;
        }

        public static void CascadeStackWindows(List<RunningWindowInfo> windows)
        {
            var usable = windows.Where(IsArrangeable).ToList();
            var targets = usable.Where(w => !w.IsMinimized).ToList();
            if (targets.Count == 0) targets = usable;
            if (targets.Count == 0) return;

            foreach (var group in targets.GroupBy(w => GetWorkArea(w.Hwnd)))
            {
                var wa = group.Key;
                // Windows arrive front to back; place the front one last so it stays in front.
                var list = group.Reverse().ToList();
                int wWidth = (int)(wa.Width * 0.68);
                int wHeight = (int)(wa.Height * 0.72);
                int step = 36;

                for (int i = 0; i < list.Count; i++)
                {
                    var win = list[i];
                    int x = wa.Left + 24 + (i * step) % Math.Max(100, wa.Width - wWidth - 48);
                    int y = wa.Top + 18 + (i * step) % Math.Max(80, wa.Height - wHeight - 36);
                    PlaceVisibleFrame(win.Hwnd, x, y, wWidth, wHeight, animate: false, flags: SWP_SHOWWINDOW);
                    SetForegroundWindow(win.Hwnd);
                }
            }
        }

        public static void TileWindowsVertical(List<RunningWindowInfo> windows)
        {
            var targets = windows.Where(w => !w.IsMinimized && IsArrangeable(w)).ToList();
            if (targets.Count == 0) return;
            foreach (var group in targets.GroupBy(w => GetWorkArea(w.Hwnd)))
            {
                var wa = group.Key;
                var list = group.ToList();
                int colWidth = Math.Max(160, wa.Width / list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    int x = wa.Left + i * colWidth;
                    int w = (i == list.Count - 1) ? Math.Max(160, wa.Right - x) : colWidth;
                    PlaceVisibleFrame(list[i].Hwnd, x, wa.Top, w, wa.Height, animate: false);
                }
            }
        }

        public static void TileWindowsGrid(List<RunningWindowInfo> windows)
        {
            var targets = windows.Where(w => !w.IsMinimized && IsArrangeable(w)).ToList();
            if (targets.Count == 0) return;
            foreach (var group in targets.GroupBy(w => GetWorkArea(w.Hwnd)))
            {
                var wa = group.Key;
                var list = group.ToList();
                int cols = (int)Math.Ceiling(Math.Sqrt(list.Count));
                int rows = (int)Math.Ceiling((double)list.Count / cols);
                int cellH = Math.Max(1, wa.Height / Math.Max(1, rows));

                for (int i = 0; i < list.Count; i++)
                {
                    int r = i / cols;
                    int c = i % cols;
                    // Stretch a short last row across the full width.
                    int inRow = Math.Min(cols, list.Count - r * cols);
                    int left = wa.Left + wa.Width * c / inRow;
                    int right = wa.Left + wa.Width * (c + 1) / inRow;
                    PlaceVisibleFrame(list[i].Hwnd, left, wa.Top + r * cellH, Math.Max(160, right - left), cellH, animate: false);
                }
            }
        }

        #region Virtual Workspaces

        private const byte VK_LWIN = 0x5B;
        private const byte VK_CONTROL = 0x11;
        private const byte VK_LEFT = 0x25;
        private const byte VK_RIGHT = 0x27;
        private const byte VK_TAB = 0x09;
        private const byte VK_D = 0x44;
        private const byte VK_F4 = 0x73;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        private static void SendKeyCombo(params byte[] keys)
        {
            foreach (var k in keys) keybd_event(k, 0, 0, UIntPtr.Zero);
            for (int i = keys.Length - 1; i >= 0; i--) keybd_event(keys[i], 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        public static int GetVirtualDesktopCount()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops");
                if (key?.GetValue("VirtualDesktopIDs") is byte[] ids && ids.Length >= 16)
                    return Math.Max(1, ids.Length / 16);
            }
            catch { }
            return 0;
        }

        public static void SwitchWorkspaceLeft() => SendKeyCombo(VK_CONTROL, VK_LWIN, VK_LEFT);
        public static void SwitchWorkspaceRight() => SendKeyCombo(VK_CONTROL, VK_LWIN, VK_RIGHT);
        public static void CreateWorkspace() => SendKeyCombo(VK_CONTROL, VK_LWIN, VK_D);
        public static void CloseWorkspace() => SendKeyCombo(VK_CONTROL, VK_LWIN, VK_F4);
        public static void OpenTaskView() => SendKeyCombo(VK_LWIN, VK_TAB);

        public static void SendPasteShortcut()
        {
            try
            {
                keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
                keybd_event(0x56 /* VK_V */, 0, 0, UIntPtr.Zero);
                keybd_event(0x56, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            }
            catch { }
        }

        #endregion

        #region Input Languages

        public static List<InputLanguageInfo> GetInputLanguages()
        {
            var list = new List<InputLanguageInfo>();
            try
            {
                IntPtr fg = GetForegroundWindow();
                uint threadId = fg != IntPtr.Zero ? GetWindowThreadProcessId(fg, out _) : 0;
                IntPtr currentHkl = GetKeyboardLayout(threadId);

                int count = GetKeyboardLayoutList(0, null);
                if (count > 0)
                {
                    var hkls = new IntPtr[count];
                    GetKeyboardLayoutList(count, hkls);
                    foreach (var hkl in hkls)
                    {
                        int langId = (int)((long)hkl & 0xFFFF);
                        string shortCode = "ENG";
                        string display = "English";
                        try
                        {
                            var ci = CultureInfo.GetCultureInfo(langId);
                            shortCode = ci.ThreeLetterISOLanguageName.ToUpperInvariant();
                            display = ci.DisplayName;
                        }
                        catch { }

                        list.Add(new InputLanguageInfo
                        {
                            Hkl = hkl,
                            ShortCode = shortCode,
                            DisplayName = display,
                            IsCurrent = hkl == currentHkl
                        });
                    }
                }
            }
            catch { }

            if (list.Count == 0)
            {
                list.Add(new InputLanguageInfo { ShortCode = "ENG", DisplayName = "English (Default)", IsCurrent = true });
            }
            return list;
        }

        public static void SwitchInputLanguage(IntPtr hkl)
        {
            try
            {
                if (hkl == IntPtr.Zero) return;
                ActivateKeyboardLayout(hkl, 0x00000100 /* KLF_SETFORPROCESS */);
                IntPtr fg = GetForegroundWindow();
                if (fg != IntPtr.Zero)
                    PostMessage(fg, WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, hkl);
            }
            catch { }
        }

        #endregion

        #region Removable Drives & System Launchers

        public static List<RemovableDriveInfo> GetRemovableDrives()
        {
            var list = new List<RemovableDriveInfo>();
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    if (d.DriveType == DriveType.Removable && d.IsReady)
                    {
                        double totalGb = d.TotalSize / (1024.0 * 1024 * 1024);
                        double freeGb = d.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                        double usedGb = totalGb - freeGb;
                        list.Add(new RemovableDriveInfo
                        {
                            DriveLetter = d.Name.TrimEnd('\\'),
                            Label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "USB Drive" : d.VolumeLabel,
                            SizeText = $"{freeGb:F1} GB free of {totalGb:F1} GB",
                            UsedPercent = totalGb > 0 ? (usedGb / totalGb) * 100.0 : 0
                        });
                    }
                }
            }
            catch { }
            return list;
        }

        public static bool EjectDrive(string driveLetter)
        {
            // 19.8.4 — the Shell.Application COM object is created on a
            // dedicated STA thread. The previous code created it on
            // whatever thread called in (DeviceService runs on background
            // threads), and creating shell COM objects from an MTA
            // thread is one of the remaining ways to earn a 0x80040154
            // "Class not registered" — the same reason StoreAppService
            // and PackagedAppActivator do their COM work on STA threads.
            bool result = false;
            var thread = new Thread(() => { result = EjectDriveOnStaThread(driveLetter); });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            if (!thread.Join(TimeSpan.FromSeconds(10))) return false;
            return result;
        }

        private static bool EjectDriveOnStaThread(string driveLetter)
        {
            object? shell = null;
            object? folder = null;
            object? item = null;
            try
            {
                Type? shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return false;
                shell = Activator.CreateInstance(shellType);
                if (shell == null) return false;
                dynamic dynShell = shell;
                folder = dynShell.Namespace(17); // ssfDRIVES
                if (folder == null) return false;
                dynamic dynFolder = folder;
                item = dynFolder.ParseName(driveLetter.TrimEnd('\\') + "\\");
                if (item == null) return false;
                ((dynamic)item).InvokeVerb("Eject");
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (item != null) try { Marshal.FinalReleaseComObject(item); } catch { }
                if (folder != null) try { Marshal.FinalReleaseComObject(folder); } catch { }
                if (shell != null) try { Marshal.FinalReleaseComObject(shell); } catch { }
            }
        }

        /// <summary>
        /// The one launch path used by the Start Menu, desktop icons, the Dock,
        /// the Run dialog, the Command Palette and every other surface.
        ///
        /// 19.8.3 routing, in order: .lnk targets are resolved first (with
        /// their arguments — never dropped); ms-settings: URIs go to the
        /// dedicated Settings activation route (LaunchSettingsPage);
        /// packaged targets and exes under a WindowsApps folder go to
        /// PackagedAppActivator; everything else goes through
        /// ShellExecuteEx below, with the target's own folder as the
        /// working directory.
        ///
        /// Packaged (Microsoft Store) apps — targets of the form
        /// "shell:AppsFolder\&lt;AppUserModelID&gt;" — are activated through
        /// PackagedAppActivator (IApplicationActivationManager on a dedicated
        /// STA thread, with the Explorer-companion retry and a CreateProcess
        /// Explorer fallback). They are deliberately NOT ShellExecuted: the
        /// parsing name routes through shell COM plumbing hosted by
        /// explorer.exe, which is exactly what produced the raw Windows
        /// "Class not registered" (0x80040154) dialog when Explorer was not
        /// running as the shell (19.8.2 fix).
        ///
        /// Everything else goes through ShellExecuteEx with
        /// SEE_MASK_FLAG_NO_UI, so a failure returns an error code to us —
        /// it is logged (with the HRESULT / Win32 error) and surfaced as
        /// Smart DE's own "Couldn't open …" toast instead of a system
        /// dialog. Launching never throws and never blocks the UI.
        /// </summary>
        [ThreadStatic] private static bool _launchRetryInProgress;

        public static void Launch(string target, string arguments = "", bool asAdmin = false, string? displayName = null)
        {
            if (string.IsNullOrWhiteSpace(target))
            {
                LogLaunchFailure("(empty)", arguments, new ArgumentException("Launch target was empty."));
                return;
            }
            target = target.Trim();
            if (target.Length > 2 && target[0] == '"' && target[^1] == '"' &&
                !target[1..^1].Contains('"'))
                target = target[1..^1];

            // ShellExecuteEx searches the current working directory before
            // System32 for an unqualified executable name. Never let an
            // elevated launch of a built-in Windows shell resolve a planted
            // local executable from the caller's working directory.
            if (asAdmin)
                target = ResolveTrustedWindowsCommandForElevation(Environment.ExpandEnvironmentVariables(target).Trim().Trim('"'));

            if (target.StartsWith("smartde://", StringComparison.OrdinalIgnoreCase))
            {
                SmartDeUriRequested?.Invoke(target, arguments ?? "");
                return;
            }

            if (target.StartsWith("wsl-app://", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("wsl-term://", StringComparison.OrdinalIgnoreCase))
            {
                bool isTerm = target.StartsWith("wsl-term://", StringComparison.OrdinalIgnoreCase);
                string rest = target.Substring(isTerm ? "wsl-term://".Length : "wsl-app://".Length);
                int slash = rest.IndexOf('/');
                if (slash > 0)
                {
                    string distro = rest.Substring(0, slash);
                    string exec = rest.Substring(slash + 1);
                    WslService.LaunchWslApp(distro, exec, isTerm, forceSudo: asAdmin, displayName: displayName);
                }
                else
                {
                    WslService.LaunchWslTerminalInFolder("~", rest);
                }
                return;
            }

            if (target.StartsWith("wsl-files://", StringComparison.OrdinalIgnoreCase))
            {
                string distro = target.Substring("wsl-files://".Length).Trim('/');
                OpenFolder(WslService.GetWslUncRoot(distro), forceBuiltIn: true);
                return;
            }

            if (target.StartsWith("wsl-session://", StringComparison.OrdinalIgnoreCase))
            {
                string distro = target.Substring("wsl-session://".Length).Trim('/');
                WslService.LaunchWslDesktopSession(string.IsNullOrWhiteSpace(distro) ? null : distro);
                return;
            }

            if (!asAdmin && ConfigService.Current.ReplaceWindowsExplorer && OpenFolderRequested != null &&
                (target.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) ||
                 target.EndsWith("\\explorer.exe", StringComparison.OrdinalIgnoreCase)) &&
                !arguments.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) &&
                !arguments.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
            {
                string? folder = string.IsNullOrWhiteSpace(arguments) ? null : arguments.Trim().Trim('"');
                if (folder != null && folder.StartsWith("/select,", StringComparison.OrdinalIgnoreCase))
                    folder = folder.Substring("/select,".Length).Trim().Trim('"');
                OpenFolder(folder, forceBuiltIn: true);
                return;
            }

            // 19.8.3 — resolve .lnk shortcuts OURSELVES before anything
            // else. Surfaces hand us both raw .lnk paths (desktop icons)
            // and pre-resolved targets (Start Menu); resolving here, once,
            // guarantees for every surface that:
            //   • the shortcut's ARGUMENTS are never dropped (the classic
            //     Squirrel case: Discord/Spotify-style shortcuts point at
            //     Update.exe with "--processStart <app>.exe" — launch the
            //     exe without those arguments and nothing happens),
            //   • a shortcut whose target is a shell: parsing name or a
            //     WindowsApps stub lands on the packaged route below
            //     instead of the shell route that produced the raw
            //     "Class not registered" dialog.
            // Admin launches keep the native path (ShellExecuteEx "runas"
            // on the .lnk itself handles its arguments).
            string? nativeShortcut = null;
            if (!asAdmin && target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var (resolved, lnkArgs) = IconHelper.ResolveShortcut(target);
                    if (!string.IsNullOrWhiteSpace(resolved) &&
                        !resolved.Equals(target, StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.IsNullOrEmpty(arguments))
                        {
                            nativeShortcut = target;
                            arguments = lnkArgs;
                        }
                        target = resolved;
                        // Shortcuts Smart DE creates for Store apps and Settings go through explorer.exe.
                        if (nativeShortcut != null && target.EndsWith("\\explorer.exe", StringComparison.OrdinalIgnoreCase) &&
                            IsPackagedOrSettingsTarget(arguments))
                        {
                            target = arguments;
                            arguments = "";
                        }
                    }
                }
                catch { }
            }

            // %ENVVAR% expansion for file-path targets (ShellExecute does
            // not reliably expand them; per-user installs love %LOCALAPPDATA%).
            if (!asAdmin && target.Contains('%'))
            {
                try { target = Environment.ExpandEnvironmentVariables(target); } catch { }
            }
            if (!string.IsNullOrEmpty(arguments) && arguments.Contains('%'))
            {
                try { arguments = Environment.ExpandEnvironmentVariables(arguments); } catch { }
            }

            // 19.8.3 — Windows Settings NEVER goes through ShellExecute
            // anymore: ms-settings: URI activation is shell plumbing and
            // fails without explorer as the shell (the 19.8.1 compat layer
            // did not cure it on real hardware). Dedicated route below.
            if (!asAdmin && target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
            {
                if (!LaunchSettingsPage(target))
                    ShowLaunchFailureToast(displayName ?? "Windows Settings", target);
                return;
            }

            // A Store app target with an empty AppUserModelID can never start.
            if (target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase) &&
                target.Length <= "shell:AppsFolder\\".Length)
            {
                LogLaunchFailure(target, arguments, new ArgumentException("Store app target has an empty AppUserModelID."));
                return;
            }

            // Packaged apps: the activation-manager route (see class doc).
            // Packaged apps have no reliably launchable exe path (the
            // WindowsApps folder is ACL-locked) — the AUMID is the app.
            if (!asAdmin && IsPackagedTarget(target))
            {
                string aumid = target.Substring("shell:AppsFolder\\".Length);
                QueuePackagedAppActivation(aumid, arguments, displayName, target);
                return;
            }

            // 19.8.3 — an exe that lives under a WindowsApps package folder
            // is a packaged stub: executing it directly fails (access
            // denied / class not registered), it must be ACTIVATED. Derive
            // the package family name from the folder name
            // (<Name>_<Version>_<Arch>_<ResourceId>_<PublisherId> →
            // <Name>_<PublisherId>) and look the AUMID up in the AppsFolder
            // enumeration cache. If no AUMID matches, fall through to the
            // generic path (which will fail logged, not silently).
            if (!asAdmin && IsWindowsAppsExePath(target))
            {
                // AppsFolder enumeration is an STA shell call and can take
                // several seconds on machines with many packages. Resolve it
                // off the caller's thread so a Dock/Desktop click never hangs.
                string windowsAppsTarget = target;
                string windowsAppsArguments = arguments;
                string? windowsAppsDisplayName = displayName;
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    try
                    {
                        var storeApps = StoreAppService.GetStoreApps();
                        if (StoreAppService.TryFindAumidForWindowsAppsPath(windowsAppsTarget, storeApps, out string aumid))
                        {
                            QueuePackagedAppActivation(aumid, windowsAppsArguments, windowsAppsDisplayName, windowsAppsTarget);
                            return;
                        }

                        string? registered = null;
                        try
                        {
                            registered = await StoreAppService.FindRegisteredLauncherAsync(windowsAppsTarget)
                                .WaitAsync(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
                        }
                        catch (TimeoutException) { AppLog.Write("Store launcher lookup timed out."); }
                        if (registered != null)
                        {
                            QueuePackagedAppActivation(registered, windowsAppsArguments, windowsAppsDisplayName, windowsAppsTarget);
                            return;
                        }
                        var pending = StoreAppService.GetStoreAppsAsync();
                        if (await System.Threading.Tasks.Task.WhenAny(pending, System.Threading.Tasks.Task.Delay(2000)) == pending &&
                            pending.IsCompletedSuccessfully &&
                            StoreAppService.TryFindAumidForWindowsAppsPath(windowsAppsTarget, pending.Result, out aumid))
                        {
                            QueuePackagedAppActivation(aumid, windowsAppsArguments, windowsAppsDisplayName, windowsAppsTarget);
                            return;
                        }
                        if (!AttemptLaunch(windowsAppsTarget, windowsAppsArguments, false, nativeShortcut, out int windowsAppsError))
                            ShowLaunchFailureToast(windowsAppsDisplayName ?? Path.GetFileNameWithoutExtension(windowsAppsTarget), windowsAppsTarget, windowsAppsError);
                    }
                    catch (Exception ex)
                    {
                        LogLaunchFailure(windowsAppsTarget, windowsAppsArguments, ex);
                        ShowLaunchFailureToast(windowsAppsDisplayName ?? Path.GetFileNameWithoutExtension(windowsAppsTarget), windowsAppsTarget);
                    }
                });
                return;
            }

            if (AttemptLaunch(target, arguments, asAdmin, nativeShortcut, out int launchError)) return;

            // The user declined the UAC prompt.
            if (asAdmin && launchError == 1223) return;

            // A saved path can go stale when an app updates into a new version folder
            // (TikTok LIVE Studio\1.42.4 -> 1.43.2, Discord\app-1.0.x).
            if (launchError is 2 or 3 && FindUpdatedVersionPath(target) is string updated)
            {
                if (AttemptLaunch(updated, arguments, asAdmin, null, out launchError)) return;
                if (asAdmin && launchError == 1223) return;
            }

            // Only a process name is known (its path could not be read): use the installed app.
            if (launchError is 2 or 3 && string.IsNullOrEmpty(arguments) && displayName != null &&
                target.IndexOfAny(new[] { '\\', '/', ':' }) < 0)
            {
                string bare = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? target[..^4] : target;
                var known = AppDiscoveryService.TryGetCachedApps()?.FirstOrDefault(a =>
                    Path.IsPathFullyQualified(a.TargetPath) &&
                    (a.Name.Equals(bare, StringComparison.OrdinalIgnoreCase) ||
                     Path.GetFileNameWithoutExtension(a.TargetPath).Equals(bare, StringComparison.OrdinalIgnoreCase)));
                if (known != null)
                {
                    if (AttemptLaunch(known.TargetPath, known.Arguments ?? "", asAdmin, null, out launchError)) return;
                    if (asAdmin && launchError == 1223) return;
                }
            }

            // Shell-replacement mode: ms-settings: URIs (Windows Settings
            // deep links) activate through the Windows experience hosts /
            // shell plumbing that explorer normally keeps alive. If the
            // first attempt failed, bring the hosts up via the Shell
            // Compatibility layer and retry exactly once — the failure and
            // the retry are both logged, never silent.
            if (!asAdmin && !_launchRetryInProgress &&
                IsPackagedOrSettingsTarget(target) && ShellCompatService.IsShellModeActive())
            {
                _launchRetryInProgress = true;
                try
                {
                    LogLaunchFailure(target, arguments, new InvalidOperationException(
                        "Launch failed in shell mode — ensuring Windows experience hosts are running, then retrying once."));
                    ShellCompatService.EnsureExperienceHostsRunning();
                    if (AttemptLaunch(target, arguments, asAdmin, nativeShortcut, out launchError)) return;
                }
                catch (Exception ex)
                {
                    LogLaunchFailure(target, arguments, ex);
                }
                finally
                {
                    _launchRetryInProgress = false;
                }
            }

            // A user-facing launch failed for good: Smart DE's own toast
            // replaces the raw Windows error dialog users used to get.
            if (launchError == 193 || displayName != null || IsPackagedOrSettingsTarget(target))
                ShowLaunchFailureToast(displayName, target, launchError);
        }

        private static readonly System.Text.RegularExpressions.Regex VersionFolder =
            new(@"^(app-)?(\d+(\.\d+){1,3})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>Maps a missing exe inside a versioned folder to the same exe in the newest sibling folder.</summary>
        internal static string? FindUpdatedVersionPath(string target)
        {
            try
            {
                if (!Path.IsPathFullyQualified(target) || target.StartsWith(@"\\") ||
                    !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || File.Exists(target)) return null;
                string[] parts = target.Split('\\');
                for (int i = parts.Length - 2; i >= 2; i--)
                {
                    var old = VersionFolder.Match(parts[i]);
                    if (!old.Success) continue;
                    string parent = string.Join('\\', parts, 0, i);
                    if (!Directory.Exists(parent)) continue;
                    string rest = string.Join('\\', parts, i + 1, parts.Length - i - 1);
                    return Directory.EnumerateDirectories(parent)
                        .Select(d => (Dir: d, Match: VersionFolder.Match(Path.GetFileName(d))))
                        .Where(x => x.Match.Success && x.Match.Groups[1].Value.Equals(old.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                        .Select(x => (Path: Path.Combine(x.Dir, rest), Version: Version.TryParse(x.Match.Groups[2].Value, out var v) ? v : null))
                        .Where(x => x.Version != null && File.Exists(x.Path))
                        .OrderByDescending(x => x.Version)
                        .Select(x => x.Path)
                        .FirstOrDefault();
                }
            }
            catch { }
            return null;
        }

        private static string ResolveTrustedWindowsCommandForElevation(string target)
        {
            if (target.IndexOfAny(new[] { '\\', '/', ':' }) >= 0)
                return target;

            string? systemCommand = target.ToLowerInvariant() switch
            {
                "cmd" or "cmd.exe" => "cmd.exe",
                "powershell" or "powershell.exe" => "powershell.exe",
                "wsl" or "wsl.exe" => "wsl.exe",
                "rundll32" or "rundll32.exe" => "rundll32.exe",
                "reg" or "reg.exe" => "reg.exe",
                "regedit" or "regedit.exe" => "regedit.exe",
                "taskmgr" or "taskmgr.exe" => "taskmgr.exe",
                "control" or "control.exe" => "control.exe",
                "mmc" or "mmc.exe" => "mmc.exe",
                "msiexec" or "msiexec.exe" => "msiexec.exe",
                "shutdown" or "shutdown.exe" => "shutdown.exe",
                "sc" or "sc.exe" => "sc.exe",
                "schtasks" or "schtasks.exe" => "schtasks.exe",
                "net" or "net.exe" => "net.exe",
                "netsh" or "netsh.exe" => "netsh.exe",
                _ => null
            };

            if (systemCommand == null)
                return target;

            // Keep the absolute path even when a component is missing.
            return systemCommand switch
            {
                "powershell.exe" => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", systemCommand),
                "regedit.exe" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), systemCommand),
                _ => Path.Combine(Environment.SystemDirectory, systemCommand)
            };
        }

        private static bool IsPackagedTarget(string target) =>
            target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase) &&
            target.Length > "shell:AppsFolder\\".Length;

        private static bool IsPackagedOrSettingsTarget(string target) =>
            target.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase);

        private static bool IsWindowsAppsExePath(string target) =>
            target.Contains("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) &&
            target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

        // ---------------------------------------------------------------
        // Windows Settings — dedicated activation route (19.8.3)
        //
        // Root cause of "Settings still doesn't open in shell mode":
        // every Settings button/tile/menu entry launched an
        // "ms-settings:…" URI through the generic ShellExecute path. URI
        // activation for the Settings app is shell plumbing — the URI is
        // resolved and the app activated by components explorer.exe
        // hosts — so without explorer as the shell the launch failed
        // (silently or with a shell error), exactly like the AppsFolder
        // parsing-name route did for Store apps in 19.8.2. The Shell
        // Compatibility layer (19.8.1) only retried that same broken
        // route behind the experience hosts.
        //
        // The fix: activate the Settings app DIRECTLY through
        // IApplicationActivationManager with its AUMID, passing the full
        // "ms-settings:<page>" URI as the activation arguments — that
        // arguments parameter is exactly how Windows itself tells
        // Settings which page to open. Fallback chain: activation fails →
        // ensure the experience hosts + Explorer companion are up →
        // retry activation once → (NORMAL mode only) explorer.exe with
        // the URI argument via CreateProcess. In shell mode the chain
        // ends at the retry (19.8.4): the explorer step opens a window.
        // Every step's HRESULT is logged. No ShellExecute
        // on an ms-settings: URI happens anywhere after this change.
        // ---------------------------------------------------------------

        /// <summary>The Settings app's AppUserModelID.</summary>
        public const string SettingsAppAumid =
            "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

        /// <summary>Opens Windows Settings on the given page. Accepts a
        /// full "ms-settings:…" URI, a bare page ("network-wifi") or ""
        /// (Settings home). Returns true when Settings was started (by any
        /// step of the fallback chain); never throws, never shows a system
        /// dialog.</summary>
        public static bool LaunchSettingsPage(string pageOrUri)
        {
            string uri = NormalizeSettingsUri(pageOrUri);
            try
            {
                // Protocol-launch the ms-settings: URI directly so Windows
                // navigates straight to the requested subpage (display,
                // personalization, network-wifi, bluetooth, sound, etc.).
                // IApplicationActivationManager.ActivateApplication ignores
                // ms-settings: URIs in its arguments and always lands on
                // Settings Home.
                try
                {
                    using var _ = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                    return true;
                }
                catch (Exception ex) { LogLaunchFailure(uri, "", ex); }

                try
                {
                    string explorer = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    using var _ = Process.Start(new ProcessStartInfo(explorer, $"\"{uri}\"")
                    {
                        UseShellExecute = false
                    });
                    return true;
                }
                catch (Exception ex) { LogLaunchFailure($"explorer.exe \"{uri}\"", "", ex); }

                QueuePackagedAppActivation(SettingsAppAumid, uri, "Windows Settings", uri);
                return true;
            }
            catch (Exception ex) { LogLaunchFailure(uri, "", ex); }
            return false;
        }

        private static string NormalizeSettingsUri(string pageOrUri)
        {
            string s = (pageOrUri ?? "").Trim();
            if (s.Length == 0) return "ms-settings:";
            if (s.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)) return s;
            if (s.StartsWith("ms-settings", StringComparison.OrdinalIgnoreCase)) return "ms-settings:";
            return "ms-settings:" + s.TrimStart(':');
        }

        /// <summary>One launch attempt via ShellExecuteEx (no shell error
        /// UI), plus the Explorer fallback for non-AppsFolder shell:
        /// targets. Returns true when the target was started (by either
        /// path); every failure is logged with its error code.</summary>
        private static bool AttemptLaunch(string target, string arguments, bool asAdmin, string? nativeShortcut, out int errorCode)
        {
            if (TryShellExecuteEx(target, arguments, asAdmin, out errorCode)) return true;

            LogLaunchFailure(target, arguments, new System.ComponentModel.Win32Exception(errorCode),
                asAdmin ? "ShellExecuteEx/runas" : "ShellExecuteEx/open");

            // Let Windows interpret the original shell link with its own arguments
            // and working directory if the extracted target cannot be executed.
            if (errorCode is 193 or 2 or 3)
            {
                if (nativeShortcut == null && Path.IsPathFullyQualified(target))
                {
                    // Start and Dock usually pass an already resolved path. Only
                    // retry a unique link whose current target and arguments agree.
                    var links = AppDiscoveryService.TryGetCachedApps()?
                        .Where(a => a.SourceShortcut != null && a.Arguments == arguments &&
                            string.Equals(a.TargetPath, target, StringComparison.OrdinalIgnoreCase))
                        .Select(a => a.SourceShortcut!).Take(2).ToArray();
                    if (links is { Length: 1 } && !links[0].Equals(target, StringComparison.OrdinalIgnoreCase))
                    {
                        var link = IconHelper.ResolveShortcut(links[0]);
                        if (link.Arguments == arguments && string.Equals(link.TargetPath, target, StringComparison.OrdinalIgnoreCase))
                            nativeShortcut = links[0];
                    }
                }
                if (nativeShortcut != null)
                {
                    if (TryShellExecuteEx(nativeShortcut, "", asAdmin, out int linkError)) return true;
                    if (linkError == 1223) { errorCode = linkError; return false; }
                    LogLaunchFailure(nativeShortcut, "", new System.ComponentModel.Win32Exception(linkError), "native shortcut");
                }
            }

            if (!asAdmin && target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
            {
                // Fallback for shell parsing names other than AppsFolder
                // (packaged apps never reach this method): Explorer opens
                // the same name. CreateProcess (UseShellExecute = false)
                // so this attempt cannot raise a shell error dialog either.
                try
                {
                    string explorer = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                    using var _ = Process.Start(new ProcessStartInfo(explorer, $"\"{target}\"")
                    {
                        UseShellExecute = false
                    });
                    return true;
                }
                catch (Exception ex2) { LogLaunchFailure($"explorer.exe \"{target}\"", "", ex2); }
            }
            return false;
        }

        /// <summary>ShellExecuteEx with SEE_MASK_FLAG_NO_UI |
        /// SEE_MASK_NOASYNC | SEE_MASK_NOCLOSEPROCESS. .NET's
        /// Process.Start(UseShellExecute = true) calls the same API
        /// WITHOUT FLAG_NO_UI, which is why Windows used to show its own
        /// "Class not registered" / "no application associated" dialogs
        /// for failed launches — with the flag, the failure is just an
        /// error code returned to us.</summary>
        private static bool TryShellExecuteEx(string target, string arguments, bool asAdmin, out int errorCode)
        {
            errorCode = 0;
            try
            {
                var sei = new SHELLEXECUTEINFO
                {
                    cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                    fMask = SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI,
                    hwnd = IntPtr.Zero,
                    lpVerb = asAdmin ? "runas" : null,
                    lpFile = target,
                    lpParameters = string.IsNullOrEmpty(arguments) ? null : arguments,
                    // 19.8.3: run file targets from their own folder —
                    // apps that resolve DLLs/config relative to the
                    // working directory failed to start when it was
                    // left null (they inherited Smart DE's folder).
                    lpDirectory = GetWorkingDirectoryFor(target),
                    nShow = SW_SHOWNORMAL
                };
                bool ok = ShellExecuteEx(ref sei);
                if (!ok) errorCode = Marshal.GetLastWin32Error();
                if (sei.hProcess != IntPtr.Zero) CloseHandle(sei.hProcess);
                return ok;
            }
            catch (Exception ex)
            {
                errorCode = ex.HResult;
                return false;
            }
        }

        /// <summary>Smart DE's own failure toast (the notification-centre
        /// toast every other feature uses) — shown instead of the raw
        /// Windows error dialog a failed launch used to produce.</summary>
        private static void ShowLaunchFailureToast(string? displayName, string target, int errorCode = 0)
        {
            string name = !string.IsNullOrWhiteSpace(displayName)
                ? displayName
                : DeriveLaunchDisplayName(target);
            Action show = () =>
            {
                try
                {
                    NotificationService.AddToast("Smart DE", $"Couldn't open {name}",
                        errorCode switch
                        {
                            193 => "Windows rejected the application format (193). Check the shortcut or reinstall a compatible version.",
                            2 or 3 => $"Windows can't find '{target}'. It may have been moved or uninstalled.",
                            _ => "The app could not be started. The failure was written to the log."
                        });
                }
                catch { }
            };
            try
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.CheckAccess())
                    dispatcher.BeginInvoke(show);
                else
                    show();
            }
            catch { }
        }

        private static void QueuePackagedAppActivation(string aumid, string? arguments, string? displayName, string target)
        {
            if (string.IsNullOrWhiteSpace(aumid) || !PendingPackagedActivations.TryAdd(aumid, 0)) return;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var result = PackagedAppActivator.Activate(aumid, arguments);
                    if (result.Success) return;
                    LogLaunchFailure(target, arguments ?? "", new COMException(
                        $"Packaged app activation failed (HRESULT 0x{result.HResult:X8}).", result.HResult));
                    ShowLaunchFailureToast(displayName, target);
                }
                catch (Exception ex)
                {
                    LogLaunchFailure(target, arguments ?? "", ex);
                    ShowLaunchFailureToast(displayName, target);
                }
                finally
                {
                    PendingPackagedActivations.TryRemove(aumid, out _);
                }
            });
        }

        private static string DeriveLaunchDisplayName(string target)
        {
            try
            {
                if (IsPackagedTarget(target))
                {
                    string aumid = target.Substring("shell:AppsFolder\\".Length);
                    int bang = aumid.IndexOf('!');
                    return bang >= 0 && bang < aumid.Length - 1 ? aumid.Substring(bang + 1) : aumid;
                }
                if (target.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
                    return "Windows Settings";
                string file = Path.GetFileName(target.Trim('"'));
                if (!string.IsNullOrEmpty(file)) return Path.GetFileNameWithoutExtension(file);
            }
            catch { }
            return target;
        }

        private static void LogLaunchFailure(string target, string arguments, Exception ex, string method = "activation")
        {
            try
            {
                string label = Uri.TryCreate(target, UriKind.Absolute, out var uri) && !uri.IsFile
                    ? (IsPackagedTarget(target) ? DeriveLaunchDisplayName(target) : uri.Scheme + ":")
                    : Path.GetFileName(target);
                label = label.Replace('\r', ' ').Replace('\n', ' ');
                string detail = $"{method} [{label}] {ex.Message}";
                if (ex is COMException comEx)
                    detail += $" (HRESULT 0x{comEx.HResult:X8})";
                else if (ex is System.ComponentModel.Win32Exception winEx)
                    detail += $" (error {winEx.NativeErrorCode})";
                AppLog.Write($"Launch failed: {detail}");
            }
            catch { }
        }

        /// <summary>The working directory for a file target: the folder
        /// the file lives in. Null for URIs, shell: names and bare exe
        /// names (PATH-resolved — inherit as before).</summary>
        private static string? GetWorkingDirectoryFor(string target)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(target)) return null;
                if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) ||
                    target.Contains("://") ||
                    target.StartsWith("ms-", StringComparison.OrdinalIgnoreCase))
                    return null;
                string path = target.Trim().Trim('"');
                if (!File.Exists(path)) return null;
                string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
                return string.IsNullOrEmpty(dir) ? null : dir;
            }
            catch { return null; }
        }

        public static event Action<string?>? OpenFolderRequested;
        public static event Action<string, string>? SmartDeUriRequested;

        public static void OpenFolder(string? path = null, bool forceBuiltIn = false)
        {
            if ((forceBuiltIn || ConfigService.Current.ReplaceWindowsExplorer) && OpenFolderRequested != null)
            {
                var app = System.Windows.Application.Current;
                if (app != null)
                    app.Dispatcher.BeginInvoke(new Action(() => OpenFolderRequested?.Invoke(path)));
                else
                    OpenFolderRequested.Invoke(path);
                return;
            }
            if (string.IsNullOrWhiteSpace(path))
                Launch("explorer.exe");
            else if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                Launch("explorer.exe", path);
            else
                Launch("explorer.exe", $"\"{path}\"");
        }

        public static void RevealInFileManager(string filePath)
        {
            if (ConfigService.Current.ReplaceWindowsExplorer && OpenFolderRequested != null)
            {
                OpenFolder(filePath, forceBuiltIn: true);
                return;
            }
            Launch("explorer.exe", $"/select,\"{filePath}\"");
        }

        public static void OpenUserFolder() => OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        /// <summary>Opens a Windows Settings page through the dedicated
        /// activation route (19.8.3) — never ShellExecute on the URI.</summary>
        public static void OpenWindowsSettings(string uri = "ms-settings:")
        {
            if (!LaunchSettingsPage(uri))
                ShowLaunchFailureToast("Windows Settings", uri);
        }
        public static void OpenControlPanel() => Launch("control.exe");
        public static void OpenAdminTools() => Launch("explorer.exe", "shell:::{D20EA4E1-3957-11d2-A40B-0C5020524153}");
        public static void OpenGodMode() => Launch("explorer.exe", "shell:::{ED7BA470-8E54-465E-825C-99712043E01C}");
        public static void OpenTaskManager() => Launch("taskmgr.exe");

        public static void LockScreen() => LockWorkStation();
        public static void SignOut() => ExitWindowsEx(0 /* EWX_LOGOFF */, 0);
        public static void Sleep() => PowerActionService.Sleep();
        public static void Restart() => PowerActionService.Restart();
        public static void Shutdown() => PowerActionService.Shutdown();

        public static (string UserName, string? AvatarPath) GetWindowsUserInfo()
        {
            string user = Environment.UserName;
            string? avatar = null;
            try
            {
                string? sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;

                // 1. Windows 11 Registry AccountPicture\Users\<SID>
                if (!string.IsNullOrEmpty(sid))
                {
                    using var regKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{sid}");
                    if (regKey != null)
                    {
                        foreach (var valName in new[] { "Image192", "Image448", "Image96", "Image1080" })
                        {
                            string? p = regKey.GetValue(valName)?.ToString();
                            if (!string.IsNullOrEmpty(p) && File.Exists(p))
                            {
                                avatar = p;
                                break;
                            }
                        }
                    }

                    // 2. C:\Users\Public\AccountPictures\<SID>
                    if (avatar == null)
                    {
                        string pubDir = Path.Combine(@"C:\Users\Public\AccountPictures", sid);
                        if (Directory.Exists(pubDir))
                        {
                            var files = Directory.GetFiles(pubDir, "*.*")
                                .Where(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                                            f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                            f.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
                                .OrderByDescending(f => f.Contains("192") || f.Contains("448"))
                                .ThenByDescending(f => new FileInfo(f).LastWriteTimeUtc)
                                .ToList();
                            if (files.Count > 0) avatar = files[0];
                        }
                    }
                }

                // 3. Roaming AccountPictures
                if (avatar == null)
                {
                    string acctDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                        "Microsoft", "Windows", "AccountPictures");
                    if (Directory.Exists(acctDir))
                    {
                        avatar = Directory.GetFiles(acctDir, "*.*")
                            .FirstOrDefault(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                                                 f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase));
                    }
                }

                // 4. Default Windows fallback
                if (avatar == null)
                {
                    string def = @"C:\ProgramData\Microsoft\User Account Pictures\user-192.png";
                    if (File.Exists(def)) avatar = def;
                }
            }
            catch { }
            return (user, avatar);
        }

        #endregion

        #region Always-on-Top & Per-Window Opacity

        [DllImport("user32.dll")]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

        public static IntPtr GetForegroundWindowHandle() => GetForegroundWindow();

        /// <summary>Returns focus to a window only while it is still shown.</summary>
        public static void RestoreFocus(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && !IsIconic(hwnd) && GetForegroundWindow() != hwnd)
                SetForegroundWindow(hwnd);
        }

        public static bool IsWindowTopMost(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            return (GetWindowLong(hwnd, -20 /* GWL_EXSTYLE */) & 0x00000008 /* WS_EX_TOPMOST */) != 0;
        }

        public static void SetWindowTopMost(IntPtr hwnd, bool topMost)
        {
            if (hwnd == IntPtr.Zero) return;
            SetWindowPos(hwnd, new IntPtr(topMost ? -1 : -2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }

        public static bool ToggleAlwaysOnTop(IntPtr hwnd)
        {
            bool next = !IsWindowTopMost(hwnd);
            SetWindowTopMost(hwnd, next);
            return next;
        }

        private static readonly HashSet<IntPtr> _ghostWindows = new();

        public static bool HasGhostWindows => _ghostWindows.Count > 0;

        public static void SetWindowClickThrough(IntPtr hwnd, bool enabled)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int ex = GetWindowLong(hwnd, -20);
                if (enabled)
                {
                    SetWindowLong(hwnd, -20, ex | 0x00080000 | 0x00000020);
                    SetWindowOpacity(hwnd, 65);
                    SetWindowTopMost(hwnd, true);
                    _ghostWindows.Add(hwnd);
                }
                else
                {
                    SetWindowLong(hwnd, -20, ex & ~0x00000020);
                    SetWindowOpacity(hwnd, 100);
                    SetWindowTopMost(hwnd, false);
                    _ghostWindows.Remove(hwnd);
                }
            }
            catch { }
        }

        public static void RestoreAllGhostWindows()
        {
            foreach (var h in _ghostWindows.ToList())
                SetWindowClickThrough(h, false);
            _ghostWindows.Clear();
        }

        public static void SetWindowOpacity(IntPtr hwnd, int percent)
        {
            if (hwnd == IntPtr.Zero) return;
            percent = Math.Clamp(percent, 25, 100);
            int ex = GetWindowLong(hwnd, -20 /* GWL_EXSTYLE */);
            if (percent < 100)
            {
                if ((ex & WS_EX_LAYERED) == 0)
                {
                    lock (_layeredLock) _layeredByUs.Add(hwnd);
                    SetWindowLong(hwnd, -20, ex | WS_EX_LAYERED);
                }
                byte alpha = (byte)Math.Round(percent / 100.0 * 255.0);
                SetLayeredWindowAttributes(hwnd, 0, alpha, 0x02 /* LWA_ALPHA */);
            }
            else
            {
                bool addedByUs;
                lock (_layeredLock) addedByUs = _layeredByUs.Remove(hwnd);
                if (addedByUs)
                {
                    SetLayeredWindowAttributes(hwnd, 0, 255, 0x02);
                    SetWindowLong(hwnd, -20, ex & ~WS_EX_LAYERED);
                }
                else if ((ex & WS_EX_LAYERED) != 0)
                {
                    // Preserve native WS_EX_LAYERED on Electron/WPF/WSLg windows
                    SetLayeredWindowAttributes(hwnd, 0, 255, 0x02);
                }
            }
        }

        #region Built-in File Manager & Shell Properties

        public static bool ShowFileProperties(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                var sei = new SHELLEXECUTEINFO
                {
                    cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
                    fMask = SEE_MASK_INVOKEIDLIST,
                    hwnd = IntPtr.Zero,
                    lpVerb = "properties",
                    lpFile = path,
                    nShow = SW_SHOWNORMAL
                };
                return ShellExecuteEx(ref sei);
            }
            catch { return false; }
        }

        public static bool IsDefaultFileManagerEnabled()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Directory\shell", false);
                return string.Equals(key?.GetValue("") as string, "SmartDEFileManager", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static bool SetAsDefaultFileManager(bool enable)
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe)) return false;

                string[] classes = { @"Software\Classes\Directory\shell", @"Software\Classes\Drive\shell" };
                foreach (var cls in classes)
                {
                    if (enable)
                    {
                        using var shellKey = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(cls);
                        if (shellKey == null) continue;
                        shellKey.SetValue("", "SmartDEFileManager", Microsoft.Win32.RegistryValueKind.String);
                        using var verbKey = shellKey.CreateSubKey("SmartDEFileManager");
                        verbKey?.SetValue("", "Open in Smart DE Files", Microsoft.Win32.RegistryValueKind.String);
                        verbKey?.SetValue("Icon", $"\"{exe}\",0", Microsoft.Win32.RegistryValueKind.String);
                        using var cmdKey = verbKey?.CreateSubKey("command");
                        string argPattern = cls.Contains("Drive", StringComparison.OrdinalIgnoreCase) ? "%1." : "%1";
                        cmdKey?.SetValue("", $"\"{exe}\" --open-folder \"{argPattern}\"", Microsoft.Win32.RegistryValueKind.String);
                    }
                    else
                    {
                        using var shellKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(cls, true);
                        if (shellKey == null) continue;
                        if (string.Equals(shellKey.GetValue("") as string, "SmartDEFileManager", StringComparison.OrdinalIgnoreCase))
                            shellKey.SetValue("", "none", Microsoft.Win32.RegistryValueKind.String);
                        try { shellKey.DeleteSubKeyTree("SmartDEFileManager", false); } catch { }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                StartupCrashLog.WriteCrash($"SetAsDefaultFileManager({enable})", ex);
                return false;
            }
        }

        #endregion

        #endregion
    }
}
