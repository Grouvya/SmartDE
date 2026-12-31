using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// "Block Windows key from opening the Windows Start menu"
    /// (DesktopConfig.BlockWinKeyMenu, default OFF — behaviour changes
    /// only when the user turns it on in Settings → Tray &amp; Shell).
    ///
    /// Why a hook, and why this shape: the Windows Start menu opens on a
    /// SOLO Windows-key press — explorer / StartMenuExperienceHost watch
    /// for Win going down and coming back up with no other key in
    /// between, and open the menu on the key-UP. A low-level keyboard
    /// hook (WH_KEYBOARD_LL) that swallows a solo Win press — both the
    /// down and the up — therefore stops the menu from ever opening, in
    /// shell-replacement mode and in normal mode alike.
    ///
    /// Win+key COMBOS keep working, via the standard track-and-decide
    /// pattern other shells use:
    ///   • Win keydown arrives → it is HELD (swallowed) and remembered.
    ///   • Another key goes down while Win is held → it's a combo: the
    ///     held Win keydown is re-injected with SendInput (injected
    ///     events carry LLKHF_INJECTED, and this hook ignores its own),
    ///     and from then on every event passes through untouched until
    ///     the Win keyup, which also passes. The shell and the hotkey
    ///     machinery see an ordinary Win+key sequence.
    ///   • Win keyup arrives with nothing in between → solo press: the
    ///     keyup is swallowed too, and the menu never opens.
    ///
    /// Smart DE's OWN Win+key bindings are unaffected either way —
    /// verified against HotkeyService: they are registered with
    /// RegisterHotKey (e.g. the Win+R Run dialog is MOD_WIN | VK_R, id
    /// 9009), and win32k matches RegisterHotKey combinations from the
    /// physical key state, not from the hook chain; on top of that, the
    /// combo path above passes the letter key through right after
    /// re-injecting the Win keydown, so those hotkeys fire as before.
    /// Shell-side combos (Win+E and friends) likewise see the
    /// re-injected sequence in combo mode.
    ///
    /// Lifecycle: the hook runs on its own thread with its own message
    /// loop, so the callback never waits on the UI thread. It is
    /// installed / removed LIVE when the setting changes (no restart),
    /// removed on exit, and — like every WH_KEYBOARD_LL hook — it dies
    /// with the process, so a crash can never leave the keyboard hooked.
    ///
    /// Known limits (honest): while a Win press is being held (before a
    /// combo key follows), apps polling GetAsyncKeyState(VK_LWIN) see
    /// the key as up until the combo starts; Win+mouse-click
    /// combinations produce no keyboard event for the click, so they
    /// are treated as a solo press (the keyup is swallowed — no Start
    /// menu, which is the point of the feature); and no user-mode hook
    /// can see the secure desktop (UAC prompts), where the Win key
    /// behaves normally.
    /// </summary>
    public static class WinKeyBlockService
    {
        public static event Action? SoloWindowsKeyPressed;

        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;
        private const uint WM_QUIT = 0x0012;
        private const uint LLKHF_INJECTED = 0x10;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;
        private const int VK_CONTROL = 0x11;
        private const int VK_SHIFT = 0x10;
        private const int VK_ESCAPE = 0x1B;

        private static void Log(string message)
        {
            try { AppLog.Write($"WinKeyBlock: {message}"); }
            catch { }
        }

        // ---------------------------------------------------------------
        // Native interop
        // ---------------------------------------------------------------

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        private const int INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public int type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG lpMsg);

        [DllImport("user32.dll")]
        private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        // ---------------------------------------------------------------
        // Hook lifecycle (own thread + message loop)
        // ---------------------------------------------------------------

        private static readonly object _lock = new();
        private static Thread? _hookThread;
        private static uint _hookThreadId;
        private static IntPtr _hookHandle = IntPtr.Zero;

        // Static field on purpose: the GC must never collect the delegate
        // while the hook is installed.
        private static readonly LowLevelKeyboardProc _proc = HookCallback;

        // Hook state — only ever touched on the hook thread.
        private static bool _lWinHeld;
        private static bool _rWinHeld;
        private static bool _comboMode;
        private static bool _ctrlEscHeld;
        private static uint _lastWinDownTime;
        private static bool _hotkeyConsumed;
        private static int _hotkeyVk;

        /// <summary>Applies the saved setting at startup (called once
        /// from App.OnStartup).</summary>
        public static void ApplyFromConfig() => SetEnabled(
            ConfigService.Current.BlockWinKeyMenu || ConfigService.Current.UseWindowsShellIntegration);

        /// <summary>Installs or removes the hook immediately — the
        /// Settings toggle calls this, no restart needed.</summary>
        public static void SetEnabled(bool enabled)
        {
            if (enabled) Start();
            else Stop();
        }

        public static void Start()
        {
            lock (_lock)
            {
                if (_hookThread != null) return;
                _hookThreadId = 0;
                _hookThread = new Thread(HookThreadMain)
                {
                    IsBackground = true,
                    Name = "WinKeyBlockHook"
                };
                _hookThread.Start();
            }
            Log(ConfigService.Current.UseWindowsShellIntegration
                ? "Smart DE Start-menu replacement ON (solo Win opens Smart DE Start; Win+key combos pass through)."
                : "Windows-key Start-menu block ON (solo Win presses are swallowed; Win+key combos pass through).");
        }

        public static void Stop()
        {
            Thread? thread;
            lock (_lock)
            {
                thread = _hookThread;
                _hookThread = null;
            }
            if (thread == null) return;

            // Wait briefly for the hook thread to publish its native id,
            // then ask its message loop to quit (the loop's finally block
            // unhooks). The join is bounded — exit must never hang on us.
            for (int waited = 0; waited < 1000 && Volatile.Read(ref _hookThreadId) == 0; waited += 25)
                Thread.Sleep(25);
            uint tid = Volatile.Read(ref _hookThreadId);
            if (tid != 0)
            {
                try { PostThreadMessage(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero); } catch { }
            }
            try { thread.Join(TimeSpan.FromSeconds(2)); } catch { }
            Log("Windows-key Start-menu block OFF.");
        }

        [DllImport("user32.dll")]
        private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        private static void HookThreadMain()
        {
            try
            {
                // Force creation of the thread's Win32 message queue BEFORE publishing _hookThreadId
                // so Stop()'s PostThreadMessage(WM_QUIT) can never fail with ERROR_INVALID_THREAD_ID.
                PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
                Volatile.Write(ref _hookThreadId, GetCurrentThreadId());
                _hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
                if (_hookHandle == IntPtr.Zero)
                {
                    Log($"SetWindowsHookEx(WH_KEYBOARD_LL) failed with error {Marshal.GetLastWin32Error()} — the Win key is NOT blocked.");
                    return;
                }
                // Message loop: required for a low-level hook to be
                // called at all, and it keeps the callback entirely off
                // the UI thread.
                while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            catch (Exception ex)
            {
                Log($"hook thread failed: {ex.Message}");
            }
            finally
            {
                if (_hookHandle != IntPtr.Zero)
                {
                    try { UnhookWindowsHookEx(_hookHandle); } catch { }
                    _hookHandle = IntPtr.Zero;
                }
                _lWinHeld = _rWinHeld = _comboMode = _ctrlEscHeld = _hotkeyConsumed = false;
                _hotkeyVk = 0;
                // If the hook could not be installed (or the loop ended
                // on its own), free the slot so a later Start() can try
                // again instead of no-oping on a dead thread reference.
                lock (_lock)
                {
                    if (_hookThread == Thread.CurrentThread) _hookThread = null;
                }
            }
        }

        // ---------------------------------------------------------------
        // The hook itself — track-and-decide (see the class doc)
        // ---------------------------------------------------------------

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0) return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            try
            {
                var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

                // Our own re-injected events are marked injected — never
                // intercept them (that would recurse).
                if ((data.flags & LLKHF_INJECTED) != 0)
                    return CallNextHookEx(_hookHandle, nCode, wParam, lParam);

                int msg = wParam.ToInt32();
                bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool isUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                int vk = (int)data.vkCode;
                bool isWin = vk == VK_LWIN || vk == VK_RWIN;

                if (isDown)
                {
                    if (ConfigService.Current.UseWindowsShellIntegration && vk == VK_ESCAPE &&
                        (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0 &&
                        (GetAsyncKeyState(VK_SHIFT) & 0x8000) == 0)
                    {
                        if (!_ctrlEscHeld)
                        {
                            _ctrlEscHeld = true;
                            SoloWindowsKeyPressed?.Invoke();
                        }
                        return (IntPtr)1;
                    }

                    if (isWin)
                    {
                        if (_comboMode)
                        {
                            // Reconcile if the other Win key's release was lost on the Secure Desktop (Win+L / UAC)
                            if ((GetAsyncKeyState(VK_LWIN) & 0x8000) == 0) _lWinHeld = false;
                            if ((GetAsyncKeyState(VK_RWIN) & 0x8000) == 0) _rWinHeld = false;
                            if (!_lWinHeld && !_rWinHeld) _comboMode = false;
                            else return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                        }
                        if ((!_lWinHeld && !_rWinHeld) || unchecked(data.time - _lastWinDownTime) > 3000)
                        {
                            _hotkeyConsumed = false;
                            _hotkeyVk = 0;
                        }
                        if (vk == VK_LWIN) _lWinHeld = true; else _rWinHeld = true;
                        _lastWinDownTime = data.time;
                        return (IntPtr)1;
                    }

                    // Reconcile stale Win-held flags if Win+L or UAC switched to Secure Desktop
                    // and swallowed the Win WM_KEYUP before we saw it. Windows only knows
                    // about the Win key once it has been re-injected; before that the
                    // keydown was swallowed and GetAsyncKeyState always reports it as up.
                    if (_comboMode)
                    {
                        if (_lWinHeld && (GetAsyncKeyState(VK_LWIN) & 0x8000) == 0) _lWinHeld = false;
                        if (_rWinHeld && (GetAsyncKeyState(VK_RWIN) & 0x8000) == 0) _rWinHeld = false;
                        if (!_lWinHeld && !_rWinHeld) _comboMode = false;
                    }
                    else if ((_lWinHeld || _rWinHeld) && unchecked(data.time - _lastWinDownTime) > 3000)
                    {
                        // A held key auto-repeats at least once a second, so this press is stale.
                        _lWinHeld = _rWinHeld = false;
                    }

                    if ((_lWinHeld || _rWinHeld) && ConfigService.Current.UseWindowsShellIntegration)
                    {
                        uint mods = 0x0008; // MOD_WIN
                        if ((GetAsyncKeyState(0x12) & 0x8000) != 0) mods |= 0x0001;
                        if ((GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0) mods |= 0x0002;
                        if ((GetAsyncKeyState(VK_SHIFT) & 0x8000) != 0) mods |= 0x0004;
                        if (HotkeyService.TryInvokeHooked(mods, (uint)vk, invoke: _hotkeyVk != vk))
                        {
                            if (_comboMode && _hotkeyVk != vk)
                            {
                                // An unassigned key stops Windows from opening Start when Win is released.
                                var mask = new[] { KeyInput(0xE8, 0, 0), KeyInput(0xE8, 0, KEYEVENTF_KEYUP) };
                                SendInput(2, mask, Marshal.SizeOf<INPUT>());
                            }
                            _hotkeyVk = vk;
                            _hotkeyConsumed = true;
                            _lastWinDownTime = data.time;
                            return (IntPtr)1;
                        }
                    }

                    if ((_lWinHeld || _rWinHeld) && !_comboMode)
                    {
                        _comboMode = true;
                        // Send Win and the combo key together so Win always arrives first.
                        var batch = new System.Collections.Generic.List<INPUT>(3);
                        if (_lWinHeld) batch.Add(KeyInput(VK_LWIN, 0, 1));
                        if (_rWinHeld) batch.Add(KeyInput(VK_RWIN, 0, 1));
                        batch.Add(KeyInput(vk, (ushort)data.scanCode, data.flags & 1));
                        if (SendInput((uint)batch.Count, batch.ToArray(), Marshal.SizeOf<INPUT>()) == batch.Count)
                            return (IntPtr)1;
                        _lWinHeld = _rWinHeld = _comboMode = false;
                        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                    }

                    return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }

                if (isUp && isWin)
                {
                    bool wasHeld = vk == VK_LWIN ? _lWinHeld : _rWinHeld;
                    if (vk == VK_LWIN) _lWinHeld = false; else _rWinHeld = false;
                    bool anyStillHeld = _lWinHeld || _rWinHeld;

                    if (_comboMode)
                    {
                        // The shell saw this Win press (re-injected) plus
                        // other keys — pass the release through as well,
                        // and leave combo mode once no Win key is held.
                        if (!anyStillHeld) _comboMode = false;
                        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                    }

                    if (wasHeld)
                    {
                        // SOLO Win press: swallow the release — the
                        // key-up is the event the Start menu opens on.
                        if (ConfigService.Current.UseWindowsShellIntegration && !_hotkeyConsumed && !anyStillHeld)
                            SoloWindowsKeyPressed?.Invoke();
                        if (!anyStillHeld) _hotkeyConsumed = false;
                        return (IntPtr)1;
                    }

                    // A release we never held (the hook was installed
                    // mid-press): pass it through so no modifier can
                    // ever appear stuck.
                    return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
                }

                if (isUp && vk == _hotkeyVk && _hotkeyVk != 0)
                {
                    _hotkeyVk = 0;
                    return (IntPtr)1;
                }

                if (isUp && vk == VK_ESCAPE && _ctrlEscHeld)
                {
                    _ctrlEscHeld = false;
                    return (IntPtr)1;
                }
            }
            catch
            {
                // A keyboard hook must never break the keyboard: on any
                // error, pass the event along untouched.
            }
            return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        // LLKHF_EXTENDED and KEYEVENTF_EXTENDEDKEY are both 1; arrow keys need it for Win+Arrow snapping.
        private static INPUT KeyInput(int vk, ushort scan, uint flags) => new()
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = scan, dwFlags = flags } }
        };
    }
}
