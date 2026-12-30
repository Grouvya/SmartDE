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
        private readonly List<(IntPtr Thumb, IntPtr Hwnd, Border Slot)> _dwmThumbs = new();
        private bool _closed;
        private int _scanGeneration;
        internal System.Threading.Tasks.Task WindowRefresh { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

        public event Action<int>? WorkspaceSelected;
        public event Action<IntPtr, int>? WindowWorkspaceDropped;

        public WorkspaceOverviewWindow(int currentWorkspace)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Width = 1216;
            Height = 668;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Inter, Segoe UI Variable Text, Segoe UI");

            _root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 18),
                Background = ThemeEngine.BlendedBgBrush,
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
            grid.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, -17, 14, 0), Background = ThemeEngine.BorderBrush, Opacity = 0.4, IsHitTestVisible = false });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var wsIcon = new Image
            {
                Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-windows.png")),
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(wsIcon, BitmapScalingMode.HighQuality);
            titleRow.Children.Add(wsIcon);
            titleRow.Children.Add(new TextBlock
            {
                Text = "Workspace Overview",
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            header.Children.Add(titleRow);
            var closeBtn = new Button
            {
                Content = EmptyStateCard.MakeIcon("fm-close.png", 12),
                Padding = new Thickness(8, 5, 8, 5),
                HorizontalAlignment = HorizontalAlignment.Right,
                ToolTip = "Close",
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            closeBtn.Click += (_, _) => CloseSafe();
            var newWsBtn = new Button
            {
                Content = EmptyStateCard.MakeIconText("New workspace", "fm-plus.png", 12, 5),
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0, 0, 44, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = ThemeEngine.AccentBrush,
                Foreground = ThemeEngine.ContrastOnAccentBrush,
                BorderBrush = ThemeEngine.AccentBrush,
                BorderThickness = new Thickness(1),
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            newWsBtn.Click += (_, _) =>
            {
                int nextWs = Math.Max(3, ConfigService.Current.WorkspaceNames.Keys.DefaultIfEmpty(3).Max()) + 1;
                ConfigService.Current.WorkspaceNames[nextWs] = $"Workspace {nextWs}";
                ConfigService.Save();
                WorkspaceSelected?.Invoke(nextWs);
                CloseSafe();
            };
            header.Children.Add(newWsBtn);
            header.Children.Add(closeBtn);
            grid.Children.Add(header);

            var wsGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-6, 0, -6, 14) };
            int maxWs = Math.Max(4, ConfigService.Current.WorkspaceNames.Keys.DefaultIfEmpty(4).Max());
            for (int i = 1; i <= maxWs; i++)
            {
                int wsNum = i;
                bool active = wsNum == currentWorkspace;
                string lbl = ConfigService.Current.WorkspaceNames.TryGetValue(wsNum, out var n) && !string.IsNullOrWhiteSpace(n) ? n : $"Workspace {wsNum}";

                var previewCard = new Border
                {
                    Height = 196,
                    Margin = new Thickness(6),
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 12),
                    Background = ThemeEngine.BlendedBgBrush,
                    BorderBrush = active ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(active ? 2 : 1),
                    Padding = new Thickness(16),
                    Cursor = Cursors.Hand,
                    AllowDrop = true,
                    Child = new Grid
                    {
                        Children =
                        {
                            new TextBlock
                            {
                                Text = active ? $"{lbl}  /  Active" : lbl,
                                FontSize = 18.75,
                                FontWeight = FontWeights.SemiBold,
                                Foreground = active ? ThemeEngine.AccentBrush : ThemeEngine.TextBrush,
                                VerticalAlignment = VerticalAlignment.Bottom
                            },
                            new TextBlock
                            {
                                Text = wsNum.ToString(),
                                FontSize = 55,
                                FontWeight = FontWeights.Bold,
                                Foreground = active ? ThemeEngine.AccentBrush : ThemeEngine.TextSecondaryBrush,
                                Opacity = active ? 0.35 : 0.18,
                                HorizontalAlignment = HorizontalAlignment.Right,
                                VerticalAlignment = VerticalAlignment.Top
                            }
                        }
                    }
                };
                previewCard.DragOver += (_, de) =>
                {
                    if (de.Data.GetDataPresent("GrouvyaOverviewHwnd"))
                    {
                        previewCard.BorderBrush = ThemeEngine.SuccessBrush;
                        de.Effects = DragDropEffects.Move;
                        de.Handled = true;
                    }
                };
                previewCard.DragLeave += (_, _) =>
                {
                    previewCard.BorderBrush = active ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
                };
                previewCard.Drop += (_, de) =>
                {
                    previewCard.BorderBrush = active ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
                    if (de.Data.GetDataPresent("GrouvyaOverviewHwnd"))
                    {
                        IntPtr dragged = de.Data.GetData("GrouvyaOverviewHwnd") is IntPtr h ? h : IntPtr.Zero;
                        WorkspaceSelected?.Invoke(wsNum);
                        if (dragged != IntPtr.Zero)
                        {
                            WindowWorkspaceDropped?.Invoke(dragged, wsNum);
                            Win32ShellService.FocusWindow(dragged);
                        }
                        CloseSafe();
                    }
                };
                previewCard.MouseLeftButtonUp += (_, _) =>
                {
                    WorkspaceSelected?.Invoke(wsNum);
                    CloseSafe();
                };
                wsGrid.Children.Add(previewCard);
            }
            _wsBar = new StackPanel();
            _wsBar.Children.Add(wsGrid);
            Grid.SetRow(_wsBar, 1);
            grid.Children.Add(_wsBar);

            _thumbsPanel = new WrapPanel { Orientation = Orientation.Horizontal };
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _thumbsPanel };
            Grid.SetRow(scroll, 2);
            grid.Children.Add(scroll);

            _root.Child = grid;
            Content = _root;

            Action themeHandler = () => Dispatcher.BeginInvoke(() =>
            {
                _root.Background = ThemeEngine.BlendedBgBrush;
                _root.BorderBrush = ThemeEngine.BorderBrush;
                _root.CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 14);
                PopulateWindows();
            });
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) =>
            {
                _closed = true;
                ThemeEngine.ThemeChanged -= themeHandler;
                DetachPreviews();
            };

            KeyDown += (_, e) => { if (e.Key == Key.Escape) CloseSafe(); };
            Deactivated += (_, _) => CloseSafe();
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: !ThemeEngine.IsClassicRetroMode);
                PopulateWindows();
            };
        }

        private void PopulateWindows() => WindowRefresh = PopulateWindowsAsync();

        private async System.Threading.Tasks.Task PopulateWindowsAsync()
        {
            if (_closed) return;
            int generation = ++_scanGeneration;
            List<Models.RunningWindowInfo> wins;
            try
            {
                wins = await System.Threading.Tasks.Task.Run(() => Win32ShellService.GetOpenWindows()
                    .Where(w => !w.ProcessName.Equals("GrouvyaDesktop", StringComparison.OrdinalIgnoreCase))
                    .ToList());
            }
            catch (Exception ex)
            {
                if (_closed || generation != _scanGeneration) return;
                AppLog.Write($"Workspace window scan failed: {ex}");
                NotificationService.AddToast("Workspace Overview", "Could not load windows", ex.Message);
                return;
            }
            if (_closed || generation != _scanGeneration || App.IsShuttingDown) return;
            DetachPreviews();
            _thumbsPanel.Children.Clear();
            IntPtr hostHwnd = new WindowInteropHelper(this).Handle;

            if (wins.Count == 0)
            {
                _thumbsPanel.Children.Add(EmptyStateCard.Create(
                    "No open windows",
                    "Open an app to see and move it across workspaces.",
                    "🪟",
                    new Thickness(8)));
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
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 14),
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
                    FontSize = 14.375,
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
                    Content = EmptyStateCard.MakeIcon("fm-minimize.png", 10),
                    Padding = new Thickness(5, 2, 5, 2),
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
                    Content = EmptyStateCard.MakeIcon("fm-close.png", 10),
                    Padding = new Thickness(5, 2, 5, 2),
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
                    for (int i = _dwmThumbs.Count - 1; i >= 0; i--)
                    {
                        if (_dwmThumbs[i].Hwnd == captured.Hwnd)
                        {
                            try { DwmThumbnailHelper.DetachThumbnail(_dwmThumbs[i].Thumb); } catch { }
                            _dwmThumbs.RemoveAt(i);
                        }
                    }
                    _thumbsPanel.Children.Remove(card);
                    Dispatcher.BeginInvoke(() =>
                    {
                        foreach (var (t, _, s) in _dwmThumbs)
                            DwmThumbnailHelper.UpdateThumbnailBounds(this, t, s);
                    }, System.Windows.Threading.DispatcherPriority.Loaded);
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
                        if (_closed || !_thumbsPanel.Children.Contains(card) ||
                            _dwmThumbs.Any(t => t.Slot == thumbSlot)) return;
                        try
                        {
                            var hThumb = DwmThumbnailHelper.AttachThumbnail(this, captured.Hwnd, thumbSlot);
                            if (hThumb != IntPtr.Zero)
                            {
                                thumbSlot.Child = null;
                                _dwmThumbs.Add((hThumb, captured.Hwnd, thumbSlot));
                            }
                        }
                        catch { }
                    };
                }
            }
        }

        private void DetachPreviews()
        {
            foreach (var (t, _, _) in _dwmThumbs)
            {
                try { DwmThumbnailHelper.DetachThumbnail(t); } catch { }
            }
            _dwmThumbs.Clear();
        }

        private void CloseSafe()
        {
            if (_closed) return;
            _closed = true;
            try { Close(); } catch { }
        }
    }
}
