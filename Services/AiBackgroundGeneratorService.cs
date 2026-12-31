using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GrouvyaDesktop.Services
{
    public static class AiBackgroundGeneratorService
    {
        private static Brush? _cachedPastelBrush;
        private static double _cachedPastelOpacity = -1;
        private static bool _cachedPastelAnimated;
        private static Brush? _cachedAiBrush;
        private static string _cachedAiKey = "";
        private static int _generationNonce = 1;
        private static readonly List<Animatable> _pastelAnimatables = new();
        private static readonly List<Animatable> _aiAnimatables = new();
        private static readonly List<DrawingGroup> _aiOpacityTargets = new();
        private static readonly List<(TranslateTransform Transform, double Strength)> _parallaxTargets = new();
        private static BitmapSource? _cachedGrainTexture;
        private static DateTime _lastFullscreenCheck = DateTime.MinValue;
        private static bool _lastFullscreenState = false;
        private static double _cpuActivityFactor = 1.0;

        // Global mouse parallax & auto-cycle favorites timers
        private static DispatcherTimer? _parallaxTimer;
        private static DispatcherTimer? _autoCycleTimer;
        private static DateTime _lastAutoCycleUtc = DateTime.UtcNow;
        private static int _autoCycleIndex = 0;

        private static readonly DependencyProperty CrossFadeGenerationProperty =
            DependencyProperty.RegisterAttached("CrossFadeGeneration", typeof(int), typeof(AiBackgroundGeneratorService), new PropertyMetadata(0));

        private static int CrossFadeGeneration(Border target) => (int)target.GetValue(CrossFadeGenerationProperty);
        private static void SetCrossFadeGeneration(Border target, int generation) => target.SetValue(CrossFadeGenerationProperty, generation);

        public static event Action? FavoriteAutoCycled;
        public static Color? LastAiBaseColor { get; private set; }
        public static readonly Color PastelEffectiveBg = Color.FromRgb(255, 224, 214);

        public static readonly string[] StylePresets =
        {
            "Ember Mesh",
            "Ember Sparks",
            "Aurora",
            "Bokeh",
            "Constellation",
            "Topo Lines",
            "Liquid Silk",
            "Iridescent Glass",
            "Light Streaks",
            "Geometric",
            "Calm Waves"
        };

        public static readonly string[] OverlayPresets =
        {
            "None",
            "Ember Sparks",
            "Constellation",
            "Bokeh",
            "Topo Lines",
            "Light Streaks",
            "Calm Waves"
        };

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDesktopWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        private const uint MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        private static int GetTargetFrameRate()
        {
            try
            {
                int cap = ConfigService.Current.AiAbstractBgFpsCap;
                if (cap == 15 || cap == 30 || cap == 60) return cap;
            }
            catch { }
            return GpuAccelerationService.TargetFrameRate;
        }

        /// <summary>Updates optional CPU-reactive speed multiplier (0.0 = idle, 1.0 = full load).</summary>
        public static void SetCpuActivity(double cpuLoad01)
        {
            cpuLoad01 = Math.Clamp(cpuLoad01, 0.0, 1.0);
            _cpuActivityFactor += (0.85 + cpuLoad01 * 0.55 - _cpuActivityFactor) * 0.4; // 0.85x calm idle -> 1.40x under load
            double ratio = ConfigService.Current.AiAbstractBgReactiveCpu ? _cpuActivityFactor : 1.0;
            if (Math.Abs(ratio - _appliedSpeedRatio) < 0.03 && (ratio != 1.0 || _appliedSpeedRatio == 1.0)) return;
            _appliedSpeedRatio = ratio;
            foreach (var clock in _aiClocks)
            {
                try { clock.Controller?.SpeedRatio = ratio; } catch { }
            }
        }

        private static readonly List<AnimationClock> _aiClocks = new();
        private static double _appliedSpeedRatio = 1.0;

        // Live brushes use controllable clocks so CPU-reactive speed changes without restarting them.
        private static void StartAnimation(Animatable target, DependencyProperty property, AnimationTimeline animation, bool cache)
        {
            if (!cache) { target.BeginAnimation(property, animation); return; }
            var clock = animation.CreateClock();
            if (_appliedSpeedRatio != 1.0) clock.Controller?.SpeedRatio = _appliedSpeedRatio;
            target.ApplyAnimationClock(property, clock);
            _aiClocks.Add(clock);
        }

        public static void EnsureBackgroundTimers()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;

            if (_parallaxTimer == null)
            {
                _parallaxTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(33) // ~30 Hz lightweight poll
                };
                _parallaxTimer.Tick += (_, _) =>
                {
                    try
                    {
                        var cfg = ConfigService.Current;
                        if (!cfg.EnableAiAbstractBg || !cfg.AiAbstractBgGlobalParallax || _parallaxTargets.Count == 0 || !ShouldAnimate())
                            return;
                        if (GetCursorPos(out POINT pt))
                        {
                            int left = GetSystemMetrics(76);
                            int top = GetSystemMetrics(77);
                            double sw = Math.Max(1.0, GetSystemMetrics(78));
                            double sh = Math.Max(1.0, GetSystemMetrics(79));
                            double nx = ((pt.X - left) / sw) * 2.0 - 1.0;
                            double ny = ((pt.Y - top) / sh) * 2.0 - 1.0;
                            SetParallaxOffset(nx, ny);
                        }
                    }
                    catch { }
                };
                _parallaxTimer.Start();
            }

            if (_autoCycleTimer == null)
            {
                _autoCycleTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
                {
                    Interval = TimeSpan.FromSeconds(30)
                };
                _autoCycleTimer.Tick += (_, _) =>
                {
                    try
                    {
                        var cfg = ConfigService.Current;
                        int mins = cfg.AiAbstractBgAutoCycleMinutes;
                        var favs = cfg.AiAbstractBgFavorites;
                        if (!cfg.EnableAiAbstractBg || mins <= 0 || favs == null || favs.Count < 2)
                            return;
                        if ((DateTime.UtcNow - _lastAutoCycleUtc).TotalMinutes < mins)
                            return;
                        _lastAutoCycleUtc = DateTime.UtcNow;
                        int current = favs.FindIndex(f =>
                            string.Equals(f.Style, cfg.AiAbstractBgStyle, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(f.Prompt ?? "", cfg.AiAbstractBgPrompt ?? "", StringComparison.Ordinal) &&
                            f.Seed == cfg.AiAbstractBgSeed);
                        _autoCycleIndex = ((current >= 0 ? current : _autoCycleIndex) + 1) % favs.Count;
                        var next = favs[_autoCycleIndex];
                        cfg.AiAbstractBgStyle = next.Style;
                        cfg.AiAbstractBgPrompt = next.Prompt;
                        cfg.AiAbstractBgSeed = next.Seed;
                        ConfigService.Save();
                        InvalidateCache();
                        ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
                        FavoriteAutoCycled?.Invoke();
                    }
                    catch { }
                };
                _autoCycleTimer.Start();
            }
        }

        /// <summary>Smooth opacity cross-fade helper when swapping preview or surface brushes.</summary>
        public static void ApplyWithCrossFade(Border target, Brush newBrush, int durationMs = 340)
        {
            if (target == null) return;
            if (!MotionSettings.AnimationsEnabled || target.Background == null || target.Child != null)
            {
                target.BeginAnimation(UIElement.OpacityProperty, null);
                target.Opacity = 1;
                target.Background = newBrush;
                return;
            }
            int generation = CrossFadeGeneration(target) + 1;
            SetCrossFadeGeneration(target, generation);
            var fadeOut = new DoubleAnimation(1.0, 0.25, TimeSpan.FromMilliseconds(durationMs * 0.4))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseIn }
            };
            fadeOut.Completed += (_, _) =>
            {
                if (CrossFadeGeneration(target) != generation) return;
                target.Background = newBrush;
                var fadeIn = new DoubleAnimation(0.25, 1.0, TimeSpan.FromMilliseconds(durationMs * 0.6))
                {
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut }
                };
                fadeIn.Completed += (_, _) =>
                {
                    if (CrossFadeGeneration(target) != generation) return;
                    target.BeginAnimation(UIElement.OpacityProperty, null);
                    target.Opacity = 1;
                };
                target.BeginAnimation(UIElement.OpacityProperty, fadeIn);
            };
            target.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }

        private static bool IsFullscreenAppActive()
        {
            var now = DateTime.UtcNow;
            if ((now - _lastFullscreenCheck).TotalSeconds < 2.0)
                return _lastFullscreenState;
            _lastFullscreenCheck = now;

            try
            {
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero || fg == GetDesktopWindow() || fg == GetShellWindow())
                {
                    _lastFullscreenState = false;
                    return false;
                }
                if (!GetWindowRect(fg, out RECT wr))
                {
                    _lastFullscreenState = false;
                    return false;
                }
                IntPtr mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (!GetMonitorInfo(mon, ref mi))
                {
                    _lastFullscreenState = false;
                    return false;
                }
                int ww = wr.Right - wr.Left;
                int wh = wr.Bottom - wr.Top;
                int mw = mi.rcMonitor.Right - mi.rcMonitor.Left;
                int mh = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                _lastFullscreenState = ww >= mw && wh >= mh && mw > 0 && mh > 0;
            }
            catch
            {
                _lastFullscreenState = false;
            }
            return _lastFullscreenState;
        }

        private static bool ShouldAnimate()
        {
            if (!MotionSettings.AnimationsEnabled) return false;
            try
            {
                var ps = System.Windows.Forms.SystemInformation.PowerStatus;
                bool onBattery = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline;
                if (onBattery && ps.BatteryLifePercent > 0f && ps.BatteryLifePercent <= 0.20f)
                    return false; // Auto-pause on low battery
            }
            catch { }

            try
            {
                if (ConfigService.Current.AiAbstractBgPauseFullscreen && IsFullscreenAppActive())
                    return false; // Auto-pause when a fullscreen app or game is active
            }
            catch { }

            return true;
        }

        private static void ClearAnimatables(List<Animatable> list)
        {
            foreach (var a in list)
            {
                try
                {
                    if (a is TranslateTransform t)
                    {
                        t.BeginAnimation(TranslateTransform.XProperty, null);
                        t.BeginAnimation(TranslateTransform.YProperty, null);
                    }
                    else if (a is RotateTransform r)
                    {
                        r.BeginAnimation(RotateTransform.AngleProperty, null);
                    }
                    else if (a is ScaleTransform s)
                    {
                        s.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                        s.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    }
                }
                catch { }
            }
            list.Clear();
        }

        private static void ClearOpacityTargets(List<DrawingGroup> list)
        {
            foreach (var dg in list)
            {
                try { dg.BeginAnimation(DrawingGroup.OpacityProperty, null); } catch { }
            }
            list.Clear();
        }

        public static void InvalidateCache()
        {
            ClearAnimatables(_aiAnimatables);
            ClearOpacityTargets(_aiOpacityTargets);
            _aiClocks.Clear();
            _parallaxTargets.Clear();
            ClearAnimatables(_pastelAnimatables);
            _cachedAiBrush = null;
            _cachedAiKey = "";
            _cachedPastelBrush = null;
            _generationNonce++;
        }

        /// <summary>Subtle mouse parallax offset for near particles &amp; ambient orbs. Normalized inputs in [-1, 1].</summary>
        public static void SetParallaxOffset(double normX, double normY)
        {
            if (!MotionSettings.AnimationsEnabled) return;
            normX = Math.Clamp(normX, -1.0, 1.0);
            normY = Math.Clamp(normY, -1.0, 1.0);
            foreach (var (t, strength) in _parallaxTargets)
            {
                try
                {
                    t.X = normX * strength;
                    t.Y = normY * strength;
                }
                catch { }
            }
        }

        private static BitmapSource GetGrainTexture()
        {
            if (_cachedGrainTexture != null) return _cachedGrainTexture;
            const int size = 128;
            var pixels = new byte[size * size * 4];
            var rng = new Random(1984);
            for (int i = 0; i < size * size; i++)
            {
                byte v = (byte)rng.Next(0, 256);
                int idx = i * 4;
                pixels[idx + 0] = v;
                pixels[idx + 1] = v;
                pixels[idx + 2] = v;
                pixels[idx + 3] = 255;
            }
            var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
            bmp.Freeze();
            _cachedGrainTexture = bmp;
            return bmp;
        }

        public static Brush GetPastelStripesBrush(double opacityFactor)
        {
            bool animate = ShouldAnimate();
            if (_cachedPastelBrush != null &&
                Math.Abs(_cachedPastelOpacity - opacityFactor) < 0.01 &&
                _cachedPastelAnimated == animate)
                return _cachedPastelBrush;

            ClearAnimatables(_pastelAnimatables);
            _cachedPastelOpacity = opacityFactor;
            _cachedPastelAnimated = animate;

            var group = new DrawingGroup();
            string[] pastelHexes = { "#FFB3BA", "#FFDFBA", "#FFFFBA", "#BAFFC9", "#BAE1FF", "#E2CFEA", "#FFB3BA" };
            double stripeH = 100.0 / (pastelHexes.Length - 1);

            byte alpha = (byte)Math.Clamp(opacityFactor * 255, 40, 245);
            group.Children.Add(new GeometryDrawing(
                FrozenBrush(Color.FromArgb(alpha, 255, 226, 232)),
                null,
                FrozenRect(new Rect(0, 0, 200, 100))));

            for (int i = 0; i < pastelHexes.Length - 1; i++)
            {
                var c1 = (Color)ColorConverter.ConvertFromString(pastelHexes[i]);
                var c2 = (Color)ColorConverter.ConvertFromString(pastelHexes[i + 1]);
                c1.A = alpha;
                c2.A = alpha;

                var grad = new LinearGradientBrush(c1, c2, new Point(0, 0), new Point(1, 0));
                grad.Freeze();
                double y = i * stripeH;
                group.Children.Add(new GeometryDrawing(grad, null, FrozenRect(new Rect(0, y, 200, stripeH + 2), 6, 6)));
            }

            var shimmer = new LinearGradientBrush(
                Color.FromArgb(30, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255),
                new Point(0, 0), new Point(1, 1));
            shimmer.Freeze();
            group.Children.Add(new GeometryDrawing(shimmer, null, FrozenRect(new Rect(0, 0, 200, 100))));

            var translate = new TranslateTransform(0, 0);
            if (animate)
            {
                var animX = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(14))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                };
                Timeline.SetDesiredFrameRate(animX, GetTargetFrameRate());
                translate.BeginAnimation(TranslateTransform.XProperty, animX);
                _pastelAnimatables.Add(translate);
            }

            var db = new DrawingBrush(group)
            {
                Viewport = new Rect(0, 0, 1, 1),
                ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                TileMode = TileMode.Tile,
                Stretch = Stretch.Fill,
                RelativeTransform = translate
            };
            GpuAccelerationService.ConfigureBrushCaching(db);

            _cachedPastelBrush = db;
            return db;
        }

        public static Brush GetAiAbstractBrush(string prompt, double opacityFactor)
        {
            EnsureBackgroundTimers();
            var cfg = ConfigService.Current;
            return BuildAbstractBrush(
                prompt,
                cfg.AiAbstractBgStyle,
                cfg.AiAbstractBgOverlayStyle,
                cfg.AiAbstractBgOverlayMix,
                cfg.AiAbstractBgSpeed,
                cfg.AiAbstractBgDensity,
                cfg.AiAbstractBgIntensity,
                cfg.AiAbstractBgSoftness,
                cfg.AiAbstractBgSeed,
                cfg.AiAbstractBgMatchTheme,
                cfg.AiAbstractBgGrain,
                cfg.AiAbstractBgTimeOfDay,
                cfg.AiAbstractBgCustomColors,
                opacityFactor,
                ThemeEngine.IsLightTheme,
                cache: true);
        }

        public static Brush CreatePreviewBrush(
            string prompt,
            string style,
            double speed,
            double density,
            double intensity,
            double softness,
            int seed,
            bool matchTheme,
            bool grain,
            bool timeOfDay)
        {
            var cfg = ConfigService.Current;
            return BuildAbstractBrush(
                prompt, style, cfg.AiAbstractBgOverlayStyle, cfg.AiAbstractBgOverlayMix,
                speed, density, intensity, softness, seed,
                matchTheme, grain, timeOfDay, cfg.AiAbstractBgCustomColors,
                0.96, ThemeEngine.IsLightTheme, cache: false);
        }

        public static Brush CreatePreviewBrush(string prompt, string style, double speed, double density, double intensity, int seed)
        {
            var cfg = ConfigService.Current;
            return CreatePreviewBrush(
                prompt, style, speed, density, intensity,
                cfg.AiAbstractBgSoftness, seed, cfg.AiAbstractBgMatchTheme, cfg.AiAbstractBgGrain, cfg.AiAbstractBgTimeOfDay);
        }

        private static Brush BuildAbstractBrush(
            string prompt,
            string style,
            string overlayStyle,
            double overlayMix,
            double speed,
            double density,
            double intensity,
            double softness,
            int seed,
            bool matchTheme,
            bool grain,
            bool timeOfDay,
            List<string>? customColors,
            double opacityFactor,
            bool isLightTheme,
            bool cache)
        {
            bool animate = ShouldAnimate();
            speed = Math.Clamp(speed <= 0 ? 1.0 : speed, 0.25, 2.0);
            density = Math.Clamp(density <= 0 ? 1.0 : density, 0.4, 1.8);
            intensity = Math.Clamp(intensity <= 0 ? 0.85 : intensity, 0.2, 1.0);
            softness = Math.Clamp(softness, 0.0, 1.0);
            overlayMix = Math.Clamp(overlayMix <= 0 ? 0.35 : overlayMix, 0.1, 0.9);
            string resolvedStyle = ResolveStyle(style, prompt);
            string resolvedOverlay = string.IsNullOrWhiteSpace(overlayStyle) ? "None" : overlayStyle;
            string themeKey = matchTheme ? $"{ThemeEngine.CurrentTheme}:{ThemeEngine.AccentHex}" : "custom";
            string customKey = (customColors != null && customColors.Count > 0) ? string.Join(",", customColors) : "";
            int hourBucket = timeOfDay ? DateTime.Now.Hour / 3 : -1;
            int fpsCap = GetTargetFrameRate();
            string key = $"{prompt}|{resolvedStyle}|{resolvedOverlay}|{overlayMix:F2}|{speed:F2}|{density:F2}|{intensity:F2}|{softness:F2}|{seed}|{themeKey}|{customKey}|{(grain ? 1 : 0)}|{hourBucket}|{fpsCap}|{opacityFactor:F2}|{(isLightTheme ? 1 : 0)}|{(animate ? 1 : 0)}";

            if (cache && _cachedAiBrush != null && _cachedAiKey == key)
                return _cachedAiBrush;

            if (cache)
            {
                ClearAnimatables(_aiAnimatables);
                ClearOpacityTargets(_aiOpacityTargets);
                _aiClocks.Clear();
                _parallaxTargets.Clear();
            }

            var rng = new Random(HashCode.Combine(prompt ?? "ember", resolvedStyle, seed));
            string p = (prompt ?? "").ToLowerInvariant();
            double effectiveOpacity = Math.Clamp(opacityFactor * intensity, 0.18, 0.98);
            byte alpha = (byte)Math.Clamp(effectiveOpacity * 255, 55, 245);

            double moodSpeed = p.Contains("calm") || p.Contains("slow") ? 0.65
                             : p.Contains("fast") || p.Contains("energetic") ? 1.45
                             : 1.0;
            double cpuMult = !cache && ConfigService.Current.AiAbstractBgReactiveCpu ? _cpuActivityFactor : 1.0;
            double totalSpeed = speed * moodSpeed * cpuMult;

            bool forceLight = !matchTheme && (p.Contains("pastel") || p.Contains("light") || p.Contains("day") || p.Contains("cloud"));
            bool forceDark = !matchTheme && (p.Contains("night") || p.Contains("dark") || p.Contains("galaxy") || p.Contains("space") || p.Contains("cyber"));
            bool lightMode = forceLight || (!forceDark && isLightTheme);

            var (baseCol, palette) = (customColors != null && customColors.Count >= 2)
                ? BuildCustomPalette(customColors, lightMode, alpha)
                : matchTheme
                    ? BuildThemeSyncedPalette(alpha)
                    : BuildHarmoniousPalette(p, resolvedStyle, lightMode, alpha, rng);

            if (timeOfDay)
            {
                (baseCol, palette) = ApplyTimeOfDayTint(baseCol, palette, DateTime.Now.Hour, lightMode);
            }

            if (cache) LastAiBaseColor = Color.FromRgb(baseCol.R, baseCol.G, baseCol.B);

            const double W = 200.0;
            const double H = 100.0;
            var rootGroup = new DrawingGroup();
            rootGroup.Children.Add(new GeometryDrawing(FrozenBrush(baseCol), null, FrozenRect(new Rect(0, 0, W, H))));

            // 1. Ambient breathing mesh gradient orbs
            AddMeshOrbsLayer(rootGroup, palette, rng, totalSpeed, intensity, softness, lightMode, animate, cache, W, H);

            // 2. Primary focal style layer
            RenderStyleLayer(rootGroup, resolvedStyle, palette, rng, totalSpeed, density, softness, lightMode, animate, cache, W, H);

            // 3. Optional secondary overlay layer (dual-layer scene composition)
            if (!resolvedOverlay.Equals("None", StringComparison.OrdinalIgnoreCase) &&
                !resolvedOverlay.Equals(resolvedStyle, StringComparison.OrdinalIgnoreCase))
            {
                var overlayGroup = new DrawingGroup { Opacity = overlayMix };
                RenderStyleLayer(overlayGroup, resolvedOverlay, palette, rng, totalSpeed * 0.78, density * 0.65, softness, lightMode, animate, cache, W, H);
                rootGroup.Children.Add(overlayGroup);
            }

            // 4. Adaptive readability vignette guard based on sampled palette luminance
            double avgLum = 0;
            for (int i = 0; i < palette.Length; i++)
                avgLum += (0.2126 * palette[i].R + 0.7152 * palette[i].G + 0.0722 * palette[i].B) / 255.0;
            avgLum = palette.Length > 0 ? avgLum / palette.Length : 0.5;
            double guardBoost = !lightMode && avgLum > 0.62 ? (avgLum - 0.62) * 85.0 : 0.0;

            var scrimCenter = lightMode ? Color.FromArgb(0, 247, 246, 243) : Color.FromArgb(0, 25, 27, 30);
            byte edgeAlpha = (byte)Math.Clamp((lightMode ? 92 + softness * 22 : 112 + softness * 28) + guardBoost, 70, 175);
            var scrimEdge = lightMode ? Color.FromArgb(edgeAlpha, 235, 236, 235) : Color.FromArgb(edgeAlpha, 14, 16, 18);
            var vignette = new RadialGradientBrush(scrimCenter, scrimEdge)
            {
                RadiusX = 0.78,
                RadiusY = 0.88,
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.5, 0.5)
            };
            vignette.Freeze();
            rootGroup.Children.Add(new GeometryDrawing(vignette, null, FrozenRect(new Rect(0, 0, W, H))));

            // 5. Optional anti-banding monochrome film grain
            if (grain)
            {
                var noiseBrush = new ImageBrush(GetGrainTexture())
                {
                    TileMode = TileMode.Tile,
                    Viewport = new Rect(0, 0, 32, 32),
                    ViewportUnits = BrushMappingMode.Absolute,
                    Opacity = lightMode ? 0.025 : 0.036
                };
                noiseBrush.Freeze();
                rootGroup.Children.Add(new GeometryDrawing(noiseBrush, null, FrozenRect(new Rect(0, 0, W, H))));
            }

            rootGroup.ClipGeometry = FrozenRect(new Rect(0, 0, W, H));

            var db = new DrawingBrush(rootGroup)
            {
                Viewport = new Rect(0, 0, 1, 1),
                ViewportUnits = BrushMappingMode.RelativeToBoundingBox,
                TileMode = TileMode.None,
                Stretch = Stretch.UniformToFill,
                AlignmentX = AlignmentX.Center,
                AlignmentY = AlignmentY.Center
            };
            GpuAccelerationService.ConfigureBrushCaching(db);

            if (cache)
            {
                _cachedAiBrush = db;
                _cachedAiKey = key;
            }
            return db;
        }

        private static void RenderStyleLayer(
            DrawingGroup target, string style, Color[] palette, Random rng, double totalSpeed, double density, double softness, bool lightMode, bool animate, bool cache, double W, double H)
        {
            switch (style)
            {
                case "Ember Sparks":
                    AddEmberSparksLayer(target, palette, rng, totalSpeed, density, softness, lightMode, animate, cache, W, H);
                    AddBokehLayer(target, palette, rng, totalSpeed * 0.45, density * 0.45, softness, lightMode, animate, cache, W, H);
                    break;

                case "Aurora":
                    AddAuroraCurtainsLayer(target, palette, rng, totalSpeed, density, softness, lightMode, animate, cache, W, H);
                    AddDepthParticlesLayer(target, palette, rng, totalSpeed, density * 0.7, softness, animate, cache, W, H);
                    break;

                case "Bokeh":
                    AddBokehLayer(target, palette, rng, totalSpeed, density, softness, lightMode, animate, cache, W, H);
                    AddDepthParticlesLayer(target, palette, rng, totalSpeed * 0.7, density * 0.6, softness, animate, cache, W, H);
                    break;

                case "Constellation":
                    AddConstellationLayer(target, palette, rng, totalSpeed, density, softness, lightMode, animate, cache, W, H);
                    break;

                case "Topo Lines":
                    AddTopoLinesLayer(target, palette, rng, totalSpeed, density, softness, lightMode, animate, cache, W, H);
                    AddDepthParticlesLayer(target, palette, rng, totalSpeed * 0.45, density * 0.4, softness, animate, cache, W, H);
                    break;

                case "Liquid Silk":
                    AddLiquidSilkLayer(target, palette, rng, totalSpeed, density, softness, lightMode, animate, cache, W, H);
                    AddBokehLayer(target, palette, rng, totalSpeed * 0.4, density * 0.35, softness, lightMode, animate, cache, W, H);
                    break;

                case "Iridescent Glass":
                    AddIridescentGlassLayer(target, palette, rng, totalSpeed, density, softness, lightMode, animate, cache, W, H);
                    break;

                case "Light Streaks":
                    AddLightStreaksLayer(target, palette, rng, totalSpeed, density, softness, lightMode, animate, cache, W, H);
                    break;

                case "Geometric":
                    AddGeometricLayer(target, palette, rng, totalSpeed, density, softness, animate, cache, W, H);
                    AddDepthParticlesLayer(target, palette, rng, totalSpeed * 0.85, density * 0.65, softness, animate, cache, W, H);
                    break;

                case "Calm Waves":
                    AddWaveRibbonsLayer(target, palette, rng, totalSpeed * 0.75, density, softness, lightMode, animate, cache, W, H);
                    AddDepthParticlesLayer(target, palette, rng, totalSpeed * 0.5, density * 0.45, softness, animate, cache, W, H);
                    break;

                default: // "Ember Mesh"
                    AddWaveRibbonsLayer(target, palette, rng, totalSpeed * 0.6, density * 0.7, softness, lightMode, animate, cache, W, H);
                    AddBokehLayer(target, palette, rng, totalSpeed * 0.55, density * 0.5, softness, lightMode, animate, cache, W, H);
                    AddDepthParticlesLayer(target, palette, rng, totalSpeed * 0.8, density * 0.75, softness, animate, cache, W, H);
                    break;
            }
        }

        private static string ResolveStyle(string? style, string? prompt)
        {
            if (!string.IsNullOrWhiteSpace(style) && !style.Equals("Auto", StringComparison.OrdinalIgnoreCase))
                return style;

            string p = (prompt ?? "").ToLowerInvariant();
            if (p.Contains("prism") || p.Contains("iridescent") || p.Contains("rainbow")) return "Iridescent Glass";
            if (p.Contains("streak") || p.Contains("rain") || p.Contains("meteor")) return "Light Streaks";
            if (p.Contains("spark") || p.Contains("ash") || p.Contains("firefly") || p.Contains("hearth")) return "Ember Sparks";
            if (p.Contains("topo") || p.Contains("contour") || p.Contains("map")) return "Topo Lines";
            if (p.Contains("silk") || p.Contains("liquid") || p.Contains("caustic") || p.Contains("glass")) return "Liquid Silk";
            if (p.Contains("aurora") || p.Contains("northern")) return "Aurora";
            if (p.Contains("bokeh") || p.Contains("blur") || p.Contains("dream")) return "Bokeh";
            if (p.Contains("star") || p.Contains("constellation") || p.Contains("galaxy") || p.Contains("space")) return "Constellation";
            if (p.Contains("geo") || p.Contains("polygon") || p.Contains("cyber") || p.Contains("retro")) return "Geometric";
            if (p.Contains("wave") || p.Contains("ocean") || p.Contains("calm") || p.Contains("minimal")) return "Calm Waves";
            return "Ember Mesh";
        }

        private static SolidColorBrush FrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static RectangleGeometry FrozenRect(Rect r, double rx = 0, double ry = 0)
        {
            var g = new RectangleGeometry(r, rx, ry);
            g.Freeze();
            return g;
        }

        private static EllipseGeometry FrozenEllipse(Point center, double rx, double ry)
        {
            var g = new EllipseGeometry(center, rx, ry);
            g.Freeze();
            return g;
        }

        private static Color ParseSafeHex(string? hex, Color fallback, byte alpha = 255)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    var c = (Color)ColorConverter.ConvertFromString(hex);
                    c.A = alpha;
                    return c;
                }
            }
            catch { }
            fallback.A = alpha;
            return fallback;
        }

        private static (Color BaseCol, Color[] Palette) BuildCustomPalette(List<string> hexes, bool lightMode, byte alpha)
        {
            var cols = new List<Color>();
            foreach (var h in hexes)
                cols.Add(ParseSafeHex(h, Color.FromRgb(255, 173, 117), alpha));
            if (cols.Count == 1) cols.Add(cols[0]);
            var expanded = new List<Color>(cols);
            for (int i = 0; i < cols.Count; i++)
                expanded.Add(BlendColor(cols[i], cols[(i + 1) % cols.Count], 0.5, alpha));
            Color baseCol = lightMode
                ? BlendColor(cols[0], Color.FromRgb(245, 244, 240), 0.90, alpha)
                : BlendColor(cols[0], Color.FromRgb(18, 20, 24), 0.88, alpha);
            return (baseCol, expanded.ToArray());
        }

        private static (Color BaseCol, Color[] Palette) BuildThemeSyncedPalette(byte alpha)
        {
            var pal = ThemeEngine.GetPalette();
            var bg = ParseSafeHex(pal.Bg, Color.FromRgb(25, 27, 30), alpha);
            var accent = ParseSafeHex(ThemeEngine.AccentHex, Color.FromRgb(255, 173, 117), alpha);
            var success = ParseSafeHex(pal.Success, Color.FromRgb(136, 221, 193), alpha);
            var warning = ParseSafeHex(pal.Warning, Color.FromRgb(255, 173, 117), alpha);
            var danger = ParseSafeHex(pal.Danger, Color.FromRgb(255, 147, 143), alpha);
            var blend1 = BlendColor(accent, success, 0.45, alpha);
            var blend2 = BlendColor(accent, danger, 0.35, alpha);
            return (bg, new[] { accent, success, warning, blend1, danger, blend2 });
        }

        private static (Color BaseCol, Color[] Palette) ApplyTimeOfDayTint(Color baseCol, Color[] palette, int hour, bool lightMode)
        {
            Color tint;
            double amount;
            if (hour >= 5 && hour <= 8)
            {
                tint = Color.FromRgb(255, 195, 150);
                amount = lightMode ? 0.14 : 0.12;
            }
            else if (hour >= 9 && hour <= 16)
            {
                tint = Color.FromRgb(185, 220, 245);
                amount = lightMode ? 0.08 : 0.07;
            }
            else if (hour >= 17 && hour <= 20)
            {
                tint = Color.FromRgb(215, 145, 185);
                amount = lightMode ? 0.14 : 0.15;
            }
            else
            {
                tint = Color.FromRgb(22, 28, 48);
                amount = lightMode ? 0.10 : 0.18;
            }

            var newBase = BlendColor(baseCol, tint, amount * 0.65, baseCol.A);
            var newPal = new Color[palette.Length];
            for (int i = 0; i < palette.Length; i++)
                newPal[i] = BlendColor(palette[i], tint, amount * 0.55, palette[i].A);
            return (newBase, newPal);
        }

        private static Color BlendColor(Color a, Color b, double t, byte alpha)
        {
            t = Math.Clamp(t, 0.0, 1.0);
            return Color.FromArgb(
                alpha,
                (byte)Math.Round(a.R + (b.R - a.R) * t),
                (byte)Math.Round(a.G + (b.G - a.G) * t),
                (byte)Math.Round(a.B + (b.B - a.B) * t));
        }

        private static (Color BaseCol, Color[] Palette) BuildHarmoniousPalette(string p, string style, bool lightMode, byte alpha, Random rng)
        {
            Color Hex(string h, byte a = 255)
            {
                var c = (Color)ColorConverter.ConvertFromString(h);
                c.A = a;
                return c;
            }

            string[] emberDark = { "#FFAD75", "#88DDC1", "#9EC8E1", "#CAB7F4", "#FF938F", "#E3C980" };
            string[] emberLight = { "#E08B55", "#3EA488", "#5E96B8", "#957CC9", "#DC6D69", "#C9A554" };

            if (p.Contains("ember") || string.IsNullOrWhiteSpace(p))
            {
                var src = lightMode ? emberLight : emberDark;
                var pal = new Color[src.Length];
                for (int i = 0; i < src.Length; i++) pal[i] = Hex(src[i], alpha);
                Color baseCol = lightMode ? Color.FromArgb(alpha, 245, 243, 238) : Color.FromArgb(alpha, 23, 25, 29);
                return (baseCol, pal);
            }

            string[]? chosen = null;
            Color? customBase = null;

            if (p.Contains("aurora") || p.Contains("northern"))
            {
                chosen = lightMode
                    ? new[] { "#3EA488", "#4E92B8", "#7E67B8", "#52AD92", "#69B5C2" }
                    : new[] { "#88DDC1", "#65B2D6", "#B19CE8", "#4FD1B2", "#7ED6DF" };
                customBase = lightMode ? Color.FromArgb(alpha, 234, 244, 243) : Color.FromArgb(alpha, 14, 22, 30);
            }
            else if (p.Contains("cyber") || p.Contains("neon"))
            {
                chosen = lightMode
                    ? new[] { "#C94E8A", "#4A7FD1", "#8C52C9", "#289E8E", "#DE764E" }
                    : new[] { "#FF6BAC", "#6BA8FF", "#C388FF", "#58E8D0", "#FFAD75" };
                customBase = lightMode ? Color.FromArgb(alpha, 242, 240, 248) : Color.FromArgb(alpha, 16, 14, 28);
            }
            else if (p.Contains("sunset") || p.Contains("fire") || p.Contains("lava") || p.Contains("warm") || p.Contains("gold"))
            {
                chosen = lightMode
                    ? new[] { "#D96A4E", "#E0974A", "#C95273", "#D6B054", "#B86675" }
                    : new[] { "#FF938F", "#FFAD75", "#FF7AA2", "#F2CE74", "#E5989B" };
                customBase = lightMode ? Color.FromArgb(alpha, 249, 241, 236) : Color.FromArgb(alpha, 28, 18, 22);
            }
            else if (p.Contains("ocean") || p.Contains("ice") || p.Contains("water") || p.Contains("sky") || p.Contains("blue"))
            {
                chosen = lightMode
                    ? new[] { "#3F7EA6", "#4BA3A3", "#5C6BC0", "#699EB8", "#4B86B4" }
                    : new[] { "#9EC8E1", "#88DDC1", "#89BBFC", "#7EB6D9", "#B4E1FF" };
                customBase = lightMode ? Color.FromArgb(alpha, 235, 243, 249) : Color.FromArgb(alpha, 13, 23, 34);
            }
            else if (p.Contains("forest") || p.Contains("emerald") || p.Contains("green") || p.Contains("nature"))
            {
                chosen = lightMode
                    ? new[] { "#3D8C6E", "#5A9B5A", "#4A918C", "#8EA651", "#689F7F" }
                    : new[] { "#88DDC1", "#78C98A", "#68BFAF", "#B8D678", "#9AE0B8" };
                customBase = lightMode ? Color.FromArgb(alpha, 238, 245, 239) : Color.FromArgb(alpha, 14, 24, 20);
            }
            else if (p.Contains("mono") || p.Contains("minimal"))
            {
                chosen = lightMode
                    ? new[] { "#6B747C", "#879099", "#525D64", "#9AA3AB", "#77828C" }
                    : new[] { "#8D969E", "#B6B8B8", "#6B7278", "#FAF7EF", "#7D8790" };
                customBase = lightMode ? Color.FromArgb(alpha, 243, 243, 242) : Color.FromArgb(alpha, 22, 24, 27);
            }
            else if (p.Contains("pastel") || p.Contains("soft") || p.Contains("dream"))
            {
                chosen = new[] { "#FFB3BA", "#FFDFBA", "#BAFFC9", "#BAE1FF", "#E2CFEA" };
                customBase = lightMode ? Color.FromArgb(alpha, 249, 245, 248) : Color.FromArgb(alpha, 32, 28, 38);
            }

            if (chosen != null && customBase.HasValue)
            {
                var pal = new Color[chosen.Length];
                for (int i = 0; i < chosen.Length; i++) pal[i] = Hex(chosen[i], alpha);
                return (customBase.Value, pal);
            }

            double baseHue = rng.NextDouble() * 360.0;
            double[] offsets = { 0, 24, -24, 150, 180, 42 };
            var harmony = new Color[offsets.Length];
            for (int i = 0; i < offsets.Length; i++)
            {
                double h = (baseHue + offsets[i] + 360.0) % 360.0;
                double s = lightMode ? 0.42 + rng.NextDouble() * 0.22 : 0.48 + rng.NextDouble() * 0.28;
                double v = lightMode ? 0.72 + rng.NextDouble() * 0.16 : 0.80 + rng.NextDouble() * 0.18;
                harmony[i] = HsvToColor(h, s, v, alpha);
            }
            Color bCol = lightMode
                ? HsvToColor(baseHue, 0.08, 0.96, alpha)
                : HsvToColor(baseHue, 0.26, 0.12, alpha);
            return (bCol, harmony);
        }

        private static void AddMeshOrbsLayer(
            DrawingGroup root, Color[] palette, Random rng, double speed, double intensity, double softness, bool lightMode, bool animate, bool cache, double W, double H)
        {
            var parallaxContainer = new DrawingGroup();
            var parallaxTrans = new TranslateTransform();
            parallaxContainer.Transform = parallaxTrans;
            if (cache) _parallaxTargets.Add((parallaxTrans, 4.5));

            int fps = GetTargetFrameRate();
            int count = 4;
            double radiusBoost = 1.0 + softness * 0.45;
            for (int i = 0; i < count; i++)
            {
                Color c = palette[i % palette.Length];
                byte peakAlpha = (byte)Math.Clamp((lightMode ? 78 : 96) * intensity * (1.0 - softness * 0.18), 22, 130);
                var brush = new RadialGradientBrush(
                    Color.FromArgb(peakAlpha, c.R, c.G, c.B),
                    Color.FromArgb(0, c.R, c.G, c.B));
                brush.Freeze();

                double cx = 25 + (i * 48) + rng.Next(-14, 14);
                double cy = 22 + ((i % 2) * 52) + rng.Next(-12, 12);
                double rx = rng.Next(48, 86) * radiusBoost;
                double ry = rng.Next(36, 62) * radiusBoost;

                var grp = new DrawingGroup();
                grp.Children.Add(new GeometryDrawing(brush, null, FrozenEllipse(new Point(cx, cy), rx, ry)));

                var tg = new TransformGroup();
                var scale = new ScaleTransform(1, 1, cx, cy);
                var trans = new TranslateTransform();
                tg.Children.Add(scale);
                tg.Children.Add(trans);

                if (animate)
                {
                    var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
                    double durX = rng.Next(11, 19) / speed;
                    double durY = rng.Next(9, 16) / speed;
                    double durS = rng.Next(8, 14) / speed;
                    double durO = rng.Next(7, 13) / speed;

                    var ax = new DoubleAnimation(-14, 14, TimeSpan.FromSeconds(durX)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease };
                    var ay = new DoubleAnimation(-9, 9, TimeSpan.FromSeconds(durY)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease };
                    var asc = new DoubleAnimation(0.92, 1.14, TimeSpan.FromSeconds(durS)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease };
                    var ao = new DoubleAnimation(0.76, 1.0, TimeSpan.FromSeconds(durO)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease };

                    Timeline.SetDesiredFrameRate(ax, fps);
                    Timeline.SetDesiredFrameRate(ay, fps);
                    Timeline.SetDesiredFrameRate(asc, fps);
                    Timeline.SetDesiredFrameRate(ao, fps);

                    StartAnimation(trans, TranslateTransform.XProperty, ax, cache);
                    StartAnimation(trans, TranslateTransform.YProperty, ay, cache);
                    StartAnimation(scale, ScaleTransform.ScaleXProperty, asc, cache);
                    StartAnimation(scale, ScaleTransform.ScaleYProperty, asc, cache);
                    StartAnimation(grp, DrawingGroup.OpacityProperty, ao, cache);

                    if (cache)
                    {
                        _aiAnimatables.Add(trans);
                        _aiAnimatables.Add(scale);
                        _aiOpacityTargets.Add(grp);
                    }
                }
                grp.Transform = tg;
                parallaxContainer.Children.Add(grp);
            }
            root.Children.Add(parallaxContainer);
        }

        private static void AddIridescentGlassLayer(
            DrawingGroup root, Color[] palette, Random rng, double speed, double density, double softness, bool lightMode, bool animate, bool cache, double W, double H)
        {
            var layer = new DrawingGroup();
            int count = Math.Max(3, (int)Math.Round(5 * density));
            for (int i = 0; i < count; i++)
            {
                Color c1 = palette[i % palette.Length];
                Color c2 = palette[(i + 1) % palette.Length];
                Color c3 = palette[(i + 3) % palette.Length];
                byte a = (byte)(lightMode ? 52 : 68);
                var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
                grad.GradientStops.Add(new GradientStop(Color.FromArgb(0, c1.R, c1.G, c1.B), 0.0));
                grad.GradientStops.Add(new GradientStop(Color.FromArgb(a, c1.R, c1.G, c1.B), 0.30));
                grad.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(a * 0.9), c2.R, c2.G, c2.B), 0.55));
                grad.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(a * 0.7), c3.R, c3.G, c3.B), 0.78));
                grad.GradientStops.Add(new GradientStop(Color.FromArgb(0, c3.R, c3.G, c3.B), 1.0));
                grad.Freeze();

                double x = rng.Next(-10, (int)W);
                double bandW = rng.Next(26, 48) * (1.0 + softness * 0.4);
                var pen = new Pen(grad, bandW) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
                pen.Freeze();
                var line = new LineGeometry(new Point(x - 35, -10), new Point(x + 45, H + 10));
                line.Freeze();
                layer.Children.Add(new GeometryDrawing(null, pen, line));
            }
            AttachSeamlessHorizontalLoop(root, layer, W, 24.0 / speed, moveRight: true, bobAmplitude: 2.0, animate, cache);
        }

        private static void AddLightStreaksLayer(
            DrawingGroup root, Color[] palette, Random rng, double speed, double density, double softness, bool lightMode, bool animate, bool cache, double W, double H)
        {
            var layer = new DrawingGroup();
            int count = Math.Max(8, (int)Math.Round(16 * density));
            for (int i = 0; i < count; i++)
            {
                Color c = palette[i % palette.Length];
                double x = rng.NextDouble() * W;
                double y = rng.NextDouble() * H;
                double len = rng.Next(18, 40) * (1.0 + softness * 0.3);
                double thickness = 0.65 + rng.NextDouble() * 1.15 + softness * 0.4;
                byte a = (byte)rng.Next(lightMode ? 45 : 55, lightMode ? 110 : 145);

                var grad = new LinearGradientBrush(
                    Color.FromArgb(0, c.R, c.G, c.B),
                    Color.FromArgb(a, c.R, c.G, c.B),
                    new Point(0, 0), new Point(1, 1));
                grad.Freeze();
                var pen = new Pen(grad, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                pen.Freeze();
                var line = new LineGeometry(new Point(x, y), new Point(x - len * 0.55, y + len));
                line.Freeze();
                layer.Children.Add(new GeometryDrawing(null, pen, line));
            }
            AttachSeamlessVerticalLoop(root, layer, H, 10.0 / speed, swayAmplitude: 3.0, downward: true, animate, cache);
        }

        private static void AddEmberSparksLayer(
            DrawingGroup root, Color[] palette, Random rng, double speed, double density, double softness, bool lightMode, bool animate, bool cache, double W, double H)
        {
            int fps = GetTargetFrameRate();
            var layer = new DrawingGroup();
            int count = Math.Max(14, (int)Math.Round(26 * density));
            for (int i = 0; i < count; i++)
            {
                Color c = palette[i % Math.Min(3, palette.Length)];
                double cx = rng.NextDouble() * W;
                double cy = rng.NextDouble() * H;
                double r = (0.9 + rng.NextDouble() * 1.9) * (1.0 + softness * 0.65);

                var halo = new RadialGradientBrush(
                    Color.FromArgb((byte)(lightMode ? 75 : 120), c.R, c.G, c.B),
                    Color.FromArgb(0, c.R, c.G, c.B));
                halo.Freeze();
                layer.Children.Add(new GeometryDrawing(halo, null, FrozenEllipse(new Point(cx, cy), r * 3.4, r * 3.4)));

                byte coreA = (byte)(lightMode ? 185 : 235);
                var core = Color.FromArgb(coreA, (byte)Math.Min(255, c.R + 28), (byte)Math.Min(255, c.G + 20), c.B);
                var spark = new DrawingGroup();
                spark.Children.Add(new GeometryDrawing(FrozenBrush(core), null, FrozenEllipse(new Point(cx, cy), r * 0.85, r * 0.85)));

                if (animate && i % 2 == 0)
                {
                    var flicker = new DoubleAnimation(0.35, 1.0, TimeSpan.FromSeconds((2.2 + rng.NextDouble() * 2.8) / speed))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        BeginTime = TimeSpan.FromSeconds(rng.NextDouble() * 2.5),
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    };
                    Timeline.SetDesiredFrameRate(flicker, fps);
                    StartAnimation(spark, DrawingGroup.OpacityProperty, flicker, cache);
                    if (cache) _aiOpacityTargets.Add(spark);
                }
                layer.Children.Add(spark);
            }
            AttachSeamlessVerticalLoop(root, layer, H, 15.0 / speed, swayAmplitude: 6.5, downward: false, animate, cache);
        }

        private static void AddTopoLinesLayer(
            DrawingGroup root, Color[] palette, Random rng, double speed, double density, double softness, bool lightMode, bool animate, bool cache, double W, double H)
        {
            var layer = new DrawingGroup();
            int rings = Math.Max(5, (int)Math.Round(7 * density));
            double baseThickness = 0.65 + softness * 0.85;
            for (int r = 0; r < rings; r++)
            {
                Color c = palette[r % palette.Length];
                byte a = (byte)Math.Clamp((lightMode ? 52 : 68) - r * 4, 20, 90);
                var pen = new Pen(FrozenBrush(Color.FromArgb(a, c.R, c.G, c.B)), baseThickness);
                pen.Freeze();
                double yCenter = 18 + (r * (64.0 / Math.Max(1, rings))) + rng.Next(-3, 4);
                double amp = 8 + (r % 3) * 6;
                var fig = new PathFigure { StartPoint = new Point(0, yCenter), IsClosed = false };
                fig.Segments.Add(new BezierSegment(
                    new Point(W * 0.25, yCenter - amp),
                    new Point(W * 0.75, yCenter + amp),
                    new Point(W, yCenter), true));
                var geo = new PathGeometry(new[] { fig });
                geo.Freeze();
                layer.Children.Add(new GeometryDrawing(null, pen, geo));
            }
            AttachSeamlessHorizontalLoop(root, layer, W, 22.0 / speed, moveRight: false, bobAmplitude: 2.5, animate, cache);
        }

        private static void AddLiquidSilkLayer(
            DrawingGroup root, Color[] palette, Random rng, double speed, double density, double softness, bool lightMode, bool animate, bool cache, double W, double H)
        {
            var layer = new DrawingGroup();
            int count = Math.Max(3, (int)Math.Round(4 * density));
            for (int i = 0; i < count; i++)
            {
                Color c1 = palette[i % palette.Length];
                Color c2 = palette[(i + 2) % palette.Length];
                byte aMid = (byte)(lightMode ? 52 : 70);
                var grad = new LinearGradientBrush(
                    Color.FromArgb(0, c1.R, c1.G, c1.B),
                    Color.FromArgb(0, c2.R, c2.G, c2.B),
                    new Point(0, 0), new Point(1, 0));
                grad.GradientStops.Add(new GradientStop(Color.FromArgb(aMid, c1.R, c1.G, c1.B), 0.28));
                grad.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(aMid * 0.85), c2.R, c2.G, c2.B), 0.72));
                grad.Freeze();

                double y0 = 15 + (i * (70.0 / Math.Max(1, count)));
                double amp = 14 + rng.Next(4, 16);
                double band = 18 + rng.Next(8, 18) + softness * 16;

                var fig = new PathFigure { StartPoint = new Point(0, y0), IsClosed = false };
                fig.Segments.Add(new BezierSegment(new Point(W / 3.0, y0 + amp), new Point(2.0 * W / 3.0, y0 - amp), new Point(W, y0), true));
                var geo = new PathGeometry(new[] { fig });
                geo.Freeze();

                var bodyPen = new Pen(grad, band) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
                bodyPen.Freeze();
                layer.Children.Add(new GeometryDrawing(null, bodyPen, geo));

                var highlightPen = new Pen(FrozenBrush(Color.FromArgb((byte)(lightMode ? 44 : 52), 255, 255, 255)), 0.7 + softness * 0.6)
                {
                    StartLineCap = PenLineCap.Flat,
                    EndLineCap = PenLineCap.Flat
                };
                highlightPen.Freeze();
                layer.Children.Add(new GeometryDrawing(null, highlightPen, geo));
            }
            AttachSeamlessHorizontalLoop(root, layer, W, 19.0 / speed, moveRight: true, bobAmplitude: 4.0, animate, cache);
        }

        private static void AddAuroraCurtainsLayer(
            DrawingGroup root, Color[] palette, Random rng, double speed, double density, double softness, bool lightMode, bool animate, bool cache, double W, double H)
        {
            var layer = new DrawingGroup();
            int count = Math.Max(3, (int)Math.Round(4 * density));
            for (int i = 0; i < count; i++)
            {
                Color cA = palette[i % palette.Length];
                Color cB = palette[(i + 1) % palette.Length];
                byte aMid = (byte)(lightMode ? 68 : 92);
                var grad = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1)
                };
                grad.GradientStops.Add(new GradientStop(Color.FromArgb(0, cA.R, cA.G, cA.B), 0.0));
                grad.GradientStops.Add(new GradientStop(Color.FromArgb(aMid, cA.R, cA.G, cA.B), 0.35));
                grad.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(aMid * 0.8), cB.R, cB.G, cB.B), 0.68));
                grad.GradientStops.Add(new GradientStop(Color.FromArgb(0, cB.R, cB.G, cB.B), 1.0));
                grad.Freeze();

                double y0 = 18 + rng.Next(0, 44);
                double amp = 14 + rng.Next(0, 16);
                double thickness = (26 + rng.Next(0, 22)) * (1.0 + softness * 0.35);
                var fig = new PathFigure { StartPoint = new Point(0, y0), IsClosed = false };
                fig.Segments.Add(new BezierSegment(new Point(66, y0 - amp), new Point(134, y0 + amp), new Point(W, y0), true));
                var geo = new PathGeometry(new[] { fig });
                geo.Freeze();

                var pen = new Pen(grad, thickness) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
                pen.Freeze();
                layer.Children.Add(new GeometryDrawing(null, pen, geo));
            }
            AttachSeamlessHorizontalLoop(root, layer, W, 16.0 / speed, moveRight: true, bobAmplitude: 4.5, animate, cache);
        }

        private static void AddBokehLayer(
            DrawingGroup root, Color[] palette, Random rng, double speed, double density, double softness, bool lightMode, bool animate, bool cache, double W, double H)
        {
            var layer = new DrawingGroup();
            int count = Math.Max(4, (int)Math.Round(9 * density));
            double rScale = 1.0 + softness * 0.35;
            for (int i = 0; i < count; i++)
            {
                Color c = palette[rng.Next(palette.Length)];
                byte a = (byte)rng.Next(lightMode ? 28 : 34, lightMode ? 68 : 88);
                double r = rng.Next(9, 24) * rScale;
                double cx = rng.NextDouble() * W;
                double cy = rng.Next(8, 92);

                var brush = new RadialGradientBrush();
                brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(a * 0.55), c.R, c.G, c.B), 0.0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(a * 0.85), c.R, c.G, c.B), 0.72));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(a * (1.0 - softness * 0.35)), c.R, c.G, c.B), 0.86));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1.0));
                brush.Freeze();
                layer.Children.Add(new GeometryDrawing(brush, null, FrozenEllipse(new Point(cx, cy), r, r)));
            }
            AttachSeamlessHorizontalLoop(root, layer, W, 22.0 / speed, moveRight: false, bobAmplitude: 3.5, animate, cache);
        }

        private static void AddConstellationLayer(
            DrawingGroup root, Color[] palette, Random rng, double speed, double density, double softness, bool lightMode, bool animate, bool cache, double W, double H)
        {
            int fps = GetTargetFrameRate();
            var layer = new DrawingGroup();
            int count = Math.Max(10, (int)Math.Round(18 * density));
            var pts = new Point[count];
            for (int i = 0; i < count; i++)
                pts[i] = new Point(rng.NextDouble() * W, 6 + rng.NextDouble() * (H - 12));

            Color lineCol = palette[0];
            var linePen = new Pen(FrozenBrush(Color.FromArgb((byte)(lightMode ? 48 : 60), lineCol.R, lineCol.G, lineCol.B)), 0.7 + softness * 0.3);
            linePen.Freeze();
            const double maxDist = 42.0;
            for (int i = 0; i < count; i++)
            {
                for (int j = i + 1; j < count; j++)
                {
                    double rawDx = pts[j].X - pts[i].X;
                    double wrappedDx = rawDx;
                    if (Math.Abs(rawDx) > W * 0.5)
                        wrappedDx = rawDx > 0 ? rawDx - W : rawDx + W;
                    double dy = pts[j].Y - pts[i].Y;
                    double dist = Math.Sqrt(wrappedDx * wrappedDx + dy * dy);
                    if (dist < maxDist)
                    {
                        var l1 = new LineGeometry(pts[i], new Point(pts[i].X + wrappedDx, pts[j].Y));
                        l1.Freeze();
                        layer.Children.Add(new GeometryDrawing(null, linePen, l1));
                        if (Math.Abs(wrappedDx - rawDx) > 0.01)
                        {
                            var l2 = new LineGeometry(pts[j], new Point(pts[j].X - wrappedDx, pts[i].Y));
                            l2.Freeze();
                            layer.Children.Add(new GeometryDrawing(null, linePen, l2));
                        }
                    }
                }
            }

            for (int i = 0; i < count; i++)
            {
                Color c = palette[i % palette.Length];
                double r = 1.1 + rng.NextDouble() * 1.9;
                var sg = new DrawingGroup();

                if (i % 4 == 0)
                {
                    var halo = new RadialGradientBrush(
                        Color.FromArgb((byte)(lightMode ? 75 : 115), c.R, c.G, c.B),
                        Color.FromArgb(0, c.R, c.G, c.B));
                    halo.Freeze();
                    double hr = r * (3.2 + softness * 1.4);
                    sg.Children.Add(new GeometryDrawing(halo, null, FrozenEllipse(pts[i], hr, hr)));
                }
                sg.Children.Add(new GeometryDrawing(FrozenBrush(Color.FromArgb(228, c.R, c.G, c.B)), null, FrozenEllipse(pts[i], r, r)));

                if (animate && i % 3 == 0)
                {
                    var twinkle = new DoubleAnimation(0.45, 1.0, TimeSpan.FromSeconds((2.5 + rng.NextDouble() * 3.5) / speed))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        BeginTime = TimeSpan.FromSeconds(rng.NextDouble() * 3.0),
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    };
                    Timeline.SetDesiredFrameRate(twinkle, fps);
                    StartAnimation(sg, DrawingGroup.OpacityProperty, twinkle, cache);
                    if (cache) _aiOpacityTargets.Add(sg);
                }
                layer.Children.Add(sg);
            }
            AttachSeamlessHorizontalLoop(root, layer, W, 28.0 / speed, moveRight: false, bobAmplitude: 1.5, animate, cache);
        }

        private static void AddGeometricLayer(
            DrawingGroup root, Color[] palette, Random rng, double speed, double density, double softness, bool animate, bool cache, double W, double H)
        {
            int fps = GetTargetFrameRate();
            var layer = new DrawingGroup();
            int count = Math.Max(5, (int)Math.Round(9 * density));
            for (int i = 0; i < count; i++)
            {
                Color c = palette[rng.Next(palette.Length)];
                c.A = (byte)rng.Next(48, 120);
                double cx = rng.Next(12, 188);
                double cy = rng.Next(10, 90);
                double sz = rng.Next(6, 15) * (1.0 + softness * 0.25);
                int sides = rng.Next(3) switch { 0 => 3, 1 => 4, _ => 6 };

                var geo = CreatePolygonGeometry(cx, cy, sz, sides, rng.NextDouble() * Math.PI);
                geo.Freeze();
                var sg = new DrawingGroup();
                if (rng.Next(2) == 0)
                {
                    sg.Children.Add(new GeometryDrawing(FrozenBrush(c), null, geo));
                }
                else
                {
                    var pen = new Pen(FrozenBrush(c), 1.2 + softness * 0.6);
                    pen.Freeze();
                    sg.Children.Add(new GeometryDrawing(null, pen, geo));
                }

                if (animate)
                {
                    var rot = new RotateTransform(0, cx, cy);
                    double dur = rng.Next(14, 28) / speed;
                    var rAnim = new DoubleAnimation(0, rng.Next(2) == 0 ? 360 : -360, TimeSpan.FromSeconds(dur))
                    {
                        RepeatBehavior = RepeatBehavior.Forever
                    };
                    Timeline.SetDesiredFrameRate(rAnim, fps);
                    StartAnimation(rot, RotateTransform.AngleProperty, rAnim, cache);
                    if (cache) _aiAnimatables.Add(rot);
                    sg.Transform = rot;
                }
                layer.Children.Add(sg);
            }
            AttachSeamlessHorizontalLoop(root, layer, W, 20.0 / speed, moveRight: true, bobAmplitude: 2.0, animate, cache);
        }

        private static void AddWaveRibbonsLayer(
            DrawingGroup root, Color[] palette, Random rng, double speed, double density, double softness, bool lightMode, bool animate, bool cache, double W, double H)
        {
            var layer = new DrawingGroup();
            int count = Math.Max(2, (int)Math.Round(4 * density));
            for (int w = 0; w < count; w++)
            {
                Color cA = palette[w % palette.Length];
                Color cB = palette[(w + 2) % palette.Length];
                byte a = (byte)(lightMode ? 105 : 135);
                var brush = new LinearGradientBrush(
                    Color.FromArgb(a, cA.R, cA.G, cA.B),
                    Color.FromArgb(a, cB.R, cB.G, cB.B),
                    new Point(0, 0), new Point(1, 0));
                brush.Freeze();
                var pen = new Pen(brush, 1.4 + rng.NextDouble() * 1.4 + softness * 1.8)
                {
                    StartLineCap = PenLineCap.Flat,
                    EndLineCap = PenLineCap.Flat
                };
                pen.Freeze();
                double y0 = 16 + (w * (68.0 / Math.Max(1, count))) + rng.Next(-4, 5);
                double amp = rng.Next(9, 22);
                var fig = new PathFigure { StartPoint = new Point(0, y0), IsClosed = false };
                fig.Segments.Add(new BezierSegment(new Point(W / 3.0, y0 - amp), new Point(2.0 * W / 3.0, y0 + amp), new Point(W, y0), true));
                var path = new PathGeometry(new[] { fig });
                path.Freeze();
                layer.Children.Add(new GeometryDrawing(null, pen, path));
            }
            AttachSeamlessHorizontalLoop(root, layer, W, 14.0 / speed, moveRight: true, bobAmplitude: 3.0, animate, cache);
        }

        private static void AddDepthParticlesLayer(
            DrawingGroup root, Color[] palette, Random rng, double speed, double density, double softness, bool animate, bool cache, double W, double H)
        {
            var farLayer = new DrawingGroup();
            int farCount = Math.Max(10, (int)Math.Round(22 * density));
            for (int i = 0; i < farCount; i++)
            {
                Color c = palette[rng.Next(palette.Length)];
                c.A = (byte)rng.Next(65, 125);
                double r = (0.6 + rng.NextDouble() * 1.0) * (1.0 + softness * 0.35);
                farLayer.Children.Add(new GeometryDrawing(FrozenBrush(c), null, FrozenEllipse(new Point(rng.NextDouble() * W, rng.NextDouble() * H), r, r)));
            }
            AttachSeamlessHorizontalLoop(root, farLayer, W, 30.0 / speed, moveRight: false, bobAmplitude: 2.2, animate, cache);

            var nearParallax = new DrawingGroup();
            var nearTrans = new TranslateTransform();
            nearParallax.Transform = nearTrans;
            if (cache) _parallaxTargets.Add((nearTrans, 6.0));

            var nearLayer = new DrawingGroup();
            int nearCount = Math.Max(6, (int)Math.Round(12 * density));
            for (int i = 0; i < nearCount; i++)
            {
                Color c = palette[rng.Next(palette.Length)];
                c.A = (byte)rng.Next(135, 220);
                double r = (1.4 + rng.NextDouble() * 2.0) * (1.0 + softness * 0.35);
                nearLayer.Children.Add(new GeometryDrawing(FrozenBrush(c), null, FrozenEllipse(new Point(rng.NextDouble() * W, rng.NextDouble() * H), r, r)));
            }
            AttachSeamlessHorizontalLoop(nearParallax, nearLayer, W, 16.0 / speed, moveRight: true, bobAmplitude: 3.8, animate, cache);
            root.Children.Add(nearParallax);
        }

        private static void AttachSeamlessHorizontalLoop(
            DrawingGroup root, DrawingGroup baseLayer, double width, double durationSeconds, bool moveRight, double bobAmplitude, bool animate, bool cache)
        {
            int fps = GetTargetFrameRate();
            var container = new DrawingGroup();
            container.Children.Add(baseLayer);

            var twin = new DrawingGroup();
            twin.Children.Add(baseLayer);
            twin.Transform = new TranslateTransform(moveRight ? -width : width, 0);
            container.Children.Add(twin);

            if (animate)
            {
                var trans = new TranslateTransform();
                var anim = new DoubleAnimation(0, moveRight ? width : -width, TimeSpan.FromSeconds(Math.Max(4.0, durationSeconds)))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                };
                Timeline.SetDesiredFrameRate(anim, fps);
                StartAnimation(trans, TranslateTransform.XProperty, anim, cache);

                if (bobAmplitude > 0.1)
                {
                    var bob = new DoubleAnimation(-bobAmplitude, bobAmplitude, TimeSpan.FromSeconds(Math.Max(5.0, durationSeconds * 0.65)))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    };
                    Timeline.SetDesiredFrameRate(bob, fps);
                    StartAnimation(trans, TranslateTransform.YProperty, bob, cache);
                }

                if (cache) _aiAnimatables.Add(trans);
                container.Transform = trans;
            }

            root.Children.Add(container);
        }

        private static void AttachSeamlessVerticalLoop(
            DrawingGroup root, DrawingGroup baseLayer, double height, double durationSeconds, double swayAmplitude, bool downward, bool animate, bool cache)
        {
            int fps = GetTargetFrameRate();
            var container = new DrawingGroup();
            container.Children.Add(baseLayer);

            var twin = new DrawingGroup();
            twin.Children.Add(baseLayer);
            twin.Transform = new TranslateTransform(0, downward ? -height : height);
            container.Children.Add(twin);

            if (animate)
            {
                var trans = new TranslateTransform();
                var animY = new DoubleAnimation(0, downward ? height : -height, TimeSpan.FromSeconds(Math.Max(4.5, durationSeconds)))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                };
                Timeline.SetDesiredFrameRate(animY, fps);
                StartAnimation(trans, TranslateTransform.YProperty, animY, cache);

                if (swayAmplitude > 0.1)
                {
                    var sway = new DoubleAnimation(-swayAmplitude, swayAmplitude, TimeSpan.FromSeconds(Math.Max(4.0, durationSeconds * 0.55)))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    };
                    Timeline.SetDesiredFrameRate(sway, fps);
                    StartAnimation(trans, TranslateTransform.XProperty, sway, cache);
                }

                if (cache) _aiAnimatables.Add(trans);
                container.Transform = trans;
            }

            root.Children.Add(container);
        }

        private static Geometry CreatePolygonGeometry(double cx, double cy, double radius, int sides, double angleOffset)
        {
            var fig = new PathFigure { IsClosed = true };
            for (int i = 0; i < sides; i++)
            {
                double a = angleOffset + i * (2.0 * Math.PI / sides);
                var pt = new Point(cx + radius * Math.Cos(a), cy + radius * Math.Sin(a));
                if (i == 0) fig.StartPoint = pt;
                else fig.Segments.Add(new LineSegment(pt, true));
            }
            return new PathGeometry(new[] { fig });
        }

        private static Color HsvToColor(double h, double s, double v, byte a)
        {
            int hi = (int)(h / 60.0) % 6;
            double f = (h / 60.0) - Math.Floor(h / 60.0);
            double p = v * (1 - s);
            double q = v * (1 - f * s);
            double t = v * (1 - (1 - f) * s);
            (double r, double g, double b) = hi switch
            {
                0 => (v, t, p),
                1 => (q, v, p),
                2 => (p, v, t),
                3 => (p, q, v),
                4 => (t, p, v),
                _ => (v, p, q)
            };
            return Color.FromArgb(a, (byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
        }
    }
}
