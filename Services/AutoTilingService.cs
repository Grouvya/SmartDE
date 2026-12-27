using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace GrouvyaDesktop.Services
{
    public static class AutoTilingService
    {
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private static readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
        private static string _lastSignature = "";
        private static bool _started = false;

        public static event Action<bool>? TilingStateChanged;

        public static bool IsEnabled
        {
            get => ConfigService.Current.EnableAutoTiling;
            set
            {
                ConfigService.Current.EnableAutoTiling = value;
                ConfigService.Save();
                _lastSignature = "";
                if (value) TileNow();
                TilingStateChanged?.Invoke(value);
            }
        }

        public static void Start()
        {
            if (_started) return;
            _started = true;
            _timer.Tick += (_, _) => { if (IsEnabled) TileIfChanged(); };
            _timer.Start();
            if (IsEnabled) TileNow();
        }

        public static void Toggle()
        {
            IsEnabled = !IsEnabled;
            NotificationService.AddToast("Auto-Tiling", IsEnabled ? "Master-Stack Tiling Enabled" : "Floating Mode Restored",
                IsEnabled ? "Open windows will automatically tile." : "Windows remain in free-floating mode.");
        }

        public static void ApplyLayoutStyle(string style)
        {
            ConfigService.Current.WindowLayoutStyle = style;
            bool tileActive = !style.Equals("Floating (Themed)", StringComparison.OrdinalIgnoreCase);
            ConfigService.Current.EnableAutoTiling = tileActive;
            ConfigService.Save();
            _lastSignature = "";
            if (tileActive) TileNow();
            TilingStateChanged?.Invoke(tileActive);
        }

        private static void TileIfChanged()
        {
            var wins = GetTileableWindows();
            string sig = string.Join("|", wins.Select(w => w.Hwnd.ToInt64()));
            if (sig == _lastSignature) return;
            _lastSignature = sig;
            ApplyMasterStack(wins);
        }

        public static void TileNow()
        {
            var wins = GetTileableWindows();
            _lastSignature = string.Join("|", wins.Select(w => w.Hwnd.ToInt64()));
            ApplyMasterStack(wins);
        }

        private static List<Models.RunningWindowInfo> GetTileableWindows()
        {
            return Win32ShellService.GetOpenWindows()
                .Where(w => !w.IsMinimized && !w.IsMaximized && !string.IsNullOrWhiteSpace(w.Title) && !Win32ShellService.IsWindowHung(w.Hwnd))
                .ToList();
        }

        private static void ApplyMasterStack(List<Models.RunningWindowInfo> wins)
        {
            if (wins.Count == 0) return;

            var wa = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                ?? new System.Drawing.Rectangle(0, 44, 1920, 1000);

            int gap = Math.Clamp(ConfigService.Current.AutoTileGapPx, 0, 32);
            int topOffset = Math.Max(wa.Top, 44);
            int areaX = wa.Left + gap;
            int areaY = topOffset + gap;
            int areaW = Math.Max(300, wa.Width - gap * 2);
            int areaH = Math.Max(300, (wa.Bottom - topOffset) - gap * 2);

            const uint SWP_NOZORDER = 0x0004;
            const uint SWP_NOACTIVATE = 0x0010 | 0x4000; // include SWP_ASYNCWINDOWPOS
            string style = ConfigService.Current.WindowLayoutStyle;

            if (style.Equals("2-Column Split", StringComparison.OrdinalIgnoreCase) && wins.Count >= 2)
            {
                int cols = wins.Count;
                int colW = Math.Max(260, (areaW - gap * (cols - 1)) / cols);
                for (int i = 0; i < cols; i++)
                {
                    int x = areaX + i * (colW + gap);
                    int w = (i == cols - 1) ? (areaX + areaW - x) : colW;
                    SetWindowPos(wins[i].Hwnd, IntPtr.Zero, x, areaY, w, areaH, SWP_NOZORDER | SWP_NOACTIVATE);
                }
                return;
            }

            if (style.Equals("Grid Layout", StringComparison.OrdinalIgnoreCase) && wins.Count >= 2)
            {
                int cols = (int)Math.Ceiling(Math.Sqrt(wins.Count));
                int rows = (int)Math.Ceiling((double)wins.Count / cols);
                int cellW = Math.Max(240, (areaW - gap * (cols - 1)) / cols);
                int cellH = Math.Max(180, (areaH - gap * (rows - 1)) / rows);
                for (int i = 0; i < wins.Count; i++)
                {
                    int r = i / cols, c = i % cols;
                    SetWindowPos(wins[i].Hwnd, IntPtr.Zero, areaX + c * (cellW + gap), areaY + r * (cellH + gap), cellW, cellH, SWP_NOZORDER | SWP_NOACTIVATE);
                }
                return;
            }

            if (style.Equals("Centered Cascade", StringComparison.OrdinalIgnoreCase))
            {
                int winW = (int)(areaW * 0.72);
                int winH = (int)(areaH * 0.78);
                int baseX = areaX + (areaW - winW) / 2 - Math.Min(wins.Count - 1, 5) * 16;
                int baseY = areaY + (areaH - winH) / 2 - Math.Min(wins.Count - 1, 5) * 12;
                for (int i = 0; i < wins.Count; i++)
                {
                    int off = (i % 6);
                    SetWindowPos(wins[i].Hwnd, IntPtr.Zero, Math.Max(areaX, baseX + off * 28), Math.Max(areaY, baseY + off * 24), winW, winH, SWP_NOZORDER | SWP_NOACTIVATE);
                }
                return;
            }

            if (wins.Count == 1)
            {
                SetWindowPos(wins[0].Hwnd, IntPtr.Zero, areaX, areaY, areaW, areaH, SWP_NOZORDER | SWP_NOACTIVATE);
                return;
            }

            int masterW = (int)(areaW * 0.56) - gap / 2;
            int stackX = areaX + masterW + gap;
            int stackW = areaW - masterW - gap;

            SetWindowPos(wins[0].Hwnd, IntPtr.Zero, areaX, areaY, masterW, areaH, SWP_NOZORDER | SWP_NOACTIVATE);

            int count = wins.Count - 1;
            int totalStackGaps = gap * Math.Max(0, count - 1);
            int itemH = Math.Max(160, (areaH - totalStackGaps) / count);

            for (int i = 0; i < count; i++)
            {
                int y = areaY + i * (itemH + gap);
                int h = (i == count - 1) ? (areaY + areaH - y) : itemH;
                SetWindowPos(wins[i + 1].Hwnd, IntPtr.Zero, stackX, y, stackW, h, SWP_NOZORDER | SWP_NOACTIVATE);
            }
        }
    }
}
