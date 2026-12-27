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
    /// transform/opacity (GPU-cheap, no layout passes), every storyboard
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
        /// The standard window/flyout entrance (19.9.0): fade in + gentle
        /// scale 0.98 → 1 over ~180 ms with the shared easing. Used by the
        /// Start menu, QuickFlyout panels (quick settings, WiFi/Bluetooth,
        /// capsules), the Flipper panel and every AnimateFadeIn caller, so
        /// all panels move the same way. Hide stays instant on purpose:
        /// flyouts close on deactivation, and animating the close would
        /// leave them visible-but-unfocused for a beat.
        /// </summary>
        private static void ResetContent(Window window)
        {
            window.Opacity = 1;
            if (window.Content is FrameworkElement fe)
            {
                fe.BeginAnimation(UIElement.OpacityProperty, null);
                fe.Opacity = 1;
                fe.RenderTransform = Transform.Identity;
            }
        }

        public static void AnimateFlyoutIn(Window window, double durationMs = StandardMs)
        {
            try
            {
                if (!MotionSettings.AnimationsEnabled)
                {
                    ResetContent(window);
                    return;
                }

                window.Opacity = 1;
                if (window.Content is FrameworkElement fe)
                {
                    fe.BeginAnimation(UIElement.OpacityProperty, null);
                    fe.Opacity = 0;
                    var scale = new ScaleTransform(0.97, 0.97);
                    fe.RenderTransform = scale;
                    fe.RenderTransformOrigin = new Point(0.5, 0.5);

                    window.Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
                    {
                        try
                        {
                            var ease = SharedEase;
                            var dur = TimeSpan.FromMilliseconds(durationMs);
                            fe.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
                            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.97, 1.0, dur) { EasingFunction = ease });
                            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.97, 1.0, dur) { EasingFunction = ease });
                        }
                        catch { ResetContent(window); }
                    });
                }
            }
            catch { ResetContent(window); }
        }

        public static void AnimateFadeIn(Window window, double durationMs = StandardMs)
            => AnimateFlyoutIn(window, durationMs);

        public static void AnimatePopIn(Window window, double durationMs = 125, double slideY = 10, double startScale = 0.96)
        {
            try
            {
                if (!MotionSettings.AnimationsEnabled)
                {
                    ResetContent(window);
                    return;
                }

                window.Opacity = 1;
                if (window.Content is FrameworkElement fe)
                {
                    fe.BeginAnimation(UIElement.OpacityProperty, null);
                    fe.Opacity = 0;
                    var scale = new ScaleTransform(startScale, startScale);
                    var trans = new TranslateTransform(0, slideY);
                    var tg = new TransformGroup();
                    tg.Children.Add(scale);
                    tg.Children.Add(trans);
                    fe.RenderTransformOrigin = new Point(0.5, 0.5);
                    fe.RenderTransform = tg;

                    window.Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
                    {
                        try
                        {
                            var ease = SharedEase;
                            var dur = TimeSpan.FromMilliseconds(durationMs);
                            fe.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
                            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(startScale, 1.0, dur) { EasingFunction = ease });
                            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(startScale, 1.0, dur) { EasingFunction = ease });
                            trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(slideY, 0, dur) { EasingFunction = ease });
                        }
                        catch { ResetContent(window); }
                    });
                }
            }
            catch { ResetContent(window); }
        }

        public static void AnimateSlideDown(Window window, double durationMs = StandardMs, double fromY = -24)
        {
            try
            {
                if (!MotionSettings.AnimationsEnabled)
                {
                    ResetContent(window);
                    return;
                }

                window.Opacity = 1;
                if (window.Content is FrameworkElement fe)
                {
                    fe.BeginAnimation(UIElement.OpacityProperty, null);
                    fe.Opacity = 0;
                    var trans = new TranslateTransform(0, fromY);
                    fe.RenderTransform = trans;

                    window.Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
                    {
                        try
                        {
                            var ease = SharedEase;
                            var dur = TimeSpan.FromMilliseconds(durationMs);
                            fe.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });
                            trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, dur) { EasingFunction = ease });
                        }
                        catch { ResetContent(window); }
                    });
                }
            }
            catch { ResetContent(window); }
        }

        /// <summary>
        /// Spring-eased slide-down for the dropdown terminal (19.9.0): a
        /// BackEase gives the panel a soft overshoot-and-settle instead of a
        /// plain ease-out. Hide stays instant (the caller just calls Hide()).
        /// </summary>
        public static void AnimateSlideDownSpring(Window window, double durationMs = SlowMs, double fromY = -28)
        {
            try
            {
                if (!MotionSettings.AnimationsEnabled)
                {
                    ResetContent(window);
                    return;
                }

                window.Opacity = 1;
                if (window.Content is FrameworkElement fe)
                {
                    fe.BeginAnimation(UIElement.OpacityProperty, null);
                    fe.Opacity = 0;
                    var trans = new TranslateTransform(0, fromY);
                    fe.RenderTransform = trans;

                    window.Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
                    {
                        try
                        {
                            var dur = TimeSpan.FromMilliseconds(durationMs);
                            fe.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = SharedEase });
                            var spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 };
                            trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, dur) { EasingFunction = spring });
                        }
                        catch { ResetContent(window); }
                    });
                }
            }
            catch { ResetContent(window); }
        }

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
                trans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0, dur) { EasingFunction = ease });
                target.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.65, 1.0, dur) { EasingFunction = ease });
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
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
            }
            catch { }
        }
    }
}
