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
        private const ushort VK_APPS = 0x5D;
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_RBUTTONDOWN = 0x0204;
        private const uint WM_RBUTTONUP = 0x0205;
        private const uint WM_CONTEXTMENU = 0x007B;
        private const uint TB_BUTTONCOUNT = 0x0418;
        private const uint TB_GETBUTTON = 0x0417;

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
            ["OneDrive"] = new[] { "OneDrive" },
            ["steam"] = new[] { "Steam" },
            ["steamwebhelper"] = new[] { "Steam" },
            ["Discord"] = new[] { "Discord" },
            ["Spotify"] = new[] { "Spotify" },
            ["WhatsApp"] = new[] { "WhatsApp" },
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
                try
                {
                    if (item == null) return false;

                    // 1. Classic Windows 10 / ExplorerPatcher ToolbarWindow32 tray (if present)
                    if (TryClassicToolbarClick(item, isRightClick: true, targetPt))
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
            try
            {
                if (item == null) return false;

                GetCursorPos(out POINT pt);
                if (TryClassicToolbarClick(item, isRightClick: false, pt))
                    return true;

                var btn = FindWin11TrayButton(item);
                if (btn == null) return false;

                if (item.ProcessId > 0) AllowSetForegroundWindow(item.ProcessId);
                if (btn.TryGetCurrentPattern(InvokePattern.Pattern, out object? pat) && pat is InvokePattern inv)
                {
                    inv.Invoke();
                    return true;
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"NativeTrayForwarder left-click error ({item?.Name}): {ex.Message}");
            }
            return false;
        }

        private static bool TryWin11XamlTrayRightClick(TrayAppItem item, POINT clickPt, int minTopPx)
        {
            var btn = FindWin11TrayButton(item);
            if (btn == null) return false;

            var existingPopups = SnapshotCandidatePopups(item.ProcessId);

            if (item.ProcessId > 0) AllowSetForegroundWindow(item.ProcessId);

            // Focus the live NotifyItemIcon inside the hidden DesktopWindowContentBridge
            // (works even while Shell_TrayWnd and TopLevelWindowForOverflowXamlIsland stay hidden!).
            btn.SetFocus();
            Thread.Sleep(45);

            // Send VK_APPS (Context Menu key) via SendInput so explorer.exe dispatches
            // the app's genuine Shell_NotifyIcon WM_CONTEXTMENU / WM_RBUTTONUP callback.
            SendContextMenuKey();

            // Wait briefly for the app's native #32768 Win32 menu or custom Electron/Qt/Steam popup
            // and reposition it cleanly directly under the cursor below Smart DE's Top Bar.
            IntPtr menuHwnd = IntPtr.Zero;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 420)
            {
                Thread.Sleep(18);
                menuHwnd = FindNewlyOpenedPopup(existingPopups, item.ProcessId);
                if (menuHwnd != IntPtr.Zero)
                    break;
            }

            if (menuHwnd != IntPtr.Zero)
            {
                RepositionMenuToCursor(menuHwnd, clickPt, minTopPx);
                return true;
            }

            // Some tray apps (e.g. UWP / slow Electron apps) open their menu slightly after 420ms
            // or show a main window/flyout directly — wait one brief extra beat before giving up.
            Thread.Sleep(120);
            menuHwnd = FindNewlyOpenedPopup(existingPopups, item.ProcessId);
            if (menuHwnd != IntPtr.Zero)
            {
                RepositionMenuToCursor(menuHwnd, clickPt, minTopPx);
                return true;
            }

            return false;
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

        private static HashSet<IntPtr> SnapshotCandidatePopups(int targetPid)
        {
            var set = new HashSet<IntPtr>();
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h)) return true;
                if (IsMenuOrTargetPopup(h, targetPid))
                    set.Add(h);
                return true;
            }, IntPtr.Zero);
            return set;
        }

        private static IntPtr FindNewlyOpenedPopup(HashSet<IntPtr> existing, int targetPid)
        {
            IntPtr foundWin32Menu = IntPtr.Zero;
            IntPtr foundAppPopup = IntPtr.Zero;

            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h) || existing.Contains(h)) return true;

                var sb = new StringBuilder(64);
                GetClassName(h, sb, sb.Capacity);
                string cls = sb.ToString();

                if (cls == "#32768")
                {
                    foundWin32Menu = h;
                    return false;
                }

                if (targetPid > 0)
                {
                    GetWindowThreadProcessId(h, out uint pid);
                    if ((int)pid == targetPid && GetWindowRect(h, out var r))
                    {
                        int w = r.Right - r.Left;
                        int ht = r.Bottom - r.Top;
                        if (w >= 60 && ht >= 30 && w <= 700 && ht <= 900)
                        {
                            foundAppPopup = h;
                        }
                    }
                }
                return true;
            }, IntPtr.Zero);

            return foundWin32Menu != IntPtr.Zero ? foundWin32Menu : foundAppPopup;
        }

        private static bool IsMenuOrTargetPopup(IntPtr h, int targetPid)
        {
            var sb = new StringBuilder(64);
            GetClassName(h, sb, sb.Capacity);
            if (sb.ToString() == "#32768") return true;
            if (targetPid > 0)
            {
                GetWindowThreadProcessId(h, out uint pid);
                return (int)pid == targetPid;
            }
            return false;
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
                EnumChildWindows(root, (child, _) =>
                {
                    var sb = new StringBuilder(128);
                    GetClassName(child, sb, sb.Capacity);
                    if (sb.ToString() == "Windows.UI.Composition.DesktopWindowContentBridge")
                        bridges.Add(child);
                    return true;
                }, IntPtr.Zero);
            }
            return bridges;
        }

        private static AutomationElement? FindWin11TrayButton(TrayAppItem item)
        {
            var needles = BuildMatchTokens(item);
            if (needles.Count == 0) return null;

            AutomationElement? best = null;
            int bestScore = 0;

            var notifyCond = new OrCondition(
                new PropertyCondition(AutomationElement.AutomationIdProperty, "NotifyItemIcon"),
                new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon"));

            foreach (var bridgeHwnd in FindXamlBridges())
            {
                try
                {
                    var root = AutomationElement.FromHandle(bridgeHwnd);
                    if (root == null) continue;
                    var buttons = root.FindAll(TreeScope.Descendants, notifyCond);
                    foreach (AutomationElement btn in buttons)
                    {
                        try
                        {
                            string rawName = (btn.Current.Name ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
                            if (string.IsNullOrWhiteSpace(rawName)) continue;
                            int score = ScoreMatch(rawName, needles);
                            if (score > bestScore)
                            {
                                bestScore = score;
                                best = btn;
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }

            return bestScore > 0 ? best : null;
        }

        private static List<string> BuildMatchTokens(TrayAppItem item)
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
            Add(item.Name);
            Add(item.ProcessName);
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

        private static int ScoreMatch(string buttonName, List<string> needles)
        {
            string normBtn = NormalizeAlphaNum(buttonName);
            int best = 0;

            foreach (var needle in needles)
            {
                if (buttonName.Equals(needle, StringComparison.OrdinalIgnoreCase))
                    return 100;

                if (buttonName.StartsWith(needle, StringComparison.OrdinalIgnoreCase))
                    best = Math.Max(best, 85);
                else if (buttonName.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    best = Math.Max(best, 70);
                else if (needle.Contains(buttonName, StringComparison.OrdinalIgnoreCase) && buttonName.Length >= 4)
                    best = Math.Max(best, 65);

                string normNeedle = NormalizeAlphaNum(needle);
                if (normNeedle.Length >= 3 && normBtn.Length >= 3)
                {
                    if (normBtn == normNeedle)
                        best = Math.Max(best, 95);
                    else if (normBtn.Contains(normNeedle) || normNeedle.Contains(normBtn))
                        best = Math.Max(best, 60);
                }
            }
            return best;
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

        private static bool TryClassicToolbarClick(TrayAppItem item, bool isRightClick, POINT clickPt)
        {
            var toolbars = new List<IntPtr>();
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

                        AllowSetForegroundWindow((int)iconPid);
                        SetForegroundWindow(td.hWnd);
                        if (isRightClick)
                        {
                            PostMessage(td.hWnd, td.uCallbackMessage, (IntPtr)td.uID, (IntPtr)WM_RBUTTONDOWN);
                            PostMessage(td.hWnd, td.uCallbackMessage, (IntPtr)td.uID, (IntPtr)WM_RBUTTONUP);
                            PostMessage(td.hWnd, td.uCallbackMessage, (IntPtr)td.uID, (IntPtr)WM_CONTEXTMENU);
                        }
                        else
                        {
                            PostMessage(td.hWnd, td.uCallbackMessage, (IntPtr)td.uID, (IntPtr)WM_LBUTTONDOWN);
                            PostMessage(td.hWnd, td.uCallbackMessage, (IntPtr)td.uID, (IntPtr)WM_LBUTTONUP);
                        }
                        return true;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(localBuf);
                    if (remoteBuf != IntPtr.Zero) VirtualFreeEx(hProc, remoteBuf, 0, MEM_RELEASE);
                    CloseHandle(hProc);
                }
            }
            return false;
        }

        #endregion
    }
}
