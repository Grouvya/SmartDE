using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// The shell's shared animation helpers. 19.9.0: every helper is gated
    /// by <see cref="MotionSettings"/> (Smart DE's animation setting AND
    /// Windows' own client-area animation setting) and uses the one shared
    /// duration/easing set below (mirrored as MotionFast/MotionStandard/
    /// MotionSlow in Themes/Tokens.xaml). Animations touch only
        /// translate transforms only (no layered-window opacity or scale
        /// changes), every storyboard
    /// start is wrapped so an animation failure can never crash or wedge a
    /// window, and nothing here ever delays input: windows are interactive
    /// from the first frame, the animation is pure decoration on top.
    /// </summary>
    public static class UiAnimationHelper
    {
        /// <summary>Shared durations (ms) — keep in sync with Tokens.xaml.</summary>
        public const double FastMs = 100;
        public const double StandardMs = 140;
        public const double SlowMs = 200;

        /// <summary>The one shared easing for window/flyout entrances
        /// (cached instance — easings are only read by animations).</summary>
        public static EasingFunctionBase SharedEase { get; } = new CubicEase { EasingMode = EasingMode.EaseOut };

        /// <summary>
        /// The standard window/flyout entrance: a short translate-only motion
        /// with shared easing. Avoiding opacity and scale changes prevents
        /// flicker in transparent and backdrop-enabled windows. Used by the
        /// Start menu, QuickFlyout panels (quick settings, WiFi/Bluetooth,
        /// capsules), the Flipper panel and every AnimateFadeIn caller, so
        /// all panels move the same way. Hide stays instant on purpose:
        /// flyouts close on deactivation, and animating the close would
        /// leave them visible-but-unfocused for a beat.
        /// </summary>
        private static readonly DependencyProperty AnimationGenerationProperty =
            DependencyProperty.RegisterAttached("AnimationGeneration", typeof(int), typeof(UiAnimationHelper), new PropertyMetadata(0));

        private static DoubleAnimation CreateAnim(double from, double to, TimeSpan dur, IEasingFunction? ease)
        {
            var anim = new DoubleAnimation(from, to, dur) { EasingFunction = ease };
            Timeline.SetDesiredFrameRate(anim, GpuAccelerationService.TargetFrameRate);
            return anim;
        }

        private static void ResetContent(Window window)
        {
            window.Opacity = 1;
            if (window.Content is FrameworkElement fe)
            {
                fe.BeginAnimation(UIElement.OpacityProperty, null);
                fe.Opacity = 1;
                fe.RenderTransform = Transform.Identity;
                fe.CacheMode = null;
            }
        }

        private static void AnimateEntrance(Window window, double durationMs, double slideY, IEasingFunction? translateEase = null)
        {
            // Activatable app windows are owned by GlobalWindowMotionService so
            // callers cannot stack a second entrance on the same window.
            if (window == null || GlobalWindowMotionService.HandlesWindow(window)) return;
            try
            {
                void Start()
                {
                    if (window.Content is not FrameworkElement fe) return;
                    fe.BeginAnimation(UIElement.OpacityProperty, null);
                    fe.Opacity = 1;
                    window.Opacity = 1;
                    if (!MotionSettings.AnimationsEnabled)
                    {
                        fe.RenderTransform = Transform.Identity;
                        return;
                    }
                    int generation = (int)fe.GetValue(AnimationGenerationProperty) + 1;
                    fe.SetValue(AnimationGenerationProperty, generation);
                    var trans = new TranslateTransform(0, slideY);
                    fe.RenderTransform = trans;
                    var slide = CreateAnim(slideY, 0, TimeSpan.FromMilliseconds(Math.Max(1, durationMs)), translateEase ?? SharedEase);
                    slide.Completed += (_, _) =>
                    {
                        if ((int)fe.GetValue(AnimationGenerationProperty) != generation) return;
                        trans.BeginAnimation(TranslateTransform.YProperty, null);
                        fe.RenderTransform = Transform.Identity;
                    };
                    trans.BeginAnimation(TranslateTransform.YProperty, slide, HandoffBehavior.SnapshotAndReplace);
                }

                if (window.IsLoaded) Start();
                else
                {
                    RoutedEventHandler? handler = null;
                    handler = (_, _) =>
                    {
                        window.Loaded -= handler;
                        Start();
                    };
                    window.Loaded += handler;
                }
            }
            catch { }
        }

        public static void AnimateFlyoutIn(Window window, double durationMs = StandardMs)
            => AnimateEntrance(window, durationMs, slideY: 5);

        public static void AnimateFadeIn(Window window, double durationMs = StandardMs)
            => AnimateFlyoutIn(window, durationMs);

        public static void AnimatePopIn(Window window, double durationMs = 125, double slideY = 10)
            => AnimateEntrance(window, durationMs, slideY);

        public static void AnimateSlideDown(Window window, double durationMs = StandardMs, double fromY = -24)
            => AnimateEntrance(window, durationMs, fromY);

        /// <summary>
        /// Spring-eased slide-down for the dropdown terminal (19.9.0): a
        /// BackEase gives the panel a soft overshoot-and-settle instead of a
        /// plain ease-out. Hide stays instant (the caller just calls Hide()).
        /// </summary>
        public static void AnimateSlideDownSpring(Window window, double durationMs = SlowMs, double fromY = -28)
            => AnimateEntrance(window, durationMs, fromY,
                translateEase: new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 });

        public static void AnimateWorkspaceSwitch(FrameworkElement target, int direction, double durationMs = 120)
        {
            try
            {
                if (!MotionSettings.AnimationsEnabled) return;
                double fromX = direction >= 0 ? 14 : -14;
                var ease = SharedEase;
                var dur = TimeSpan.FromMilliseconds(durationMs);
                var trans = new TranslateTransform(fromX, 0);
                target.RenderTransform = trans;
                int generation = (int)target.GetValue(AnimationGenerationProperty) + 1;
                target.SetValue(AnimationGenerationProperty, generation);
                var slide = CreateAnim(fromX, 0, dur, ease);
                slide.Completed += (_, _) =>
                {
                    if ((int)target.GetValue(AnimationGenerationProperty) != generation) return;
                    trans.BeginAnimation(TranslateTransform.XProperty, null);
                    target.RenderTransform = Transform.Identity;
                };
                trans.BeginAnimation(TranslateTransform.XProperty, slide, HandoffBehavior.SnapshotAndReplace);
            }
            catch { }
        }

        public static void AnimateDockBounce(Image img)
        {
            try
            {
                if (!MotionSettings.AnimationsEnabled) return;
                if (img.RenderTransform is not TransformGroup tg || tg.Children.Count < 2 || tg.Children[1] is not TranslateTransform tt)
                    return;

                var kf = new DoubleAnimationUsingKeyFrames();
                Timeline.SetDesiredFrameRate(kf, GpuAccelerationService.TargetFrameRate);
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(-12, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(85)), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(170)), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(-4, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(235)), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(300)), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
                tt.BeginAnimation(TranslateTransform.YProperty, kf);
            }
            catch { }
        }

        /// <summary>
        /// A gentle, cheap looping pulse (scale 1 ↔ 1.12, transform-only)
        /// for the Top Bar weather glyph (19.9.0). Does nothing at all when
        /// animations are disabled — the glyph just sits still.
        /// </summary>
        public static void StartGentlePulse(FrameworkElement target)
        {
            try
            {
                if (target == null) return;
                StopGentlePulse(target);
                if (!MotionSettings.AnimationsEnabled) return;
                var scale = new ScaleTransform(1, 1);
                target.RenderTransform = scale;
                target.RenderTransformOrigin = new Point(0.5, 0.5);
                var anim = new DoubleAnimation(1.0, 1.12, TimeSpan.FromMilliseconds(1600))
                {
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever
                };
                Timeline.SetDesiredFrameRate(anim, GpuAccelerationService.TargetFrameRate);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            }
            catch { }
        }

        public static void StopGentlePulse(FrameworkElement target)
        {
            try
            {
                if (target?.RenderTransform is ScaleTransform scale)
                {
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                }
                if (target != null) target.RenderTransform = Transform.Identity;
            }
            catch { }
        }
    }
}
