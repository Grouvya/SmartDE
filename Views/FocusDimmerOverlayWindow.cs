using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace GrouvyaDesktop.Views
{
    /// <summary>A click-through shade kept directly behind the active app window.</summary>
    public class FocusDimmerOverlayWindow : Window
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }
        private delegate bool EnumProc(IntPtr hwnd, IntPtr param);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr param);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;

        private EventHandler? _displayChangedHandler;
        private readonly Action _updateBounds;
        private readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(200) };
        private Brush _shade = Brushes.Transparent;

        public FocusDimmerOverlayWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = false;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            ResizeMode = ResizeMode.NoResize;
            SetDimLevel(45);

            _updateBounds = Services.MonitorPlacement.Pin(this, () => Services.MonitorPlacement.VirtualScreen);

            SourceInitialized += (_, _) =>
            {
                Services.Win32ShellService.PinToAllWorkspaces(this);
                // The shade is a viewing aid; captures should keep the real desktop colors.
                Services.ScreenCaptureHelper.ExcludeFromCapture(this);
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    int style = GetWindowLong(hwnd, GWL_EXSTYLE);
                    SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
                }
            };
            _follow.Tick += (_, _) => FollowActiveWindow();
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    FollowActiveWindow();
                    // WPF finishes showing the window after this event.
                    Dispatcher.BeginInvoke(DispatcherPriority.Loaded, FollowActiveWindow);
                    _follow.Start();
                }
                else
                {
                    _follow.Stop();
                    Background = Brushes.Transparent;
                }
            };
            _displayChangedHandler = (_, _) => Dispatcher.BeginInvoke(_updateBounds);
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += _displayChangedHandler;
            Closed += (_, _) =>
            {
                _follow.Stop();
                if (_displayChangedHandler != null)
                {
                    Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= _displayChangedHandler;
                    _displayChangedHandler = null;
                }
            };
        }

        public void SetDimLevel(int percent)
        {
            byte alpha = (byte)(Math.Clamp(percent, 15, 85) * 255 / 100);
            var brush = new SolidColorBrush(Color.FromArgb(alpha, 4, 8, 18));
            brush.Freeze();
            _shade = brush;
            if (IsVisible) FollowActiveWindow();
        }

        internal IntPtr TestTarget;

        internal bool IsDirectlyBehind(IntPtr target) =>
            GetWindow(target, 2 /* GW_HWNDNEXT */) == new WindowInteropHelper(this).Handle;

        internal void FollowActiveWindow()
        {
            if (!IsVisible) return;
            try
            {
                IntPtr self = new WindowInteropHelper(this).Handle;
                IntPtr target = TestTarget != IntPtr.Zero ? TestTarget : FindTarget(self);
                if (target == IntPtr.Zero)
                {
                    // Nothing to focus on, so leave the desktop undimmed.
                    if (!ReferenceEquals(Background, Brushes.Transparent)) Background = Brushes.Transparent;
                    return;
                }
                if (GetWindow(target, 2 /* GW_HWNDNEXT */) != self)
                    SetWindowPos(self, target, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
                if (TestTarget == IntPtr.Zero && !ReferenceEquals(Background, _shade)) Background = _shade;
            }
            catch (Exception ex) { Services.AppLog.Write($"Focus dimmer: {ex.Message}"); }
        }

        private static IntPtr FindTarget(IntPtr self)
        {
            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                IntPtr root = GetAncestor(fg, 3 /* GA_ROOTOWNER */);
                if (root == IntPtr.Zero) root = fg;
                if (IsDesktop(root)) return IntPtr.Zero;
                if (IsCandidate(root, self)) return root;
            }

            // A menu or flyout has focus: keep the window the user was working in.
            IntPtr found = IntPtr.Zero;
            EnumWindows((hwnd, _) =>
            {
                if (IsDesktop(hwnd) && IsWindowVisible(hwnd)) return false;
                if (!IsCandidate(hwnd, self)) return true;
                found = hwnd;
                return false;
            }, IntPtr.Zero);
            return found;
        }

        private static string ClassOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(128);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static bool IsOwn(IntPtr hwnd) =>
            GetWindowThreadProcessId(hwnd, out uint pid) != 0 && pid == (uint)Environment.ProcessId;

        private static bool IsDesktop(IntPtr hwnd)
        {
            if (IsOwn(hwnd)) return HwndSource.FromHwnd(hwnd)?.RootVisual is DesktopIconsWindow;
            return ClassOf(hwnd) is "Progman" or "WorkerW";
        }

        private static bool IsCandidate(IntPtr hwnd, IntPtr self)
        {
            if (hwnd == self || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return false;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((ex & (WS_EX_TOPMOST | WS_EX_TRANSPARENT)) != 0) return false;
            if (!GetWindowRect(hwnd, out var r) || r.Right - r.Left < 120 || r.Bottom - r.Top < 80) return false;

            if (IsOwn(hwnd))
            {
                return HwndSource.FromHwnd(hwnd)?.RootVisual is Window w && w.Owner == null &&
                       w is not (DesktopIconsWindow or DesktopWidgetsWindow or QuickFlyoutWindow or TopBarWindow or DockWindow
                           or SecondaryBarWindow or SecondaryDockWindow or ToastBannerWindow or VolumeOsdWindow);
            }

            if ((ex & WS_EX_APPWINDOW) == 0 && ((ex & WS_EX_TOOLWINDOW) != 0 || GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero))
                return false;
            if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
            if (ClassOf(hwnd) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow")
                return false;
            return GetWindowTextLength(hwnd) > 0;
        }
    }
}
