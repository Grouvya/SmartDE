using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Models;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class WindowSwitcherWindow : Window
    {
        private readonly List<IntPtr> _thumbIds = new();
        private List<RunningWindowInfo> _allWindows = new();
        private List<RunningWindowInfo> _windows = new();
        private int _selectedIndex = 0;

        public WindowSwitcherWindow()
        {
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this, preferredWidth: 860, preferredHeight: 520);
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: true);
            };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; HideSwitcher(); } };
            Deactivated += (_, _) => HideSwitcher();
            Action themeHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) => ThemeEngine.ThemeChanged -= themeHandler;
            ApplyTheme();
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            RootBorder.Background = ThemeEngine.BlendedBgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            RootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            RootBorder.CornerRadius = new CornerRadius(classic ? 0 : 16);
            RootBorder.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5 };
            TxtTitle.Foreground = ThemeEngine.TextBrush;
            TxtSwitchFilter.Background = ThemeEngine.SurfaceBrush;
            TxtSwitchFilter.Foreground = ThemeEngine.TextBrush;
            TxtSwitchFilter.CaretBrush = ThemeEngine.TextBrush;
            TxtSwitchFilter.BorderBrush = ThemeEngine.BorderBrush;
            foreach (var b in new[] { BtnCascade, BtnTile, BtnClose })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = ThemeEngine.TextBrush;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
            IconSwitchCascade.Source = EmptyStateCard.GetIcon("fm-grid.png");
            IconSwitchTile.Source = EmptyStateCard.GetIcon("fm-tile.png");
        }

        private int _scanRequest;
        private string _emptyMessage = "No open windows.";

        public async void OpenSwitcher()
        {
            if (IsVisible)
            {
                HideSwitcher();
                return;
            }

            int request = ++_scanRequest;
            _allWindows = new();
            _emptyMessage = "Loading windows…";
            TxtSwitchFilter.Text = "";
            RenderFilteredWindows("");

            Show();
            UiAnimationHelper.AnimateFadeIn(this, 130);
            Activate();
            TxtSwitchFilter.Focus();
            try
            {
                var windows = await System.Threading.Tasks.Task.Run(
                    () => Win32ShellService.GetOpenWindows(forceRefresh: true));
                if (request != _scanRequest || !IsVisible || App.IsShuttingDown) return;
                _allWindows = windows;
                _emptyMessage = "No open windows.";
            }
            catch (Exception ex)
            {
                if (request != _scanRequest || !IsVisible || App.IsShuttingDown) return;
                AppLog.Write($"Window switcher scan failed: {ex}");
                _emptyMessage = "Could not load windows. Reopen the switcher to retry.";
            }
            RenderFilteredWindows(TxtSwitchFilter.Text);
        }

        private void TxtSwitchFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (IsVisible) RenderFilteredWindows(TxtSwitchFilter.Text);
        }

        private void RenderFilteredWindows(string query)
        {
            DetachAll();
            string q = query.Trim();
            _windows = string.IsNullOrEmpty(q)
                ? _allWindows
                : _allWindows.FindAll(w => w.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || w.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase));
            _selectedIndex = 0;
            BtnTile.IsEnabled = BtnCascade.IsEnabled = _windows.Count > 0;
            CardsPanel.Children.Clear();

            var slots = new List<(Border Slot, IntPtr Hwnd)>();
            for (int i = 0; i < _windows.Count; i++)
            {
                var w = _windows[i];
                int idx = i;
                var card = new Border
                {
                    Width = 240,
                    Margin = new Thickness(6),
                    Padding = new Thickness(8),
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 12),
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = i == _selectedIndex ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(i == _selectedIndex ? 2 : 1),
                    Cursor = Cursors.Hand
                };

                var sp = new StackPanel();
                var top = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                if (w.Icon != null)
                {
                    var img = new Image { Source = w.Icon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    Grid.SetColumn(img, 0);
                    top.Children.Add(img);
                }

                var title = new TextBlock
                {
                    Text = w.Title,
                    Foreground = ThemeEngine.TextBrush,
                    FontSize = 14.375,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(title, 1);
                top.Children.Add(title);

                var cardActions = new StackPanel { Orientation = Orientation.Horizontal };
                var minBtn = new Button
                {
                    Content = EmptyStateCard.MakeIcon("fm-minimize.png", 10),
                    Padding = new Thickness(6, 3, 6, 3),
                    Margin = new Thickness(4, 0, 0, 0),
                    Background = ThemeEngine.BgBrush,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    Cursor = Cursors.Hand,
                    ToolTip = "Minimize Window"
                };
                minBtn.Click += (_, e) =>
                {
                    e.Handled = true;
                    Win32ShellService.MinimizeWindow(w.Hwnd);
                    HideSwitcher();
                };
                var closeBtn = new Button
                {
                    Content = EmptyStateCard.MakeIcon("fm-close.png", 10),
                    Padding = new Thickness(6, 3, 6, 3),
                    Margin = new Thickness(4, 0, 0, 0),
                    Background = ThemeEngine.BgBrush,
                    Foreground = ThemeEngine.DangerBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    Cursor = Cursors.Hand,
                    ToolTip = "Close Window"
                };
                closeBtn.Click += (_, e) =>
                {
                    e.Handled = true;
                    Win32ShellService.CloseWindow(w.Hwnd);
                    HideSwitcher();
                };
                cardActions.Children.Add(minBtn);
                cardActions.Children.Add(closeBtn);
                Grid.SetColumn(cardActions, 2);
                top.Children.Add(cardActions);
                sp.Children.Add(top);

                var thumbSlot = new Border
                {
                    Height = 130,
                    CornerRadius = new CornerRadius(8),
                    Background = ThemeEngine.BgBrush
                };
                slots.Add((thumbSlot, w.Hwnd));
                sp.Children.Add(thumbSlot);

                card.Child = sp;
                card.MouseEnter += (_, _) =>
                {
                    _selectedIndex = idx;
                    HighlightSelected();
                };
                card.MouseLeftButtonUp += (_, _) =>
                {
                    Win32ShellService.FocusWindow(w.Hwnd);
                    HideSwitcher();
                };
                CardsPanel.Children.Add(card);
            }

            if (_windows.Count == 0)
            {
                CardsPanel.Children.Add(new TextBlock
                {
                    Text = _allWindows.Count == 0 ? _emptyMessage : "No matching windows.",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    FontSize = 17.5,
                    Margin = new Thickness(20)
                });
            }

            int renderGen = System.Threading.Interlocked.Increment(ref _thumbRenderGen);
            Dispatcher.BeginInvoke(() =>
            {
                if (!IsVisible || renderGen != System.Threading.Volatile.Read(ref _thumbRenderGen))
                    return;
                foreach (var (slot, hwnd) in slots)
                {
                    var tid = DwmThumbnailHelper.AttachThumbnail(this, hwnd, slot);
                    if (tid != IntPtr.Zero) _thumbIds.Add(tid);
                }
            });
        }

        private int _thumbRenderGen;

        private void HighlightSelected()
        {
            for (int i = 0; i < CardsPanel.Children.Count; i++)
            {
                if (CardsPanel.Children[i] is Border b)
                {
                    bool sel = i == _selectedIndex;
                    b.BorderBrush = sel ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
                    b.BorderThickness = new Thickness(sel ? 2 : 1);
                    b.Effect = sel
                        ? new System.Windows.Media.Effects.DropShadowEffect
                        {
                            Color = ThemeEngine.AccentBrush.Color,
                            BlurRadius = 14,
                            ShadowDepth = 0,
                            Opacity = 0.5
                        }
                        : null;
                }
            }
        }

        private void DetachAll()
        {
            foreach (var id in _thumbIds) DwmThumbnailHelper.DetachThumbnail(id);
            _thumbIds.Clear();
        }

        public void HideSwitcher()
        {
            ++_scanRequest;
            System.Threading.Interlocked.Increment(ref _thumbRenderGen);
            DetachAll();
            if (IsVisible) Hide();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                HideSwitcher();
            }
            else if (e.Key == Key.Right && _windows.Count > 0)
            {
                _selectedIndex = (_selectedIndex + 1) % _windows.Count;
                HighlightSelected();
            }
            else if (e.Key == Key.Left && _windows.Count > 0)
            {
                _selectedIndex = (_selectedIndex - 1 + _windows.Count) % _windows.Count;
                HighlightSelected();
            }
            else if (e.Key == Key.Enter && _windows.Count > 0 && _selectedIndex < _windows.Count)
            {
                Win32ShellService.FocusWindow(_windows[_selectedIndex].Hwnd);
                HideSwitcher();
            }
            else if (e.Key == Key.Delete && _windows.Count > 0 && _selectedIndex < _windows.Count)
            {
                var target = _windows[_selectedIndex];
                Win32ShellService.CloseWindow(target.Hwnd);
                _allWindows.Remove(target);
                RenderFilteredWindows(TxtSwitchFilter.Text);
            }
        }

        private void BtnCascade_Click(object sender, RoutedEventArgs e)
        {
            Win32ShellService.CascadeStackWindows(_windows);
            HideSwitcher();
        }

        private void BtnTile_Click(object sender, RoutedEventArgs e)
        {
            Win32ShellService.TileWindowsGrid(_windows);
            HideSwitcher();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => HideSwitcher();
    }
}
