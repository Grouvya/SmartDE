using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GrouvyaDesktop.Models;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    /// <summary>
    /// Non-activating stacked floating toast banner shown at the top-right
    /// below the Top Bar when NotificationService.AddToast is called.
    /// Supports up to 4 stacked banners and optional quick action buttons.
    /// </summary>
    public sealed class ToastBannerWindow : Window
    {
        private static readonly List<ToastBannerWindow> _activeBanners = new();
        private readonly DispatcherTimer _closeTimer;
        private readonly NotificationItem _item;
        private readonly Border _timeoutBar;
        private readonly double _timeoutTrack;
        private readonly TimeSpan _lifetime;
        private bool _dismissed;

        internal static bool IsErrorText(string text)
        {
            foreach (var word in new[] { "error", "fail", "mismatch", "not found", "timeout", "timed out", "couldn't", "could not", "denied", "unavailable" })
                if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private ToastBannerWindow(NotificationItem item)
        {
            _item = item;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            var toastArea = ContentAwareWindowHelper.GetWorkAreaDip();
            Width = Math.Min(449, Math.Max(240, toastArea.Width - 24));
            SizeToContent = SizeToContent.Height;

            bool classic = ThemeEngine.IsClassicRetroMode;
            string combined = $"{item.AppName} {item.Title} {item.Body}";
            bool isErr = IsErrorText(combined);
            bool isWarn = !isErr && (combined.Contains("connecting", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("not installed", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("blocked", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("busy", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("stopped early", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("checking", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("waiting", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("cannot remove", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("in use", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("no text", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("delayed", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("paused", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("password needed", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("limit reached", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("unplugged", StringComparison.OrdinalIgnoreCase));
            bool isNeutral = !isErr && !isWarn && (combined.Contains("disconnected", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("unpaired", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("stopped", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("cancelled", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("canceled", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("disabled", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("forgotten", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("unpinned", StringComparison.OrdinalIgnoreCase));
            bool isOk = !isErr && !isWarn && !isNeutral && (combined.Contains("saved", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("copied", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("extracted", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("exported", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("verified", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("match", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("connected", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("paired", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("removed", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("renamed", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("undid", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("complete", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("enabled", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("installed", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("updated", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("synced", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("cleaned", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("mounted", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("encrypted", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("decrypted", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("restored", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("created", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("linked", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("pinned", StringComparison.OrdinalIgnoreCase)
                      || combined.Contains("done", StringComparison.OrdinalIgnoreCase));

            Brush statusBrush = isErr
                ? ThemeEngine.DangerBrush
                : isWarn
                    ? ThemeEngine.WarningBrush
                    : isOk
                        ? ThemeEngine.SuccessBrush
                        : isNeutral
                            ? ThemeEngine.TextSecondaryBrush
                            : ThemeEngine.InfoBrush;

            Brush statusTintBrush = isErr
                ? ThemeEngine.DangerTintBrush
                : isOk
                    ? ThemeEngine.SuccessTintBrush
                    : isNeutral
                        ? ThemeEngine.SurfaceBrush
                        : ThemeEngine.InfoTintBrush;

            var subtleBorder = classic
                ? ThemeEngine.BorderBrush
                : new SolidColorBrush(Color.FromArgb(82, ThemeEngine.TextSecondaryBrush.Color.R, ThemeEngine.TextSecondaryBrush.Color.G, ThemeEngine.TextSecondaryBrush.Color.B));

            var root = new Border
            {
                CornerRadius = new CornerRadius(classic ? 0 : 13),
                Background = ThemeEngine.PanelBgBrush,
                BorderBrush = subtleBorder,
                BorderThickness = new Thickness(classic ? 2 : 1),
                Margin = new Thickness(8),
                Cursor = Cursors.Hand,
                ClipToBounds = true,
                Effect = classic
                    ? ThemeEngine.CreateClassicShadowEffect()
                    : new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 22,
                        ShadowDepth = 6,
                        Opacity = 0.38
                    }
            };

            var rootStack = new StackPanel();
            var contentGrid = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };

            var header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var appLabel = new TextBlock
            {
                Text = item.AppName,
                FontSize = 14.375,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0)
            };
            header.Children.Add(appLabel);

            var timeLabel = new TextBlock
            {
                Text = item.Timestamp.ToString("HH:mm"),
                FontSize = 13.75,
                Foreground = ThemeEngine.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(timeLabel, 1);
            header.Children.Add(timeLabel);

            var closeGlyph = EmptyStateCard.MakeIcon("fm-close.png", 11);
            closeGlyph.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(closeGlyph, 2);
            header.Children.Add(closeGlyph);
            contentGrid.Children.Add(header);

            string toastIconFile = isErr || isWarn ? "fm-warning.png"
                : isOk ? "fm-check.png"
                : "fm-props.png";
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            var iconBadge = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(classic ? 0 : 7),
                Background = statusTintBrush,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            var statusImg = EmptyStateCard.MakeIcon(toastIconFile, 14);
            statusImg.HorizontalAlignment = HorizontalAlignment.Center;
            statusImg.VerticalAlignment = VerticalAlignment.Center;
            iconBadge.Child = statusImg;
            titleRow.Children.Add(iconBadge);
            titleRow.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = 18.125,
                FontWeight = FontWeights.SemiBold,
                Foreground = statusBrush,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 362,
                MaxHeight = 74,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            contentGrid.Children.Add(titleRow);

            if (!string.IsNullOrWhiteSpace(item.Body))
            {
                contentGrid.Children.Add(new TextBlock
                {
                    Text = item.Body,
                    FontSize = 15.625,
                    Foreground = ThemeEngine.TextBrush,
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = isErr ? 84 : 63,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }

            if (!string.IsNullOrWhiteSpace(item.ActionLabel) && item.ActionCallback != null)
            {
                var actionBtn = new Button
                {
                    Content = item.ActionLabel,
                    FontSize = 13.75,
                    FontWeight = FontWeights.SemiBold,
                    Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(0, 8, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Background = ThemeEngine.AccentBrush,
                    Foreground = ThemeEngine.ContrastOnAccentBrush,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand
                };
                actionBtn.Click += (_, e) =>
                {
                    e.Handled = true;
                    Dismiss();
                    NotificationService.InvokeAction(item);
                };
                contentGrid.Children.Add(actionBtn);
            }

            rootStack.Children.Add(contentGrid);

            _timeoutTrack = Math.Max(40, Width - 16);
            var timeoutBar = new Border
            {
                Height = 4,
                Background = statusBrush,
                CornerRadius = new CornerRadius(0, 2, 2, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = _timeoutTrack
            };
            rootStack.Children.Add(timeoutBar);

            root.Child = rootStack;
            Content = root;

            _timeoutBar = timeoutBar;
            // Errors and banners with a button need more time to read and reach.
            _lifetime = TimeSpan.FromSeconds(item.ActionCallback != null ? 8 : isErr ? 6 : 3.5);
            _closeTimer = new DispatcherTimer { Interval = _lifetime };
            _closeTimer.Tick += (_, _) => Dismiss();
            Loaded += (_, _) => RestartCountdown();

            MouseLeftButtonUp += (_, _) => Dismiss();
            MouseRightButtonUp += (_, _) => DismissAll();
            MouseEnter += (_, _) =>
            {
                _closeTimer.Stop();
                _timeoutBar.BeginAnimation(WidthProperty, null);
            };
            MouseLeave += (_, _) => { if (IsLoaded && IsVisible) RestartCountdown(); };
            SourceInitialized += (_, _) => Win32ShellService.PinToAllWorkspaces(this);
            SizeChanged += (_, _) => ReflowAll();
            Closed += (_, _) =>
            {
                _dismissed = true;
                _closeTimer.Stop();
                if (_activeBanners.Remove(this)) ReflowAll();
            };
        }

        private void RestartCountdown()
        {
            if (_dismissed) return;
            _closeTimer.Stop();
            _timeoutBar.BeginAnimation(WidthProperty, new System.Windows.Media.Animation.DoubleAnimation(_timeoutTrack, 0, _lifetime));
            _closeTimer.Start();
        }

        /// <summary>Keeps visible banners out of a screenshot taken while they are up.</summary>
        internal static void HideFromCapture()
        {
            foreach (var b in _activeBanners) ScreenCaptureHelper.ExcludeFromCapture(b);
            if (_activeBanners.Count > 0) ScreenCaptureHelper.Flush();
        }

        internal static void ReflowVisible() => ReflowAll();

        public static void DismissAll()
        {
            foreach (var b in _activeBanners.ToArray()) b.Dismiss();
        }

        internal static void DismissItem(NotificationItem item)
        {
            foreach (var b in _activeBanners.ToArray())
                if (ReferenceEquals(b._item, item)) b.Dismiss();
        }

        internal static void DismissItems(IEnumerable<NotificationItem> items)
        {
            var set = items as HashSet<NotificationItem> ?? new HashSet<NotificationItem>(items);
            foreach (var b in _activeBanners.ToArray())
                if (set.Contains(b._item)) b.Dismiss();
        }

        private void Dismiss()
        {
            _closeTimer.Stop();
            if (_dismissed) return;
            _dismissed = true;
            _activeBanners.Remove(this);
            try { Close(); } catch { }
            ReflowAll();
        }

        private static void ReflowAll()
        {
            try
            {
                var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
                var wa = screen.WorkingArea;
                double scale = MonitorPlacement.GetScale(wa);
                int inset = (int)Math.Round(8 * scale);
                int reservedTop = screen.Primary
                    ? screen.Bounds.Top + (int)Math.Round(Win32ShellService.EffectiveTopBarHeightDip * scale)
                    : screen.Bounds.Top + (int)Math.Round(48 * scale);
                int startTop = Math.Max(wa.Top, reservedTop) + inset;
                int top = startTop;
                int bottomLimit = wa.Bottom - (int)Math.Round(8 * scale);
                var overflow = new List<ToastBannerWindow>();
                foreach (var b in _activeBanners.ToArray())
                {
                    b.UpdateLayout();
                    int w = Math.Max(1, (int)Math.Round((b.ActualWidth > 1 ? b.ActualWidth : b.Width) * scale));
                    int h = Math.Max(1, (int)Math.Round((b.ActualHeight > 1 ? b.ActualHeight : 82) * scale));
                    if (top + h > bottomLimit)
                    {
                        // Keep the first banner even when it is taller than the remaining space.
                        if (top == startTop)
                        {
                            int leftOnly = wa.Right - w - (int)Math.Round(10 * scale);
                            MonitorPlacement.Place(b, new System.Drawing.Rectangle(leftOnly, Math.Min(top, Math.Max(wa.Top, bottomLimit - h)), w, h));
                        }
                        else overflow.Add(b);
                        continue;
                    }
                    int left = wa.Right - w - (int)Math.Round(10 * scale);
                    MonitorPlacement.Place(b, new System.Drawing.Rectangle(left, top, w, h));
                    top += h + (int)Math.Round(4 * scale);
                }
                foreach (var b in overflow) b.Dismiss();
            }
            catch { }
        }

        public static void ShowToast(NotificationItem item)
        {
            ToastBannerWindow? banner = null;
            try
            {
                if (App.IsShuttingDown || Application.Current == null) return;
                if (item.ActionCallback == null)
                    foreach (var b in _activeBanners)
                        if (b._item.ActionCallback == null && b._item.AppName == item.AppName && b._item.Title == item.Title && b._item.Body == item.Body)
                        {
                            if (!b.IsMouseOver) b.RestartCountdown();
                            return;
                        }
                while (_activeBanners.Count >= 4)
                    _activeBanners[0].Dismiss();

                banner = new ToastBannerWindow(item);
                _activeBanners.Add(banner);
                ReflowAll();

                UiAnimationHelper.AnimatePopIn(banner, 125, slideY: -8);
                banner.Show();
                ReflowAll();
                if (!banner._dismissed) banner._closeTimer.Start();
            }
            catch (Exception ex)
            {
                AppLog.Write($"Toast banner failed: {ex.Message}");
                banner?.Dismiss();
            }
        }
    }
}
