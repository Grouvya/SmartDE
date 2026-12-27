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

        private ToastBannerWindow(NotificationItem item)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 340;
            SizeToContent = SizeToContent.Height;

            bool classic = ThemeEngine.IsClassicRetroMode;
            var root = new Border
            {
                CornerRadius = new CornerRadius(classic ? 10 : 14),
                Background = ThemeEngine.PanelBgBrush,
                BorderBrush = classic ? ThemeEngine.BorderBrush : ThemeEngine.AccentBrush,
                BorderThickness = new Thickness(classic ? 2 : 1.2),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(8),
                Cursor = Cursors.Hand,
                Effect = classic
                    ? ThemeEngine.CreateClassicShadowEffect()
                    : new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 18,
                        ShadowDepth = 4,
                        Opacity = 0.45
                    }
            };

            var outerGrid = new Grid();
            outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            bool isErr = (item.Title + " " + item.Body).Contains("error", StringComparison.OrdinalIgnoreCase)
                      || (item.Title + " " + item.Body).Contains("fail", StringComparison.OrdinalIgnoreCase)
                      || (item.Title + " " + item.Body).Contains("cannot", StringComparison.OrdinalIgnoreCase);
            var accentStrip = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 2, 10, 2),
                Background = isErr ? ThemeEngine.DangerBrush : ThemeEngine.AccentBrush
            };
            outerGrid.Children.Add(accentStrip);

            var stack = new StackPanel();
            Grid.SetColumn(stack, 1);
            outerGrid.Children.Add(stack);
            var header = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            var appPill = new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2, 7, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock
                {
                    Text = item.AppName,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeEngine.AccentBrush
                }
            };
            header.Children.Add(appPill);
            header.Children.Add(new TextBlock
            {
                Text = "✕",
                FontSize = 10,
                Foreground = ThemeEngine.TextSecondaryBrush,
                HorizontalAlignment = HorizontalAlignment.Right
            });
            stack.Children.Add(header);

            stack.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                TextWrapping = TextWrapping.Wrap
            });

            if (!string.IsNullOrWhiteSpace(item.Body))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = item.Body,
                    FontSize = 11.5,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 52,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }

            if (!string.IsNullOrWhiteSpace(item.ActionLabel) && item.ActionCallback != null)
            {
                var actionBtn = new Button
                {
                    Content = item.ActionLabel,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(0, 6, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Background = ThemeEngine.AccentBrush,
                    Foreground = ThemeEngine.ContrastOnAccentBrush,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand
                };
                actionBtn.Click += (_, e) =>
                {
                    e.Handled = true;
                    try { item.ActionCallback(); } catch { }
                    Dismiss();
                };
                stack.Children.Add(actionBtn);
            }

            root.Child = outerGrid;
            Content = root;

            _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            _closeTimer.Tick += (_, _) => Dismiss();

            MouseLeftButtonUp += (_, _) => Dismiss();
            MouseRightButtonUp += (_, _) => DismissAll();
            MouseEnter += (_, _) => _closeTimer.Stop();
            MouseLeave += (_, _) => _closeTimer.Start();
            SourceInitialized += (_, _) => Win32ShellService.PinToAllWorkspaces(this);
            SizeChanged += (_, _) => ReflowAll();
            Closed += (_, _) =>
            {
                _closeTimer.Stop();
                _activeBanners.Remove(this);
            };
        }

        public static void DismissAll()
        {
            foreach (var b in _activeBanners.ToArray())
            {
                b._closeTimer.Stop();
                _activeBanners.Remove(b);
                try { b.Close(); } catch { }
            }
        }

        private void Dismiss()
        {
            _closeTimer.Stop();
            _activeBanners.Remove(this);
            try { Close(); } catch { }
            ReflowAll();
        }

        private static void ReflowAll()
        {
            try
            {
                var wa = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                    ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
                var src = Application.Current?.MainWindow != null
                    ? PresentationSource.FromVisual(Application.Current.MainWindow)
                    : null;
                double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

                double topY = Math.Max((wa.Top / sy) + 6, 86);
                foreach (var b in _activeBanners)
                {
                    b.Left = (wa.Right / sx) - b.Width - 10;
                    b.Top = topY;
                    topY += (b.ActualHeight > 0 ? b.ActualHeight : 82) + 4;
                }
            }
            catch { }
        }

        public static void ShowToast(NotificationItem item)
        {
            try
            {
                if (App.IsShuttingDown || Application.Current == null) return;
                while (_activeBanners.Count >= 4)
                    _activeBanners[0].Dismiss();

                var banner = new ToastBannerWindow(item);
                _activeBanners.Add(banner);
                ReflowAll();

                UiAnimationHelper.AnimatePopIn(banner, 125, slideY: -8, startScale: 0.96);
                banner.Show();
                ReflowAll();
                banner._closeTimer.Start();
            }
            catch { }
        }
    }
}
