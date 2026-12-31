using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using GrouvyaDesktop.Models;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Forwards genuine native Windows system-tray right-click (native app tray context menu)
    /// and left-click (native tray default action) directly to Windows 11 XAML Taskbar
    /// (Shell_TrayWnd / TopLevelWindowForOverflowXamlIsland -> DesktopWindowContentBridge)
    /// or classic Windows 10 ToolbarWindow32 tray icons — WITHOUT unhiding the Windows taskbar.
    /// Automatically repositions native popup menus (#32768 or app-owned popups) directly
    /// beneath Smart DE's Top Bar at the user's cursor.
    /// </summary>
    public static class NativeTrayForwarderService
    {
        // Left and right gestures share Explorer's overflow, pointer and keyboard focus.
        private static readonly object GestureLock = new();
        private const ushort VK_APPS = 0x5D;
        private const uint INPUT_MOUSE = 0;
        private const uint INPUT_KEYBOARD = 1;
        private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_RBUTTONDOWN = 0x0204;
        private const uint WM_RBUTTONUP = 0x0205;
        private const uint WM_CONTEXTMENU = 0x007B;
        private static readonly IntPtr MK_LBUTTON = new(0x0001);
        private static readonly IntPtr MK_RBUTTON = new(0x0002);
        private const uint TB_BUTTONCOUNT = 0x0418;
        private const uint TB_GETBUTTON = 0x0417;
        private const uint TB_GETBUTTONTEXTW = 0x044B;

        private const uint PROCESS_VM_OPERATION = 0x0008;
        private const uint PROCESS_VM_READ = 0x0010;
        private const uint MEM_COMMIT = 0x1000;
        private const uint MEM_RESERVE = 0x2000;
        private const uint MEM_RELEASE = 0x8000;
        private const uint PAGE_READWRITE = 0x04;

        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx, dy;
            public uint mouseData, dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk, wScan;
            public uint dwFlags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TBBUTTON64
        {
            public int iBitmap;
            public int idCommand;
            public byte fsState;
            public byte fsStyle;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)]
            public byte[] bReserved;
            public IntPtr dwData;
            public IntPtr iString;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TRAYDATA
        {
            public IntPtr hWnd;
            public uint uID;
            public uint uCallbackMessage;
            public uint Reserved0;
            public uint Reserved1;
            public IntPtr hIcon;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int dwProcessId);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, uint dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, uint dwSize, uint dwFreeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, IntPtr lpBuffer, uint nSize, out UIntPtr lpNumberOfBytesRead);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private static readonly Dictionary<string, string[]> ProcessAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Taskmgr"] = new[] { "Task Manager" },
            ["nvcontainer"] = new[] { "NVIDIA", "GeForce" },
            ["NVDisplay.Container"] = new[] { "NVIDIA", "GeForce" },
            ["NVIDIA Overlay"] = new[] { "NVIDIA", "GeForce" },
            ["SecurityHealthSystray"] = new[] { "Windows Security" },
            ["RadeonSoftware"] = new[] { "AMD Software", "Radeon Software" },
            ["OneDrive"] = new[] { "OneDrive" },
            ["steam"] = new[] { "Steam" },
            ["steamwebhelper"] = new[] { "Steam" },
            ["Discord"] = new[] { "Discord" },
            ["Spotify"] = new[] { "Spotify" },
            ["WhatsApp"] = new[] { "WhatsApp" },
            ["WhatsApp.Root"] = new[] { "WhatsApp" },
            ["Muse.Root"] = new[] { "Muse", "Muse Hub" },
            ["copilotapp"] = new[] { "Copilot", "Microsoft Copilot" },
            ["Telegram"] = new[] { "Telegram" },
            ["obs64"] = new[] { "OBS" },
            ["ShareX"] = new[] { "ShareX" },
            ["PowerToys"] = new[] { "PowerToys" }
        };

        public static POINT GetCurrentCursorPos()
        {
            GetCursorPos(out POINT pt);
            return pt;
        }

        /// <summary>
        /// Triggers the real native Windows tray right-click context menu for the given tray app
        /// and snaps the menu directly to the cursor below Smart DE's Top Bar.
        /// Returns true if a native menu was triggered/detected.
        /// </summary>
        public static Task<bool> TryShowNativeContextMenuAsync(TrayAppItem item, POINT? clickPt = null, int minTopPx = 0)
        {
            POINT targetPt;
            if (clickPt.HasValue) targetPt = clickPt.Value;
            else GetCursorPos(out targetPt);

            return Task.Run(() =>
            {
                lock (GestureLock)
                try
                {
                    if (item == null) return false;
                    if (!TrayAppControlService.IsItemIdentityCurrent(item))
                    {
                        AppLog.Write($"NativeTrayForwarder: skipped stale tray identity for '{item.Name}' (PID {item.ProcessId}).");
                        return false;
                    }

                    // 1. Classic Windows 10 / ExplorerPatcher ToolbarWindow32 tray (if present)
                    if (TryClassicToolbarClick(item, isRightClick: true, targetPt, minTopPx))
                        return true;

                    // 2. Windows 11 XAML Taskbar / Overflow Island (DesktopWindowContentBridge via UIA)
                    return TryWin11XamlTrayRightClick(item, targetPt, minTopPx);
                }
                catch (Exception ex)
                {
                    AppLog.Write($"NativeTrayForwarder right-click error ({item?.Name}): {ex.Message}");
                    return false;
                }
            });
        }

        /// <summary>
        /// Triggers the real native Windows tray left-click action via UIA InvokePattern (Win11)
        /// or classic ToolbarWindow32 callback (Win10).
        /// </summary>
        public static bool TryInvokeNativeLeftClick(TrayAppItem item)
        {
            lock (GestureLock)
            try
            {
                if (item == null) return false;
                if (!TrayAppControlService.IsItemIdentityCurrent(item))
                {
                    AppLog.Write($"NativeTrayForwarder: skipped stale tray identity for '{item.Name}' (PID {item.ProcessId}).");
                    return false;
                }

                GetCursorPos(out POINT pt);
                if (TryClassicToolbarClick(item, isRightClick: false, pt))
                    return true;

                var btn = FindWin11TrayButton(item, out IntPtr bridgeHwnd);
                if (btn == null) return false;

                if (item.ProcessId > 0) AllowSetForegroundWindow(item.ProcessId);
                if (btn.TryGetCurrentPattern(InvokePattern.Pattern, out object? pat) && pat is InvokePattern inv)
                {
                    inv.Invoke();
                    return true;
                }

                IntPtr hostRoot = bridgeHwnd != IntPtr.Zero ? GetAncestor(bridgeHwnd, GA_ROOT) : IntPtr.Zero;
                bool hostVisible = hostRoot != IntPtr.Zero && IsWindowVisible(hostRoot);
                bool clicked = hostVisible
                    ? SendTrayClick(btn, hostRoot, right: false)
                    : PostTrayLeftClickToHiddenHost(btn, bridgeHwnd);
                AppLog.Write($"NativeTrayForwarder: Windows 11 left-click gesture for '{item.Tooltip}' (PID {item.ProcessId}); {(hostVisible ? "mouse" : "hidden-host messages")} sent={clicked}.");
                return clicked;
            }
            catch (Exception ex)
            {
                AppLog.Write($"NativeTrayForwarder left-click error ({item?.Name}): {ex.Message}");
            }
            return false;
        }

        private static bool TryWin11XamlTrayRightClick(TrayAppItem item, POINT clickPt, int minTopPx)
        {
            // Never unhide Explorer's native taskbar (Shell_TrayWnd) to deliver a
            // tray right-click: TryWin11XamlTrayRightClickCore posts directly to the
            // hidden DesktopWindowContentBridge without disturbing taskbar visibility.
            return TryWin11XamlTrayRightClickCore(item, clickPt, minTopPx, out _);
        }

        private static bool TryWin11XamlTrayRightClickCore(TrayAppItem item, POINT clickPt, int minTopPx, out IntPtr openedMenu)
        {
            openedMenu = IntPtr.Zero;
            var btn = FindWin11TrayButton(item, out IntPtr bridgeHwnd);
            if (btn == null) return false;

            var existingPopups = SnapshotVisibleWindows();

            if (item.ProcessId > 0) AllowSetForegroundWindow(item.ProcessId);

            // Windows 11's NotifyItemIcon provider can expose a tray item to UIA while
            // its taskbar is hidden. Focus plus VK_APPS alone is not consistently routed
            // to the icon's owner, so first send a real right-button gesture at its UIA
            // screen position. Keep the context-key path as a fallback for providers that
            // expose keyboard focus but no usable hit-test location.
            try { btn.SetFocus(); } catch { }
            Thread.Sleep(35);
            IntPtr hostRoot = bridgeHwnd != IntPtr.Zero ? GetAncestor(bridgeHwnd, GA_ROOT) : IntPtr.Zero;
            bool isHostVisible = hostRoot != IntPtr.Zero && IsWindowVisible(hostRoot);
            bool gestureSent = isHostVisible
                ? SendTrayClick(btn, hostRoot, right: true)
                : PostTrayRightClickToHiddenHost(btn, bridgeHwnd);
            AppLog.Write($"NativeTrayForwarder: Windows 11 right-click gesture for '{item.Tooltip}' (PID {item.ProcessId}); {(isHostVisible ? "mouse" : "hidden-host messages")} sent={gestureSent}.");

            IntPtr menuHwnd = gestureSent ? WaitForNewTrayPopup(existingPopups, item.ProcessId, 650) : IntPtr.Zero;

            if (menuHwnd != IntPtr.Zero)
            {
                RepositionMenuToCursor(menuHwnd, clickPt, minTopPx);
                openedMenu = menuHwnd;
                return true;
            }

            // Only send VK_APPS if the tray button actually holds keyboard focus so we never
            // hijack the context menu of an unrelated foreground application.
            bool hasFocus = false;
            try { hasFocus = btn.Current.HasKeyboardFocus; } catch { }
            if (hasFocus)
            {
                SendContextMenuKey();
                menuHwnd = WaitForNewTrayPopup(existingPopups, item.ProcessId, 700);
                if (menuHwnd != IntPtr.Zero)
                {
                    AppLog.Write($"NativeTrayForwarder: native menu detected via keyboard for '{item.ProcessName}' (PID {item.ProcessId}).");
                    RepositionMenuToCursor(menuHwnd, clickPt, minTopPx);
                    openedMenu = menuHwnd;
                    return true;
                }
            }

            return false;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT point);

        private static bool SendTrayClick(AutomationElement button, IntPtr host, bool right)
        {
            // Explorer publishes the button before the overflow animation completes.
            // Wait for two stable samples without moving the user's pointer.
            if (!GetCursorPos(out POINT original)) return false;
            POINT point = default;
            bool sampled = false;
            for (int attempt = 0; ; attempt++)
            {
                if (!IsWindowVisible(host) || !GetCursorPos(out POINT pos) ||
                    pos.X != original.X || pos.Y != original.Y || App.IsShuttingDown) return false;
                if (TryGetTrayButtonCenter(button, out POINT candidate) &&
                    GetAncestor(WindowFromPoint(candidate), GA_ROOT) == host)
                {
                    if (sampled && point.X == candidate.X && point.Y == candidate.Y) break;
                    point = candidate;
                    sampled = true;
                }
                else sampled = false;
                if (attempt >= 10) return false;
                Thread.Sleep(25);
            }
            if (!SetCursorPos(point.X, point.Y)) return false;
            try
            {
                Thread.Sleep(25);
                if (!GetCursorPos(out POINT cursor) || cursor.X != point.X || cursor.Y != point.Y ||
                    !IsWindowVisible(host) || GetAncestor(WindowFromPoint(cursor), GA_ROOT) != host ||
                    !TryGetTrayButtonCenter(button, out POINT current) || current.X != point.X || current.Y != point.Y)
                    return false;
                var inputs = new INPUT[]
                {
                    new() { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = right ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_LEFTDOWN } } },
                    new() { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = right ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_LEFTUP } } }
                };
                bool sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
                if (sent) Thread.Sleep(25);
                return sent;
            }
            finally
            {
                if (GetCursorPos(out POINT now) && now.X == point.X && now.Y == point.Y)
                    SetCursorPos(original.X, original.Y);
            }
        }

        private static bool TryGetTrayButtonCenter(AutomationElement button, out POINT point)
        {
            point = default;
            try
            {
                var current = button.Current;
                if (current.IsOffscreen) return false;

                // Some Windows 11 tray providers expose a valid visible bounds
                // rectangle but throw NoClickablePointException for GetClickablePoint.
                // The center of that rectangle is the same safe hit target used by
                // the hidden-host path.
                var bounds = current.BoundingRectangle;
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0 ||
                    double.IsNaN(bounds.Left) || double.IsNaN(bounds.Top) ||
                    double.IsInfinity(bounds.Left) || double.IsInfinity(bounds.Top) ||
                    double.IsInfinity(bounds.Width) || double.IsInfinity(bounds.Height))
                    return false;

                double x = bounds.Left + bounds.Width / 2;
                double y = bounds.Top + bounds.Height / 2;
                if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y))
                    return false;

                point = new POINT { X = (int)Math.Round(x), Y = (int)Math.Round(y) };
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool PostTrayLeftClickToHiddenHost(AutomationElement button, IntPtr bridgeHwnd)
        {
            try
            {
                if (bridgeHwnd == IntPtr.Zero) return false;
                var bounds = button.Current.BoundingRectangle;
                if (bounds.Width <= 0 || bounds.Height <= 0) return false;
                var point = new POINT
                {
                    X = (int)Math.Round(bounds.Left + bounds.Width / 2),
                    Y = (int)Math.Round(bounds.Top + bounds.Height / 2)
                };
                if (!ScreenToClient(bridgeHwnd, ref point)) return false;
                IntPtr coordinates = (IntPtr)((point.Y << 16) | (point.X & 0xFFFF));
                bool moved = PostMessage(bridgeHwnd, WM_MOUSEMOVE, IntPtr.Zero, coordinates);
                bool down = PostMessage(bridgeHwnd, WM_LBUTTONDOWN, MK_LBUTTON, coordinates);
                bool up = PostMessage(bridgeHwnd, WM_LBUTTONUP, IntPtr.Zero, coordinates);
                Thread.Sleep(35);
                return moved && down && up;
            }
            catch (Exception ex)
            {
                AppLog.Write($"NativeTrayForwarder: hidden tray host left-click failed: {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        private static bool PostTrayRightClickToHiddenHost(AutomationElement button, IntPtr bridgeHwnd)
        {
            try
            {
                if (bridgeHwnd == IntPtr.Zero) return false;
                var bounds = button.Current.BoundingRectangle;
                if (bounds.Width <= 0 || bounds.Height <= 0) return false;
                var point = new POINT
                {
                    X = (int)Math.Round(bounds.Left + bounds.Width / 2),
                    Y = (int)Math.Round(bounds.Top + bounds.Height / 2)
                };
                if (!ScreenToClient(bridgeHwnd, ref point)) return false;
                IntPtr coordinates = (IntPtr)((point.Y << 16) | (point.X & 0xFFFF));

                // Posting to the XAML island host routes the gesture through Explorer's
                // NotifyItemIcon hit testing even though Shell_TrayWnd is intentionally
                // hidden. A physical click here would hit the app underneath the taskbar.
                bool moved = PostMessage(bridgeHwnd, WM_MOUSEMOVE, IntPtr.Zero, coordinates);
                bool down = PostMessage(bridgeHwnd, WM_RBUTTONDOWN, MK_RBUTTON, coordinates);
                bool up = PostMessage(bridgeHwnd, WM_RBUTTONUP, IntPtr.Zero, coordinates);
                Thread.Sleep(35);
                return moved && down && up;
            }
            catch (Exception ex)
            {
                AppLog.Write($"NativeTrayForwarder: hidden tray host right-click failed: {ex.GetType().Name}: {ex.Message}");
                return false;
            }
        }

        private static void SendContextMenuKey()
        {
            var inputs = new INPUT[]
            {
                new()
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_APPS, dwFlags = 0 } }
                },
                new()
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_APPS, dwFlags = KEYEVENTF_KEYUP } }
                }
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }

        private static HashSet<IntPtr> SnapshotVisibleWindows()
        {
            var set = new HashSet<IntPtr>();
            EnumWindows((h, _) =>
            {
                // Related processes may already have visible windows. Never move those.
                if (IsWindowVisible(h)) set.Add(h);
                return true;
            }, IntPtr.Zero);
            return set;
        }

        private static IntPtr FindNewlyOpenedPopup(HashSet<IntPtr> existing, HashSet<int> allowedPids)
        {
            IntPtr foundWin32Menu = IntPtr.Zero;
            IntPtr foundAppPopup = IntPtr.Zero;


            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h) || existing.Contains(h)) return true;

                var sb = new StringBuilder(64);
                GetClassName(h, sb, sb.Capacity);
                string cls = sb.ToString();

                // Shadows and hover tips can appear before the actual popup.
                // Moving one makes the click look successful while the menu
                // stays at Explorer's overflow panel.
                if (cls.Equals("SysShadow", StringComparison.OrdinalIgnoreCase) ||
                    cls.Equals("tooltips_class32", StringComparison.OrdinalIgnoreCase) ||
                    cls.Contains("ToolTip", StringComparison.OrdinalIgnoreCase))
                    return true;

                GetWindowThreadProcessId(h, out uint pid);
                if (cls == "#32768")
                {
                    if (allowedPids.Contains((int)pid))
                    {
                        foundWin32Menu = h;
                        return false;
                    }
                    return true;
                }

                if (allowedPids.Contains((int)pid) && GetWindowRect(h, out var r))
                {
                    int w = r.Right - r.Left;
                    int ht = r.Bottom - r.Top;
                    if (w >= 60 && ht >= 30 && w <= 700 && ht <= 900)
                    {
                        foundAppPopup = h;
                    }
                }
                return true;
            }, IntPtr.Zero);

            return foundWin32Menu != IntPtr.Zero ? foundWin32Menu : foundAppPopup;
        }

        private static HashSet<int> BuildRelatedPidSet(int targetPid)
        {
            var set = new HashSet<int>();
            if (targetPid <= 0) return set;
            set.Add(targetPid);
            try
            {
                using var target = Process.GetProcessById(targetPid);
                string name = target.ProcessName;
                // Steam can render the tray popup in its separate Chromium helper.
                // Only consider helpers from the same Steam installation and session.
                if (name.Equals("steam", StringComparison.OrdinalIgnoreCase) &&
                    Path.GetDirectoryName(target.MainModule?.FileName) is string root)
                {
                    string helperRoot = Path.Combine(root, "bin", "cef") + Path.DirectorySeparatorChar;
                    foreach (var helper in Process.GetProcessesByName("steamwebhelper"))
                    {
                        using (helper)
                        {
                            try
                            {
                                if (helper.SessionId == target.SessionId &&
                                    helper.MainModule?.FileName?.StartsWith(helperRoot, StringComparison.OrdinalIgnoreCase) == true)
                                    set.Add(helper.Id);
                            }
                            catch { /* Process exited or is inaccessible. */ }
                        }
                    }
                }
                // Keep the clicked process only. Same-name siblings can own unrelated popups.
            }
            catch { }
            return set;
        }

        private static void RepositionMenuToCursor(IntPtr menuHwnd, POINT clickPt, int minTopPx)
        {
            try
            {
                if (!GetWindowRect(menuHwnd, out var rect)) return;
                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                if (w <= 0 || h <= 0) return;

                // If the menu already opened right near the cursor, leave it alone
                int dx = Math.Abs(rect.Left - clickPt.X);
                int dy = Math.Abs(rect.Top - clickPt.Y);
                if (dx < 80 && dy < 80) return;

                var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(clickPt.X, clickPt.Y));
                var bounds = scr.Bounds;

                int x = clickPt.X;
                int y = Math.Max(clickPt.Y + 4, minTopPx);

                if (x + w > bounds.Right - 8) x = Math.Max(bounds.Left + 8, bounds.Right - w - 8);
                if (y + h > bounds.Bottom - 8) y = Math.Max(bounds.Top + 8, clickPt.Y - h - 4);
                if (x < bounds.Left + 4) x = bounds.Left + 4;
                if (y < bounds.Top + 4) y = bounds.Top + 4;

                SetWindowPos(menuHwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
            catch { }
        }

        private static List<IntPtr> FindXamlBridges()
        {
            var bridges = new List<IntPtr>();
            foreach (var cls in new[] { "TopLevelWindowForOverflowXamlIsland", "Shell_TrayWnd" })
            {
                IntPtr root = FindWindow(cls, null);
                if (root == IntPtr.Zero) continue;
                bool overflow = cls == "TopLevelWindowForOverflowXamlIsland";
                if (overflow && !IsWindowVisible(root)) continue;
                int before = bridges.Count;
                EnumChildWindows(root, (child, _) =>
                {
                    var sb = new StringBuilder(128);
                    GetClassName(child, sb, sb.Capacity);
                    if (sb.ToString() == "Windows.UI.Composition.DesktopWindowContentBridge")
                        bridges.Add(child);
                    return true;
                }, IntPtr.Zero);
                // Some Explorer builds expose overflow UIA directly on the island.
                if (overflow && bridges.Count == before) bridges.Add(root);
            }
            return bridges;
        }

        private static AutomationElement? FindWin11TrayButton(TrayAppItem item, out IntPtr bridgeHwnd)
        {
            bridgeHwnd = IntPtr.Zero;
            var needles = BuildMatchTokens(item);
            if (needles.Count == 0) return null;

            var scored = new List<(AutomationElement Element, IntPtr BridgeHwnd, int Score)>();
            int candidateCount = 0;

            var notifyCond = new OrCondition(
                new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon"),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon"));

            // Explorer creates the overflow island and populates its UIA tree separately.
            // Open it at most once, then rediscover the bridge on each attempt.
            var elapsed = Stopwatch.StartNew();
            int delay = 30;
            for (int attempt = 0; ; attempt++)
            {
                scored.Clear();
                candidateCount = 0;
                foreach (var hostHwnd in FindXamlBridges())
                {
                    try
                    {
                        var root = AutomationElement.FromHandle(hostHwnd);
                        if (root == null) continue;
                        var buttons = root.FindAll(TreeScope.Descendants, notifyCond);
                        foreach (AutomationElement btn in buttons)
                        {
                            try
                            {
                                string rawName = (btn.Current.Name ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
                                if (string.IsNullOrWhiteSpace(rawName)) continue;
                                candidateCount++;
                                int score = ScoreMatch(rawName, needles);
                                if (score > 0) scored.Add((btn, hostHwnd, score));
                            }
                            catch { }
                        }
                    }
                    catch { }
                }

                var strongMatches = scored.Where(x => x.Score >= 70).ToList();
                if (strongMatches.Count == 0)
                {
                    if (attempt == 0 && !IsWindowVisible(FindWindow("TopLevelWindowForOverflowXamlIsland", null)))
                        TryOpenWin11TrayOverflow();
                    long remaining = 1200 - elapsed.ElapsedMilliseconds;
                    if (remaining <= 0 || attempt >= 8 || App.IsShuttingDown)
                    {
                        AppLog.Write($"NativeTrayForwarder: no match for '{item.ProcessName}' after {attempt + 1} scans ({candidateCount} candidates).");
                        return null;
                    }
                    Thread.Sleep((int)Math.Min(remaining, delay));
                    delay = Math.Min(240, delay * 2);
                    continue;
                }
                int bestScore = strongMatches.Max(x => x.Score);
                var bestMatches = strongMatches.Where(x => x.Score == bestScore).ToList();
                if (bestMatches.Count != 1)
                {
                    AppLog.Write($"NativeTrayForwarder: refusing ambiguous Windows 11 tray match for '{item.Tooltip}' ({bestMatches.Count} equal candidates, score {bestScore}).");
                    return null;
                }
                if (App.IsShuttingDown || !TrayAppControlService.IsItemIdentityCurrent(item)) return null;
                bridgeHwnd = bestMatches[0].BridgeHwnd;
                return bestMatches[0].Element;
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
        private const uint GA_ROOT = 2;

        private static bool TryOpenWin11TrayOverflow()
        {
            // Look on Shell_TrayWnd first so we find the overflow chevron button across all Windows languages
            IntPtr trayRoot = FindWindow("Shell_TrayWnd", null);
            var trayBridges = new List<IntPtr>();
            if (trayRoot != IntPtr.Zero)
            {
                EnumChildWindows(trayRoot, (child, _) =>
                {
                    var sb = new StringBuilder(128);
                    GetClassName(child, sb, sb.Capacity);
                    if (sb.ToString() == "Windows.UI.Composition.DesktopWindowContentBridge")
                        trayBridges.Add(child);
                    return true;
                }, IntPtr.Zero);
            }

            foreach (IntPtr hostHwnd in trayBridges)
            {
                try
                {
                    var root = AutomationElement.FromHandle(hostHwnd);
                    if (root == null) continue;
                    var elements = root.FindAll(TreeScope.Descendants,
                        new OrCondition(
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                            new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon"),
                            new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon")));
                    foreach (AutomationElement element in elements)
                    {
                        try
                        {
                            string name = element.Current.Name ?? "";
                            string automationId = element.Current.AutomationId ?? "";
                            bool isOverflowControl =
                                name.Contains("hidden icons", StringComparison.OrdinalIgnoreCase) ||
                                automationId.Contains("overflow", StringComparison.OrdinalIgnoreCase) ||
                                automationId.Contains("chevron", StringComparison.OrdinalIgnoreCase);
                            if (!isOverflowControl || !element.Current.IsEnabled) continue;
                            if (IsWindowVisible(FindWindow("TopLevelWindowForOverflowXamlIsland", null))) return false;

                            if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object? expandObject) && expandObject is ExpandCollapsePattern expand)
                            {
                                if (expand.Current.ExpandCollapseState == ExpandCollapseState.Collapsed)
                                {
                                    expand.Expand();
                                    AppLog.Write("NativeTrayForwarder: expanded the Windows 11 hidden tray overflow to locate the requested app icon.");
                                    return true;
                                }
                                return false;
                            }
                            if (element.TryGetCurrentPattern(TogglePattern.Pattern, out object? toggleObject) && toggleObject is TogglePattern toggle)
                            {
                                if (toggle.Current.ToggleState == ToggleState.Off)
                                {
                                    toggle.Toggle();
                                    AppLog.Write("NativeTrayForwarder: toggled the Windows 11 hidden tray overflow to locate the requested app icon.");
                                    return true;
                                }
                                return false;
                            }
                            if (element.TryGetCurrentPattern(InvokePattern.Pattern, out object? invokeObject) && invokeObject is InvokePattern invoke)
                            {
                                invoke.Invoke();
                                AppLog.Write("NativeTrayForwarder: opened the Windows 11 hidden tray overflow to locate the requested app icon.");
                                return true;
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return false;
        }

        internal static List<string> BuildMatchTokens(TrayAppItem item)
        {
            var tokens = new List<string>();
            void Add(string? s)
            {
                if (string.IsNullOrWhiteSpace(s)) return;
                string clean = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (clean.Length >= 2 && !tokens.Contains(clean, StringComparer.OrdinalIgnoreCase))
                    tokens.Add(clean);
            }

            Add(item.Tooltip);
            if (!string.IsNullOrWhiteSpace(item.Tooltip))
            {
                int sep = item.Tooltip.IndexOf(" - ", StringComparison.Ordinal);
                if (sep >= 3) Add(item.Tooltip.Substring(0, sep));
            }
            Add(item.Name);
            Add(item.ProcessName);
            if (!string.IsNullOrWhiteSpace(item.ProcessName) &&
                item.ProcessName.EndsWith(".Root", StringComparison.OrdinalIgnoreCase) &&
                item.ProcessName.Length > 5)
            {
                Add(item.ProcessName.Substring(0, item.ProcessName.Length - 5));
            }
            if (!string.IsNullOrWhiteSpace(item.ExecutablePath))
            {
                try
                {
                    Add(Path.GetFileNameWithoutExtension(item.ExecutablePath));
                    var fvi = FileVersionInfo.GetVersionInfo(item.ExecutablePath);
                    Add(fvi.ProductName);
                    Add(fvi.FileDescription);
                }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(item.ProcessName) &&
                ProcessAliases.TryGetValue(item.ProcessName, out var aliases))
            {
                foreach (var a in aliases) Add(a);
            }
            if (!string.IsNullOrWhiteSpace(item.Name) &&
                ProcessAliases.TryGetValue(item.Name, out var nameAliases))
            {
                foreach (var a in nameAliases) Add(a);
            }

            return tokens;
        }

        internal static int ScoreMatch(string buttonName, List<string> needles)
        {
            string normBtn = NormalizeAlphaNum(buttonName);
            int best = 0;

            foreach (var needle in needles)
            {
                if (buttonName.Equals(needle, StringComparison.OrdinalIgnoreCase))
                    return 100;

                if (buttonName.StartsWith(needle, StringComparison.OrdinalIgnoreCase))
                    best = Math.Max(best, 85);
                else if (ContainsToken(buttonName, needle))
                    best = Math.Max(best, 70);
                else if (needle.Contains(buttonName, StringComparison.OrdinalIgnoreCase) && buttonName.Length >= 4)
                    best = Math.Max(best, 65);

                string normNeedle = NormalizeAlphaNum(needle);
                if (normNeedle.Length >= 3 && normBtn.Length >= 3)
                {
                    if (normBtn == normNeedle)
                        best = Math.Max(best, 95);
                    else if (ContainsToken(normBtn, normNeedle) || ContainsToken(normNeedle, normBtn))
                        best = Math.Max(best, 60);
                }
            }
            return best;
        }

        private static bool ContainsToken(string haystack, string needle)
        {
            if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(needle)) return false;
            int index = 0;
            while ((index = haystack.IndexOf(needle, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                bool left = index == 0 || !char.IsLetterOrDigit(haystack[index - 1]);
                int end = index + needle.Length;
                bool right = end >= haystack.Length || !char.IsLetterOrDigit(haystack[end]);
                if (left && right) return true;
                index++;
            }
            return false;
        }

        private static string NormalizeAlphaNum(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        #region Classic Windows 10 / ExplorerPatcher ToolbarWindow32 Fallback

        private static bool TryClassicToolbarClick(TrayAppItem item, bool isRightClick, POINT clickPt, int minTopPx = 0)
        {
            var toolbars = new List<IntPtr>();
            var candidates = new List<(IntPtr OwnerWindow, uint OwnerPid, uint Callback, uint IconId, string Label)>();
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            if (tray != IntPtr.Zero)
            {
                IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
                IntPtr pager = notify != IntPtr.Zero ? FindWindowEx(notify, IntPtr.Zero, "SysPager", null) : IntPtr.Zero;
                IntPtr tb = pager != IntPtr.Zero ? FindWindowEx(pager, IntPtr.Zero, "ToolbarWindow32", null) : IntPtr.Zero;
                if (tb != IntPtr.Zero) toolbars.Add(tb);
            }
            IntPtr overflow = FindWindow("NotifyIconOverflowWindow", null);
            if (overflow != IntPtr.Zero)
            {
                IntPtr tb = FindWindowEx(overflow, IntPtr.Zero, "ToolbarWindow32", null);
                if (tb != IntPtr.Zero) toolbars.Add(tb);
            }

            foreach (var tb in toolbars)
            {
                int count = (int)SendMessage(tb, TB_BUTTONCOUNT, IntPtr.Zero, IntPtr.Zero);
                if (count <= 0) continue;

                GetWindowThreadProcessId(tb, out uint explorerPid);
                IntPtr hProc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ, false, explorerPid);
                if (hProc == IntPtr.Zero) continue;

                IntPtr remoteBuf = VirtualAllocEx(hProc, IntPtr.Zero, 512, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                IntPtr localBuf = Marshal.AllocHGlobal(512);
                try
                {
                    if (remoteBuf == IntPtr.Zero) continue;

                    for (int i = 0; i < count; i++)
                    {
                        if (SendMessage(tb, TB_GETBUTTON, (IntPtr)i, remoteBuf) == IntPtr.Zero) continue;
                        if (!ReadProcessMemory(hProc, remoteBuf, localBuf, (uint)Marshal.SizeOf<TBBUTTON64>(), out _)) continue;
                        var btn = Marshal.PtrToStructure<TBBUTTON64>(localBuf);
                        if (btn.dwData == IntPtr.Zero) continue;

                        if (!ReadProcessMemory(hProc, btn.dwData, localBuf, (uint)Marshal.SizeOf<TRAYDATA>(), out _)) continue;
                        var td = Marshal.PtrToStructure<TRAYDATA>(localBuf);
                        if (td.hWnd == IntPtr.Zero) continue;

                        GetWindowThreadProcessId(td.hWnd, out uint iconPid);
                        if ((int)iconPid != item.ProcessId) continue;
                        string label = ReadToolbarButtonText(tb, hProc, btn.idCommand);
                        candidates.Add((td.hWnd, iconPid, td.uCallbackMessage, td.uID, label));
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(localBuf);
                    if (remoteBuf != IntPtr.Zero) VirtualFreeEx(hProc, remoteBuf, 0, MEM_RELEASE);
                    CloseHandle(hProc);
                }
            }
            if (candidates.Count == 0) return false;
            var selected = candidates;
            if (candidates.Count > 1)
            {
                string expected = NormalizeAlphaNum(item.Tooltip);
                selected = candidates.Where(c =>
                {
                    string label = NormalizeAlphaNum(c.Label);
                    return expected.Length >= 3 && label.Length >= 3 &&
                           (label == expected || label.Contains(expected) || expected.Contains(label));
                }).ToList();
                if (selected.Count != 1)
                {
                    AppLog.Write($"NativeTrayForwarder: refusing ambiguous classic tray match for '{item.Tooltip}' (PID {item.ProcessId}, {candidates.Count} matching icons).");
                    return false;
                }
            }

            var match = selected[0];
            AllowSetForegroundWindow((int)match.OwnerPid);
            SetForegroundWindow(match.OwnerWindow);
            if (isRightClick)
            {
                // Per Win32 Shell_NotifyIcon NOTIFYICON_VERSION_4, WM_CONTEXTMENU expects:
                //   wParam = MAKEWPARAM(x, y) (screen coordinates)
                //   lParam = MAKELPARAM(WM_CONTEXTMENU, uID) (HIWORD = icon ID)
                var existingPopups = SnapshotVisibleWindows();
                IntPtr v4WParam = (IntPtr)(((clickPt.Y & 0xFFFF) << 16) | (clickPt.X & 0xFFFF));
                IntPtr v4LParam = (IntPtr)(((int)(match.IconId & 0xFFFF) << 16) | (int)(WM_CONTEXTMENU & 0xFFFF));
                bool contextQueued = PostMessage(match.OwnerWindow, match.Callback, v4WParam, v4LParam);
                IntPtr popup = contextQueued
                    ? WaitForNewTrayPopup(existingPopups, item.ProcessId, 360)
                    : IntPtr.Zero;
                if (popup != IntPtr.Zero)
                {
                    RepositionMenuToCursor(popup, clickPt, minTopPx);
                    return true;
                }

                existingPopups = SnapshotVisibleWindows();
                bool downQueued = PostMessage(match.OwnerWindow, match.Callback,
                    (IntPtr)match.IconId, (IntPtr)WM_RBUTTONDOWN);
                bool upQueued = PostMessage(match.OwnerWindow, match.Callback,
                    (IntPtr)match.IconId, (IntPtr)WM_RBUTTONUP);
                popup = (downQueued || upQueued)
                    ? WaitForNewTrayPopup(existingPopups, item.ProcessId, 420)
                    : IntPtr.Zero;
                if (popup != IntPtr.Zero)
                {
                    RepositionMenuToCursor(popup, clickPt, minTopPx);
                    return true;
                }

                AppLog.Write($"NativeTrayForwarder: classic right-click callback did not open a detectable menu for '{item.Tooltip}' (PID {item.ProcessId}); trying the Windows 11 tray path.");
                return false;
            }
            else
            {
                bool downQueued = PostMessage(match.OwnerWindow, match.Callback,
                    (IntPtr)match.IconId, (IntPtr)WM_LBUTTONDOWN);
                bool upQueued = PostMessage(match.OwnerWindow, match.Callback,
                    (IntPtr)match.IconId, (IntPtr)WM_LBUTTONUP);
                return downQueued || upQueued;
            }
        }

        private static IntPtr WaitForNewTrayPopup(HashSet<IntPtr> existing, int targetPid, int timeoutMs)
        {
            var allowedPids = BuildRelatedPidSet(targetPid);
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < timeoutMs)
            {
                Thread.Sleep(18);
                IntPtr popup = FindNewlyOpenedPopup(existing, allowedPids);
                if (popup != IntPtr.Zero)
                    return popup;
            }
            return IntPtr.Zero;
        }

        private static string ReadToolbarButtonText(IntPtr toolbar, IntPtr explorerProcess, int commandId)
        {
            IntPtr remoteBuffer = VirtualAllocEx(explorerProcess, IntPtr.Zero, 512, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (remoteBuffer == IntPtr.Zero) return "";
            IntPtr localBuffer = Marshal.AllocHGlobal(512);
            try
            {
                IntPtr chars = SendMessage(toolbar, TB_GETBUTTONTEXTW, (IntPtr)commandId, remoteBuffer);
                int length = chars.ToInt32();
                if (length <= 0 || length > 255) return "";
                int bytes = (length + 1) * sizeof(char);
                if (!ReadProcessMemory(explorerProcess, remoteBuffer, localBuffer, (uint)bytes, out UIntPtr read) || read.ToUInt64() < (ulong)(length * sizeof(char))) return "";
                return Marshal.PtrToStringUni(localBuffer, length)?.TrimEnd('\0') ?? "";
            }
            catch { return ""; }
            finally
            {
                Marshal.FreeHGlobal(localBuffer);
                VirtualFreeEx(explorerProcess, remoteBuffer, 0, MEM_RELEASE);
            }
        }

        #endregion
    }
}
