using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GrouvyaDesktop.Services
{
    public static class HotkeyService
    {
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private const int WM_HOTKEY = 0x0312;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT = 0x0004;
        private const uint MOD_WIN = 0x0008;
        private const uint MOD_NOREPEAT = 0x4000;

        private const int ID_START_SEARCH = 9001;
        private const int ID_TERMINAL = 9002;
        private const int ID_QUICK_SET = 9003;
        private const int ID_SWITCHER = 9004;
        private const int ID_CLIPBOARD = 9005;
        private const int ID_COLOR_PICKER = 9006;
        private const int ID_ALWAYS_ON_TOP = 9007;
        private const int ID_AUTO_TILE = 9008;
        private const int ID_RUN_DIALOG = 9009;

        public static event Action? StartSearchHotkey;
        public static event Action? TerminalHotkey;
        public static event Action? QuickSettingsHotkey;
        public static event Action? WindowSwitcherHotkey;
        public static event Action? ClipboardHotkey;
        public static event Action? ColorPickerHotkey;
        public static event Action? AlwaysOnTopHotkey;
        public static event Action? AutoTileHotkey;
        public static event Action? RunDialogHotkey;

        private static IntPtr _hwnd;
        private static HwndSource? _hwndSource;

        public static void Register(Window hostWindow)
        {
            try
            {
                IntPtr nextHwnd = new WindowInteropHelper(hostWindow).Handle;
                if (nextHwnd == IntPtr.Zero) return;

                if (_hwnd != IntPtr.Zero)
                {
                    UnregisterAll();
                }
                if (_hwndSource != null)
                {
                    try { _hwndSource.RemoveHook(WndProc); } catch { }
                    _hwndSource = null;
                }
                _hwnd = nextHwnd;
                _hwndSource = HwndSource.FromHwnd(_hwnd);
                _hwndSource?.AddHook(WndProc);

                RegisterConfiguredHotkeys();
            }
            catch { }
        }

        public static void RebindAll()
        {
            UnregisterAll();
            RegisterConfiguredHotkeys();
        }

        private static void RegisterConfiguredHotkeys()
        {
            if (_hwnd == IntPtr.Zero) return;
            var hk = ConfigService.Current.Hotkeys;
            TryReg(ID_START_SEARCH, hk.StartSearch, MOD_ALT, 0x20);
            TryReg(ID_TERMINAL, hk.Terminal, MOD_CONTROL, 0xC0);
            TryReg(ID_QUICK_SET, hk.QuickSettings, MOD_ALT, 0x51);
            TryReg(ID_SWITCHER, hk.WindowSwitcher, MOD_ALT, 0x57);
            TryReg(ID_CLIPBOARD, hk.Clipboard, MOD_CONTROL | MOD_SHIFT, 0x56);
            TryReg(ID_COLOR_PICKER, hk.ColorPicker, MOD_CONTROL | MOD_SHIFT, 0x43);
            TryReg(ID_ALWAYS_ON_TOP, hk.AlwaysOnTop, MOD_CONTROL | MOD_SHIFT, 0x54);
            TryReg(ID_AUTO_TILE, hk.AutoTile, MOD_ALT, 0x54);
            TryReg(ID_RUN_DIALOG, hk.RunDialog, MOD_WIN, 0x52 /* VK_R */);
        }

        private static void TryReg(int id, string combo, uint fallbackMods, uint fallbackVk)
        {
            if (ParseHotkey(combo, out uint mods, out uint vk))
                RegisterHotKey(_hwnd, id, mods | MOD_NOREPEAT, vk);
            else
                RegisterHotKey(_hwnd, id, fallbackMods | MOD_NOREPEAT, fallbackVk);
        }

        public static bool ParseHotkey(string? combo, out uint mods, out uint vk)
        {
            mods = 0;
            vk = 0;
            if (string.IsNullOrWhiteSpace(combo)) return false;

            var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 2) return false;

            for (int i = 0; i < parts.Length - 1; i++)
            {
                string m = parts[i].ToUpperInvariant();
                if (m is "CTRL" or "CONTROL") mods |= MOD_CONTROL;
                else if (m == "ALT") mods |= MOD_ALT;
                else if (m == "SHIFT") mods |= MOD_SHIFT;
                else if (m is "WIN" or "WINDOWS") mods |= MOD_WIN;
                else return false; // reject unknown/misspelled modifiers instead of registering bare keys
            }

            if (mods == 0) return false;

            string key = parts[^1].ToUpperInvariant();
            vk = key switch
            {
                "SPACE" => 0x20,
                "`" or "OEM3" or "TILDE" => 0xC0,
                "TAB" => 0x09,
                "ENTER" or "RETURN" => 0x0D,
                "ESC" or "ESCAPE" => 0x1B,
                _ when key.Length == 1 && key[0] is >= 'A' and <= 'Z' => (uint)key[0],
                _ when key.Length == 1 && key[0] is >= '0' and <= '9' => (uint)key[0],
                _ when key.StartsWith("F") && int.TryParse(key.Substring(1), out int fn) && fn is >= 1 and <= 24 => (uint)(0x70 + fn - 1),
                _ => ParseNamedKey(key)
            };

            return vk != 0 && mods != 0;
        }

        // The recorder stores WPF key names such as D1, NumPad5, Left or OemPlus.
        private static uint ParseNamedKey(string key)
        {
            if (key.Length < 2 || !char.IsLetter(key[0]) || key.Contains(',')) return 0;
            if (!Enum.TryParse<System.Windows.Input.Key>(key, true, out var parsed) || !Enum.IsDefined(parsed)) return 0;
            uint vk = (uint)System.Windows.Input.KeyInterop.VirtualKeyFromKey(parsed);
            return vk is 0 or 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5) ? 0 : vk;
        }

        public static void UnregisterAll()
        {
            if (_hwnd == IntPtr.Zero) return;
            try
            {
                for (int id = ID_START_SEARCH; id <= ID_RUN_DIALOG; id++)
                    UnregisterHotKey(_hwnd, id);
            }
            catch { }
        }

        public static void Shutdown()
        {
            UnregisterAll();
            if (_hwndSource != null)
            {
                try { _hwndSource.RemoveHook(WndProc); } catch { }
                _hwndSource = null;
            }
            _hwnd = IntPtr.Zero;
        }

        private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == ID_START_SEARCH) { StartSearchHotkey?.Invoke(); handled = true; }
                else if (id == ID_TERMINAL) { TerminalHotkey?.Invoke(); handled = true; }
                else if (id == ID_QUICK_SET) { QuickSettingsHotkey?.Invoke(); handled = true; }
                else if (id == ID_SWITCHER) { WindowSwitcherHotkey?.Invoke(); handled = true; }
                else if (id == ID_CLIPBOARD) { ClipboardHotkey?.Invoke(); handled = true; }
                else if (id == ID_COLOR_PICKER) { ColorPickerHotkey?.Invoke(); handled = true; }
                else if (id == ID_ALWAYS_ON_TOP) { AlwaysOnTopHotkey?.Invoke(); handled = true; }
                else if (id == ID_AUTO_TILE) { AutoTileHotkey?.Invoke(); handled = true; }
                else if (id == ID_RUN_DIALOG) { RunDialogHotkey?.Invoke(); handled = true; }
            }
            return IntPtr.Zero;
        }
    }
}
