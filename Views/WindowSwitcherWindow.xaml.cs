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
            ContentAwareWindowHelper.Attach(this);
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
        private IntPtr _foregroundBeforeOpen;
        private string _emptyMessage = "No open windows.";

        public async void OpenSwitcher()
        {
            if (IsVisible)
            {
                HideSwitcher();
                return;
            }

            int request = ++_scanRequest;
            _foregroundBeforeOpen = Win32ShellService.GetForegroundWindowHandle();
            _allWindows = new();
            _emptyMessage = "Loading windows…";
            TxtSwitchFilter.Text = "";
            RenderFilteredWindows("");

            Show();
            PlaceOnCursorMonitor();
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
            // Preselect the previous window so Enter switches away from the current one.
            _selectedIndex = string.IsNullOrEmpty(q) && _windows.Count > 1 && _windows[0].Hwnd == _foregroundBeforeOpen ? 1 : 0;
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
                card.MouseMove += (_, me) =>
                {
                    // Ignore the synthetic move WPF raises when cards appear under a resting cursor.
                    var pos = me.GetPosition(this);
                    if (pos == _lastMouse) return;
                    bool first = double.IsNaN(_lastMouse.X);
                    _lastMouse = pos;
                    if (first || _selectedIndex == idx) return;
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
        private Point _lastMouse = new(double.NaN, double.NaN);

        private void PlaceOnCursorMonitor()
        {
            var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
            var wa = screen.WorkingArea;
            double scale = MonitorPlacement.GetScale(screen.Bounds);
            int w = Math.Max(1, (int)Math.Round((ActualWidth > 1 ? ActualWidth : Width) * scale));
            int h = Math.Max(1, (int)Math.Round((ActualHeight > 1 ? ActualHeight : Height) * scale));
            int left = wa.Left + Math.Max(0, (wa.Width - w) / 2);
            int top = wa.Top + Math.Max(0, (wa.Height - h) / 2);
            MonitorPlacement.Place(this, new System.Drawing.Rectangle(left, top, w, h));
        }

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
            _lastMouse = new Point(double.NaN, double.NaN);
            System.Threading.Interlocked.Increment(ref _thumbRenderGen);
            DetachAll();
            if (IsVisible) Hide();
        }

        private void MoveSelection(int delta)
        {
            _selectedIndex = ((_selectedIndex + delta) % _windows.Count + _windows.Count) % _windows.Count;
            HighlightSelected();
            if (CardsPanel.Children[_selectedIndex] is FrameworkElement card) card.BringIntoView();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            bool has = _windows.Count > 0 && _selectedIndex < _windows.Count;
            // While editing filter text, these keys belong to the text box.
            bool editing = TxtSwitchFilter.IsKeyboardFocused && TxtSwitchFilter.Text.Length > 0;
            int perRow = Math.Max(1, (int)(CardsPanel.ActualWidth / 252));
            switch (e.Key)
            {
                case Key.Escape: HideSwitcher(); break;
                case Key.Right when has && !editing: MoveSelection(1); break;
                case Key.Left when has && !editing: MoveSelection(-1); break;
                case Key.Tab when has: MoveSelection(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); break;
                case Key.Down when has: MoveSelection(_selectedIndex + perRow < _windows.Count ? perRow : _windows.Count - 1 - _selectedIndex); break;
                case Key.Up when has: MoveSelection(_selectedIndex >= perRow ? -perRow : -_selectedIndex); break;
                case Key.Enter when has && e.OriginalSource is not Button:
                    Win32ShellService.FocusWindow(_windows[_selectedIndex].Hwnd);
                    HideSwitcher();
                    break;
                case Key.Delete when has && !editing:
                    if (e.IsRepeat) break;
                    var target = _windows[_selectedIndex];
                    int keep = _selectedIndex;
                    Win32ShellService.CloseWindow(target.Hwnd);
                    _allWindows.Remove(target);
                    RenderFilteredWindows(TxtSwitchFilter.Text);
                    if (_windows.Count > 0)
                    {
                        _selectedIndex = Math.Min(keep, _windows.Count - 1);
                        HighlightSelected();
                    }
                    break;
                default: return;
            }
            e.Handled = true;
        }

        private void BtnCascade_Click(object sender, RoutedEventArgs e)
        {
            Win32ShellService.SaveWindowBoundsSnapshot(_windows);
            Win32ShellService.CascadeStackWindows(_windows);
            HideSwitcher();
        }

        private void BtnTile_Click(object sender, RoutedEventArgs e)
        {
            Win32ShellService.SaveWindowBoundsSnapshot(_windows);
            Win32ShellService.TileWindowsGrid(_windows);
            HideSwitcher();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => HideSwitcher();
    }
}
