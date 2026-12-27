using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    /// <summary>
    /// Native Smart DE Workspace Overview with live DWM window thumbnails,
    /// workspace switching pills, and click-to-focus.
    /// </summary>
    public sealed class WorkspaceOverviewWindow : Window
    {
        private readonly Border _root;
        private readonly WrapPanel _thumbsPanel;
        private readonly StackPanel _wsBar;
        private readonly List<(IntPtr Thumb, IntPtr Hwnd)> _dwmThumbs = new();
        private bool _closed;

        public event Action<int>? WorkspaceSelected;

        public WorkspaceOverviewWindow(int currentWorkspace)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 860;
            Height = 520;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            _root = new Border
            {
                CornerRadius = new CornerRadius(18),
                Background = ThemeEngine.PanelBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18),
                Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 26,
                    ShadowDepth = 6,
                    Opacity = 0.5
                }
            };

            var grid = new Grid();
            grid.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, -17, 14, 0), Background = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)), IsHitTestVisible = false });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            header.Children.Add(new TextBlock
            {
                Text = "Workspace Overview",
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            var closeBtn = new Button
            {
                Content = "✕",
                Padding = new Thickness(8, 4, 8, 4),
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            closeBtn.Click += (_, _) => CloseSafe();
            header.Children.Add(closeBtn);
            grid.Children.Add(header);

            _wsBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            int maxWs = Math.Max(3, ConfigService.Current.WorkspaceNames.Keys.DefaultIfEmpty(3).Max());
            for (int i = 1; i <= maxWs; i++)
            {
                int wsNum = i;
                bool active = wsNum == currentWorkspace;
                string lbl = ConfigService.Current.WorkspaceNames.TryGetValue(wsNum, out var n) && !string.IsNullOrWhiteSpace(n) ? n : $"WS {wsNum}";
                var b = new Button
                {
                    Content = lbl,
                    Padding = new Thickness(12, 6, 12, 6),
                    Margin = new Thickness(0, 0, 6, 0),
                    Background = active ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush,
                    Foreground = active ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
                    BorderBrush = active ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold,
                    Cursor = Cursors.Hand,
                    AllowDrop = true
                };
                b.DragOver += (_, de) =>
                {
                    if (de.Data.GetDataPresent("GrouvyaOverviewHwnd")) { de.Effects = DragDropEffects.Move; de.Handled = true; }
                };
                b.Drop += (_, de) =>
                {
                    if (de.Data.GetDataPresent("GrouvyaOverviewHwnd"))
                    {
                        WorkspaceSelected?.Invoke(wsNum);
                        CloseSafe();
                    }
                };
                b.Click += (_, _) =>
                {
                    WorkspaceSelected?.Invoke(wsNum);
                    CloseSafe();
                };
                _wsBar.Children.Add(b);
            }
            Grid.SetRow(_wsBar, 1);
            grid.Children.Add(_wsBar);

            _thumbsPanel = new WrapPanel { Orientation = Orientation.Horizontal };
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _thumbsPanel };
            Grid.SetRow(scroll, 2);
            grid.Children.Add(scroll);

            _root.Child = grid;
            Content = _root;

            KeyDown += (_, e) => { if (e.Key == Key.Escape) CloseSafe(); };
            Deactivated += (_, _) => CloseSafe();
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: true);
                PopulateWindows();
            };
        }

        private void PopulateWindows()
        {
            _thumbsPanel.Children.Clear();
            IntPtr hostHwnd = new WindowInteropHelper(this).Handle;
            var wins = Win32ShellService.GetOpenWindows()
                .Where(w => !w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (wins.Count == 0)
            {
                _thumbsPanel.Children.Add(new TextBlock
                {
                    Text = "No open windows on this workspace.",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    FontSize = 13,
                    Margin = new Thickness(8)
                });
                return;
            }

            foreach (var w in wins)
            {
                var captured = w;
                var card = new Border
                {
                    Width = 250,
                    Height = 168,
                    Margin = new Thickness(6),
                    CornerRadius = new CornerRadius(14),
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = captured.IsActive ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(captured.IsActive ? 1.5 : 1),
                    Padding = new Thickness(8),
                    Cursor = Cursors.Hand
                };
                var sp = new Grid();
                sp.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                sp.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

                var titleRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                if (captured.Icon != null)
                    titleRow.Children.Add(new Image { Source = captured.Icon, Width = 15, Height = 15, Margin = new Thickness(0, 0, 6, 0) });
                var titleTb = new TextBlock
                {
                    Text = captured.Title,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeEngine.TextBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(titleTb, 1);
                titleRow.Children.Add(titleTb);
                var cardBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed };
                Grid.SetColumn(cardBtns, 2);
                var minWinBtn = new Button
                {
                    Content = "—",
                    FontSize = 10,
                    Padding = new Thickness(5, 1, 5, 1),
                    Background = Brushes.Transparent,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = "Minimize Window"
                };
                minWinBtn.Click += (_, ev) =>
                {
                    ev.Handled = true;
                    Win32ShellService.MinimizeWindow(captured.Hwnd);
                    card.Opacity = 0.55;
                };
                var closeWinBtn = new Button
                {
                    Content = "✕",
                    FontSize = 10,
                    Padding = new Thickness(5, 1, 5, 1),
                    Background = Brushes.Transparent,
                    Foreground = ThemeEngine.DangerBrush,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = "Close Window"
                };
                closeWinBtn.Click += (_, ev) =>
                {
                    ev.Handled = true;
                    Win32ShellService.CloseWindow(captured.Hwnd);
                    _thumbsPanel.Children.Remove(card);
                };
                cardBtns.Children.Add(minWinBtn);
                cardBtns.Children.Add(closeWinBtn);
                titleRow.Children.Add(cardBtns);
                card.MouseEnter += (_, _) => cardBtns.Visibility = Visibility.Visible;
                card.MouseLeave += (_, _) => cardBtns.Visibility = Visibility.Collapsed;
                sp.Children.Add(titleRow);

                var thumbSlot = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = ThemeEngine.BgBrush,
                    ClipToBounds = true
                };
                Grid.SetRow(thumbSlot, 1);
                sp.Children.Add(thumbSlot);

                if (captured.Icon != null)
                {
                    thumbSlot.Child = new Image
                    {
                        Source = captured.Icon,
                        Width = 42,
                        Height = 42,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        Opacity = 0.85
                    };
                }

                card.Child = sp;
                Point dragPt = default;
                card.PreviewMouseLeftButtonDown += (_, ev) => dragPt = ev.GetPosition(card);
                card.MouseMove += (_, ev) =>
                {
                    if (ev.LeftButton == MouseButtonState.Pressed)
                    {
                        var cur = ev.GetPosition(card);
                        if (Math.Abs(cur.X - dragPt.X) > 10 || Math.Abs(cur.Y - dragPt.Y) > 10)
                            DragDrop.DoDragDrop(card, new DataObject("GrouvyaOverviewHwnd", captured.Hwnd), DragDropEffects.Move);
                    }
                };
                card.MouseLeftButtonUp += (_, _) =>
                {
                    Win32ShellService.FocusWindow(captured.Hwnd);
                    CloseSafe();
                };
                _thumbsPanel.Children.Add(card);

                if (hostHwnd != IntPtr.Zero && !captured.IsMinimized)
                {
                    thumbSlot.Loaded += (_, _) =>
                    {
                        try
                        {
                            var hThumb = DwmThumbnailHelper.AttachThumbnail(this, captured.Hwnd, thumbSlot);
                            if (hThumb != IntPtr.Zero)
                            {
                                thumbSlot.Child = null;
                                _dwmThumbs.Add((hThumb, captured.Hwnd));
                            }
                        }
                        catch { }
                    };
                }
            }
        }

        private void CloseSafe()
        {
            if (_closed) return;
            _closed = true;
            foreach (var (t, _) in _dwmThumbs)
            {
                try { DwmThumbnailHelper.DetachThumbnail(t); } catch { }
            }
            _dwmThumbs.Clear();
            try { Close(); } catch { }
        }
    }
}
