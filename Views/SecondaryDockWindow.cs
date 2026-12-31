using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GrouvyaDesktop.Models;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public class SecondaryDockWindow : Window
    {
        public bool AllowHostClose { get; set; }
        private readonly Border _pill;
        private readonly StackPanel _icons;
        private readonly Action _reposition;
        private readonly System.Windows.Forms.Screen _screen;
        private readonly DispatcherTimer _runningTimer;
        private double _dockHeight = 80;
        private string _runningSignature = "";
        private List<RunningWindowInfo> _screenWindows = new();
        private int _scanGeneration;

        public SecondaryDockWindow(System.Windows.Forms.Screen screen)
        {
            _screen = screen;
            ShowActivated = false;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Height = 80;

            _icons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var pillWrap = new Grid();
            var topHairline = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, -5, 12, 0), Opacity = 0.4, IsHitTestVisible = false };
            topHairline.SetResourceReference(Border.BackgroundProperty, "ThemeBorderBrush");
            pillWrap.Children.Add(topHairline);
            pillWrap.Children.Add(_icons);
            _pill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 16),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(10, 6, 10, 6),
                Child = pillWrap
            };
            // Shrinks the row when more apps are pinned than fit across the monitor.
            var fit = new Viewbox
            {
                Child = _pill, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom
            };
            Content = new Grid { Children = { fit } };

            Closing += (_, e) => { if (!AllowHostClose && !App.IsShuttingDown) e.Cancel = true; };
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: false);
            };
            var bounds = screen.Bounds;
            _reposition = MonitorPlacement.Pin(this, () =>
                MonitorPlacement.EdgeStrip(bounds, _dockHeight, MonitorPlacement.GetScale(bounds), bottom: true));

            ApplyTheme();
            RenderPinned();
            Action themeHandler = () => Dispatcher.BeginInvoke(() => { ApplyTheme(); RenderPinned(); });
            Action pinsChangedHandler = () => Dispatcher.BeginInvoke(RenderPinned);
            ThemeEngine.ThemeChanged += themeHandler;
            DockWindow.PinnedAppsChanged += pinsChangedHandler;
            _runningTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _runningTimer.Tick += (_, _) => RefreshRunningIfChanged();
            Loaded += (_, _) => { RefreshRunningIfChanged(); _runningTimer.Start(); };
            Closed += (_, _) =>
            {
                _runningTimer.Stop();
                ThemeEngine.ThemeChanged -= themeHandler;
                DockWindow.PinnedAppsChanged -= pinsChangedHandler;
            };
        }

        private void RefreshRunningIfChanged()
        {
            int generation = ++_scanGeneration;
            var bounds = _screen.Bounds;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                List<RunningWindowInfo> windows;
                try
                {
                    windows = ScanWindows(bounds);
                    DockAppMatcher.ResolveAumids(windows);
                }
                catch { return; }
                string signature = string.Join("|", windows.Select(w => $"{w.Hwnd}:{w.ProcessId}:{w.IsMinimized}"));
                Dispatcher.BeginInvoke(() =>
                {
                    if (generation != _scanGeneration || signature == _runningSignature) return;
                    _runningSignature = signature;
                    _screenWindows = windows;
                    RenderPinned();
                });
            });
        }

        private List<RunningWindowInfo> WindowsForPin(PinnedApp pin)
        {
            var pins = ConfigService.Current.PinnedApps.Where(p => p != null && !string.IsNullOrWhiteSpace(p.ExecutablePath)).ToList();
            int index = pins.FindIndex(p => DockAppMatcher.SamePin(p, pin.ExecutablePath, pin.Arguments));
            if (index < 0) return new List<RunningWindowInfo>();
            var assigned = DockAppMatcher.Assign(pins, _screenWindows, DockAppMatcher.CachedAumid);
            return assigned[index];
        }

        private void ActivatePin(PinnedApp pin, bool newInstance = false)
        {
            if (!newInstance)
            {
                var open = WindowsForPin(pin);
                if (open.Count > 0)
                {
                    var target = open[0];
                    IntPtr fg = DockAppMatcher.GetForegroundWindow();
                    if (!DockAppMatcher.IsIconic(target.Hwnd) &&
                        (fg == target.Hwnd || DockAppMatcher.RootOwner(fg) == target.Hwnd))
                    {
                        Win32ShellService.MinimizeWindow(target.Hwnd);
                        return;
                    }
                    Win32ShellService.FocusWindow(target.Hwnd);
                    return;
                }
            }
            LaunchOntoThisScreen(pin);
        }

        private void LaunchOntoThisScreen(PinnedApp pin)
        {
            var bounds = _screen.WorkingArea;
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                HashSet<IntPtr> before;
                try { before = Win32ShellService.GetOpenWindows(includeIcons: false).Select(w => w.Hwnd).ToHashSet(); }
                catch { before = new HashSet<IntPtr>(); }
                await Dispatcher.InvokeAsync(() => Win32ShellService.Launch(pin.ExecutablePath, pin.Arguments, displayName: pin.Name));
                for (int i = 0; i < 20; i++)
                {
                    await System.Threading.Tasks.Task.Delay(150);
                    RunningWindowInfo? match = null;
                    try
                    {
                        var fresh = Win32ShellService.GetOpenWindows(includeIcons: false).Where(w => !before.Contains(w.Hwnd)).ToList();
                        DockAppMatcher.ResolveAumids(fresh);
                        match = fresh.FirstOrDefault(w => DockAppMatcher.Score(pin, w, DockAppMatcher.CachedAumid(w)) > 0);
                    }
                    catch { }
                    if (match == null) continue;
                    var hwnd = match.Hwnd;
                    await Dispatcher.InvokeAsync(() =>
                    {
                        var current = Win32ShellService.GetWindowBounds(hwnd);
                        int width = current is { Width: > 200 } ? current.Value.Width : Math.Min(1100, bounds.Width - 80);
                        int height = current is { Height: > 160 } ? current.Value.Height : Math.Min(720, bounds.Height - 80);
                        int x = bounds.Left + Math.Max(0, (bounds.Width - width) / 2);
                        int y = bounds.Top + Math.Max(0, (bounds.Height - height) / 2);
                        Win32ShellService.MoveResizeWindow(hwnd, x, y, width, height);
                        Win32ShellService.FocusWindow(hwnd);
                    });
                    return;
                }
            });
        }

        private static List<RunningWindowInfo> ScanWindows(System.Drawing.Rectangle bounds)
        {
            return Win32ShellService.GetOpenWindows(includeIcons: false)
                .Where(w =>
                {
                    try { return System.Windows.Forms.Screen.FromHandle(w.Hwnd).Bounds == bounds; }
                    catch { return false; }
                })
                .ToList();
        }

        public void CloseForDisplayChange()
        {
            AllowHostClose = true;
            Close();
        }

        public void ApplyTheme()
        {
            _pill.Background = ThemeEngine.BlendedBgBrush;
            _pill.BorderBrush = ThemeEngine.BorderBrush;
            _pill.BorderThickness = new Thickness(ThemeEngine.IsClassicRetroMode ? 2 : 1);
            _pill.CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 12 : 18);
            _pill.Effect = ThemeEngine.IsClassicRetroMode ? ThemeEngine.CreateClassicShadowEffect() : null;
        }

        public void ApplyDockPreferences()
        {
            ApplyTheme();
            RenderPinned();
        }

        private void RenderPinned()
        {
            _icons.Children.Clear();
            int sz = Math.Clamp(ConfigService.Current.DockIconSize, 38, 64);
            int imgSz = Math.Max(22, sz - 18);
            double needed = Math.Max(80, sz + 24); // padding, border and margin around the tiles
            if (needed != _dockHeight)
            {
                _dockHeight = needed;
                Height = needed;
                if (IsLoaded) _reposition();
            }
            foreach (var pin in ConfigService.Current.PinnedApps)
            {
                if (pin == null || string.IsNullOrWhiteSpace(pin.ExecutablePath)) continue;
                ImageSource? icon = null;
                if (!string.IsNullOrWhiteSpace(pin.IconPath))
                    icon = DockAppMatcher.LoadPinIcon(pin.IconPath);
                icon ??= DockAppMatcher.LoadPinIcon(pin.ExecutablePath);
                icon ??= ColorfulIconHelper.GetAppLogo();

                var tile = new Border
                {
                    Width = sz,
                    Height = sz,
                    Margin = new Thickness(3, 0, 3, 0),
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    ToolTip = pin.Name
                };
                var img = new Image
                {
                    Source = icon,
                    Width = imgSz,
                    Height = imgSz,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                tile.Child = img;
                tile.MouseEnter += (_, _) => tile.Background = ThemeEngine.SurfaceHoverBrush;
                tile.MouseLeave += (_, _) => tile.Background = Brushes.Transparent;
                bool pressed = false;
                tile.MouseLeftButtonDown += (_, _) => pressed = true;
                tile.MouseLeave += (_, _) => pressed = false;
                tile.MouseLeftButtonUp += (_, _) =>
                {
                    if (!pressed) return;
                    pressed = false;
                    ActivatePin(pin);
                };
                tile.MouseDown += (_, me) =>
                {
                    if (me.ChangedButton == MouseButton.Middle)
                    {
                        ActivatePin(pin, newInstance: true);
                        me.Handled = true;
                    }
                };
                _icons.Children.Add(tile);
            }

            var pins = ConfigService.Current.PinnedApps.Where(p => p != null && !string.IsNullOrWhiteSpace(p.ExecutablePath)).ToList();
            var claimed = new HashSet<IntPtr>(DockAppMatcher.Assign(pins, _screenWindows, DockAppMatcher.CachedAumid).SelectMany(list => list).Select(w => w.Hwnd));
            foreach (var group in _screenWindows
                .Where(w => !claimed.Contains(w.Hwnd))
                .GroupBy(DockAppMatcher.GroupKey, StringComparer.OrdinalIgnoreCase))
            {
                var windows = group.ToList();
                var first = windows[0];
                ImageSource? icon = windows.Select(w => w.Icon).FirstOrDefault(i => i != null)
                    ?? DockAppMatcher.LoadPinIcon(first.ExecutablePath)
                    ?? ColorfulIconHelper.GetAppLogo();
                var tile = new Border
                {
                    Width = sz,
                    Height = sz,
                    Margin = new Thickness(3, 0, 3, 0),
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    ToolTip = string.IsNullOrWhiteSpace(first.Title) ? first.ProcessName : first.Title
                };
                var img = new Image
                {
                    Source = icon,
                    Width = imgSz,
                    Height = imgSz,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                tile.Child = img;
                tile.MouseEnter += (_, _) => tile.Background = ThemeEngine.SurfaceHoverBrush;
                tile.MouseLeave += (_, _) => tile.Background = Brushes.Transparent;
                IntPtr hwnd = first.Hwnd;
                tile.MouseLeftButtonUp += (_, _) => Win32ShellService.FocusWindow(hwnd);
                _icons.Children.Add(tile);
            }
            _pill.Visibility = _icons.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
