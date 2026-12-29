using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
        private const int SampleW = 64;
        private const int SampleH = 36;
        private const byte OpaqueAlphaThreshold = 235;
        private static readonly object _sampleLock = new();
        private static System.Drawing.Bitmap? _fullBmp;
        private static System.Drawing.Bitmap? _smallBmp;
        private static byte[]? _smallBytes;
        private static Color[,]? _screenSample;
        private static Color[,]? _screenSampleBack;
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
                        BrushCache.Clear();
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
                            lock (_sampleLock)
                            {
                                try { _fullBmp?.Dispose(); } catch { }
                                try { _smallBmp?.Dispose(); } catch { }
                                _fullBmp = null;
                                _smallBmp = null;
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

                lock (_sampleLock)
                {
                    if (_fullBmp == null || _fullBmp.Width != bounds.Width || _fullBmp.Height != bounds.Height)
                    {
                        try { _fullBmp?.Dispose(); } catch { }
                        _fullBmp = new System.Drawing.Bitmap(bounds.Width, bounds.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    }
                    _smallBmp ??= new System.Drawing.Bitmap(SampleW, SampleH, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    _smallBytes ??= new byte[SampleW * SampleH * 4];

                    using (var fg = System.Drawing.Graphics.FromImage(_fullBmp))
                    {
                        fg.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, _fullBmp.Size, System.Drawing.CopyPixelOperation.SourceCopy);
                    }
                    using (var g = System.Drawing.Graphics.FromImage(_smallBmp))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                        g.DrawImage(_fullBmp, 0, 0, SampleW, SampleH);
                    }

                    var rect = new System.Drawing.Rectangle(0, 0, SampleW, SampleH);
                    var data = _smallBmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    int stride;
                    try
                    {
                        stride = Math.Abs(data.Stride);
                        int byteCount = stride * SampleH;
                        if (_smallBytes.Length != byteCount) _smallBytes = new byte[byteCount];
                        Marshal.Copy(data.Scan0, _smallBytes, 0, byteCount);
                    }
                    finally
                    {
                        _smallBmp.UnlockBits(data);
                    }

                    // Write into a separate back buffer so UI-thread readers never see a torn frame.
                    var backGrid = _screenSampleBack ?? new Color[SampleW, SampleH];
                    if (ReferenceEquals(backGrid, _screenSample))
                        backGrid = new Color[SampleW, SampleH];
                    for (int y = 0; y < SampleH; y++)
                    {
                        int row = y * stride;
                        for (int x = 0; x < SampleW; x++)
                        {
                            int idx = row + x * 4;
                            backGrid[x, y] = Color.FromRgb(_smallBytes[idx + 2], _smallBytes[idx + 1], _smallBytes[idx]);
                        }
                    }
                    _screenSampleBack = _screenSample;
                    _screenSample = backGrid;
                    _sampleBounds = bounds;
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

        private static (Color Avg, double Variance) SampleBackdropBehind(DependencyObject element)
        {
            Color fallback = ThemeEngine.GetEffectiveBackgroundColor();
            Color[,]? grid;
            System.Drawing.Rectangle bounds;
            lock (_sampleLock)
            {
                grid = _screenSample;
                bounds = _sampleBounds;
            }
            if (grid == null || bounds.Width <= 0 || bounds.Height <= 0) return (fallback, 0.0);

            try
            {
                if (element is Visual v && PresentationSource.FromVisual(v) != null && element is FrameworkElement fe)
                {
                    var pt = v.PointToScreen(new Point(fe.ActualWidth * 0.5, fe.ActualHeight * 0.5));
                    double nx = Math.Clamp((pt.X - bounds.Left) / bounds.Width, 0.0, 0.9999);
                    double ny = Math.Clamp((pt.Y - bounds.Top) / bounds.Height, 0.0, 0.9999);
                    int cx = (int)(nx * SampleW);
                    int cy = (int)(ny * SampleH);

                    // 3x3 neighborhood average + luminance spread to prevent shimmer & detect busy backdrops.
                    double rSum = 0, gSum = 0, bSum = 0;
                    double minLum = 1.0, maxLum = 0.0;
                    int count = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int sy = Math.Clamp(cy + dy, 0, SampleH - 1);
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int sx = Math.Clamp(cx + dx, 0, SampleW - 1);
                            var c = grid[sx, sy];
                            rSum += c.R; gSum += c.G; bSum += c.B;
                            double lum = ThemeEngine.RelativeLuminance(c);
                            if (lum < minLum) minLum = lum;
                            if (lum > maxLum) maxLum = lum;
                            count++;
                        }
                    }
                    var avg = Color.FromRgb(
                        (byte)Math.Clamp((int)Math.Round(rSum / count), 0, 255),
                        (byte)Math.Clamp((int)Math.Round(gSum / count), 0, 255),
                        (byte)Math.Clamp((int)Math.Round(bSum / count), 0, 255));
                    return (avg, maxLum - minLum);
                }
            }
            catch { }
            return (fallback, 0.0);
        }

        private static void RefreshVisibleWindowsRealtime()
        {
            if (_shuttingDown) return;
            var app = Application.Current;
            if (app == null) return;
            bool anyActive = false;
            foreach (Window win in app.Windows)
            {
                if (!win.IsVisible || win.WindowState == WindowState.Minimized) continue;
                anyActive = true;
                try { ApplyToVisualTree(win, skipCollapsed: true); } catch { }
            }
            if (anyActive)
                _ = System.Threading.Tasks.Task.Run(UpdateScreenSampleIfStale);
        }

        public static void RefreshAllOpenWindows()
        {
            if (_shuttingDown) return;
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(() =>
            {
                foreach (Window win in app.Windows)
                {
                    try { ApplyToVisualTree(win, skipCollapsed: false); } catch { }
                }
            });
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

        private static Color ComputeOkLabOpposite(Color bg)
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
            bool isDarkBg = ThemeEngine.RelativeLuminance(bg) <= 0.179;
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

            return ThemeEngine.ContrastRatio(bg, cand) >= 4.5
                ? cand
                : ThemeEngine.SubtractFromBackground(bg, 4.5);
        }

        public static Color GetComplementaryTextColor(Color localBg)
            => ComputeOkLabOpposite(localBg);

        private static Color LerpColor(Color cur, Color target, double t)
        {
            int dr = Math.Abs(cur.R - target.R);
            int dg = Math.Abs(cur.G - target.G);
            int db = Math.Abs(cur.B - target.B);
            if (dr <= 3 && dg <= 3 && db <= 3) return target;
            return Color.FromRgb(
                (byte)Math.Clamp((int)Math.Round(cur.R + (target.R - cur.R) * t), 0, 255),
                (byte)Math.Clamp((int)Math.Round(cur.G + (target.G - cur.G) * t), 0, 255),
                (byte)Math.Clamp((int)Math.Round(cur.B + (target.B - cur.B) * t), 0, 255));
        }

        private static Color ApplyBrushOpacity(Color c, double opacity)
        {
            if (opacity >= 0.999) return c;
            byte a = (byte)Math.Clamp((int)Math.Round(c.A * Math.Clamp(opacity, 0.0, 1.0)), 0, 255);
            return Color.FromArgb(a, c.R, c.G, c.B);
        }

        private static Color? ExtractBrushColorAt(Brush? brush, DependencyObject owner, DependencyObject target)
        {
            if (brush == null) return null;
            if (brush is SolidColorBrush scb) return ApplyBrushOpacity(scb.Color, scb.Opacity);
            if (brush is LinearGradientBrush lgb && lgb.GradientStops.Count > 0)
            {
                double t = 0.5;
                try
                {
                    if (owner is FrameworkElement ownerFe && target is FrameworkElement targetFe &&
                        ownerFe.ActualWidth > 0 && ownerFe.ActualHeight > 0 &&
                        PresentationSource.FromVisual(ownerFe) != null && PresentationSource.FromVisual(targetFe) != null)
                    {
                        var rel = targetFe.TranslatePoint(new Point(targetFe.ActualWidth * 0.5, targetFe.ActualHeight * 0.5), ownerFe);
                        double rx = lgb.MappingMode == BrushMappingMode.Absolute ? rel.X : Math.Clamp(rel.X / ownerFe.ActualWidth, 0.0, 1.0);
                        double ry = lgb.MappingMode == BrushMappingMode.Absolute ? rel.Y : Math.Clamp(rel.Y / ownerFe.ActualHeight, 0.0, 1.0);
                        double dx = lgb.EndPoint.X - lgb.StartPoint.X;
                        double dy = lgb.EndPoint.Y - lgb.StartPoint.Y;
                        double denom = dx * dx + dy * dy;
                        if (denom > 0.0001)
                            t = Math.Clamp(((rx - lgb.StartPoint.X) * dx + (ry - lgb.StartPoint.Y) * dy) / denom, 0.0, 1.0);
                    }
                }
                catch { }
                return ApplyBrushOpacity(SampleGradientStops(lgb.GradientStops, t), lgb.Opacity);
            }
            if (brush is GradientBrush gb && gb.GradientStops.Count > 0)
                return ApplyBrushOpacity(SampleGradientStops(gb.GradientStops, 0.5), gb.Opacity);
            if (brush is DrawingBrush)
                return ApplyBrushOpacity(ThemeEngine.GetEffectiveBackgroundColor(), brush.Opacity);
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

        private static Color CompositeOver(Color top, Color bottom)
        {
            double alpha = top.A / 255.0;
            return Color.FromRgb(
                (byte)Math.Clamp((int)Math.Round(top.R * alpha + bottom.R * (1.0 - alpha)), 0, 255),
                (byte)Math.Clamp((int)Math.Round(top.G * alpha + bottom.G * (1.0 - alpha)), 0, 255),
                (byte)Math.Clamp((int)Math.Round(top.B * alpha + bottom.B * (1.0 - alpha)), 0, 255));
        }

        public static Color GetEffectiveLocalBackground(DependencyObject element)
            => GetEffectiveLocalBackgroundWithVariance(element).Color;

        private static (Color Color, double Variance) GetEffectiveLocalBackgroundWithVariance(DependencyObject element)
        {
            var layers = new List<Color>(4);
            DependencyObject? current = element;
            int guard = 0;
            while (current != null && guard++ < 48)
            {
                // Ignore inherited theme-default white Background on CheckBox/RadioButton whose
                // custom ControlTemplate draws only a toggle/bullet and never fills behind the label.
                Brush? bg = current switch
                {
                    CheckBox or RadioButton => current.ReadLocalValue(Control.BackgroundProperty) != DependencyProperty.UnsetValue
                        ? ((Control)current).Background
                        : null,
                    Control c => c.Background,
                    Panel p => p.Background,
                    Border b => b.Background,
                    _ => null
                };
                Color? col = ExtractBrushColorAt(bg, current, element);
                // If a Button/TabItem/MenuItem has a transparent own Background, check its template root Border.
                if ((!col.HasValue || col.Value.A < 16) && current is ButtonBase or TabItem or MenuItem)
                {
                    try
                    {
                        if (VisualTreeHelper.GetChildrenCount(current) > 0 &&
                            VisualTreeHelper.GetChild(current, 0) is Border templateBorder)
                        {
                            col = ExtractBrushColorAt(templateBorder.Background, templateBorder, element);
                        }
                    }
                    catch { }
                }
                if (col.HasValue && col.Value.A >= 16)
                {
                    layers.Add(col.Value);
                    if (col.Value.A >= OpaqueAlphaThreshold) break;
                }
                current = GetParentSafe(current);
            }

            if (layers.Count > 0 && layers[^1].A >= OpaqueAlphaThreshold)
            {
                Color result = ThemeEngine.GetEffectiveBackgroundColor();
                for (int i = layers.Count - 1; i >= 0; i--)
                    result = CompositeOver(layers[i], result);
                return (result, 0.0);
            }

            // CopyFromScreen already includes translucent window layers composited on screen,
            // so avoid double-compositing our own semi-transparent backgrounds on top of it.
            var (screenColor, variance) = SampleBackdropBehind(element);
            return (screenColor, variance);
        }

        private static DependencyObject? GetParentSafe(DependencyObject node)
        {
            try
            {
                var vp = VisualTreeHelper.GetParent(node);
                if (vp != null) return vp;
            }
            catch { }
            try { return LogicalTreeHelper.GetParent(node); }
            catch { return null; }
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
                || s.Contains("Fluent Icons", StringComparison.OrdinalIgnoreCase)
                || s.Contains("MDL2", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Symbol", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Wingdings", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Webdings", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Marlett", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Emoji", StringComparison.OrdinalIgnoreCase);
        }

        private static void ApplyFontAdaptation(DependencyObject element, FontFamily? currentFont, double fontSize, Color localBg, Color fg, double variance)
        {
            var desiredMode = fontSize <= 15.0 ? TextFormattingMode.Display : TextFormattingMode.Ideal;
            if (TextOptions.GetTextFormattingMode(element) != desiredMode)
                TextOptions.SetTextFormattingMode(element, desiredMode);
            if (element is TextBlock tbHalo)
            {
                bool hasCustomEffect = tbHalo.Effect != null && !ReferenceEquals(tbHalo.Effect, DarkHalo) && !ReferenceEquals(tbHalo.Effect, LightHalo);
                if (!hasCustomEffect)
                {
                    Effect? desired = variance > 0.28
                        ? (ThemeEngine.RelativeLuminance(fg) > 0.5 ? DarkHalo : LightHalo)
                        : null;
                    if (desired != null && !ReferenceEquals(tbHalo.Effect, desired))
                        tbHalo.SetCurrentValue(UIElement.EffectProperty, desired);
                    else if (desired == null && tbHalo.Effect != null)
                        tbHalo.ClearValue(UIElement.EffectProperty);
                }
            }

            if (ShouldPreserveFont(currentFont)) return;

            FontFamily targetFont = ThemeEngine.IsClassicRetroMode
                ? RetroBodyFont
                : fontSize >= 18.0 ? EmberHeadingFont : EmberBodyFont;
            if (!ReferenceEquals(currentFont, targetFont))
            {
                if (element is TextBlock tbFont)
                    tbFont.SetCurrentValue(TextBlock.FontFamilyProperty, targetFont);
                else if (element is Control ctrlFont)
                    ctrlFont.SetCurrentValue(Control.FontFamilyProperty, targetFont);
            }

            // Evaluate against the settled complementary target color, not a mid-lerp color,
            // so transient animation frames never permanently thicken font weights.
            Color settledFg = GetComplementaryTextColor(localBg);
            double ratio = ThemeEngine.ContrastRatio(localBg, settledFg);
            if (ratio < 5.5)
            {
                if (element is TextBlock tb && tb.FontWeight == FontWeights.Normal)
                    tb.SetCurrentValue(TextBlock.FontWeightProperty, FontWeights.Medium);
                else if (element is Control ctrl && ctrl.FontWeight == FontWeights.Normal)
                    ctrl.SetCurrentValue(Control.FontWeightProperty, FontWeights.Medium);
            }
        }

        private static SolidColorBrush PickSmoothedOppositeBrush(Color localBg, Brush? currentFg, bool smooth)
        {
            Color target = GetComplementaryTextColor(localBg);
            if (smooth && currentFg is SolidColorBrush scb && scb.Color.A >= 220)
                target = LerpColor(scb.Color, target, 0.45);
            return GetCachedBrush(target);
        }

        private static void ApplyToFlowDocument(System.Windows.Documents.FlowDocument doc, Color localBg, SolidColorBrush nextFg, bool skipCollapsed)
        {
            foreach (var block in doc.Blocks)
            {
                if (block is not System.Windows.Documents.Paragraph p) continue;
                foreach (var inline in p.Inlines)
                {
                    if (inline is System.Windows.Documents.Run run)
                    {
                        ApplyToInlineRun(run, localBg, nextFg, skipCollapsed);
                    }
                    else if (inline is System.Windows.Documents.Span span)
                    {
                        foreach (var sub in span.Inlines)
                        {
                            if (sub is System.Windows.Documents.Run subRun)
                                ApplyToInlineRun(subRun, localBg, nextFg, skipCollapsed);
                        }
                    }
                }
            }
        }

        private static void ApplyToInlineRun(System.Windows.Documents.Run run, Color localBg, SolidColorBrush nextFg, bool skipCollapsed)
        {
            if (run.ReadLocalValue(System.Windows.Documents.TextElement.ForegroundProperty) != DependencyProperty.UnsetValue &&
                run.Foreground is SolidColorBrush runScb)
            {
                var effectiveRunColor = CompositeOver(ApplyBrushOpacity(runScb.Color, runScb.Opacity), localBg);
                if (ThemeEngine.ContrastRatio(localBg, effectiveRunColor) >= 3.0)
                    return;
            }
            var runFg = PickSmoothedOppositeBrush(localBg, run.Foreground, skipCollapsed);
            if (!ReferenceEquals(run.Foreground, runFg))
                run.SetCurrentValue(System.Windows.Documents.TextElement.ForegroundProperty, runFg);
        }

        public static void ApplyToVisualTree(DependencyObject? root)
            => ApplyToVisualTree(root, skipCollapsed: false);

        public static void ApplyToVisualTree(DependencyObject? root, bool skipCollapsed)
        {
            if (root == null) return;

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

                if (node is TextBlock tb)
                {
                    var (localBg, variance) = GetEffectiveLocalBackgroundWithVariance(tb);
                    var nextFg = PickSmoothedOppositeBrush(localBg, tb.Foreground, skipCollapsed);
                    if (!ReferenceEquals(tb.Foreground, nextFg))
                        tb.SetCurrentValue(TextBlock.ForegroundProperty, nextFg);
                    foreach (var inline in tb.Inlines)
                    {
                        if (inline is System.Windows.Documents.Run run)
                        {
                            // Preserve intentional semantic foreground colors unless their composited contrast fails readability.
                            if (run.ReadLocalValue(System.Windows.Documents.TextElement.ForegroundProperty) != DependencyProperty.UnsetValue &&
                                run.Foreground is SolidColorBrush runScb)
                            {
                                var effectiveRunColor = CompositeOver(ApplyBrushOpacity(runScb.Color, runScb.Opacity), localBg);
                                if (ThemeEngine.ContrastRatio(localBg, effectiveRunColor) >= 3.0)
                                    continue;
                            }
                            var runFg = PickSmoothedOppositeBrush(localBg, run.Foreground, skipCollapsed);
                            if (!ReferenceEquals(run.Foreground, runFg))
                                run.SetCurrentValue(System.Windows.Documents.TextElement.ForegroundProperty, runFg);
                        }
                    }
                    ApplyFontAdaptation(tb, tb.FontFamily, tb.FontSize, localBg, nextFg.Color, variance);
                }
                else if (node is TextBoxBase tbb)
                {
                    var (localBg, variance) = GetEffectiveLocalBackgroundWithVariance(tbb);
                    var nextFg = PickSmoothedOppositeBrush(localBg, tbb.Foreground, skipCollapsed);
                    if (!ReferenceEquals(tbb.Foreground, nextFg))
                        tbb.SetCurrentValue(Control.ForegroundProperty, nextFg);
                    if (tbb is TextBox box && !ReferenceEquals(box.CaretBrush, nextFg))
                        box.SetCurrentValue(TextBoxBase.CaretBrushProperty, nextFg);
                    else if (tbb is RichTextBox rtb && rtb.Document != null)
                        ApplyToFlowDocument(rtb.Document, localBg, nextFg, skipCollapsed);
                    ApplyFontAdaptation(tbb, tbb.FontFamily, tbb.FontSize, localBg, nextFg.Color, variance);
                }
                else if (node is PasswordBox pb)
                {
                    var (localBg, variance) = GetEffectiveLocalBackgroundWithVariance(pb);
                    var nextFg = PickSmoothedOppositeBrush(localBg, pb.Foreground, skipCollapsed);
                    if (!ReferenceEquals(pb.Foreground, nextFg))
                        pb.SetCurrentValue(Control.ForegroundProperty, nextFg);
                    if (!ReferenceEquals(pb.CaretBrush, nextFg))
                        pb.SetCurrentValue(PasswordBox.CaretBrushProperty, nextFg);
                    ApplyFontAdaptation(pb, pb.FontFamily, pb.FontSize, localBg, nextFg.Color, variance);
                }
                else if (node is ButtonBase or MenuItem or Label or ComboBox or ComboBoxItem or ListBoxItem or TreeViewItem or TabItem or Expander or GroupBox)
                {
                    var ctrl = (Control)node;
                    var (localBg, variance) = GetEffectiveLocalBackgroundWithVariance(ctrl);
                    var nextFg = PickSmoothedOppositeBrush(localBg, ctrl.Foreground, skipCollapsed);
                    if (!ReferenceEquals(ctrl.Foreground, nextFg))
                        ctrl.SetCurrentValue(Control.ForegroundProperty, nextFg);
                    ApplyFontAdaptation(ctrl, ctrl.FontFamily, ctrl.FontSize, localBg, nextFg.Color, variance);
                }

                if (node is ComboBox cmb)
                {
                    foreach (var item in cmb.Items)
                        if (item is DependencyObject itemObj) stack.Push(itemObj);
                }

                if (node is FrameworkElement elem)
                {
                    if (elem.ContextMenu != null && (!skipCollapsed || elem.ContextMenu.IsOpen))
                        stack.Push(elem.ContextMenu);
                    if (elem.ToolTip is DependencyObject ttObj && (!skipCollapsed || (ttObj is ToolTip tt && tt.IsOpen)))
                        stack.Push(ttObj);
                }

                if (node is Popup popup && popup.Child != null && (!skipCollapsed || popup.IsOpen))
                    stack.Push(popup.Child);

                if (node is TabControl tc)
                {
                    foreach (var item in tc.Items)
                        if (item is DependencyObject tabObj) stack.Push(tabObj);
                }

                if (node is HeaderedContentControl hcc)
                {
                    if (hcc.Header is DependencyObject hdrObj) stack.Push(hdrObj);
                    if (hcc.Content is DependencyObject hccContentObj) stack.Push(hccContentObj);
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

                if (node is MenuItem mi)
                {
                    foreach (var item in mi.Items)
                        if (item is DependencyObject childObj) stack.Push(childObj);
                }

                if (node is ContextMenu cm)
                {
                    foreach (var item in cm.Items)
                        if (item is DependencyObject childObj) stack.Push(childObj);
                }

                int count = 0;
                try { count = VisualTreeHelper.GetChildrenCount(node); } catch { }
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        var child = VisualTreeHelper.GetChild(node, i);
                        if (child != null) stack.Push(child);
                    }
                    catch { }
                }
            }
        }
    }
}
