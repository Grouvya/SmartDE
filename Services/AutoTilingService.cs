using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace GrouvyaDesktop.Services
{
    public static class AutoTilingService
    {
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private static void SetWindowPos(IntPtr hwnd, IntPtr _, int x, int y, int w, int h, uint flags) =>
            Win32ShellService.PlaceVisibleFrame(hwnd, x, y, w, h, animate: false, flags: flags);

        private static readonly object _layoutLock = new();
        // Windows keep the slot order they were first seen in, so focusing one doesn't reshuffle the rest.
        private static readonly List<IntPtr> _order = new();

        private static readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
        private static EventHandler? _tickHandler;
        private static string _lastSignature = "";
        private static bool _started = false;
        private static int _tileInFlight = 0;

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
            _tickHandler = (_, _) => { if (IsEnabled) TileIfChangedAsync(); };
            _timer.Tick += _tickHandler;
            _timer.Start();
            if (IsEnabled) TileNow();
        }

        public static void Stop()
        {
            _started = false;
            try { _timer.Stop(); } catch { }
            if (_tickHandler != null)
            {
                _timer.Tick -= _tickHandler;
                _tickHandler = null;
            }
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

        private static string Signature(List<Models.RunningWindowInfo> wins) =>
            string.Join("|", wins.Select(w =>
            {
                var wa = System.Windows.Forms.Screen.FromHandle(w.Hwnd).WorkingArea;
                return $"{w.Hwnd.ToInt64()}@{wa.X},{wa.Y},{wa.Width},{wa.Height}";
            }));

        private static void TileIfChangedAsync()
        {
            // Don't fight a drag in progress.
            int primaryButton = GetSystemMetrics(23) != 0 ? 0x02 : 0x01;
            if ((GetAsyncKeyState(primaryButton) & 0x8000) != 0) return;
            if (Interlocked.Exchange(ref _tileInFlight, 1) == 1) return;
            _ = Task.Run(() =>
            {
                try
                {
                    lock (_layoutLock)
                    {
                        var wins = GetTileableWindows();
                        string sig = Signature(wins);
                        if (sig == _lastSignature || !ConfigService.Current.EnableAutoTiling) return;
                        _lastSignature = sig;
                        ApplyLayoutPerMonitor(wins);
                    }
                }
                catch { }
                finally { Interlocked.Exchange(ref _tileInFlight, 0); }
            });
        }

        public static void TileNow()
        {
            _ = Task.Run(() =>
            {
                try
                {
                    lock (_layoutLock)
                    {
                        var wins = GetTileableWindows();
                        _lastSignature = Signature(wins);
                        ApplyLayoutPerMonitor(wins);
                    }
                }
                catch { }
            });
        }

        private static List<Models.RunningWindowInfo> GetTileableWindows()
        {
            var wins = Win32ShellService.GetOpenWindows(includeIcons: false)
                .Where(w => !w.IsMinimized && !w.IsMaximized && !string.IsNullOrWhiteSpace(w.Title) &&
                            Win32ShellService.IsArrangeable(w) && Win32ShellService.IsUserFacingWindow(w.Hwnd, w.ProcessId))
                .ToList();
            _order.RemoveAll(h => !Win32ShellService.IsValidWindow(h));
            foreach (var w in wins)
                if (!_order.Contains(w.Hwnd)) _order.Add(w.Hwnd);
            return wins.OrderBy(w => _order.IndexOf(w.Hwnd)).ToList();
        }

        private static void ApplyLayoutPerMonitor(List<Models.RunningWindowInfo> allWins)
        {
            if (allWins.Count == 0) return;

            var primaryBounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);

            foreach (var group in allWins.GroupBy(w =>
            {
                try { return System.Windows.Forms.Screen.FromHandle(w.Hwnd).WorkingArea; }
                catch { return System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? new System.Drawing.Rectangle(0, 44, 1920, 1000); }
            }))
            {
                var wa = group.Key;
                bool isPrimary = wa.IntersectsWith(primaryBounds);
                ApplyMasterStack(group.ToList(), wa, isPrimary);
            }
        }

        private static void ApplyMasterStack(List<Models.RunningWindowInfo> wins, System.Drawing.Rectangle wa, bool isPrimary)
        {
            if (wins.Count == 0) return;

            int gap = Math.Clamp(ConfigService.Current.AutoTileGapPx, 0, 32);
            int topOffset = isPrimary ? Math.Max(wa.Top, 44) : wa.Top;
            int areaX = wa.Left + gap;
            int areaY = topOffset + gap;
            int areaW = Math.Max(300, wa.Width - gap * 2);
            int areaH = Math.Max(300, (wa.Bottom - topOffset) - gap * 2);

            const uint SWP_NOZORDER = 0x0004;
            const uint SWP_NOACTIVATE = 0x0010 | 0x4000; // include SWP_ASYNCWINDOWPOS
            string style = ConfigService.Current.WindowLayoutStyle ?? "";

            if (style.Equals("2-Column Split", StringComparison.OrdinalIgnoreCase) && wins.Count >= 2)
            {
                // True 2-column split: split evenly between left and right columns so widths never go negative
                int leftCount = (wins.Count + 1) / 2;
                int rightCount = wins.Count - leftCount;
                int leftW = Math.Max(160, (areaW - gap) / 2);
                int rightX = areaX + leftW + gap;
                int rightW = Math.Max(160, areaX + areaW - rightX);

                TileVerticalColumn(wins.Take(leftCount).ToList(), areaX, areaY, leftW, areaH, gap, SWP_NOZORDER | SWP_NOACTIVATE);
                TileVerticalColumn(wins.Skip(leftCount).ToList(), rightX, areaY, rightW, areaH, gap, SWP_NOZORDER | SWP_NOACTIVATE);
                return;
            }

            if (style.Equals("Grid Layout", StringComparison.OrdinalIgnoreCase) && wins.Count >= 2)
            {
                int cols = (int)Math.Ceiling(Math.Sqrt(wins.Count));
                int rows = (int)Math.Ceiling((double)wins.Count / cols);
                int cellW = Math.Max(1, (areaW - gap * (cols - 1)) / Math.Max(1, cols));
                int cellH = Math.Max(1, (areaH - gap * (rows - 1)) / Math.Max(1, rows));
                for (int i = 0; i < wins.Count; i++)
                {
                    int r = i / cols, c = i % cols;
                    int x = areaX + c * (cellW + gap);
                    int y = areaY + r * (cellH + gap);
                    int w = (c == cols - 1) ? Math.Max(80, areaX + areaW - x) : cellW;
                    int h = (r == rows - 1) ? Math.Max(80, areaY + areaH - y) : cellH;
                    SetWindowPos(wins[i].Hwnd, IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE);
                }
                return;
            }

            if (style.Equals("Centered Cascade", StringComparison.OrdinalIgnoreCase))
            {
                int winW = Math.Max(200, (int)(areaW * 0.72));
                int winH = Math.Max(160, (int)(areaH * 0.78));
                int baseX = areaX + (areaW - winW) / 2 - Math.Min(wins.Count - 1, 5) * 16;
                int baseY = areaY + (areaH - winH) / 2 - Math.Min(wins.Count - 1, 5) * 12;
                for (int i = 0; i < wins.Count; i++)
                {
                    int off = (i % 6);
                    int x = Math.Clamp(baseX + off * 28, areaX, Math.Max(areaX, areaX + areaW - winW));
                    int y = Math.Clamp(baseY + off * 24, areaY, Math.Max(areaY, areaY + areaH - winH));
                    SetWindowPos(wins[i].Hwnd, IntPtr.Zero, x, y, winW, winH, SWP_NOZORDER | SWP_NOACTIVATE);
                }
                return;
            }

            if (wins.Count == 1)
            {
                SetWindowPos(wins[0].Hwnd, IntPtr.Zero, areaX, areaY, areaW, areaH, SWP_NOZORDER | SWP_NOACTIVATE);
                return;
            }

            int masterW = Math.Max(160, (int)(areaW * 0.56) - gap / 2);
            int stackX = areaX + masterW + gap;
            int stackW = Math.Max(160, areaX + areaW - stackX);

            SetWindowPos(wins[0].Hwnd, IntPtr.Zero, areaX, areaY, masterW, areaH, SWP_NOZORDER | SWP_NOACTIVATE);
            TileVerticalColumn(wins.Skip(1).ToList(), stackX, areaY, stackW, areaH, gap, SWP_NOZORDER | SWP_NOACTIVATE);
        }

        private static void TileVerticalColumn(List<Models.RunningWindowInfo> colWins, int x, int areaY, int width, int areaH, int gap, uint flags)
        {
            int count = colWins.Count;
            if (count == 0) return;
            int effectiveGap = count > 1 && gap * (count - 1) > areaH / 3 ? 2 : gap;
            int totalGaps = effectiveGap * Math.Max(0, count - 1);
            int itemH = Math.Max(60, (areaH - totalGaps) / count);

            for (int i = 0; i < count; i++)
            {
                int y = areaY + i * (itemH + effectiveGap);
                int h = (i == count - 1) ? Math.Max(60, areaY + areaH - y) : itemH;
                if (y + h > areaY + areaH)
                    y = Math.Max(areaY, areaY + areaH - h);
                SetWindowPos(colWins[i].Hwnd, IntPtr.Zero, x, y, width, h, flags);
            }
        }
    }
}
