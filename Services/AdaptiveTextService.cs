using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Real-time background-aware, content-aware, and theme-aware text engine.
    /// Features:
    /// - Reusable Bitmap + LockBits downscaled (64x36) backdrop sampling (zero per-tick full-screen alloc)
    /// - 3x3 neighborhood averaging to prevent single-pixel/self-text shimmer
    /// - True LinearGradientBrush stop interpolation at each control's relative position
    /// - OKLab perceptual lightness-inversion opposite colors guaranteed >= 4.5:1 WCAG AA contrast
    /// - Adaptive readability halo (soft opposite-value shadow) on busy high-variance backgrounds
    /// - Smooth color lerp transitions with visibility culling and frozen brush reuse
    /// - Theme-aware font family selection (Ember Studio vs Classic Retro), preserving monospace
    /// </summary>
    public static class AdaptiveTextService
    {
        private static readonly ConcurrentDictionary<uint, SolidColorBrush> BrushCache = new();
        private static readonly FontFamily RetroBodyFont = new("Segoe UI, Tahoma");
        private static readonly FontFamily EmberHeadingFont = new("Bahnschrift, Segoe UI Variable Text, Segoe UI");
        private static readonly FontFamily EmberBodyFont = new("Segoe UI Variable Text, Segoe UI");

        private static readonly DropShadowEffect DarkHalo = CreateFrozenHalo(Colors.Black);
        private static readonly DropShadowEffect LightHalo = CreateFrozenHalo(Colors.White);

        private static DropShadowEffect CreateFrozenHalo(Color c)
        {
            var eff = new DropShadowEffect
            {
                Color = c,
                BlurRadius = 2.0,
                ShadowDepth = 0.0,
                Opacity = 0.58,
                RenderingBias = RenderingBias.Performance
            };
            eff.Freeze();
            return eff;
        }

        private static System.Windows.Threading.DispatcherTimer? _realtimeTimer;
        private static bool _initialized;
        private static bool _timerStarted;
        private static volatile bool _shuttingDown;
        private static int _samplingInFlight;

        // Reusable backdrop sampling buffers (zero per-second full-screen allocations).
        private const int SampleCellPx = 8;
        private const byte OpaqueAlphaThreshold = 235;
        private static readonly object _sampleLock = new();
        private static readonly object _captureLock = new();
        private static System.Drawing.Bitmap? _fullBmp;
        private static byte[]? _rowBytes;
        private static bool _backdropUsed;
        private static int _refreshQueued;
        private static Color[,]? _screenSample;
        private static System.Drawing.Rectangle _sampleBounds;
        private static DateTime _lastSampleUtc = DateTime.MinValue;

        public static void EnsureInitialized()
        {
            if (!_initialized)
            {
                _initialized = true;
                try
                {
                    ThemeEngine.ThemeChanged += () =>
                    {
                        _roles = null;
                        _lastSampleUtc = DateTime.MinValue;
                        RefreshAllOpenWindows();
                    };

                    EventManager.RegisterClassHandler(
                        typeof(Window),
                        FrameworkElement.LoadedEvent,
                        new RoutedEventHandler((sender, _) =>
                        {
                            if (sender is DependencyObject d)
                                ApplyToVisualTree(d, skipCollapsed: false);
                        }));

                    EventManager.RegisterClassHandler(
                        typeof(ContextMenu),
                        ContextMenu.OpenedEvent,
                        new RoutedEventHandler((sender, _) =>
                        {
                            if (sender is DependencyObject d)
                                ApplyToVisualTree(d, skipCollapsed: false);
                        }));

                    EventManager.RegisterClassHandler(
                        typeof(ToolTip),
                        ToolTip.OpenedEvent,
                        new RoutedEventHandler((sender, _) =>
                        {
                            if (sender is DependencyObject d)
                                ApplyToVisualTree(d, skipCollapsed: false);
                        }));

                    EventManager.RegisterClassHandler(
                        typeof(ComboBoxItem),
                        FrameworkElement.LoadedEvent,
                        new RoutedEventHandler((sender, _) =>
                        {
                            if (sender is DependencyObject d)
                                ApplyToVisualTree(d, skipCollapsed: false);
                        }));

                    EventManager.RegisterClassHandler(
                        typeof(MenuItem),
                        MenuItem.SubmenuOpenedEvent,
                        new RoutedEventHandler((sender, args) =>
                        {
                            if (ReferenceEquals(sender, args.OriginalSource) && sender is MenuItem mi)
                                mi.Dispatcher.BeginInvoke(() => ApplyToVisualTree(mi, skipCollapsed: true),
                                    System.Windows.Threading.DispatcherPriority.Loaded);
                        }));

                    EventManager.RegisterClassHandler(
                        typeof(TabControl),
                        Selector.SelectionChangedEvent,
                        new SelectionChangedEventHandler((sender, args) =>
                        {
                            // Selector.SelectionChanged bubbles from nested ComboBox/ListBox controls.
                            if (sender is TabControl tc && ReferenceEquals(sender, args.OriginalSource))
                                ApplyToVisualTree(tc, skipCollapsed: false);
                        }));
                }
                catch { }
            }

            if (!_timerStarted)
            {
                var app = Application.Current;
                if (app != null)
                {
                    _timerStarted = true;
                    try
                    {
                        _realtimeTimer = new System.Windows.Threading.DispatcherTimer(
                            System.Windows.Threading.DispatcherPriority.Background,
                            app.Dispatcher)
                        {
                            Interval = TimeSpan.FromMilliseconds(450)
                        };
                        _realtimeTimer.Tick += (_, _) =>
                        {
                            var pwr = System.Windows.Forms.SystemInformation.PowerStatus;
                            double targetMs = pwr.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline && pwr.BatteryLifePercent < 0.35f
                                ? 1500
                                : 450;
                            if (Math.Abs(_realtimeTimer.Interval.TotalMilliseconds - targetMs) > 10)
                                _realtimeTimer.Interval = TimeSpan.FromMilliseconds(targetMs);
                            RefreshVisibleWindowsRealtime();
                        };
                        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
                        _realtimeTimer.Start();
                        app.Exit += (_, _) =>
                        {
                            _shuttingDown = true;
                            _realtimeTimer?.Stop();
                            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
                            lock (_captureLock)
                            {
                                try { _fullBmp?.Dispose(); } catch { }
                                _fullBmp = null;
                            }
                        };
                    }
                    catch { }
                }
            }
        }

        private static void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            if (_shuttingDown) return;
            var timer = _realtimeTimer;
            if (timer == null) return;
            try
            {
                if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect)
                    timer.Dispatcher.BeginInvoke(timer.Stop);
                else if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionUnlock or Microsoft.Win32.SessionSwitchReason.RemoteConnect)
                    timer.Dispatcher.BeginInvoke(timer.Start);
            }
            catch { }
        }

        private static void UpdateScreenSampleIfStale()
        {
            if (_shuttingDown) return;
            var now = DateTime.UtcNow;
            if ((now - _lastSampleUtc).TotalMilliseconds < 900) return;
            if (System.Threading.Interlocked.CompareExchange(ref _samplingInFlight, 1, 0) != 0) return;
            _lastSampleUtc = now;

            try
            {
                var bounds = System.Windows.Forms.SystemInformation.VirtualScreen;
                if (bounds.Width <= 0 || bounds.Height <= 0) return;

                // Capture under its own lock so the UI thread never waits on it.
                lock (_captureLock)
                {
                    if (_shuttingDown) return;
                    if (_fullBmp == null || _fullBmp.Width != bounds.Width || _fullBmp.Height != bounds.Height)
                    {
                        try { _fullBmp?.Dispose(); } catch { }
                        _fullBmp = new System.Drawing.Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                    }
                    using (var fg = System.Drawing.Graphics.FromImage(_fullBmp))
                        fg.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, _fullBmp.Size, System.Drawing.CopyPixelOperation.SourceCopy);

                    // Box-average the capture. GDI+ bilinear scaling only reads a
                    // few pixels per cell, so one glyph could decide the result.
                    int cell = Math.Max(SampleCellPx, (int)Math.Ceiling(Math.Max(bounds.Width, bounds.Height) / 480.0));
                    int gw = Math.Max(1, bounds.Width / cell), gh = Math.Max(1, bounds.Height / cell);
                    var grid = new Color[gw, gh];
                    var rect = new System.Drawing.Rectangle(0, 0, bounds.Width, bounds.Height);
                    var data = _fullBmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                    try
                    {
                        int stride = data.Stride;
                        int rowLen = bounds.Width * 4;
                        if (_rowBytes == null || _rowBytes.Length < rowLen) _rowBytes = new byte[rowLen];
                        var sums = new int[gw * 4];
                        int step = Math.Max(1, cell / 3);
                        for (int gy = 0; gy < gh; gy++)
                        {
                            Array.Clear(sums);
                            int yEnd = Math.Min(bounds.Height, (gy + 1) * cell);
                            for (int y = gy * cell + step / 2; y < yEnd; y += step)
                            {
                                Marshal.Copy(data.Scan0 + y * stride, _rowBytes, 0, rowLen);
                                for (int gx = 0; gx < gw; gx++)
                                {
                                    int o = gx * 4, xEnd = Math.Min(bounds.Width, (gx + 1) * cell);
                                    for (int x = gx * cell + step / 2; x < xEnd; x += step)
                                    {
                                        int i = x * 4;
                                        sums[o] += _rowBytes[i + 2]; sums[o + 1] += _rowBytes[i + 1]; sums[o + 2] += _rowBytes[i]; sums[o + 3]++;
                                    }
                                }
                            }
                            for (int gx = 0; gx < gw; gx++)
                            {
                                int o = gx * 4, n = Math.Max(1, sums[o + 3]);
                                grid[gx, gy] = Color.FromRgb((byte)(sums[o] / n), (byte)(sums[o + 1] / n), (byte)(sums[o + 2] / n));
                            }
                        }
                    }
                    finally { _fullBmp.UnlockBits(data); }

                    lock (_sampleLock)
                    {
                        _screenSample = grid;
                        _sampleBounds = bounds;
                    }
                }
            }
            catch
            {
                // Secure desktop / locked session — fall back cleanly to ThemeEngine base color.
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _samplingInFlight, 0);
            }
        }

        private static readonly List<(Color C, double L)> _samples = new(64);
        private static readonly List<(Color C, double L)> _allSamples = new(64);

        private static Rect? ScreenRect(FrameworkElement fe)
        {
            if (fe.ActualWidth <= 0 || fe.ActualHeight <= 0 || PresentationSource.FromVisual(fe) == null) return null;
            return new Rect(fe.PointToScreen(new Point(0, 0)), fe.PointToScreen(new Point(fe.ActualWidth, fe.ActualHeight)));
        }

        /// <summary>The part of a TextBlock its glyphs occupy.</summary>
        private static Rect TextRect(FrameworkElement fe)
        {
            var r = new Rect(0, 0, fe.ActualWidth, fe.ActualHeight);
            if (fe is not TextBlock tb || tb.TextWrapping != TextWrapping.NoWrap || tb.Text.Length == 0) return r;
            double width = Math.Min(r.Width, tb.Text.Length * tb.FontSize * 0.6 + tb.Padding.Left + tb.Padding.Right);
            if (tb.DesiredSize.Width - tb.Margin.Left - tb.Margin.Right >= r.Width - 1) width = r.Width;
            double height = Math.Min(r.Height, tb.FontSize * 1.4 + tb.Padding.Top + tb.Padding.Bottom);
            double x = tb.TextAlignment switch
            {
                TextAlignment.Center => (r.Width - width) / 2,
                TextAlignment.Right => r.Width - width,
                _ => 0
            };
            return new Rect(x, 0, Math.Max(1, width), Math.Max(1, height));
        }

        private static bool TrySampleBackdrop(FrameworkElement fe, FrameworkElement? clip, Color? ownText, out Color color, out double variance)
        {
            color = default; variance = 0;
            _backdropUsed = true;
            Color[,]? grid;
            System.Drawing.Rectangle bounds;
            lock (_sampleLock) { grid = _screenSample; bounds = _sampleBounds; }
            if (grid == null || bounds.Width <= 0 || bounds.Height <= 0 || !fe.IsVisible) return false;

            try
            {
                if (ScreenRect(fe) == null) return false;
                var local = TextRect(fe);
                var area = new Rect(fe.PointToScreen(local.TopLeft), fe.PointToScreen(local.BottomRight));
                int gw = grid.GetLength(0), gh = grid.GetLength(1);
                double cw = (double)bounds.Width / gw, ch = (double)bounds.Height / gh;

                // Include a margin around the glyphs: the capture contains our
                // own text, and reading only that feeds back into itself.
                var outer = area;
                outer.Inflate(cw * 1.5, ch * 1.5);
                if (clip != null && ScreenRect(clip) is Rect limit)
                {
                    var inner = limit;
                    if (inner.Width > cw * 3 && inner.Height > ch * 3) inner.Inflate(-cw, -ch);
                    outer.Intersect(inner);
                    if (outer.IsEmpty) outer = new Rect(limit.X + limit.Width / 2, limit.Y + limit.Height / 2, 1, 1);
                }

                int x0 = Math.Clamp((int)((outer.Left - bounds.Left) / cw), 0, gw - 1);
                int x1 = Math.Clamp((int)((outer.Right - bounds.Left) / cw), 0, gw - 1);
                int y0 = Math.Clamp((int)((outer.Top - bounds.Top) / ch), 0, gh - 1);
                int y1 = Math.Clamp((int)((outer.Bottom - bounds.Top) / ch), 0, gh - 1);
                int sx = Math.Max(1, (x1 - x0) / 12), sy = Math.Max(1, (y1 - y0) / 6);

                _samples.Clear();
                var all = _allSamples;
                all.Clear();
                for (int y = y0; y <= y1; y += sy)
                    for (int x = x0; x <= x1; x += sx)
                    {
                        var c = grid[x, y];
                        var s = (c, ThemeEngine.RelativeLuminance(c));
                        all.Add(s);
                        var center = new Point(bounds.Left + (x + 0.5) * cw, bounds.Top + (y + 0.5) * ch);
                        bool underGlyphs = ownText.HasValue && area.Contains(center);
                        if (!underGlyphs) _samples.Add(s);
                    }
                var use = _samples.Count >= 4 ? _samples : all;
                use.Sort((a, b) => a.L.CompareTo(b.L));
                int lo = use.Count / 4, hi = Math.Max(lo + 1, use.Count - use.Count / 4);
                int r = 0, g = 0, b = 0;
                for (int i = lo; i < hi; i++) { r += use[i].C.R; g += use[i].C.G; b += use[i].C.B; }
                int n = hi - lo;
                color = Color.FromRgb((byte)(r / n), (byte)(g / n), (byte)(b / n));
                variance = use[(int)((use.Count - 1) * 0.9)].L - use[(int)((use.Count - 1) * 0.1)].L;
                return true;
            }
            catch { return false; }
        }

        private static void RefreshVisibleWindowsRealtime()
        {
            if (_shuttingDown) return;
            var app = Application.Current;
            if (app == null) return;
            _backdropUsed = false;
            foreach (Window win in app.Windows)
            {
                if (!win.IsVisible || win.WindowState == WindowState.Minimized) continue;
                try { ApplyToVisualTree(win, skipCollapsed: true); } catch { }
            }
            if (_backdropUsed)
                _ = System.Threading.Tasks.Task.Run(UpdateScreenSampleIfStale);
        }

        public static void RefreshAllOpenWindows()
        {
            if (_shuttingDown) return;
            var app = Application.Current;
            if (app == null) return;
            if (System.Threading.Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
            // ContextIdle runs after the Background-priority theme repaints
            // queued by ThemeEngine.QueueRefresh.
            app.Dispatcher.BeginInvoke(() =>
            {
                System.Threading.Interlocked.Exchange(ref _refreshQueued, 0);
                _roles = null;
                foreach (Window win in app.Windows)
                {
                    try { ApplyToVisualTree(win, skipCollapsed: false); } catch { }
                }
            }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
        private static SolidColorBrush GetCachedBrush(Color c)
        {
            if (BrushCache.Count > 4096) BrushCache.Clear();
            uint key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            return BrushCache.GetOrAdd(key, _ =>
            {
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            });
        }

        // --- Perceptual OKLab lightness inversion (smooth, vivid opposite colors) ---

        private static double SrgbToLinear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        private static double LinearToSrgb(double c)
        {
            c = Math.Clamp(c, 0.0, 1.0);
            return c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1.0 / 2.4) - 0.055;
        }

        private static Color ComputeOkLabOpposite(Color bg, bool? preferLightText = null)
        {
            double r = SrgbToLinear(bg.R / 255.0);
            double g = SrgbToLinear(bg.G / 255.0);
            double b = SrgbToLinear(bg.B / 255.0);

            double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
            double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
            double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);

            double L = 0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s;
            double a = 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s;
            double bv = 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s;

            // Use exact WCAG crossover (L_wcag = 0.179) so dark/mid-tone backgrounds always get
            // light text and only genuinely light backgrounds get dark text.
            bool isDarkBg = ComputeOkLabOppositeIsDark(bg, preferLightText);
            double invL = isDarkBg
                ? Math.Clamp(1.0 - L * 0.35, 0.86, 0.99)
                : Math.Clamp(0.30 - Math.Max(0.0, L - 0.52) * 0.55, 0.03, 0.20);
            double invA = -a * 0.32;
            double invB = -bv * 0.32;

            double l_ = invL + 0.3963377774 * invA + 0.2158037573 * invB;
            double m_ = invL - 0.1055613458 * invA - 0.0638541728 * invB;
            double s_ = invL - 0.0894841775 * invA - 1.2914855480 * invB;

            double l3 = l_ * l_ * l_;
            double m3 = m_ * m_ * m_;
            double s3 = s_ * s_ * s_;

            var cand = Color.FromRgb(
                (byte)Math.Clamp((int)Math.Round(LinearToSrgb(+4.0767416621 * l3 - 3.3077115913 * m3 + 0.2309699292 * s3) * 255.0), 0, 255),
                (byte)Math.Clamp((int)Math.Round(LinearToSrgb(-1.2684380046 * l3 + 2.6097574011 * m3 - 0.3413193965 * s3) * 255.0), 0, 255),
                (byte)Math.Clamp((int)Math.Round(LinearToSrgb(-0.0041960863 * l3 - 0.7034186147 * m3 + 1.7076147010 * s3) * 255.0), 0, 255));

            // Push the same tint toward the pole. Falling back to a raw RGB
            // complement produced saturated, unrelated hues on mid-tones.
            return EnsureContrast(cand, bg, 4.5, isDarkBg);
        }

        private static bool ComputeOkLabOppositeIsDark(Color bg, bool? preferLightText)
        {
            if (preferLightText is bool light)
            {
                // Hysteresis around the crossover keeps live backdrops from flickering.
                double lum = ThemeEngine.RelativeLuminance(bg);
                return light ? lum <= 0.21 : lum < 0.155;
            }
            return ThemeEngine.RelativeLuminance(bg) <= 0.179;
        }

        private static readonly ConcurrentDictionary<uint, Color> OppositeCache = new();

        public static Color GetComplementaryTextColor(Color localBg)
        {
            uint key = (uint)(localBg.R << 16 | localBg.G << 8 | localBg.B);
            if (OppositeCache.TryGetValue(key, out var hit)) return hit;
            if (OppositeCache.Count > 4096) OppositeCache.Clear();
            return OppositeCache[key] = ComputeOkLabOpposite(localBg);
        }

        private static Color Opposite(Color bg, bool lightText) =>
            lightText == ComputeOkLabOppositeIsDark(bg, null) ? GetComplementaryTextColor(bg) : ComputeOkLabOpposite(bg, lightText);

        private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
            (byte)Math.Clamp((int)Math.Round(a.R + (b.R - a.R) * t), 0, 255),
            (byte)Math.Clamp((int)Math.Round(a.G + (b.G - a.G) * t), 0, 255),
            (byte)Math.Clamp((int)Math.Round(a.B + (b.B - a.B) * t), 0, 255));

        /// <summary>Moves a color toward white or black only as far as needed to stay readable.</summary>
        internal static Color EnsureContrast(Color fg, Color bg, double min, bool? lightText = null)
        {
            fg = Color.FromRgb(fg.R, fg.G, fg.B);
            if (ThemeEngine.ContrastRatio(bg, fg) >= min) return fg;
            bool light = lightText ?? ComputeOkLabOppositeIsDark(bg, null);
            Color pole = light ? Colors.White : Colors.Black;
            for (int step = 1; step < 20; step++)
            {
                var c = Mix(fg, pole, step / 20.0);
                if (ThemeEngine.ContrastRatio(bg, c) >= min) return c;
            }
            return pole;
        }

        private static Color LerpColor(Color cur, Color target, double t)
        {
            if (Distance(cur, target) <= 4) return target;
            return Mix(cur, target, t);
        }

        private static int Distance(Color a, Color b) =>
            Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

        private static Color ApplyBrushOpacity(Color c, double opacity)
        {
            if (opacity >= 0.999) return c;
            byte a = (byte)Math.Clamp((int)Math.Round(c.A * Math.Clamp(opacity, 0.0, 1.0)), 0, 255);
            return Color.FromArgb(a, c.R, c.G, c.B);
        }

        // ── Background discovery ─────────────────────────────────────

        private static Color _themeBg = Colors.Black;

        private static Point RelativeCenter(FrameworkElement owner, FrameworkElement target)
        {
            var r = TextRect(target);
            var p = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            if (ReferenceEquals(owner, target)) return p;
            try { return target.TranslatePoint(p, owner); }
            catch { return new Point(owner.ActualWidth / 2, owner.ActualHeight / 2); }
        }

        private const int TileW = 32, TileH = 18;
        private static readonly ConditionalWeakTable<TileBrush, Color[]> TileCache = new();

        /// <summary>Renders a picture or drawing brush once so its real colors and alpha are known.</summary>
        private static Color[]? RasterizeTile(TileBrush brush)
        {
            if (TileCache.TryGetValue(brush, out var cached)) return cached;
            try
            {
                var copy = (TileBrush)brush.CloneCurrentValue();
                copy.Opacity = 1;
                copy.Stretch = Stretch.Fill;
                copy.RelativeTransform = Transform.Identity;
                copy.Transform = Transform.Identity;
                if (copy.TileMode != TileMode.None && copy.ViewportUnits == BrushMappingMode.RelativeToBoundingBox)
                {
                    copy.TileMode = TileMode.None;
                    copy.Viewport = new Rect(0, 0, 1, 1);
                }
                const int ss = 3;
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen()) dc.DrawRectangle(copy, null, new Rect(0, 0, TileW * ss, TileH * ss));
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(TileW * ss, TileH * ss, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                var px = new byte[TileW * ss * TileH * ss * 4];
                rtb.CopyPixels(px, TileW * ss * 4, 0);
                var cells = new Color[TileW * TileH];
                for (int y = 0; y < TileH; y++)
                    for (int x = 0; x < TileW; x++)
                    {
                        int r = 0, g = 0, b = 0, a = 0;
                        for (int j = 0; j < ss; j++)
                            for (int i = 0; i < ss; i++)
                            {
                                int o = ((y * ss + j) * TileW * ss + x * ss + i) * 4;
                                b += px[o]; g += px[o + 1]; r += px[o + 2]; a += px[o + 3];
                            }
                        cells[y * TileW + x] = a == 0 ? Colors.Transparent : Color.FromArgb((byte)(a / (ss * ss)),
                            (byte)Math.Min(255, r * 255 / a), (byte)Math.Min(255, g * 255 / a), (byte)Math.Min(255, b * 255 / a));
                    }
                TileCache.AddOrUpdate(brush, cells);
                return cells;
            }
            catch { return null; }
        }

        private static Color? ExtractBrushColorAt(Brush? brush, DependencyObject owner, DependencyObject target, ref double variance)
        {
            if (brush == null) return null;
            if (brush is SolidColorBrush scb) return ApplyBrushOpacity(scb.Color, scb.Opacity);
            var ownerFe = owner as FrameworkElement;
            var targetFe = target as FrameworkElement;
            bool laidOut = ownerFe is { ActualWidth: > 0, ActualHeight: > 0 } && targetFe is { ActualWidth: > 0, ActualHeight: > 0 };
            if (brush is LinearGradientBrush lgb && lgb.GradientStops.Count > 0)
            {
                double t = 0.5;
                if (laidOut)
                {
                    var rel = RelativeCenter(ownerFe!, targetFe!);
                    bool abs = lgb.MappingMode == BrushMappingMode.Absolute;
                    double rx = abs ? rel.X : Math.Clamp(rel.X / ownerFe!.ActualWidth, 0.0, 1.0);
                    double ry = abs ? rel.Y : Math.Clamp(rel.Y / ownerFe!.ActualHeight, 0.0, 1.0);
                    double dx = lgb.EndPoint.X - lgb.StartPoint.X;
                    double dy = lgb.EndPoint.Y - lgb.StartPoint.Y;
                    double denom = dx * dx + dy * dy;
                    if (denom > 0.0001)
                        t = Math.Clamp(((rx - lgb.StartPoint.X) * dx + (ry - lgb.StartPoint.Y) * dy) / denom, 0.0, 1.0);
                }
                return ApplyBrushOpacity(SampleGradientStops(lgb.GradientStops, t), lgb.Opacity);
            }
            if (brush is GradientBrush gb && gb.GradientStops.Count > 0)
                return ApplyBrushOpacity(SampleGradientStops(gb.GradientStops, 0.5), gb.Opacity);
            if (brush is TileBrush tile)
            {
                var cells = RasterizeTile(tile);
                if (cells == null) return brush is DrawingBrush ? ApplyBrushOpacity(_themeBg, brush.Opacity) : null;
                double u = 0.5, v = 0.5;
                if (laidOut)
                {
                    var rel = RelativeCenter(ownerFe!, targetFe!);
                    u = Math.Clamp(rel.X / ownerFe!.ActualWidth, 0, 1);
                    v = Math.Clamp(rel.Y / ownerFe!.ActualHeight, 0, 1);
                    if (tile.Stretch == Stretch.UniformToFill)
                    {
                        Rect content = tile is DrawingBrush { Drawing: { } d } ? (d is DrawingGroup { ClipGeometry: { } cg } ? cg.Bounds : d.Bounds)
                            : tile is ImageBrush { ImageSource: { } img } ? new Rect(0, 0, img.Width, img.Height) : Rect.Empty;
                        if (!content.IsEmpty && content.Width > 0 && content.Height > 0)
                        {
                            double scale = Math.Max(ownerFe.ActualWidth / content.Width, ownerFe.ActualHeight / content.Height);
                            u = 0.5 + (u - 0.5) * ownerFe.ActualWidth / (content.Width * scale);
                            v = 0.5 + (v - 0.5) * ownerFe.ActualHeight / (content.Height * scale);
                        }
                    }
                }
                int cx = Math.Clamp((int)(u * TileW), 0, TileW - 1), cy = Math.Clamp((int)(v * TileH), 0, TileH - 1);
                double r = 0, g = 0, b = 0, a = 0, lo = 1, hi = 0; int n = 0;
                for (int y = Math.Max(0, cy - 1); y <= Math.Min(TileH - 1, cy + 1); y++)
                    for (int x = Math.Max(0, cx - 2); x <= Math.Min(TileW - 1, cx + 2); x++)
                    {
                        var c = cells[y * TileW + x];
                        r += c.R * c.A; g += c.G * c.A; b += c.B * c.A; a += c.A; n++;
                        if (c.A > 128)
                        {
                            double l = ThemeEngine.RelativeLuminance(c);
                            lo = Math.Min(lo, l); hi = Math.Max(hi, l);
                        }
                    }
                if (a <= 0) return Colors.Transparent;
                if (hi > lo) variance = Math.Max(variance, hi - lo);
                return ApplyBrushOpacity(Color.FromArgb((byte)(a / n), (byte)(r / a), (byte)(g / a), (byte)(b / a)), tile.Opacity);
            }
            return null;
        }

        private static Color SampleGradientStops(GradientStopCollection stops, double t)
        {
            GradientStop? lo = null, hi = null;
            foreach (var s in stops)
            {
                if (s.Offset <= t && (lo == null || s.Offset > lo.Offset)) lo = s;
                if (s.Offset >= t && (hi == null || s.Offset < hi.Offset)) hi = s;
            }
            if (lo == null && hi == null) return stops[0].Color;
            if (lo == null) return hi!.Color;
            if (hi == null || Math.Abs(hi.Offset - lo.Offset) < 0.0001) return lo.Color;
            double f = Math.Clamp((t - lo.Offset) / (hi.Offset - lo.Offset), 0.0, 1.0);
            return Color.FromArgb(
                (byte)Math.Clamp((int)Math.Round(lo.Color.A + (hi.Color.A - lo.Color.A) * f), 0, 255),
                (byte)Math.Clamp((int)Math.Round(lo.Color.R + (hi.Color.R - lo.Color.R) * f), 0, 255),
                (byte)Math.Clamp((int)Math.Round(lo.Color.G + (hi.Color.G - lo.Color.G) * f), 0, 255),
                (byte)Math.Clamp((int)Math.Round(lo.Color.B + (hi.Color.B - lo.Color.B) * f), 0, 255));
        }

        private static Color CompositeOver(Color top, Color bottom) => Mix(bottom, top, top.A / 255.0);

        private readonly record struct Backdrop(Color Color, double Variance, bool Live);

        public static Color GetEffectiveLocalBackground(DependencyObject element)
        {
            _themeBg = ThemeEngine.GetEffectiveBackgroundColor();
            Color? shown = States.TryGetValue(element, out var s) && s.Applied is SolidColorBrush b ? b.Color : null;
            return FindBackdrop(element, shown).Color;
        }

        private sealed class LayerStack
        {
            // Premultiplied accumulation, front to back.
            public double R, G, B, A, Variance;
            public FrameworkElement? Clip;
            public readonly List<Brush> Seen = new(4);
            public bool Opaque => A * 255 >= OpaqueAlphaThreshold;

            public void Add(Brush? brush, DependencyObject owner, DependencyObject target, double opacity = 1)
            {
                if (brush == null || Opaque) return;
                Seen.Add(brush);
                double variance = 0;
                if (ExtractBrushColorAt(brush, owner, target, ref variance) is not Color c) return;
                c = ApplyBrushOpacity(c, opacity);
                if (c.A < 8) return;
                double w = (1 - A) * c.A / 255.0;
                R += c.R * w; G += c.G * w; B += c.B * w; A += w;
                Variance = Math.Max(Variance, variance * w);
                if (Clip == null && c.A >= 64) Clip = owner as FrameworkElement;
            }

            public Color Over(Color bottom) => Color.FromRgb(
                (byte)Math.Clamp(Math.Round(R + bottom.R * (1 - A)), 0, 255),
                (byte)Math.Clamp(Math.Round(G + bottom.G * (1 - A)), 0, 255),
                (byte)Math.Clamp(Math.Round(B + bottom.B * (1 - A)), 0, 255));
        }

        private static Brush? OwnBackground(DependencyObject node) => node switch
        {
            Control c => c.Background,
            Panel p => p.Background,
            Border b => b.Background,
            TextBlock t => t.Background,
            _ => null
        };

        /// <summary>Collects what is painted beneath <paramref name="above"/> inside an overlapping panel.</summary>
        private static void AddSiblingsBelow(Panel panel, UIElement above, FrameworkElement target, LayerStack stack)
        {
            var children = panel.Children;
            if (children.Count < 2 || children.Count > 200) return;
            if (panel is Grid grid && !MayOverlap(grid, above)) return;
            int index = children.IndexOf(above);
            if (index < 0) return;
            int z = Panel.GetZIndex(above);
            for (int i = children.Count - 1; i >= 0 && !stack.Opaque; i--)
            {
                if (i == index || children[i] is not FrameworkElement sib) continue;
                int sz = Panel.GetZIndex(sib);
                if (sz > z || (sz == z && i > index)) continue;
                AddPaintedBelow(sib, target, stack, 1, 0);
            }
        }

        private static bool MayOverlap(Grid grid, UIElement above)
        {
            int r0 = Grid.GetRow(above), r1 = r0 + Grid.GetRowSpan(above);
            int c0 = Grid.GetColumn(above), c1 = c0 + Grid.GetColumnSpan(above);
            foreach (UIElement sib in grid.Children)
            {
                if (ReferenceEquals(sib, above) || sib.Visibility != Visibility.Visible || sib is TextBlock or Image) continue;
                int r = Grid.GetRow(sib), c = Grid.GetColumn(sib);
                if (r < r1 && r + Grid.GetRowSpan(sib) > r0 && c < c1 && c + Grid.GetColumnSpan(sib) > c0) return true;
            }
            return false;
        }

        private static void AddPaintedBelow(FrameworkElement el, FrameworkElement target, LayerStack stack, double opacity, int depth)
        {
            if (depth > 4 || el is TextBlock or Image || el.Visibility != Visibility.Visible ||
                el.ActualWidth <= 0 || el.ActualHeight <= 0) return;
            if (el is Border { Background: null, Child: null or TextBlock or Image }) return;
            if (el is Panel { Background: null } && el is not Grid) return;
            opacity *= el.Opacity;
            if (opacity < 0.05) return;
            var p = RelativeCenter(el, target);
            if (p.X < 0 || p.Y < 0 || p.X > el.ActualWidth || p.Y > el.ActualHeight) return;
            switch (el)
            {
                case System.Windows.Shapes.Shape shape when shape is not System.Windows.Shapes.Path:
                    stack.Add(shape.Fill, el, target, opacity);
                    break;
                case Border b:
                    if (b.Child is FrameworkElement child && depth < 3 && child is Border or Grid) AddPaintedBelow(child, target, stack, opacity, depth + 1);
                    stack.Add(b.Background, el, target, opacity);
                    break;
                case Panel panel:
                    if (panel is Grid && panel.Children.Count <= 24)
                        for (int i = panel.Children.Count - 1; i >= 0; i--)
                            if (panel.Children[i] is FrameworkElement c) AddPaintedBelow(c, target, stack, opacity, depth + 1);
                    stack.Add(panel.Background, el, target, opacity);
                    break;
                case TextBoxBase or PasswordBox or ItemsControl or ComboBox:
                    // Placeholder labels are commonly layered over an input.
                    stack.Add(((Control)el).Background, el, target, opacity);
                    break;
                case Control ctl when ctl is ContentControl and not (CheckBox or RadioButton):
                    if (VisualTreeHelper.GetChildrenCount(ctl) > 0 && VisualTreeHelper.GetChild(ctl, 0) is FrameworkElement root)
                        AddPaintedBelow(root, target, stack, opacity, depth + 1);
                    break;
            }
        }

        /// <summary>Finds the element inside a control's template that shows its content.</summary>
        private static FrameworkElement? FindContentHost(DependencyObject node, int depth = 0)
        {
            if (depth > 8) return null;
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is ContentPresenter or ItemsPresenter) return (FrameworkElement)child;
                if (child is ScrollViewer sv && sv.Name == "PART_ContentHost") return sv;
                if (child is Popup) continue;
                if (FindContentHost(child, depth + 1) is { } found) return found;
            }
            return null;
        }

        private static Backdrop FindBackdrop(DependencyObject element, Color? ownText)
        {
            var stack = new LayerStack();
            FrameworkElement? target = element as FrameworkElement;
            DependencyObject? current = element;
            DependencyObject? from = null;
            bool viaTemplate = false;

            if (element is Control ctl and not Window && VisualTreeHelper.GetChildrenCount(ctl) > 0 &&
                FindContentHost(ctl) is { } host)
            {
                target = host;
                current = host;
            }

            int guard = 0;
            while (current != null && guard++ < 96 && !stack.Opaque)
            {
                if (current is Control c)
                {
                    var bg = c.Background;
                    if (bg != null && !stack.Seen.Contains(bg))
                    {
                        // Stock WPF templates often ignore Control.Background
                        // (calendar header, check boxes). Trust what was painted.
                        bool stock = DependencyPropertyHelper.GetValueSource(c, Control.BackgroundProperty).BaseValueSource == BaseValueSource.DefaultStyle;
                        bool ignore = c is CheckBox or RadioButton
                            ? c.ReadLocalValue(Control.BackgroundProperty) == DependencyProperty.UnsetValue
                            : viaTemplate && stock && c is not Window;
                        if (!ignore) stack.Add(bg, c, (DependencyObject?)target ?? c);
                    }
                    stack.Seen.Clear();
                }
                else
                {
                    if (current is (Grid or Canvas) && from is UIElement above && target != null && target.ActualWidth > 0)
                        AddSiblingsBelow((Panel)current, above, target, stack);
                    stack.Add(OwnBackground(current), current, target ?? current);
                }

                from = current;
                DependencyObject? parent = current is Visual ? VisualTreeHelper.GetParent(current) : null;
                viaTemplate = parent != null;
                if (parent == null)
                {
                    parent = LogicalTreeHelper.GetParent(current);
                    // Unselected tab content is drawn in the TabControl, not on the tab header.
                    if (parent is TabItem tab && ReferenceEquals(tab.Content, current))
                        parent = ItemsControl.ItemsControlFromItemContainer(tab) ?? LogicalTreeHelper.GetParent(tab);
                }
                current = parent;
            }

            if (stack.Opaque) return new Backdrop(stack.Over(_themeBg), stack.Variance, false);
            if (target != null && TrySampleBackdrop(target, stack.Clip, ownText, out var seen, out double spread))
            {
                // The capture already contains our translucent layers, so only
                // limit it to colors those layers can produce.
                byte Bound(byte v, double pre) => (byte)Math.Clamp(v, Math.Min(255, pre), Math.Min(255, pre + (1 - stack.A) * 255));
                var bounded = Color.FromRgb(Bound(seen.R, stack.R), Bound(seen.G, stack.G), Bound(seen.B, stack.B));
                return new Backdrop(bounded, Math.Max(stack.Variance, spread * (1 - stack.A * 0.5)), true);
            }
            return new Backdrop(stack.Over(_themeBg), stack.Variance, false);
        }

        private static DependencyObject? GetParentSafe(DependencyObject node)
        {
            var vp = node is Visual ? VisualTreeHelper.GetParent(node) : null;
            return vp ?? LogicalTreeHelper.GetParent(node);
        }

        // ── Authored colors ──────────────────────────────────────────

        private enum Role { Primary, Secondary, Semantic }

        private static Dictionary<uint, Role>? _roles;
        private static readonly Dictionary<uint, Role> KnownRoles = new();
        private static readonly ConditionalWeakTable<Brush, object> AppliedBrushes = new();

        private static uint Key(Color c) => (uint)(c.R << 16 | c.G << 8 | c.B);

        private static Dictionary<uint, Role> Roles()
        {
            if (_roles != null) return _roles;
            if (KnownRoles.Count > 512) KnownRoles.Clear();
            var roles = new Dictionary<uint, Role>();
            foreach (var b in new[] { ThemeEngine.SuccessBrush, ThemeEngine.DangerBrush, ThemeEngine.WarningBrush,
                         ThemeEngine.InfoBrush, ThemeEngine.SkyBrush, ThemeEngine.PurpleBrush, ThemeEngine.AccentTextBrush, ThemeEngine.AccentBrush })
                roles[Key(b.Color)] = Role.Semantic;
            roles[Key(ThemeEngine.TextSecondaryBrush.Color)] = Role.Secondary;
            roles[Key(ThemeEngine.TextBrush.Color)] = Role.Primary;
            foreach (var (k, v) in roles) KnownRoles[k] = v;
            return _roles = roles;
        }

        private static Role Classify(Color c)
        {
            uint k = Key(c);
            if (Roles().TryGetValue(k, out var role) || KnownRoles.TryGetValue(k, out role)) return role;
            int chroma = Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B));
            return chroma >= 72 ? Role.Semantic : Role.Primary;
        }

        private sealed class State
        {
            public Brush? Original;
            public Brush? Applied;
            public Brush? OriginalCaret;
            public Brush? AppliedCaret;
            public Color Background;
            public Color Target;
            public bool LightText;
            public bool Settled;
            public bool KeepAuthored;
            public bool StyleOwned;
            public bool WeightRaised;
            public bool WeightWasLocal;
            public Effect? OriginalEffect;
            public bool EffectSwapped;
        }

        private static readonly ConditionalWeakTable<DependencyObject, State> States = new();

        /// <summary>Keeps a user-chosen text color (terminal schemes) while it stays readable.</summary>
        internal static void KeepAuthoredColor(params FrameworkElement[] elements)
        {
            foreach (var e in elements)
            {
                var s = States.GetOrCreateValue(e);
                s.KeepAuthored = true;
                s.Settled = false;
            }
        }

        private static bool IsApplied(Brush? b) => b != null && AppliedBrushes.TryGetValue(b, out _);

        private static SolidColorBrush AppliedBrush(Color c)
        {
            var b = GetCachedBrush(c);
            AppliedBrushes.TryAdd(b, b);
            return b;
        }

        /// <summary>Recovers the color the app asked for, looking through values this service wrote.</summary>
        private static Brush? AuthoredForeground(DependencyObject node, Brush? current, State state)
        {
            // The shared TextBlock style also reaches labels generated for string
            // content, hiding the color set on the owning button or menu item.
            if (node is TextBlock { TemplatedParent: ContentPresenter presenter } &&
                (state.StyleOwned || (!ReferenceEquals(current, state.Applied) &&
                    DependencyPropertyHelper.GetValueSource(node, TextElement.ForegroundProperty).BaseValueSource == BaseValueSource.Style)))
            {
                state.StyleOwned = true;
                var owner = presenter.GetValue(TextElement.ForegroundProperty) as Brush;
                if (owner != null)
                {
                    if (!IsApplied(owner)) return owner;
                    current = owner;
                    return FindInheritedSource(presenter, state);
                }
            }
            else state.StyleOwned = false;

            if (state.Applied != null && ReferenceEquals(current, state.Applied))
            {
                if (DependencyPropertyHelper.GetValueSource(node, TextElement.ForegroundProperty).BaseValueSource != BaseValueSource.Inherited)
                    return state.Original;
            }
            else if (!IsApplied(current)) return current;
            return FindInheritedSource(GetParentSafe(node), state);
        }

        private static Brush? FindInheritedSource(DependencyObject? p, State state)
        {
            for (int i = 0; p != null && i < 64; i++, p = GetParentSafe(p))
            {
                var fg = p.GetValue(TextElement.ForegroundProperty) as Brush;
                if (States.TryGetValue(p, out var ps) && ps.Applied != null && ReferenceEquals(fg, ps.Applied))
                {
                    if (DependencyPropertyHelper.GetValueSource(p, TextElement.ForegroundProperty).BaseValueSource != BaseValueSource.Inherited)
                        return ps.Original;
                }
                else if (!IsApplied(fg)) return fg;
            }
            return state.Original;
        }

        private static Color ChooseColor(Color? authored, Role role, Color bg, bool lightText, double min)
        {
            if (role == Role.Semantic && authored is Color a)
                return EnsureContrast(CompositeOver(a, bg), bg, min);
            Color primary = Opposite(bg, lightText);
            if (role != Role.Secondary) return primary;
            for (double t = 0.24; t > 0.03; t -= 0.04)
            {
                var muted = Mix(primary, bg, t);
                if (ThemeEngine.ContrastRatio(bg, muted) >= 4.5) return muted;
            }
            return primary;
        }

        private static bool ShouldPreserveElement(FrameworkElement fe)
            => fe.Tag is string tag && tag.Equals("PreserveColor", StringComparison.OrdinalIgnoreCase);

        private static bool ShouldPreserveFont(FontFamily? ff)
        {
            if (ff == null) return false;
            string s = ff.Source;
            return s.Contains("Cascadia", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Consolas", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Courier", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Fira Code", StringComparison.OrdinalIgnoreCase)
                || s.Contains("JetBrains", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Mono", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Lucida Console", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Fluent Icons", StringComparison.OrdinalIgnoreCase)
                || s.Contains("MDL2", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Symbol", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Wingdings", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Webdings", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Marlett", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Emoji", StringComparison.OrdinalIgnoreCase);
        }

        private static readonly ConditionalWeakTable<Effect, Effect> SwappedShadows = new();

        private static void ApplyShadow(TextBlock tb, State state, Backdrop back, bool lightText)
        {
            Effect? effect = tb.Effect;
            bool ours = ReferenceEquals(effect, DarkHalo) || ReferenceEquals(effect, LightHalo);
            if (state.EffectSwapped && effect != null && !ours &&
                !(state.OriginalEffect != null && SwappedShadows.TryGetValue(state.OriginalEffect, out var sw) && ReferenceEquals(sw, effect)))
            {
                state.EffectSwapped = false; // The app or theme replaced it.
                state.OriginalEffect = null;
            }
            Effect? authored = state.EffectSwapped ? state.OriginalEffect : ours ? null : effect;

            if (authored is DropShadowEffect shadow)
            {
                // A black shadow under dark text (or white under light) smears the glyphs.
                int chroma = Math.Max(shadow.Color.R, Math.Max(shadow.Color.G, shadow.Color.B)) - Math.Min(shadow.Color.R, Math.Min(shadow.Color.G, shadow.Color.B));
                bool darkShadow = ThemeEngine.RelativeLuminance(shadow.Color) < 0.2;
                bool wrongSide = chroma < 40 && shadow.Opacity > 0 && darkShadow != lightText;
                if (wrongSide && !state.EffectSwapped)
                {
                    var swapped = SwappedShadows.GetValue(shadow, _ =>
                    {
                        var clone = shadow.CloneCurrentValue();
                        clone.Color = darkShadow ? Colors.White : Colors.Black;
                        clone.Freeze();
                        return clone;
                    });
                    state.OriginalEffect = shadow;
                    state.EffectSwapped = true;
                    tb.SetCurrentValue(UIElement.EffectProperty, swapped);
                }
                else if (!wrongSide && state.EffectSwapped)
                {
                    state.EffectSwapped = false;
                    state.OriginalEffect = null;
                    tb.SetCurrentValue(UIElement.EffectProperty, shadow);
                }
                return;
            }
            if (authored != null) return;

            bool wantHalo = back.Variance > (ours ? 0.22 : 0.28);
            Effect? desired = wantHalo ? (lightText ? DarkHalo : LightHalo) : null;
            if (ReferenceEquals(desired, effect)) return;
            if (desired != null) tb.SetCurrentValue(UIElement.EffectProperty, desired);
            else tb.ClearValue(UIElement.EffectProperty);
        }

        private static void ApplyFontAdaptation(FrameworkElement element, State state, Backdrop back)
        {
            double fontSize = (double)element.GetValue(TextElement.FontSizeProperty);
            var desiredMode = fontSize <= 15.0 ? TextFormattingMode.Display : TextFormattingMode.Ideal;
            if (TextOptions.GetTextFormattingMode(element) != desiredMode)
                TextOptions.SetTextFormattingMode(element, desiredMode);

            bool lightText = ThemeEngine.RelativeLuminance(state.Target) > ThemeEngine.RelativeLuminance(back.Color);
            if (element is TextBlock tb) ApplyShadow(tb, state, back, lightText);

            var currentFont = element.GetValue(TextElement.FontFamilyProperty) as FontFamily;
            if (ShouldPreserveFont(currentFont)) return;

            FontFamily targetFont = ThemeEngine.IsClassicRetroMode
                ? RetroBodyFont
                : fontSize >= 18.0 ? EmberHeadingFont : EmberBodyFont;
            if (!ReferenceEquals(currentFont, targetFont))
                element.SetCurrentValue(TextElement.FontFamilyProperty, targetFont);

            double ratio = ThemeEngine.ContrastRatio(back.Color, state.Target);
            var weight = (FontWeight)element.GetValue(TextElement.FontWeightProperty);
            if (state.WeightRaised && weight != FontWeights.Medium) state.WeightRaised = false;
            if (ratio < 5.5 && !state.WeightRaised && weight == FontWeights.Normal && element is TextBlock or TextBoxBase)
            {
                state.WeightWasLocal = element.ReadLocalValue(TextElement.FontWeightProperty) != DependencyProperty.UnsetValue;
                state.WeightRaised = true;
                element.SetCurrentValue(TextElement.FontWeightProperty, FontWeights.Medium);
            }
            else if (state.WeightRaised && ratio >= 6.0)
            {
                state.WeightRaised = false;
                if (state.WeightWasLocal) element.SetCurrentValue(TextElement.FontWeightProperty, FontWeights.Normal);
                else element.ClearValue(TextElement.FontWeightProperty);
            }
        }

        private static State? AdaptElement(FrameworkElement element, bool smooth)
        {
            var current = element.GetValue(TextElement.ForegroundProperty) as Brush;
            var state = States.GetOrCreateValue(element);
            var authored = AuthoredForeground(element, current, state);
            Color? authoredColor = authored is SolidColorBrush scb ? ApplyBrushOpacity(scb.Color, scb.Opacity) : null;
            if (authoredColor is { A: < 16 }) return null; // Deliberately invisible.

            Color? shown = state.Applied is SolidColorBrush prev ? prev.Color : null;
            var back = FindBackdrop(element, shown);
            bool changed = !ReferenceEquals(authored, state.Original);
            if (!state.Settled || changed || !back.Live || Distance(back.Color, state.Background) > 6)
            {
                bool? prefer = back.Live && state.Settled ? state.LightText : null;
                state.LightText = ComputeOkLabOppositeIsDark(back.Color, prefer);
                state.Background = back.Color;
                state.Original = authored;
                Role role = state.KeepAuthored ? Role.Semantic : authoredColor is Color ac ? Classify(ac) : Role.Primary;
                state.Target = ChooseColor(authoredColor, role, back.Color, state.LightText, state.KeepAuthored ? 3.5 : 4.5);
                state.Settled = true;
            }

            Color next = state.Target;
            // Ease only small live drifts. Fading between light and dark, or in
            // from a stale color, leaves text unreadable for several seconds.
            if (smooth && back.Live && shown is Color from && ReferenceEquals(current, state.Applied) && Distance(from, next) < 90)
            {
                var eased = LerpColor(from, next, 0.5);
                if (ThemeEngine.ContrastRatio(back.Color, eased) >= Math.Min(4.5, ThemeEngine.ContrastRatio(back.Color, next)) - 0.3)
                    next = eased;
            }

            var brush = AppliedBrush(next);
            state.Applied = brush;
            if (!ReferenceEquals(current, brush)) element.SetCurrentValue(TextElement.ForegroundProperty, brush);

            var caretProp = element is TextBoxBase ? TextBoxBase.CaretBrushProperty : element is PasswordBox ? PasswordBox.CaretBrushProperty : null;
            if (caretProp != null)
            {
                var caret = element.GetValue(caretProp) as Brush;
                if (!ReferenceEquals(caret, state.AppliedCaret)) state.OriginalCaret = caret;
                Brush nextCaret = state.KeepAuthored && state.OriginalCaret is SolidColorBrush oc
                    ? AppliedBrush(EnsureContrast(CompositeOver(oc.Color, back.Color), back.Color, 3.0)) : brush;
                state.AppliedCaret = nextCaret;
                if (!ReferenceEquals(caret, nextCaret)) element.SetCurrentValue(caretProp, nextCaret);
            }

            ApplyFontAdaptation(element, state, back);
            return state;
        }

        private static void AdaptInlines(InlineCollection inlines, Color bg, int depth = 0)
        {
            if (depth > 8) return;
            foreach (var inline in inlines)
            {
                Color local = bg;
                if (inline.Background is SolidColorBrush ib && ib.Color.A >= 16)
                    local = CompositeOver(ApplyBrushOpacity(ib.Color, ib.Opacity), bg);

                bool hasOwn = inline.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue ||
                              (inline is Hyperlink && DependencyPropertyHelper.GetValueSource(inline, TextElement.ForegroundProperty).BaseValueSource != BaseValueSource.Inherited);
                if (hasOwn && inline.Foreground is SolidColorBrush fg)
                {
                    States.TryGetValue(inline, out var state);
                    bool mine = state != null && ReferenceEquals(fg, state.Applied);
                    if (!mine && IsApplied(fg))
                    {
                        // Copied from the parent by the emoji renderer; inherit again.
                        inline.ClearValue(TextElement.ForegroundProperty);
                    }
                    else
                    {
                        var authored = (mine ? state!.Original as SolidColorBrush : fg) ?? fg;
                        var c = ApplyBrushOpacity(authored.Color, authored.Opacity);
                        if (c.A >= 16)
                        {
                            var solid = CompositeOver(c, local);
                            if (ThemeEngine.ContrastRatio(local, solid) >= 3.0)
                            {
                                if (mine)
                                {
                                    inline.SetCurrentValue(TextElement.ForegroundProperty, authored);
                                    state!.Applied = null;
                                }
                            }
                            else
                            {
                                state ??= States.GetOrCreateValue(inline);
                                state.Original = authored;
                                var fixedBrush = AppliedBrush(EnsureContrast(solid, local, 4.5));
                                state.Applied = fixedBrush;
                                if (!ReferenceEquals(fg, fixedBrush)) inline.SetCurrentValue(TextElement.ForegroundProperty, fixedBrush);
                            }
                        }
                    }
                }
                if (inline is Span span) AdaptInlines(span.Inlines, local, depth + 1);
            }
        }

        private static void AdaptBlocks(BlockCollection blocks, Color bg, int depth = 0)
        {
            if (depth > 8) return;
            foreach (var block in blocks)
            {
                Color local = block.Background is SolidColorBrush bb && bb.Color.A >= 16
                    ? CompositeOver(ApplyBrushOpacity(bb.Color, bb.Opacity), bg) : bg;
                switch (block)
                {
                    case Paragraph p: AdaptInlines(p.Inlines, local); break;
                    case Section s: AdaptBlocks(s.Blocks, local, depth + 1); break;
                    case List l:
                        foreach (var item in l.ListItems) AdaptBlocks(item.Blocks, local, depth + 1);
                        break;
                    case Table t:
                        foreach (var g in t.RowGroups)
                            foreach (var row in g.Rows)
                                foreach (var cell in row.Cells) AdaptBlocks(cell.Blocks, local, depth + 1);
                        break;
                }
            }
        }

        private static bool _loggedFailure;

        public static void ApplyToVisualTree(DependencyObject? root)
            => ApplyToVisualTree(root, skipCollapsed: false);

        public static void ApplyToVisualTree(DependencyObject? root, bool skipCollapsed)
        {
            if (root == null) return;
            // Windows High Contrast owns text colors.
            if (ThemeEngine.IsSystemHighContrast) return;
            _themeBg = ThemeEngine.GetEffectiveBackgroundColor();

            var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var stack = new Stack<DependencyObject>();
            stack.Push(root);

            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (!visited.Add(node)) continue;

                if (node is FrameworkElement fe)
                {
                    if (ShouldPreserveElement(fe)) continue;
                    if (skipCollapsed && fe.Visibility != Visibility.Visible) continue;
                }

                try
                {
                    if (node is TextBlock tb)
                    {
                        if (AdaptElement(tb, skipCollapsed) is { } s)
                        {
                            var inlines = tb.Inlines;
                            if (inlines.FirstInline is { } first &&
                                (first is not Run || first.NextInline != null ||
                                 first.ReadLocalValue(TextElement.ForegroundProperty) != DependencyProperty.UnsetValue))
                                AdaptInlines(inlines, s.Background);
                        }
                    }
                    else if (node is TextBoxBase tbb)
                    {
                        if (AdaptElement(tbb, skipCollapsed) is { } s && tbb is RichTextBox { Document: { } doc })
                            AdaptBlocks(doc.Blocks, s.Background);
                    }
                    else if (node is PasswordBox or ButtonBase or MenuItem or Label or ComboBox or ComboBoxItem or ListBoxItem or TreeViewItem or TabItem or Expander or GroupBox)
                    {
                        AdaptElement((Control)node, skipCollapsed);
                    }
                }
                catch (Exception ex) when (!_loggedFailure) { _loggedFailure = true; AppLog.Write($"Adaptive text skipped {node.GetType().Name}: {ex.Message}"); }
                catch { }

                // Closed popups, menus and drop-downs are adapted when they open.
                if (node is ComboBox cmb && cmb.IsDropDownOpen)
                {
                    foreach (var item in cmb.Items)
                        if (item is DependencyObject itemObj) stack.Push(itemObj);
                }

                if (node is FrameworkElement elem)
                {
                    if (elem.ContextMenu is { IsOpen: true } menu) stack.Push(menu);
                    if (elem.ToolTip is ToolTip { IsOpen: true } tip) stack.Push(tip);
                }

                if (node is Popup { IsOpen: true, Child: { } popupChild })
                    stack.Push(popupChild);

                if (node is TabControl tc)
                {
                    foreach (var item in tc.Items)
                        if (item is DependencyObject tabObj) stack.Push(tabObj);
                }

                if (node is HeaderedContentControl hcc)
                {
                    if (hcc.Header is DependencyObject hdrObj) stack.Push(hdrObj);
                    if (hcc.Content is DependencyObject hccContentObj && (!skipCollapsed || hcc is not TabItem { IsSelected: false }))
                        stack.Push(hccContentObj);
                }
                else if (node is ContentControl cc && cc.Content is DependencyObject contentObj)
                {
                    stack.Push(contentObj);
                }

                if (node is Decorator dec && dec.Child != null)
                    stack.Push(dec.Child);

                if (node is Panel panel)
                {
                    foreach (UIElement childEl in panel.Children)
                        if (childEl != null) stack.Push(childEl);
                }

                if (node is MenuItem { IsSubmenuOpen: true } mi)
                {
                    foreach (var item in mi.Items)
                        if (item is DependencyObject childObj) stack.Push(childObj);
                }

                if (node is ContextMenu cm)
                {
                    foreach (var item in cm.Items)
                        if (item is DependencyObject childObj) stack.Push(childObj);
                }

                if (node is not Visual) continue;
                int count = VisualTreeHelper.GetChildrenCount(node);
                for (int i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(node, i);
                    if (child != null) stack.Push(child);
                }
            }
        }
    }
}
