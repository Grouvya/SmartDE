using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GrouvyaDesktop.Services
{
    public static class HotkeyService
    {
        [DllImport("user32.dll", SetLastError = true)]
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

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        public const string DisabledBinding = "None";

        private static IntPtr _hwnd;
        private static HwndSource? _hwndSource;
        private static bool _suspended;
        private static readonly List<string> _failed = new();
        private static readonly HashSet<(uint, uint)> _claimed = new();
        private static volatile Dictionary<(uint Mods, uint Vk), int> _hooked = new();

        /// <summary>Shortcuts that Windows refused, usually because another app already owns them.</summary>
        public static IReadOnlyList<string> FailedBindings => _failed.ToArray();

        public static bool IsDisabledBinding(string? combo) =>
            string.Equals(combo?.Trim(), DisabledBinding, StringComparison.OrdinalIgnoreCase);

        /// <summary>Releases the shortcuts while the user records a new one, so existing combos reach the recorder.</summary>
        public static void SetSuspended(bool suspended)
        {
            if (_suspended == suspended) return;
            _suspended = suspended;
            if (suspended) UnregisterAll();
            else RegisterConfiguredHotkeys();
        }

        /// <summary>Called from the keyboard hook for Win combinations that Explorer owns.</summary>
        internal static bool TryInvokeHooked(uint mods, uint vk, bool invoke)
        {
            var hooked = _hooked;
            if (hooked.Count == 0 || !hooked.TryGetValue((mods, vk), out int id)) return false;
            if (invoke) PostMessage(_hwnd, WM_HOTKEY, (IntPtr)id, IntPtr.Zero);
            return true;
        }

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
            catch (Exception ex) { AppLog.Write($"Hotkeys: registration failed: {ex.Message}"); }
        }

        public static void RebindAll()
        {
            _suspended = false;
            UnregisterAll();
            RegisterConfiguredHotkeys();
        }

        private static void RegisterConfiguredHotkeys()
        {
            if (_hwnd == IntPtr.Zero || _suspended) return;
            var hk = ConfigService.Current.Hotkeys ?? new Models.HotkeyBindingsConfig();
            var def = new Models.HotkeyBindingsConfig();
            _failed.Clear();
            _claimed.Clear();
            var hooked = new Dictionary<(uint, uint), int>();
            var bindings = new (int Id, string Combo, string Default)[]
            {
                (ID_START_SEARCH, hk.StartSearch, def.StartSearch),
                (ID_TERMINAL, hk.Terminal, def.Terminal),
                (ID_QUICK_SET, hk.QuickSettings, def.QuickSettings),
                (ID_SWITCHER, hk.WindowSwitcher, def.WindowSwitcher),
                (ID_CLIPBOARD, hk.Clipboard, def.Clipboard),
                (ID_COLOR_PICKER, hk.ColorPicker, def.ColorPicker),
                (ID_ALWAYS_ON_TOP, hk.AlwaysOnTop, def.AlwaysOnTop),
                (ID_AUTO_TILE, hk.AutoTile, def.AutoTile),
                (ID_RUN_DIALOG, hk.RunDialog, def.RunDialog)
            };
            foreach (var (id, combo, fallback) in bindings)
            {
                if (IsDisabledBinding(combo)) continue;
                string effective = combo;
                if (!ParseHotkey(combo, out uint mods, out uint vk))
                {
                    effective = fallback;
                    ParseHotkey(fallback, out mods, out vk);
                }
                if (!_claimed.Add((mods, vk)))
                {
                    _failed.Add(effective);
                    continue;
                }
                if (RegisterHotKey(_hwnd, id, mods | MOD_NOREPEAT, vk)) continue;

                int error = Marshal.GetLastWin32Error();
                if ((mods & MOD_WIN) != 0 && ConfigService.Current.UseWindowsShellIntegration)
                {
                    hooked[(mods, vk)] = id;
                    continue;
                }
                AppLog.Write($"Hotkeys: could not register {effective} (error {error}).");
                _failed.Add(effective);
            }
            _hooked = hooked;
        }

        /// <summary>Returns why a shortcut can't be used, or null when it is acceptable.</summary>
        public static string? Validate(string combo)
        {
            if (string.IsNullOrWhiteSpace(combo) || IsDisabledBinding(combo)) return null;
            if (!ParseHotkey(combo, out uint mods, out uint vk)) return $"\"{combo}\" isn't a valid shortcut.";
            bool functionKey = vk is >= 0x70 and <= 0x87;
            if (mods == MOD_SHIFT && !functionKey)
                return $"\"{combo}\" would block normal typing. Add Ctrl, Alt or Win.";
            return null;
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
                _ when key.StartsWith("F") && int.TryParse(key.Substring(1), System.Globalization.NumberStyles.None, null, out int fn) && fn is >= 1 and <= 24 => (uint)(0x70 + fn - 1),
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
            _hooked = new();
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
            if (msg == WM_HOTKEY && !App.IsShuttingDown)
            {
                Action? handler = wParam.ToInt64() switch
                {
                    ID_START_SEARCH => StartSearchHotkey,
                    ID_TERMINAL => TerminalHotkey,
                    ID_QUICK_SET => QuickSettingsHotkey,
                    ID_SWITCHER => WindowSwitcherHotkey,
                    ID_CLIPBOARD => ClipboardHotkey,
                    ID_COLOR_PICKER => ColorPickerHotkey,
                    ID_ALWAYS_ON_TOP => AlwaysOnTopHotkey,
                    ID_AUTO_TILE => AutoTileHotkey,
                    ID_RUN_DIALOG => RunDialogHotkey,
                    _ => null
                };
                if (handler != null)
                {
                    handled = true;
                    try { handler(); }
                    catch (Exception ex) { AppLog.Write($"Hotkeys: handler {wParam.ToInt64()} failed: {ex}"); }
                }
            }
            return IntPtr.Zero;
        }
    }
}
