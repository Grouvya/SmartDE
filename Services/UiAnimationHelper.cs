using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace GrouvyaDesktop.Services
{
    public static class UiAnimationHelper
    {
        /// <summary>
        /// The one shared flyout animation (UI polish pass): fade in + slight
        /// 8 px slide, 140 ms, CubicEase EaseOut — no scale pop. Used by the
        /// Start menu, QuickFlyout panels (quick settings, WiFi/Bluetooth,
        /// capsules), the Flipper panel and every AnimateFadeIn caller, so all
        /// panels move the same way. Hide stays instant on purpose: flyouts
        /// close on deactivation, and animating the close would leave them
        /// visible-but-unfocused for a beat.
        /// </summary>
        public static void AnimateFlyoutIn(Window window, double durationMs = 140)
        {
            try
            {
                if (!ConfigService.Current.EnableWindowAnimations)
                {
                    window.Opacity = 1;
                    return;
                }

                window.Opacity = 0;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var dur = TimeSpan.FromMilliseconds(durationMs);
                window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });

                if (window.Content is FrameworkElement fe)
                {
                    var trans = new TranslateTransform(0, 8);
                    fe.RenderTransform = trans;
                    fe.RenderTransformOrigin = new Point(0.5, 0);
                    trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, dur) { EasingFunction = ease });
                }
            }
            catch
            {
                window.Opacity = 1;
            }
        }

        public static void AnimateFadeIn(Window window, double durationMs = 140)
            => AnimateFlyoutIn(window, durationMs);

        public static void AnimatePopIn(Window window, double durationMs = 160, double slideY = 12, double startScale = 0.95)
        {
            try
            {
                if (!ConfigService.Current.EnableWindowAnimations)
                {
                    window.Opacity = 1;
                    return;
                }

                window.Opacity = 0;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease });

                if (window.Content is FrameworkElement fe)
                {
                    var scale = new ScaleTransform(startScale, startScale);
                    var trans = new TranslateTransform(0, slideY);
                    var tg = new TransformGroup();
                    tg.Children.Add(scale);
                    tg.Children.Add(trans);
                    fe.RenderTransformOrigin = new Point(0.5, 0.5);
                    fe.RenderTransform = tg;

                    var dur = TimeSpan.FromMilliseconds(durationMs);
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(startScale, 1.0, dur) { EasingFunction = ease });
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(startScale, 1.0, dur) { EasingFunction = ease });
                    trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(slideY, 0, dur) { EasingFunction = ease });
                }
            }
            catch
            {
                window.Opacity = 1;
            }
        }

        public static void AnimateSlideDown(Window window, double durationMs = 180, double fromY = -32)
        {
            try
            {
                if (!ConfigService.Current.EnableWindowAnimations)
                {
                    window.Opacity = 1;
                    return;
                }

                window.Opacity = 0;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var dur = TimeSpan.FromMilliseconds(durationMs);
                window.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, dur) { EasingFunction = ease });

                if (window.Content is FrameworkElement fe)
                {
                    var trans = new TranslateTransform(0, fromY);
                    fe.RenderTransform = trans;
                    trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, dur) { EasingFunction = ease });
                }
            }
            catch
            {
                window.Opacity = 1;
            }
        }

        public static void AnimateWorkspaceSwitch(FrameworkElement target, int direction, double durationMs = 160)
        {
            try
            {
                if (!ConfigService.Current.EnableWindowAnimations) return;
                double fromX = direction >= 0 ? 18 : -18;
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var dur = TimeSpan.FromMilliseconds(durationMs);
                var trans = new TranslateTransform(fromX, 0);
                target.RenderTransform = trans;
                trans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0, dur) { EasingFunction = ease });
                target.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.55, 1.0, dur) { EasingFunction = ease });
            }
            catch { }
        }

        public static void AnimateDockBounce(Image img)
        {
            try
            {
                if (!ConfigService.Current.EnableWindowAnimations) return;
                if (img.RenderTransform is not TransformGroup tg || tg.Children.Count < 2 || tg.Children[1] is not TranslateTransform tt)
                    return;

                var kf = new DoubleAnimationUsingKeyFrames();
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(-13, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120)), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(240)), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(-5, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(330)), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(420)), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
                tt.BeginAnimation(TranslateTransform.YProperty, kf);
            }
            catch { }
        }
    }
}
