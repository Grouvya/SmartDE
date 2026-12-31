using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GrouvyaDesktop.Services
{
    /// <summary>Applies one consistent grow, close, and jelly motion to app windows.</summary>
    public static class GlobalWindowMotionService
    {
        private sealed class MotionState
        {
            public bool Shown;
            public bool Closing;
            public bool AllowClose;
            public double LastLeft;
            public double LastTop;
            public DateTime LastEntranceUtc;
            public ScaleTransform Scale = new(1, 1);
            public SkewTransform Skew = new();
            public RotateTransform Rotate = new();
            public TranslateTransform Translate = new();
            public TransformGroup Group = new();
        }

        private static readonly ConditionalWeakTable<Window, MotionState> States = new();
        private static DispatcherTimer? _scanTimer;
        private static readonly CubicEase Ease = new() { EasingMode = EasingMode.EaseOut };

        private static bool ShouldExcludeWindow(Window window)
        {
            if (window == null) return true;
            if (!window.ShowActivated || !window.IsHitTestVisible) return true;
            string typeName = window.GetType().Name;
            return typeName is "TopBarWindow"
                or "DockWindow"
                or "DesktopIconsWindow"
                or "DesktopWidgetsWindow"
                or "SecondaryBarWindow"
                or "SecondaryDockWindow"
                or "ScreenshotOverlayWindow"
                or "ColorPickerOverlayWindow"
                or "NightLightOverlayWindow"
                or "FocusDimmerOverlayWindow"
                or "SnapOverlayWindow"
                or "ToastBannerWindow"
                or "VolumeOsdWindow"
                or "CompactHudWindow";
        }

        private static bool IsModalOrOwnedDialog(Window window)
        {
            if (ComponentDispatcher.IsThreadModal) return true;
            if (window.Owner != null) return true;
            try
            {
                if (window.DialogResult.HasValue) return true;
            }
            catch { }
            return false;
        }

        public static bool HandlesWindow(Window window) => window != null && !ShouldExcludeWindow(window);

        public static void Start(Application app)
        {
            if (_scanTimer != null) return;
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window window && HandlesWindow(window) && !States.TryGetValue(window, out MotionState _))
                    Attach(window);
            }));
            _scanTimer = new DispatcherTimer(DispatcherPriority.Background, app.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(100)
            };
            _scanTimer.Tick += (_, _) =>
            {
                foreach (Window window in app.Windows)
                    if (!ShouldExcludeWindow(window) && !States.TryGetValue(window, out _)) Attach(window);
            };
            _scanTimer.Start();
            foreach (Window window in app.Windows)
                if (!ShouldExcludeWindow(window) && !States.TryGetValue(window, out _)) Attach(window);
        }

        public static void Stop()
        {
            try { _scanTimer?.Stop(); } catch { }
            _scanTimer = null;
        }

        private static void Attach(Window window)
        {
            var state = States.GetValue(window, _ => new MotionState());
            state.LastLeft = window.Left;
            state.LastTop = window.Top;
            state.Group.Children.Add(state.Scale);
            state.Group.Children.Add(state.Skew);
            state.Group.Children.Add(state.Rotate);
            state.Group.Children.Add(state.Translate);

            window.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is not true)
                {
                    state.Shown = false;
                    ResetMotion(state);
                    return;
                }
                if (!state.Shown)
                {
                    state.Shown = true;
                    state.LastLeft = window.Left;
                    state.LastTop = window.Top;
                    AnimateOpen(window, state);
                }
            };
            window.LocationChanged += (_, _) =>
            {
                double dx = window.Left - state.LastLeft;
                double dy = window.Top - state.LastTop;
                state.LastLeft = window.Left;
                state.LastTop = window.Top;
                if (state.Shown && !state.Closing && MotionSettings.AnimationsEnabled &&
                    window is not Views.QuickFlyoutWindow { IsBottomAnchored: true } &&
                    window.WindowState == WindowState.Normal &&
                    (DateTime.UtcNow - state.LastEntranceUtc).TotalMilliseconds > 220 &&
                    (Math.Abs(dx) + Math.Abs(dy)) > 1)
                    Jelly(window, state, dx, dy);
            };
            window.Closing += (_, e) =>
            {
                if (e.Cancel || state.AllowClose || state.Closing || App.IsShuttingDown ||
                    !window.IsVisible || !MotionSettings.AnimationsEnabled ||
                    window.Content is not FrameworkElement ||
                    IsModalOrOwnedDialog(window))
                    return;
                e.Cancel = true;
                state.Closing = true;
                AnimateClose(window, state);
            };
            window.Closed += (_, _) => States.Remove(window);

            if (window.IsVisible)
            {
                state.Shown = true;
                AnimateOpen(window, state);
            }
        }

        private static bool Prepare(Window window, MotionState state)
        {
            if (window.Content is not FrameworkElement content) return false;
            if (content.RenderTransform != null &&
                content.RenderTransform != Transform.Identity &&
                !ReferenceEquals(content.RenderTransform, state.Group))
            {
                return false;
            }
            content.RenderTransformOrigin = new Point(0.5, 0.5);
            content.RenderTransform = state.Group;
            return true;
        }

        private static void AnimateOpen(Window window, MotionState state)
        {
            if (!MotionSettings.AnimationsEnabled || !Prepare(window, state)) return;
            state.LastEntranceUtc = DateTime.UtcNow;
            ResetMotion(state);
            if (window is Views.DropdownTerminalWindow)
            {
                state.Translate.Y = -28;
                var slide = new DoubleAnimation(-28, 0, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
                };
                Timeline.SetDesiredFrameRate(slide, GpuAccelerationService.TargetFrameRate);
                state.Translate.BeginAnimation(TranslateTransform.YProperty, slide, HandoffBehavior.SnapshotAndReplace);
                return;
            }
            state.Scale.ScaleX = state.Scale.ScaleY = 0.86;
            state.Translate.Y = 7;
            Animate(state.Scale, ScaleTransform.ScaleXProperty, 1, 180);
            Animate(state.Scale, ScaleTransform.ScaleYProperty, 1, 180);
            Animate(state.Translate, TranslateTransform.YProperty, 0, 180);
        }

        private static void ResetMotion(MotionState state)
        {
            state.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            state.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            state.Translate.BeginAnimation(TranslateTransform.YProperty, null);
            state.Skew.BeginAnimation(SkewTransform.AngleXProperty, null);
            state.Rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            state.Scale.ScaleX = state.Scale.ScaleY = 1;
            state.Translate.X = state.Translate.Y = 0;
            state.Skew.AngleX = state.Skew.AngleY = 0;
            state.Rotate.Angle = 0;
        }

        private static void AnimateClose(Window window, MotionState state)
        {
            if (!Prepare(window, state))
            {
                state.AllowClose = true;
                window.Close();
                return;
            }
            var scale = new DoubleAnimation(0.9, TimeSpan.FromMilliseconds(130)) { EasingFunction = Ease };
            scale.Completed += (_, _) =>
            {
                state.AllowClose = true;
                try { window.Close(); } catch { }
            };
            state.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, scale, HandoffBehavior.SnapshotAndReplace);
            state.Scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.9, TimeSpan.FromMilliseconds(130)) { EasingFunction = Ease },
                HandoffBehavior.SnapshotAndReplace);
            Animate(state.Translate, TranslateTransform.YProperty, 6, 130);
        }

        private static void Jelly(Window window, MotionState state, double dx, double dy)
        {
            if (!Prepare(window, state)) return;
            const double jellyBoost = 5.0;
            double horizontalImpulse = Math.Clamp(dx * 0.003 * jellyBoost, -0.55, 0.55);
            double verticalImpulse = Math.Clamp(dy * 0.003 * jellyBoost, -0.55, 0.55);
            double rotationImpulse = Math.Clamp((dx * 0.035 + dy * 0.012) * jellyBoost, -22.5, 22.5);
            double skewImpulse = Math.Clamp((dx * 0.055 - dy * 0.02) * jellyBoost, -35, 35);
            JellyAxis(state.Scale, ScaleTransform.ScaleXProperty, 1, horizontalImpulse);
            JellyAxis(state.Scale, ScaleTransform.ScaleYProperty, 1, -horizontalImpulse * 0.58 + verticalImpulse * 0.35);
            JellyAxis(state.Rotate, RotateTransform.AngleProperty, 0, rotationImpulse);
            JellyAxis(state.Skew, SkewTransform.AngleXProperty, 0, skewImpulse);
        }

        private static void JellyAxis(Animatable target, DependencyProperty property, double rest, double impulse)
        {
            var motion = new DoubleAnimationUsingKeyFrames();
            Timeline.SetDesiredFrameRate(motion, GpuAccelerationService.TargetFrameRate);
            motion.KeyFrames.Add(new LinearDoubleKeyFrame(rest + impulse, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            motion.KeyFrames.Add(new EasingDoubleKeyFrame(rest - impulse * 0.32, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(75)),
                new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.14 }));
            motion.KeyFrames.Add(new EasingDoubleKeyFrame(rest + impulse * 0.1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(155)), Ease));
            motion.KeyFrames.Add(new EasingDoubleKeyFrame(rest, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(255)), Ease));
            target.BeginAnimation(property, motion, HandoffBehavior.SnapshotAndReplace);
        }

        private static void Animate(Animatable target, DependencyProperty property, double to, int durationMs)
        {
            var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = Ease };
            Timeline.SetDesiredFrameRate(animation, GpuAccelerationService.TargetFrameRate);
            target.BeginAnimation(property, animation, HandoffBehavior.SnapshotAndReplace);
        }
    }
}
