using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Text.RegularExpressions;
using GrouvyaDesktop.Models;
using GrouvyaDesktop.Services;
using Path = System.IO.Path;

namespace GrouvyaDesktop.Views
{
    public partial class DockWindow : Window
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetCursorPos(out POINT lpPoint);

        private readonly DispatcherTimer _refreshTimer;
        private readonly DispatcherTimer _autoHideTimer;
        private List<DockItemViewModel> _items = new();
        private string _lastSignature = "";
        private Point _dragStart;
        private QuickFlyoutWindow? _stackFlyout;
        private bool _isDockShown = true;
        private DateTime _lastHoverUtc = DateTime.UtcNow;
        private double _scaleX = 1.0;
        private double _scaleY = 1.0;
        private System.Drawing.Rectangle _screenBounds = new(0, 0, 1920, 1080);
        private HashSet<uint> _audioPids = new();
        private HashSet<string> _audioNames = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _unpinnedOrder = new();
        private IntPtr _dockHwnd;
        private IntPtr _foregroundBeforeDock;
        private IntPtr _foregroundAtPress;
        private bool _pressed;
        private bool _dragging;
        private DateTime _pressedUtc;
        private ContextMenu? _openMenu;
        private string? _stackItemId;
        private string? _stackDismissedId;
        private DateTime _stackDismissedUtc;
        private HashSet<(IntPtr, uint)> _knownHwnds = new();
        private bool _firstWindowScan = true;
        private int _dockTickCount = 0;
        private bool _windowScanInFlight;
        private bool _forceWindowScanQueued;
        // Other shell probes can block the shared thread pool for seconds.
        // Reuse one worker. RefreshDock coalesces requests while it is busy.
        private readonly System.Collections.Concurrent.BlockingCollection<Action> _scanQueue = new(1);
        private bool _taskbarRevealedForUac;
        private readonly HashSet<string> _dockActivationsInFlight = new(StringComparer.OrdinalIgnoreCase);

        public DockWindow()
        {
            InitializeComponent();
            Closing += (_, e) => { if (!App.IsShuttingDown) e.Cancel = true; else CloseDockThumbnails(); };
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                PositionDockToBottom();
                ApplyDockAppBar();
                ThemeEngine.ApplyGlassBackdrop(this, rounded: false);
                var hwndSrc = System.Windows.Interop.HwndSource.FromHwnd(
                    new System.Windows.Interop.WindowInteropHelper(this).Handle);
                _dockHwnd = hwndSrc?.Handle ?? IntPtr.Zero;
                hwndSrc?.AddHook(DockWndProc);
            };
            Loaded += (_, _) => PositionDockToBottom();
            SizeChanged += (_, _) => UpdateDockViewport();

            // 19.9.0: cursor-driven continuous dock magnification.
            AppIconsPanel.MouseMove += AppIconsPanel_MouseMove;
            AppIconsPanel.MouseLeave += (_, _) => ResetDockMagnification();
            AppIconsScroll.PreviewMouseWheel += (_, e) =>
            {
                if (AppIconsScroll.ScrollableWidth <= 0) return;
                double pitch = DockPitch;
                double step = Math.Sign(e.Delta) * Math.Max(1, Math.Round(Math.Abs(e.Delta) / 120.0));
                AppIconsScroll.ScrollToHorizontalOffset((Math.Round(AppIconsScroll.HorizontalOffset / pitch) - step) * pitch);
                e.Handled = true;
            };

            ApplyTheme();
            Action themeHandler = ThemeEngine.QueueRefresh(this, () =>
            {
                ApplyTheme();
                DockAppMatcher.ClearIconCache();
                RefreshDock(force: true);
            });
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) =>
            {
                ThemeEngine.ThemeChanged -= themeHandler;
                _scanQueue.CompleteAdding();
                _refreshTimer?.Stop();
                _autoHideTimer?.Stop();
                _previewHideTimer?.Stop();
                CloseDockThumbnails();
            };

            var queue = _scanQueue;
            var worker = new System.Threading.Thread(() =>
            {
                foreach (var scan in queue.GetConsumingEnumerable()) scan();
            }) { IsBackground = true, Name = "Smart DE dock scan" };
            worker.Start();
            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _refreshTimer.Tick += (_, _) => RefreshDock(force: false);
            _refreshTimer.Start();
            RefreshDock(force: true);

            BtnTrash.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                var m = new ContextMenu();
                var miOpen = new MenuItem { Header = "Open Recycle Bin", Icon = EmptyStateCard.MakeIcon("fm-trash.png") };
                miOpen.Click += (_, _) => Win32ShellService.Launch("explorer.exe", "shell:RecycleBinFolder");
                var miEmpty = new MenuItem { Header = "Empty Recycle Bin", Icon = EmptyStateCard.MakeIcon("fm-delete-perm.png") };
                miEmpty.Click += async (_, _) =>
                {
                    var answer = EmberMessageDialog.Show(
                        this,
                        "Permanently remove every item in the Windows Recycle Bin? This cannot be undone.",
                        "Empty Recycle Bin",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning,
                        origin: "Dock",
                        isDanger: true);
                    if (answer != MessageBoxResult.Yes) return;

                    try
                    {
                        bool emptied = await System.Threading.Tasks.Task.Run(() => StorageCleanupService.EmptyRecycleBin());
                        if (emptied)
                        {
                            ++_trashGeneration;
                            _lastTrashHasItems = false;
                            ImgTrash.Source = EmptyStateCard.GetIcon("fm-trash.png");
                            BtnTrash.ToolTip = "Recycle Bin (Empty)";
                            NotificationService.AddToast("Recycle Bin", "Emptied", "All items were removed.");
                        }
                        else
                        {
                            NotificationService.AddToast("Recycle Bin", "Could Not Empty", "Windows did not empty the Recycle Bin. It may already be empty or access may have been denied.");
                        }
                    }
                    catch (Exception ex)
                    {
                        NotificationService.AddToast("Recycle Bin", "Error", ex.Message);
                    }
                };
                m.Items.Add(miOpen);
                m.Items.Add(miEmpty);
                OpenDockMenu(m, BtnTrash);
            };

            _autoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _autoHideTimer.Tick += (_, _) => UpdateAutoHide();
            _autoHideTimer.Start();
        }

        private void PositionDockToBottom()
        {
            _screenBounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            var source = PresentationSource.FromVisual(this);
            _scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            _scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            Height = 82;
            double scale = MonitorPlacement.GetScale(_screenBounds);
            int dockPx = Math.Max(1, (int)Math.Round(Height * scale));
            MonitorPlacement.Place(this, new System.Drawing.Rectangle(_screenBounds.Left, _screenBounds.Bottom - dockPx, _screenBounds.Width, dockPx));
            Width = _screenBounds.Width / scale;
            UpdateDockViewport();
        }

        private static double DockPitch => Math.Clamp(ConfigService.Current.DockIconSize, 38, 64) + 6;

        private static double DockViewport(double width, double pitch)
        {
            // 168 DIP for buttons, separators and pill edges, plus 16 per screen edge.
            return Math.Max(1, Math.Floor((width - 200) / pitch)) * pitch;
        }

        private void UpdateDockViewport()
        {
            double pitch = DockPitch;
            AppIconsScroll.MaxWidth = DockViewport(ActualWidth > 0 ? ActualWidth : Width, pitch);
            if (AppIconsScroll.HorizontalOffset > 0)
                AppIconsScroll.ScrollToHorizontalOffset(Math.Round(AppIconsScroll.HorizontalOffset / pitch) * pitch);
        }

        /// <summary>
        /// Reserves screen space for the dock the same way the Windows taskbar does,
        /// so maximized windows stop at the dock instead of sliding underneath it:
        /// auto-hide OFF → a regular bottom AppBar reserving the dock's full height;
        /// auto-hide ON → an auto-hide AppBar, where Windows keeps only a ~2px
        /// sliver and the dock slides over maximized windows when revealed.
        /// If the bottom edge's auto-hide slot is already taken (e.g. by an
        /// auto-hidden Windows taskbar), registration fails silently and the dock
        /// keeps floating over windows exactly as it did before.
        /// </summary>
        public void ApplyDockAppBar()
        {
            Win32ShellService.UnregisterAppBar(this);
            Win32ShellService.UnregisterAutoHideAppBar(this, Win32ShellService.ABE_BOTTOM);
            if (ConfigService.Current.AutoHideDock)
            {
                Win32ShellService.RegisterAutoHideAppBar(this, Win32ShellService.ABE_BOTTOM);
            }
            else
            {
                // sizeWindow: false — the Dock owns its geometry. The shell may
                // shrink the rect it returns for ABM_SETPOS around other bottom
                // appbars (the Windows taskbar), and RegisterAppBar used to adopt
                // that rect as the window height, squashing the dock into a flat
                // sliver strip whenever auto-hide was off (19.8.7 fix). The
                // reservation still proposes the full 82 DIP; only the window
                // sizing is decoupled from the shell's answer.
                Win32ShellService.RegisterAppBar(this, Win32ShellService.ABE_BOTTOM, 82, sizeWindow: false);
            }
            // The window's size/position come from the Dock's own layout in BOTH
            // modes — re-assert them on every (re)registration so a runtime
            // toggle (or an ABN_POSCHANGED / TaskbarCreated re-assert) can never
            // leave the window at a height some other path imposed.
            PositionDockToBottom();
        }

        /// <summary>
        /// 19.9.0 — LIGHTWEIGHT re-assert of the Dock's AppBar reservation:
        /// ABM_QUERYPOS/SETPOS on the EXISTING registration only. No
        /// ABM_REMOVE/ABM_NEW, no window resizing.
        ///
        /// This replaces ApplyDockAppBar() on the two hot paths that used
        /// to call it — the ABN_POSCHANGED handler below and the window
        /// guard's AppBarReassertRequested (via App.xaml.cs). The full
        /// path UNREGISTERS the Dock AppBar and registers it again: for
        /// the duration between REMOVE and SETPOS the bottom reservation
        /// does not exist, the system work area grows, maximized windows
        /// expand into it — then SETPOS shrinks the work area again and
        /// they contract. Repeated (POSCHANGED echoes debounced at only
        /// 600 ms, plus the guard's sweep re-requesting every ~7 s for a
        /// maximized window that overlaps), that is a textbook visible
        /// shake/breathing loop for every maximized app on screen.
        /// A same-rect SETPOS, by contrast, leaves the work area
        /// unchanged and moves nothing.
        /// Full registration (ApplyDockAppBar) still happens where the
        /// registration itself can be gone or must change: startup,
        /// auto-hide toggles, display changes, TaskbarCreated.
        /// Auto-hide mode has no SETPOS position to re-assert (Windows
        /// reserves only the sliver), so it is a deliberate no-op there.
        /// </summary>
        public void ReassertDockAppBar()
        {
            if (ConfigService.Current.AutoHideDock) return;
            Win32ShellService.UpdateAppBarPosition(this, Win32ShellService.ABE_BOTTOM, 82, sizeWindow: false);
        }

        public void ApplyDockPreferences()
        {
            ApplyDockAppBar();
            if (!ConfigService.Current.AutoHideDock && !_isDockShown)
                SlideDock(show: true);
            RenderIcons();
        }

        private DateTime _lastDockAppBarAssertUtc = DateTime.MinValue;

        private IntPtr DockWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Clicking the dock takes focus before the click is handled, so
            // remember which window was in front for click-to-minimize.
            if (msg == 0x0021 /* WM_MOUSEACTIVATE */)
            {
                IntPtr fg = DockAppMatcher.GetForegroundWindow();
                if (fg != hwnd && fg != IntPtr.Zero) _foregroundBeforeDock = fg;
            }
            else if (msg == 0x0006 /* WM_ACTIVATE */ && (wParam.ToInt64() & 0xFFFF) == 0)
            {
                _foregroundBeforeDock = IntPtr.Zero;
            }
            else if (msg == Win32ShellService.AppBarCallbackMessage &&
                wParam.ToInt32() == Win32ShellService.ABN_POSCHANGED)
            {
                // The AppBar layout changed elsewhere: re-assert the Dock's
                // reservation (debounced against echoes of our own SETPOS).
                // 19.9.0: lightweight re-assert only — the full
                // unregister/register cycle here was a shake source (see
                // ReassertDockAppBar).
                if ((DateTime.UtcNow - _lastDockAppBarAssertUtc).TotalMilliseconds > 600)
                {
                    _lastDockAppBarAssertUtc = DateTime.UtcNow;
                    Dispatcher.BeginInvoke(ReassertDockAppBar);
                }
            }
            else if (msg == Win32ShellService.TaskbarCreatedMessageId)
            {
                // Explorer (re)started: AppBar registrations were lost — redo them.
                _lastDockAppBarAssertUtc = DateTime.UtcNow;
                Dispatcher.BeginInvoke(() =>
                {
                    // A restarted Explorer brings its taskbar back next to the dock.
                    if (!App.IsShuttingDown && !_taskbarRevealedForUac && ConfigService.Current.UseWindowsShellIntegration)
                        Win32ShellService.SetWindowsTaskbarVisible(false);
                    ApplyDockAppBar();
                });
            }
            return IntPtr.Zero;
        }

        private void UpdateAutoHide()
        {
            if (!ConfigService.Current.AutoHideDock)
            {
                if (!_isDockShown) SlideDock(show: true);
                return;
            }
            if (!GetCursorPos(out var pt)) return;
            var bounds = _screenBounds;

            bool onScreen = bounds.Contains(pt.X, pt.Y);
            bool atBottomEdge = onScreen && pt.Y >= bounds.Bottom - 6;
            bool atBottomCorner = onScreen && pt.Y >= bounds.Bottom - 28 &&
                                  (pt.X <= bounds.Left + 70 || pt.X >= bounds.Right - 70);

            bool overDock = false;
            if (_isDockShown && !atBottomEdge && !atBottomCorner && DockPill.IsVisible)
            {
                try
                {
                    var topLeft = DockPill.PointToScreen(new Point(0, -16));
                    double wPx = DockPill.ActualWidth * _scaleX;
                    double hPx = Math.Max((DockPill.ActualHeight + 24) * _scaleY, bounds.Bottom - topLeft.Y);
                    overDock = pt.X >= topLeft.X - 10 && pt.X <= topLeft.X + wPx + 10 &&
                               pt.Y >= topLeft.Y && pt.Y <= topLeft.Y + hPx;
                }
                catch { }
            }

            bool popupOpen = (_stackFlyout != null && _stackFlyout.IsVisible) ||
                             (_isDockShown && (_openMenu?.IsOpen == true || _previewWin != null || _dragging));
            if (atBottomEdge || atBottomCorner || overDock || popupOpen)
            {
                _lastHoverUtc = DateTime.UtcNow;
                if (!_isDockShown) SlideDock(show: true);
            }
            else if (_isDockShown && (DateTime.UtcNow - _lastHoverUtc).TotalMilliseconds > 420)
            {
                SlideDock(show: false);
            }
        }

        private void SlideDock(bool show)
        {
            _isDockShown = show;
            PeekHandle.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            DockPill.IsHitTestVisible = show;
            double targetY = show ? 0 : 88;
            if (!MotionSettings.AnimationsEnabled)
            {
                DockSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
                DockSlideTransform.Y = targetY;
                return;
            }
            var anim = new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(show ? 140 : 150))
            {
                EasingFunction = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn }
            };
            Timeline.SetDesiredFrameRate(anim, GpuAccelerationService.TargetFrameRate);
            DockSlideTransform.BeginAnimation(TranslateTransform.YProperty, anim);
        }

        public void ApplyTheme()
        {
            DockPill.Background = ThemeEngine.BlendedBgBrush;
            DockPill.BorderBrush = ThemeEngine.BorderBrush;
            DockPill.BorderThickness = new Thickness(ThemeEngine.IsClassicRetroMode ? 2 : 1);
            DockPill.CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 12 : 18);
            DockPill.Effect = ThemeEngine.IsClassicRetroMode
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 18,
                    ShadowDepth = 4,
                    Opacity = 0.45,
                    RenderingBias = GpuAccelerationService.IsHardwareAccelerationEnabled
                        ? System.Windows.Media.Effects.RenderingBias.Performance
                        : System.Windows.Media.Effects.RenderingBias.Quality
                };
            PeekHandle.Background = ThemeEngine.AccentBrush;
            SepLeft.Background = ThemeEngine.BorderBrush;
            SepRight.Background = ThemeEngine.BorderBrush;

            var fg = ThemeEngine.TextBrush;
            foreach (var b in new[] { BtnFiles, BtnTrash, BtnShowDesktop })
            {
                b.Background = Brushes.Transparent;
                b.Foreground = fg;
            }
            BtnShowDesktop.BorderBrush = ThemeEngine.BorderBrush;
        }

        public static event Action? PinnedAppsChanged;

        public void PinApp(string name, string exePath, string arguments = "")
        {
            if (string.IsNullOrWhiteSpace(exePath)) return;
            arguments ??= "";
            if (ConfigService.Current.PinnedApps.Any(p => DockAppMatcher.SamePin(p, exePath, arguments))) return;
            ConfigService.Current.PinnedApps.Add(new PinnedApp
            {
                Name = string.IsNullOrWhiteSpace(name) ? DefaultPinName(exePath) : name,
                ExecutablePath = exePath,
                Arguments = arguments
            });
            CommitPinChange();
        }

        public void UnpinApp(string exePath)
        {
            if (ConfigService.Current.PinnedApps.RemoveAll(p =>
                p != null && string.Equals(p.ExecutablePath, exePath, StringComparison.OrdinalIgnoreCase)) > 0)
                CommitPinChange();
        }

        internal static string DefaultPinName(string path)
        {
            string trimmed = path.TrimEnd('\\', '/');
            string name = Directory.Exists(path) ? Path.GetFileName(trimmed) : Path.GetFileNameWithoutExtension(trimmed);
            return string.IsNullOrWhiteSpace(name) ? path : name;
        }

        private static int FindPinIndex(DockItemViewModel item) =>
            ConfigService.Current.PinnedApps.FindIndex(p => DockAppMatcher.SamePin(p, item.ExecutablePath, item.Arguments));

        private void MovePin(int from, int to)
        {
            var pins = ConfigService.Current.PinnedApps;
            if (from < 0 || to < 0 || from >= pins.Count || to >= pins.Count || from == to) return;
            var moved = pins[from];
            pins.RemoveAt(from);
            pins.Insert(to, moved);
            CommitPinChange();
        }

        private void CommitPinChange()
        {
            ConfigService.Save();
            RefreshDock(force: true);
            PinnedAppsChanged?.Invoke();
        }

        private bool HasAudio(RunningWindowInfo w) =>
            _audioPids.Contains(w.ProcessId) ||
            (_audioNames.Count > 0 && !DockAppMatcher.IsFrameHost(w) && _audioNames.Contains(w.ProcessName));

        private bool? _lastTrashHasItems;
        private bool _trashProbeRunning, _audioProbeRunning;
        private int _trashGeneration;

        public void RefreshDock(bool force)
        {
            if (_scanQueue.IsAddingCompleted || App.IsShuttingDown) return;
            _dockTickCount++;
            if (!_trashProbeRunning && (force || _dockTickCount % 6 == 0))
            {
                _trashProbeRunning = true;
                _ = RefreshTrashAsync();
            }
            if (!_audioProbeRunning && (force || _dockTickCount % 3 == 0))
            {
                _audioProbeRunning = true;
                _ = RefreshAudioAsync();
            }

            async Task RefreshTrashAsync()
            {
                try
                {
                    int generation = _trashGeneration;
                    var (items, bytes) = await Task.Run(() => StorageCleanupService.GetRecycleBinInfo());
                    if (generation != _trashGeneration || App.IsShuttingDown || !_refreshTimer.IsEnabled) return;
                    bool hasItems = items > 0;
                    BtnTrash.ToolTip = hasItems
                        ? $"Recycle Bin ({items} item{(items == 1 ? "" : "s")} • {StorageCleanupService.FormatBytes(bytes)})"
                        : "Recycle Bin (Empty)";
                    if (_lastTrashHasItems != hasItems)
                    {
                        _lastTrashHasItems = hasItems;
                        ImgTrash.Source = EmptyStateCard.GetIcon(hasItems ? "fm-trash-full.png" : "fm-trash.png");
                    }
                }
                catch (Exception ex) { AppLog.Write($"Dock Recycle Bin probe failed: {ex.Message}"); }
                finally { _trashProbeRunning = false; }
            }

            async Task RefreshAudioAsync()
            {
                try
                {
                    (_audioPids, _audioNames) = await Task.Run(AudioService.GetActiveAudioProcesses);
                }
                catch (Exception ex) { AppLog.Write($"Dock audio session probe failed: {ex.Message}"); }
                finally { _audioProbeRunning = false; }
            }

            if (_windowScanInFlight)
            {
                _forceWindowScanQueued |= force;
                return;
            }
            _windowScanInFlight = true;
            _ = ScanDockWindowsAsync(force);
        }

        private long _completedScans;
        internal async Task TestScanBurstAsync()
        {
            TestDockLayout();
            long baseline = _completedScans;
            for (int i = 0; i < 25; i++) RefreshDock(force: true);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (_completedScans < baseline + 2)
            {
                if (timer.Elapsed.TotalSeconds > 15)
                    throw new TimeoutException("Dock refresh burst did not complete.");
                await Task.Delay(30);
            }
            AppLog.Write($"StressTest: dock handled 25 refresh requests in {timer.ElapsedMilliseconds} ms.");
        }

        private void TestDockLayout()
        {
            int savedSize = ConfigService.Current.DockIconSize;
            try
            {
                foreach (int size in new[] { 40, 50, 60, 64 })
                {
                    ConfigService.Current.DockIconSize = size;
                    RenderIcons();
                    AppIconsPanel.Children.Clear();
                    double pitch = DockPitch;
                    if (DockViewport(1920, pitch) < 1600 || DockViewport(800, pitch) > 600)
                        throw new InvalidOperationException("Dock viewport does not follow monitor width.");
                    int capacity = (int)(AppIconsScroll.MaxWidth / pitch);
                    var sample = new DrawingImage(new GeometryDrawing(Brushes.White, null,
                        new RectangleGeometry(new Rect(0, 0, 32, 32))));
                    for (int i = 0; i < capacity + 3; i++)
                        AppIconsPanel.Children.Add(CreateDockButton(new DockItemViewModel { Name = "Test", Icon = sample, IsActive = true }, i));
                    AppIconsScroll.ScrollToLeftEnd();
                    UpdateLayout();
                    if (Math.Abs(AppIconsScroll.ViewportWidth - capacity * pitch) > 1 ||
                        Math.Abs(AppIconsScroll.ScrollableWidth - 3 * pitch) > 1)
                        throw new InvalidOperationException($"Unexpected dock viewport at {size}: {AppIconsScroll.ViewportWidth}, overflow {AppIconsScroll.ScrollableWidth}.");
                    foreach (int index in new[] { 0, capacity - 1 })
                    {
                        var tile = (Border)AppIconsPanel.Children[index];
                        SetDockIconScale(tile, 1.45, false);
                        var icon = GetDockIconImages(tile).Icon!;
                        var bounds = icon.TransformToAncestor(AppIconsScroll).TransformBounds(new Rect(icon.RenderSize));
                        if (bounds.Top < -0.5 || bounds.Left < -0.5 || bounds.Right > AppIconsScroll.ViewportWidth + 0.5 ||
                            bounds.Width <= icon.ActualWidth || icon.TranslatePoint(new Point(), this).Y < -0.5)
                            throw new InvalidOperationException($"Dock magnification clipped at {size}: {bounds}.");
                    }
                }
                AppLog.Write("StressTest: dock width, overflow and magnification passed at 40, 50, 60 and 64.");
            }
            finally
            {
                ConfigService.Current.DockIconSize = savedSize;
                RenderIcons();
            }
        }

        private async Task ScanDockWindowsAsync(bool force)
        {
            var waitTimer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var paths = ConfigService.Current.PinnedApps.Where(p => p != null)
                    .SelectMany(p => new[] { p.IconPath, p.ExecutablePath })
                    .Where(p => !string.IsNullOrWhiteSpace(p) && !p.StartsWith("smartde://", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var icons = new Dictionary<string, ImageSource?>(StringComparer.OrdinalIgnoreCase);
                var completion = new TaskCompletionSource<List<RunningWindowInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
                List<RunningWindowInfo> Scan()
                {
                    UiPerformanceMonitor.Record("Dock worker queue", waitTimer, 250);
                    var scanTimer = System.Diagnostics.Stopwatch.StartNew();
                    var windows = Win32ShellService.GetOpenWindows(forceRefresh: force);
                    UiPerformanceMonitor.Record("Dock window enumeration", scanTimer, 250);
                    scanTimer.Restart();
                    DockAppMatcher.ResolveAumids(windows);
                    foreach (string path in paths)
                        icons[path] = DockAppMatcher.LoadPinIcon(path);
                    UiPerformanceMonitor.Record("Dock pinned icons", scanTimer, 250);
                    waitTimer.Restart();
                    return windows;
                }
                if (!_scanQueue.TryAdd(() =>
                {
                    try { completion.TrySetResult(Scan()); }
                    catch (Exception ex) { completion.TrySetException(ex); }
                })) return;
                var openWindows = await completion.Task;
                UiPerformanceMonitor.Record("Dock UI dispatch", waitTimer, 250);
                if (_refreshTimer.IsEnabled && !Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                {
                    ApplyDockWindowSnapshot(openWindows, force, icons);
                    _completedScans++;
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"Dock window scan failed: {ex}");
            }
            finally
            {
                _windowScanInFlight = false;
                bool runAgain = _forceWindowScanQueued;
                _forceWindowScanQueued = false;
                if (runAgain && !Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                    _ = Dispatcher.BeginInvoke(() => RefreshDock(force: true), DispatcherPriority.Background);
            }
        }

        private void ApplyDockWindowSnapshot(List<RunningWindowInfo> openWindows, bool force, Dictionary<string, ImageSource?> icons)
        {
            if (_taskbarRevealedForUac &&
                !openWindows.Any(w => Win32ShellService.IsUacOrCredentialWindow(w.Hwnd, w.ProcessName)))
            {
                _taskbarRevealedForUac = false;
                if (ConfigService.Current.UseWindowsShellIntegration)
                    Win32ShellService.SetWindowsTaskbarVisible(false);
            }

            ApplyAppSnapRulesForNewWindows(openWindows);
            ImageSource? IconFor(string? path) => string.IsNullOrWhiteSpace(path) ? null :
                path.StartsWith("smartde://", StringComparison.OrdinalIgnoreCase)
                    ? IconHelper.GetIconForPath(path) : icons.GetValueOrDefault(path);
            var pinned = ConfigService.Current.PinnedApps
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.ExecutablePath))
                .Select(p => (App: p, Icon: IconFor(p.IconPath) ?? IconFor(p.ExecutablePath)))
                .ToList();
            // While the dock itself holds focus, keep highlighting the app it took focus from.
            IntPtr heldForeground = _foregroundBeforeDock != IntPtr.Zero && DockAppMatcher.GetForegroundWindow() == _dockHwnd
                ? DockAppMatcher.RootOwner(_foregroundBeforeDock) : IntPtr.Zero;
            bool IsActiveWindow(RunningWindowInfo w) => w.IsActive || (heldForeground != IntPtr.Zero && w.Hwnd == heldForeground && !w.IsMinimized);

            var sig = string.Join("|", openWindows.OrderBy(w => w.Hwnd).Select(w =>
                          $"{w.Hwnd}:{w.ProcessId}:{w.ExecutablePath}:{IsActiveWindow(w)}:{w.IsMinimized}:{w.IsMaximized}:{HasAudio(w)}:{w.Icon != null}:{DockAppMatcher.CachedAumid(w)}"))
                      + "#" + string.Join(",", pinned.Select(p =>
                          $"{p.App.ExecutablePath}:{p.App.Name}:{p.App.IconPath}:{p.App.Arguments}:{p.Icon != null}"));

            // Rebuilding buttons mid-click, mid-drag or under an open menu drops the interaction.
            bool interacting = _dragging || _openMenu?.IsOpen == true ||
                               (_pressed && (DateTime.UtcNow - _pressedUtc).TotalSeconds < 3);
            if (!force && (sig == _lastSignature || interacting))
            {
                var titles = new Dictionary<IntPtr, string>();
                foreach (var w in openWindows) titles[w.Hwnd] = w.Title;
                foreach (var item in _items)
                    foreach (var win in item.Windows)
                        if (titles.TryGetValue(win.Hwnd, out string? title)) win.Title = title;
                return;
            }

            var dockItems = new List<DockItemViewModel>();
            var matchedWindows = new HashSet<IntPtr>();

            // 1. Pinned apps
            var assigned = DockAppMatcher.Assign(pinned.Select(p => p.App).ToList(), openWindows, DockAppMatcher.CachedAumid);
            for (int i = 0; i < pinned.Count; i++)
            {
                var pinEntry = pinned[i];
                var pin = pinEntry.App;
                var wins = assigned[i];
                foreach (var w in wins) matchedWindows.Add(w.Hwnd);

                dockItems.Add(new DockItemViewModel
                {
                    Id = DockAppMatcher.PinId(pin.ExecutablePath, pin.Arguments),
                    Name = pin.Name,
                    ExecutablePath = pin.ExecutablePath,
                    Arguments = pin.Arguments ?? "",
                    IsPinned = true,
                    IsActive = wins.Any(IsActiveWindow),
                    Icon = IconFor(pin.IconPath)
                           ?? wins.Select(w => w.Icon).FirstOrDefault(icon => icon != null)
                           ?? pinEntry.Icon
                           ?? ColorfulIconHelper.GetAppLogo(),
                    Windows = wins
                });
            }

            // 2. Unpinned running apps grouped by process. Windows arrive in
            // z-order, so keep the order in which apps first appeared.
            var unpinnedGroups = openWindows
                .Where(w => !matchedWindows.Contains(w.Hwnd))
                .GroupBy(DockAppMatcher.GroupKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            _unpinnedOrder.RemoveAll(key => !unpinnedGroups.ContainsKey(key));
            foreach (var key in unpinnedGroups.Keys)
                if (!_unpinnedOrder.Contains(key, StringComparer.OrdinalIgnoreCase)) _unpinnedOrder.Add(key);

            foreach (var key in _unpinnedOrder)
            {
                var windows = unpinnedGroups[key];
                var first = windows[0];
                dockItems.Add(new DockItemViewModel
                {
                    Id = key,
                    Name = string.IsNullOrWhiteSpace(first.ProcessName) || DockAppMatcher.IsFrameHost(first) ? first.Title : first.ProcessName,
                    ExecutablePath = string.IsNullOrWhiteSpace(first.ExecutablePath) ? first.ProcessName : first.ExecutablePath,
                    IsPinned = false,
                    IsActive = windows.Any(IsActiveWindow),
                    Icon = windows.Select(w => w.Icon).FirstOrDefault(icon => icon != null)
                           ?? ColorfulIconHelper.GetAppLogo(),
                    Windows = windows
                });
            }

            _items = dockItems;
            RenderIcons();
            _lastSignature = sig;
        }
        private void ApplyAppSnapRulesForNewWindows(List<RunningWindowInfo> openWindows)
        {
            if (_firstWindowScan)
            {
                _firstWindowScan = false;
                _knownHwnds = openWindows.Select(w => (w.Hwnd, w.ProcessId)).ToHashSet();
                return;
            }

            var rules = ConfigService.Current.AppSnapRules;
            if (rules.Count > 0)
            {
                foreach (var w in openWindows)
                {
                    if (_knownHwnds.Contains((w.Hwnd, w.ProcessId)) || !Win32ShellService.IsUserFacingWindow(w.Hwnd, w.ProcessId)) continue;
                    var rule = rules.FirstOrDefault(r =>
                        WindowRulesService.RuleMatches(r.ProcessName, w.ProcessName, w.Title, Win32ShellService.IsWslgWindow(w.Hwnd)));
                    if (rule != null)
                    {
                        switch (rule.SnapZone)
                        {
                            case "Left": Win32ShellService.SnapWindowLeft(w.Hwnd); break;
                            case "Right": Win32ShellService.SnapWindowRight(w.Hwnd); break;
                            case "Maximize": Win32ShellService.MaximizeWindow(w.Hwnd); break;
                            case "TopLeft": Win32ShellService.SnapWindowZone(w.Hwnd, 0, 0, 0.5, 0.5); break;
                            case "TopRight": Win32ShellService.SnapWindowZone(w.Hwnd, 0.5, 0, 0.5, 0.5); break;
                            case "OneThirdLeft": Win32ShellService.SnapWindowZone(w.Hwnd, 0, 0, 0.34, 1.0); break;
                            case "TwoThirdsRight": Win32ShellService.SnapWindowZone(w.Hwnd, 0.34, 0, 0.66, 1.0); break;
                        }
                    }
                }
            }
            // Remember windows hidden on another virtual desktop so rules don't reapply on return.
            _knownHwnds.RemoveWhere(k => !Win32ShellService.IsValidWindow(k.Item1));
            foreach (var w in openWindows) _knownHwnds.Add((w.Hwnd, w.ProcessId));
        }

        private void RenderIcons()
        {
            UpdateDockViewport();
            // The window and its AppBar reservation stay 82 DIP tall, so
            // large icons borrow space from the pill's padding.
            int sz = Math.Clamp(ConfigService.Current.DockIconSize, 38, 64);
            double border = DockPill.BorderThickness.Top * 2;
            double pad = Math.Clamp((82 - 8 - border - (sz + 2)) / 2, 2, 7);
            DockPill.Padding = new Thickness(12, pad, 12, pad);
            DockPill.Margin = new Thickness(0, 0, 0, Math.Clamp(82 - border - pad * 2 - (sz + 2), 0, 8));

            _pressed = false;
            AppIconsPanel.Children.Clear();
            for (int i = 0; i < _items.Count; i++)
            {
                AppIconsPanel.Children.Add(CreateDockButton(_items[i], i));
            }
            if (_previewItem != null && !_items.Any(SamePreview)) CloseDockThumbnails();
        }

        private bool SamePreview(DockItemViewModel item) =>
            _previewItem != null && item.Id == _previewItem.Id &&
            item.Windows.Select(w => w.Hwnd).ToHashSet().SetEquals(_previewItem.Windows.Select(w => w.Hwnd));

        private Window? _previewWin;
        private DockItemViewModel? _previewItem;
        private readonly List<IntPtr> _previewThumbs = new();
        private DispatcherTimer? _previewHideTimer;

        private void ScheduleHideDockThumbnails()
        {
            if (_previewHideTimer == null)
            {
                _previewHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
                _previewHideTimer.Tick += (_, _) =>
                {
                    _previewHideTimer.Stop();
                    if (_previewWin == null || _previewWin.IsMouseOver) return;
                    bool overAnchor = AppIconsPanel.Children.OfType<Border>()
                        .Any(b => b.IsMouseOver && b.Tag is DockItemViewModel it && SamePreview(it));
                    if (!overAnchor) CloseDockThumbnails();
                };
            }
            _previewHideTimer.Stop();
            _previewHideTimer.Start();
        }

        private void CloseDockThumbnails()
        {
            foreach (var id in _previewThumbs) DwmThumbnailHelper.DetachThumbnail(id);
            _previewThumbs.Clear();
            if (_previewWin != null)
            {
                try { _previewWin.Close(); } catch { }
                _previewWin = null;
            }
            _previewItem = null;
        }

        private void ShowDockThumbnails(DockItemViewModel item, Border anchor)
        {
            if (_previewWin != null && SamePreview(item))
                return;

            CloseDockThumbnails();
            if (_dragging || _openMenu?.IsOpen == true || _stackFlyout?.IsVisible == true || !_isDockShown) return;
            _previewItem = item;

            var cards = new StackPanel { Orientation = Orientation.Horizontal };
            var pendingThumbs = new List<(IntPtr Hwnd, Border Slot)>();

            foreach (var w in item.Windows.Take(3))
            {
                var card = new Border
                {
                    Width = 196,
                    Margin = new Thickness(4),
                    Padding = new Thickness(7),
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };

                var v = new StackPanel();
                var header = new Grid();
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                string baseTitle = string.IsNullOrWhiteSpace(w.Title) ? item.Name : w.Title;
                var titleTb = new TextBlock
                {
                    Text = baseTitle,
                    FontSize = 13.75,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeEngine.TextBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                uint capturedPid = w.ProcessId;
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        using var pr = System.Diagnostics.Process.GetProcessById((int)capturedPid);
                        long mb = pr.WorkingSet64 / (1024 * 1024);
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (_previewWin != null && SamePreview(item))
                                titleTb.Text = $"{baseTitle} • {mb} MB";
                        });
                    }
                    catch { }
                });
                Grid.SetColumn(titleTb, 0);

                var closeBtn = new Button
                {
                    Content = EmptyStateCard.MakeIcon("fm-close.png", 10),
                    Width = 18,
                    Height = 18,
                    Padding = new Thickness(0),
                    Margin = new Thickness(4, 0, 0, 0),
                    Background = Brushes.Transparent,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = "Close Window"
                };
                IntPtr hwndCopy = w.Hwnd;
                closeBtn.Click += (_, e) =>
                {
                    e.Handled = true;
                    Win32ShellService.CloseWindow(hwndCopy);
                    CloseDockThumbnails();
                    _ = Dispatcher.BeginInvoke(() => RefreshDock(force: true), DispatcherPriority.Background);
                };
                Grid.SetColumn(closeBtn, 1);

                header.Children.Add(titleTb);
                header.Children.Add(closeBtn);
                v.Children.Add(header);

                var slot = new Border
                {
                    Width = 180,
                    Height = 104,
                    CornerRadius = new CornerRadius(6),
                    Background = ThemeEngine.InputBrush,
                    Margin = new Thickness(0, 6, 0, 0)
                };
                v.Children.Add(slot);
                pendingThumbs.Add((w.Hwnd, slot));

                card.Child = v;
                card.MouseEnter += (_, _) => card.BorderBrush = ThemeEngine.AccentBrush;
                card.MouseLeave += (_, _) => card.BorderBrush = ThemeEngine.BorderBrush;
                card.MouseLeftButtonUp += (_, _) =>
                {
                    Win32ShellService.FocusWindow(hwndCopy);
                    CloseDockThumbnails();
                };
                cards.Children.Add(card);
            }

            var root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 14),
                Background = ThemeEngine.BgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6),
                Child = cards
            };

            var win = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                SizeToContent = SizeToContent.WidthAndHeight,
                Content = root
            };

            win.MouseEnter += (_, _) => _previewHideTimer?.Stop();
            win.MouseLeave += (_, _) => ScheduleHideDockThumbnails();
            win.Loaded += (_, _) =>
            {
                try
                {
                    var src = PresentationSource.FromVisual(this);
                    double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                    double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
                    if (PresentationSource.FromVisual(anchor) == null) return;
                    var anchorScreen = anchor.PointToScreen(new Point(anchor.ActualWidth / 2.0, 0));
                    double cx = anchorScreen.X / sx;
                    double topY = anchorScreen.Y / sy;

                    var wa = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                        ?? new System.Drawing.Rectangle(0, 0, 1920, 1040);
                    double minLeft = wa.Left / sx + 8;
                    double left = Math.Clamp(cx - win.ActualWidth / 2.0, minLeft, Math.Max(minLeft, (wa.Right / sx) - win.ActualWidth - 8));
                    double minTop = Math.Max(46, Win32ShellService.EffectiveTopBarHeightDip + 4);
                    double top = Math.Max(minTop, topY - win.ActualHeight - 10);
                    win.Left = left;
                    win.Top = top;
                    UiAnimationHelper.AnimatePopIn(win, 140, slideY: 8);

                    foreach (var (hwnd, slot) in pendingThumbs)
                    {
                        var id = DwmThumbnailHelper.AttachThumbnail(win, hwnd, slot);
                        if (id != IntPtr.Zero) _previewThumbs.Add(id);
                    }
                }
                catch { }
            };

            _previewWin = win;
            win.Show();
        }


        private Border CreateDockButton(DockItemViewModel item, int index)
        {
            int sz = Math.Clamp(ConfigService.Current.DockIconSize, 38, 64);
            var container = new Border
            {
                Width = sz,
                Height = sz + 2,
                Margin = new Thickness(3, 0, 3, 0),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 12),
                Background = item.IsActive ? ThemeEngine.SurfaceHoverBrush : Brushes.Transparent,
                BorderBrush = item.IsActive ? ThemeEngine.AccentBrush : Brushes.Transparent,
                BorderThickness = new Thickness(item.IsActive ? 1 : 0),
                Cursor = Cursors.Hand,
                AllowDrop = true,
                Tag = item,
                ToolTip = item.Name
            };
            bool pressed = false;
            // Running apps show live thumbnails, which already carry the titles.
            if (item.Windows.Count > 0 || string.IsNullOrWhiteSpace(item.Name))
                ToolTipService.SetIsEnabled(container, false);

            var stack = new Grid();
            stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            int imgSz = Math.Max(22, sz - 18);
            var img = new Image
            {
                Source = item.Icon,
                Width = imgSz,
                Height = imgSz,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                // 19.9.0: magnification grows the icon UP from the dock
                // floor (origin at the bottom edge), macOS-style.
                RenderTransformOrigin = new Point(0.5, 1.0),
                Tag = "icon",
                RenderTransform = new TransformGroup
                {
                    Children = { new ScaleTransform(1, 1), new TranslateTransform(0, 0) }
                }
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            Grid.SetRow(img, 0);
            stack.Children.Add(img);

            // 19.9.0: subtle floor reflection — a vertically flipped,
            // gradient-faded copy of the icon in a short strip at the
            // bottom of the icon cell. Its ScaleTransform is driven by the
            // same magnification routine (ScaleY = -scale), so the
            // reflection grows/shrinks with the icon; it stays grounded
            // during the launch bounce, like a real reflection would.
            if (item.Icon != null)
            {
                var refl = new Image
                {
                    Source = item.Icon,
                    Width = imgSz,
                    Height = Math.Max(6, imgSz * 0.42),
                    Stretch = Stretch.Fill,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Opacity = 0.5,
                    IsHitTestVisible = false,
                    Tag = "reflection",
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new ScaleTransform(1, -1),
                    OpacityMask = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0),
                        EndPoint = new Point(0, 1),
                        GradientStops =
                        {
                            new GradientStop(Color.FromArgb(140, 255, 255, 255), 0),
                            new GradientStop(Colors.Transparent, 1)
                        }
                    }
                };
                RenderOptions.SetBitmapScalingMode(refl, BitmapScalingMode.HighQuality);
                Grid.SetRow(refl, 0);
                stack.Children.Add(refl);
            }

            // Multi-window count badge
            if (item.Windows.Count > 1)
            {
                var badge = new Border
                {
                    MinWidth = 16,
                    Height = 16,
                    CornerRadius = new CornerRadius(8),
                    Background = ThemeEngine.AccentBrush,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 2, 2, 0),
                    Padding = new Thickness(3, 0, 3, 0),
                    Child = new TextBlock
                    {
                        Text = item.Windows.Count.ToString(),
                        FontSize = 11.875,
                        FontWeight = FontWeights.Bold,
                        Foreground = ThemeEngine.ContrastOnAccentBrush,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                Grid.SetRow(badge, 0);
                stack.Children.Add(badge);
            }

            // Active audio indicator badge
            if (item.Windows.Any(HasAudio))
            {
                var audioBadge = new Border
                {
                    Width = 15,
                    Height = 15,
                    CornerRadius = new CornerRadius(7.5),
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.AccentBrush,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 1, 2),
                    Child = EmptyStateCard.MakeIcon("fm-volume.png", 9)
                };
                Grid.SetRow(audioBadge, 0);
                stack.Children.Add(audioBadge);
            }

            // Running indicator dot(s)
            if (item.IsRunning)
            {
                var dots = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 3)
                };
                int count = Math.Min(item.Windows.Count, 3);
                for (int i = 0; i < count; i++)
                {
                    var dot = new Border
                    {
                        Width = item.IsActive ? Math.Min(15, (sz - 8) / count - 2) : 6,
                        Height = 3.5,
                        CornerRadius = new CornerRadius(2),
                        Margin = new Thickness(1, 0, 1, 0),
                        // 19.9.0: running dots are theme-accent for every
                        // running app — full-strength (with glow) for the
                        // active app, dimmed accent for the rest.
                        Background = item.IsActive ? ThemeEngine.AccentOrThemeGradientBrush : ThemeEngine.AccentDimBrush
                    };
                    if (item.IsActive)
                    {
                        dot.Effect = new System.Windows.Media.Effects.DropShadowEffect
                        {
                            Color = ThemeEngine.AccentBrush.Color,
                            BlurRadius = 8,
                            ShadowDepth = 0,
                            Opacity = 0.85
                        };
                    }
                    dots.Children.Add(dot);
                }
                Grid.SetRow(dots, 1);
                stack.Children.Add(dots);
            }

            container.Child = stack;

            // Hover: live DWM thumbnail preview (magnification itself is
            // cursor-driven on the whole panel — see AppIconsPanel_MouseMove)
            container.MouseEnter += (_, _) =>
            {
                if (!item.IsActive) container.Background = ThemeEngine.SurfaceHoverBrush;
                UpdateDockMagnification();
                _previewHideTimer?.Stop();
                if (item.Windows.Count > 0)
                    ShowDockThumbnails(item, container);
                else
                    CloseDockThumbnails();
            };
            container.MouseLeave += (_, _) =>
            {
                container.Background = item.IsActive ? ThemeEngine.SurfaceHoverBrush : Brushes.Transparent;
                if (!_dragging) _pressed = false;
                pressed = false;
                ScheduleHideDockThumbnails();
            };

            // Click & Drag
            container.MouseLeftButtonDown += (_, e) =>
            {
                _dragStart = e.GetPosition(this);
                pressed = _pressed = true;
                _pressedUtc = DateTime.UtcNow;
                IntPtr fg = DockAppMatcher.GetForegroundWindow();
                _foregroundAtPress = fg == _dockHwnd ? _foregroundBeforeDock : fg;
            };
            container.MouseMove += (_, e) =>
            {
                if (pressed && !_dragging && e.LeftButton == MouseButtonState.Pressed)
                {
                    var pos = e.GetPosition(this);
                    if (Math.Abs(pos.X - _dragStart.X) > 8 || Math.Abs(pos.Y - _dragStart.Y) > 8)
                    {
                        pressed = _pressed = false;
                        if (!DockAppMatcher.CanPin(item)) return;
                        _dragging = true;
                        CloseDockThumbnails();
                        try
                        {
                            var data = new DataObject();
                            data.SetData("GrouvyaDockItem", item);
                            DragDrop.DoDragDrop(container, data, DragDropEffects.Copy | DragDropEffects.Move);
                        }
                        catch (Exception ex) { AppLog.Write($"Dock drag failed: {ex.Message}"); }
                        finally
                        {
                            _dragging = false;
                            ResetDockDropHighlight();
                        }
                    }
                }
            };
            container.MouseLeftButtonUp += (_, e) =>
            {
                // DoDragDrop consumes the release, and a press that began
                // elsewhere is not a click on this icon.
                if (!pressed) return;
                pressed = _pressed = false;
                e.Handled = true;
                _ = HandleDockItemClickAsync(item, container);
            };
            container.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowDockContextMenu(item, container); };

            // Drop files onto Dock app icon OR reorder pinned Dock icons
            container.DragOver += (_, e) =>
            {
                if (item.IsPinned && e.Data.GetDataPresent("GrouvyaDockItem"))
                {
                    if (e.Data.GetData("GrouvyaDockItem") is DockItemViewModel { IsPinned: true })
                    {
                        e.Effects = DragDropEffects.Move;
                        container.Background = ThemeEngine.AccentBrush;
                        e.Handled = true;
                    }
                    return;
                }
                if ((e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent("GrouvyaDesktopIcon")) &&
                    DockAppMatcher.AcceptsFileDrop(item))
                {
                    e.Effects = PickDropEffect(e.AllowedEffects);
                    container.Background = ThemeEngine.AccentBrush;
                    e.Handled = true;
                }
            };
            container.DragLeave += (_, _) =>
            {
                container.Background = item.IsActive ? ThemeEngine.SurfaceHoverBrush : Brushes.Transparent;
            };
            container.Drop += (_, e) =>
            {
                container.Background = item.IsActive ? ThemeEngine.SurfaceHoverBrush : Brushes.Transparent;
                ResetDockDropHighlight();
                if (item.IsPinned && e.Data.GetDataPresent("GrouvyaDockItem") &&
                    e.Data.GetData("GrouvyaDockItem") is DockItemViewModel dragged && dragged.IsPinned)
                {
                    MovePin(FindPinIndex(dragged), FindPinIndex(item));
                    e.Handled = true;
                    return;
                }
                // Folders, Store apps and URI pins cannot take a file argument;
                // let the drop fall through to the dock, which pins it.
                if (!DockAppMatcher.AcceptsFileDrop(item)) return;
                if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                    e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                {
                    string dropArgs = string.IsNullOrWhiteSpace(item.Arguments) ? $"\"{files[0]}\"" : $"{item.Arguments} \"{files[0]}\"";
                    Win32ShellService.Launch(item.ExecutablePath, dropArgs, displayName: item.Name);
                    e.Handled = true;
                }
                else if (e.Data.GetDataPresent("GrouvyaDesktopIcon") &&
                         e.Data.GetData("GrouvyaDesktopIcon") is DesktopIconItem deskItem)
                {
                    string deskArgs = string.IsNullOrWhiteSpace(item.Arguments) ? $"\"{deskItem.FullPath}\"" : $"{item.Arguments} \"{deskItem.FullPath}\"";
                    Win32ShellService.Launch(item.ExecutablePath, deskArgs, displayName: item.Name);
                    e.Handled = true;
                }
            };

            container.MouseDown += (_, me) =>
            {
                if (me.ChangedButton == MouseButton.Middle && !string.IsNullOrEmpty(item.ExecutablePath) && DockAppMatcher.CanPin(item))
                {
                    Win32ShellService.Launch(item.ExecutablePath, item.Arguments, displayName: item.Name);
                    me.Handled = true;
                }
            };

            return container;
        }

        // ── 19.9.0: continuous, cursor-driven dock magnification ─────────
        // Replaces the old stepped version (hovered icon 1.22×, neighbour
        // 1.09×, everything else 1.0×). Every icon's scale is now a smooth
        // cosine falloff of the cursor's distance to the icon's centre:
        // 1.45× directly under the cursor, easing back to 1.0× at ~1.7 icon
        // pitches away. Scales are SET (not animated) on every mouse move —
        // mouse-move events arrive fast enough that direct setting is the
        // smooth option; only the reset when the cursor leaves the panel is
        // animated. Transform-only, so no layout pass is ever triggered.

        private void AppIconsPanel_MouseMove(object sender, MouseEventArgs e)
        {
            UpdateDockMagnification();
        }

        private void UpdateDockMagnification()
        {
            try
            {
                double cursorX = Mouse.GetPosition(AppIconsPanel).X;
                foreach (var child in AppIconsPanel.Children)
                {
                    if (child is not Border b) continue;
                    double pitch = b.ActualWidth + 6; // width + 3px margins each side
                    if (pitch <= 6) continue;
                    double centerX = b.TranslatePoint(new Point(b.ActualWidth / 2, 0), AppIconsPanel).X;
                    double dist = Math.Abs(cursorX - centerX);
                    double range = pitch * 1.7;
                    double scale = 1.0;
                    if (dist < range)
                    {
                        double t = dist / range;
                        double falloff = Math.Cos(t * Math.PI / 2);
                        scale = 1.0 + 0.45 * falloff * falloff;
                    }
                    SetDockIconScale(b, scale, animate: false);
                }
            }
            catch { }
        }

        private void ResetDockMagnification()
        {
            try
            {
                foreach (var child in AppIconsPanel.Children)
                {
                    if (child is Border b)
                        SetDockIconScale(b, 1.0, animate: MotionSettings.AnimationsEnabled);
                }
            }
            catch { }
        }

        private void SetDockIconScale(Border container, double scale, bool animate)
        {
            var (icon, reflection) = GetDockIconImages(container);
            if (icon?.RenderTransform is TransformGroup tg && tg.Children.Count >= 2 &&
                tg.Children[0] is ScaleTransform st && tg.Children[1] is TranslateTransform tt)
            {
                double lift = 0;
                if (scale > 1 && icon.ActualHeight > 0 && icon.Parent is FrameworkElement parent)
                {
                    // Measure the unscaled top, independent of the previous animation frame.
                    var origin = parent.TranslatePoint(new Point(0, VisualTreeHelper.GetOffset(icon).Y), this);
                    double room = Math.Max(0, origin.Y - 1);
                    scale = Math.Min(scale, 1 + room / icon.ActualHeight);
                    lift = -Math.Min((scale - 1) * 14, Math.Max(0, room - (scale - 1) * icon.ActualHeight));
                }
                if (animate)
                {
                    var dur = TimeSpan.FromMilliseconds(UiAnimationHelper.FastMs);
                    var ease = UiAnimationHelper.SharedEase;
                    st.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale, dur) { EasingFunction = ease });
                    st.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale, dur) { EasingFunction = ease });
                    tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(lift, dur) { EasingFunction = ease });
                }
                else
                {
                    // Direct set (clearing any in-flight reset animation
                    // first). Note: this also cancels a launch bounce if
                    // the cursor moves mid-bounce — the bounce is 420 ms
                    // and the cursor is normally still over the icon, so
                    // the trade-off is invisible in practice.
                    st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    st.ScaleX = scale;
                    st.ScaleY = scale;
                    tt.BeginAnimation(TranslateTransform.YProperty, null);
                    tt.Y = lift;
                }
            }
            if (reflection?.RenderTransform is ScaleTransform rs)
            {
                if (animate)
                {
                    var dur = TimeSpan.FromMilliseconds(UiAnimationHelper.FastMs);
                    var ease = UiAnimationHelper.SharedEase;
                    rs.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale, dur) { EasingFunction = ease });
                    rs.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(-scale, dur) { EasingFunction = ease });
                }
                else
                {
                    rs.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    rs.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    rs.ScaleX = scale;
                    rs.ScaleY = -scale;
                }
            }
        }

        private static (Image? Icon, Image? Reflection) GetDockIconImages(Border container)
        {
            Image? icon = null, reflection = null;
            if (container.Child is Grid g)
            {
                foreach (var child in g.Children)
                {
                    if (child is Image im)
                    {
                        if ((im.Tag as string) == "reflection") reflection = im;
                        else icon ??= im;
                    }
                }
            }
            return (icon, reflection);
        }

        private async Task HandleDockItemClickAsync(DockItemViewModel item, FrameworkElement anchor)
        {
            if (!_dockActivationsInFlight.Add(item.Id)) return;
            IntPtr previousForeground = _foregroundAtPress;
            _foregroundAtPress = IntPtr.Zero;
            try
            {
                CloseDockThumbnails();
                // A second click on the same icon dismisses its flyout. The
                // press usually closed it already by taking focus.
                bool reopen = (_stackItemId == item.Id && _stackFlyout?.IsVisible == true) ||
                              (_stackDismissedId == item.Id && (DateTime.UtcNow - _stackDismissedUtc).TotalMilliseconds < 400);
                _stackDismissedId = null;
                if (reopen)
                {
                    _stackFlyout?.CloseSafe();
                    _stackDismissedId = null;
                    return;
                }
                if (item.IsPinned && await Task.Run(() => Directory.Exists(item.ExecutablePath)))
                {
                    if (!App.IsShuttingDown && IsVisible)
                        await OpenFolderStackPopupAsync(item.Id, item.Name, item.ExecutablePath, anchor);
                    return;
                }
                if (App.IsShuttingDown) return;

                // Dock snapshots are refreshed asynchronously, so an app can close or restart
                // between the last scan and a click. Rebind stale HWNDs using a lightweight
                // background scan: icon extraction can be slow for hung apps and must never
                // block dock clicks on the UI thread.
                var liveWindows = item.Windows
                    .Where(w => Win32ShellService.IsUserFacingWindow(w.Hwnd, w.ProcessId))
                    .ToList();
                // Empty pinned entries can also be stale: apps may have opened
                // after the last dock snapshot, or Windows may have exposed a
                // different process/window handle for an existing instance.
                // Recheck these before launching so one click restores the app
                // instead of creating another copy.
                if (liveWindows.Count != item.Windows.Count || (item.IsPinned && liveWindows.Count == 0))
                {
                    var scanned = await Task.Run(() =>
                    {
                        var all = Win32ShellService.GetOpenWindows(forceRefresh: true, includeIcons: false);
                        DockAppMatcher.ResolveAumids(all);
                        return all;
                    });
                    var pins = ConfigService.Current.PinnedApps
                        .Where(p => p != null && !string.IsNullOrWhiteSpace(p.ExecutablePath)).ToList();
                    var assigned = DockAppMatcher.Assign(pins, scanned, DockAppMatcher.CachedAumid);
                    if (item.IsPinned)
                    {
                        int idx = pins.FindIndex(p => DockAppMatcher.SamePin(p, item.ExecutablePath, item.Arguments));
                        liveWindows = idx >= 0 ? assigned[idx] : liveWindows;
                    }
                    else
                    {
                        var owned = assigned.SelectMany(a => a).Select(w => w.Hwnd).ToHashSet();
                        liveWindows = scanned.Where(w => !owned.Contains(w.Hwnd) &&
                            DockAppMatcher.GroupKey(w).Equals(item.Id, StringComparison.OrdinalIgnoreCase)).ToList();
                    }
                }
                item.Windows = liveWindows;
                item.IsActive = liveWindows.Any(w => w.IsActive);

                if (liveWindows.Count == 0)
                {
                    if (anchor is Border b && b.Child is Grid g && g.Children.Count > 0 && g.Children[0] is Image img)
                        UiAnimationHelper.AnimateDockBounce(img);
                    bool staleWindowWasSystemHost = item.ExecutablePath.Contains("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
                    if (item.IsPinned || (!staleWindowWasSystemHost && await Task.Run(() => File.Exists(item.ExecutablePath))))
                        Win32ShellService.Launch(item.ExecutablePath, item.Arguments, displayName: item.Name);
                    else
                        RefreshDock(force: true);
                    return;
                }

                if (liveWindows.Count == 1)
                {
                    var targetWin = liveWindows[0];
                    if (previousForeground != IntPtr.Zero && !DockAppMatcher.IsIconic(targetWin.Hwnd) &&
                        (previousForeground == targetWin.Hwnd || DockAppMatcher.RootOwner(previousForeground) == targetWin.Hwnd))
                    {
                        _foregroundBeforeDock = IntPtr.Zero;
                        Win32ShellService.MinimizeWindow(targetWin.Hwnd);
                        return;
                    }
                    bool focused = Win32ShellService.TryFocusOrToggleWindow(targetWin.Hwnd);
                    if (!focused && Win32ShellService.IsUacOrCredentialWindow(targetWin.Hwnd, targetWin.ProcessName))
                    {
                        if (ConfigService.Current.UseWindowsShellIntegration)
                        {
                            Win32ShellService.SetWindowsTaskbarVisible(true);
                            _taskbarRevealedForUac = true;
                        }
                        NotificationService.AddToast(
                            "UAC Prompt Active",
                            "Windows blocks focusing UAC directly",
                            "Click the flashing shield on the Windows taskbar (or press Alt+Tab) to open it.");
                    }
                    return;
                }

                // Multiple stackable windows -> show live DWM thumbnail stack popup above dock.
                _stackFlyout?.CloseSafe();
                var thumbIds = new List<IntPtr>();
                var panel = new StackPanel();
                panel.Children.Add(new TextBlock
                {
                    Text = $"{item.Name} ({item.Windows.Count} windows)",
                    FontSize = 16.25,
                    FontWeight = FontWeights.Bold,
                    Foreground = ThemeEngine.TextBrush,
                    Margin = new Thickness(0, 0, 0, 8)
                });

                var scroll = new ScrollViewer { MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                var winStack = new StackPanel();
                var slots = new List<(Border Slot, IntPtr Hwnd)>();

                foreach (var win in item.Windows)
                {
                    var card = new Border
                    {
                        Background = ThemeEngine.SurfaceBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                        Padding = new Thickness(8),
                        Margin = new Thickness(0, 0, 0, 6)
                    };
                    var sp = new StackPanel();

                    var titleRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                    titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var titleTxt = new TextBlock
                {
                    Text = win.Title,
                    Foreground = ThemeEngine.TextBrush,
                    FontSize = 14.375,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                    Grid.SetColumn(titleTxt, 0);

                    var closeBtn = new Button
                {
                    Content = EmptyStateCard.MakeIcon("fm-close.png", 10),
                    Padding = new Thickness(7, 4, 7, 4),
                    Margin = new Thickness(6, 0, 0, 0),
                    Background = ThemeEngine.BgBrush,
                    Foreground = ThemeEngine.DangerBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    Cursor = Cursors.Hand,
                    ToolTip = "Close Window"
                };
                    closeBtn.Click += (_, e) =>
                    {
                        e.Handled = true;
                        Win32ShellService.CloseWindow(win.Hwnd);
                        _stackFlyout?.CloseSafe();
                    };
                    Grid.SetColumn(closeBtn, 1);
                    titleRow.Children.Add(titleTxt);
                    titleRow.Children.Add(closeBtn);
                    sp.Children.Add(titleRow);

                    var previewSlot = new Border
                {
                    Height = 115,
                    CornerRadius = new CornerRadius(8),
                    Background = ThemeEngine.BgBrush,
                    Cursor = Cursors.Hand
                };
                    previewSlot.MouseLeftButtonUp += (_, _) =>
                    {
                        Win32ShellService.FocusWindow(win.Hwnd);
                        _stackFlyout?.CloseSafe();
                    };
                    slots.Add((previewSlot, win.Hwnd));
                    sp.Children.Add(previewSlot);

                    card.Child = sp;
                    winStack.Children.Add(card);
                }
                scroll.Content = winStack;
                panel.Children.Add(scroll);

                var stackAllBtn = new Button
            {
                Content = EmptyStateCard.MakeIconText("Cascade Stack These Windows", "fm-tile.png", 13),
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(8, 6, 8, 6),
                Background = ThemeEngine.AccentBrush,
                Foreground = ThemeEngine.ContrastOnAccentBrush,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
                stackAllBtn.Click += (_, _) =>
                {
                    Win32ShellService.CascadeStackWindows(item.Windows);
                    _stackFlyout?.CloseSafe();
                };
                panel.Children.Add(stackAllBtn);

                var flyout = new QuickFlyoutWindow(panel, 310);
                flyout.Loaded += (_, _) =>
                {
                    foreach (var (slot, hwnd) in slots)
                    {
                        var tid = DwmThumbnailHelper.AttachThumbnail(flyout, hwnd, slot);
                        if (tid != IntPtr.Zero) thumbIds.Add(tid);
                    }
                };
                flyout.Closed += (_, _) =>
                {
                    foreach (var tid in thumbIds) DwmThumbnailHelper.DetachThumbnail(tid);
                };
                ShowStackFlyout(flyout, item.Id, anchor);
            }
            catch (Exception ex)
            {
                AppLog.Write($"Dock activation failed for '{item.Name}' ({item.ExecutablePath}): {ex.GetType().Name}: {ex.Message}");
                NotificationService.AddToast("Dock", $"Couldn't open {item.Name}", ex.Message);
            }
            finally
            {
                _dockActivationsInFlight.Remove(item.Id);
            }
        }

        private void ShowStackFlyout(QuickFlyoutWindow flyout, string itemId, FrameworkElement anchor)
        {
            _stackFlyout = flyout;
            _stackItemId = itemId;
            flyout.Deactivated += (_, _) =>
            {
                if (flyout.SuppressCloseOnDeactivate) return;
                _stackDismissedId = itemId;
                _stackDismissedUtc = DateTime.UtcNow;
            };
            var pt = PresentationSource.FromVisual(anchor) != null
                ? anchor.PointToScreen(new Point(anchor.ActualWidth / 2, 0))
                : new Point(_screenBounds.Left + (_screenBounds.Width / 2.0), _screenBounds.Bottom - 82 * _scaleY);
            double dockTop = (_screenBounds.Bottom / _scaleY) - DockPill.ActualHeight - DockPill.Margin.Bottom;
            double minTop = Math.Max(48, Win32ShellService.EffectiveTopBarHeightDip + 4);
            flyout.ShowAbove(pt.X / _scaleX, dockTop - 10, minTop);
        }

        internal static List<(string Path, bool Folder, ImageSource? Icon)> ReadFolderPreview(
            string folderPath, System.Threading.CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var results = new List<(string Path, bool Folder, ImageSource? Icon)>();
            var options = new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                IgnoreInaccessible = false
            };
            foreach (var entry in new DirectoryInfo(folderPath).EnumerateFileSystemInfos("*", options).Take(36))
            {
                cancellation.ThrowIfCancellationRequested();
                string path = entry.FullName;
                bool folder = (entry.Attributes & FileAttributes.Directory) != 0;
                results.Add((path, folder, IconHelper.GetIconForPath(path, folder)));
            }
            return results;
        }

        private async Task OpenFolderStackPopupAsync(string itemId, string folderName, string folderPath, FrameworkElement anchor)
        {
            _stackFlyout?.CloseSafe();
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = folderName,
                FontSize = 16.875,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var scroll = new ScrollViewer { MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            var status = new TextBlock { Text = "Loading folder…", Foreground = ThemeEngine.TextSecondaryBrush };
            scroll.Content = status;
            panel.Children.Add(scroll);
            var openBtn = new Button
            {
                Content = EmptyStateCard.MakeIconText("Open Folder", "fm-folder.png", 13),
                Margin = new Thickness(0, 8, 0, 0),
                Padding = new Thickness(8, 6, 8, 6),
                Background = ThemeEngine.AccentBrush,
                Foreground = ThemeEngine.ContrastOnAccentBrush,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            panel.Children.Add(openBtn);
            var flyout = new QuickFlyoutWindow(panel, 310);
            openBtn.Click += (_, _) =>
            {
                Win32ShellService.OpenFolder(folderPath);
                flyout.CloseSafe();
            };
            ShowStackFlyout(flyout, itemId, anchor);
            using var closed = new System.Threading.CancellationTokenSource();
            void OnClosed(object? sender, EventArgs e) => closed.Cancel();
            flyout.Closed += OnClosed;
            try
            {
                var entries = await Task.Run(() => ReadFolderPreview(folderPath, closed.Token), closed.Token);
                if (!flyout.IsVisible || flyout != _stackFlyout || App.IsShuttingDown) return;
                if (entries.Count == 0) { status.Text = "This folder is empty."; return; }
                foreach (var (entry, isDir, icon) in entries)
                {
                    string name = isDir ? Path.GetFileName(entry) : Path.GetFileNameWithoutExtension(entry);
                    if (string.IsNullOrEmpty(name)) name = Path.GetFileName(entry);
                    var tile = new Border
                    {
                        Width = 82,
                        Height = 76,
                        Margin = new Thickness(3),
                        Padding = new Thickness(4),
                        CornerRadius = new CornerRadius(9),
                        Background = ThemeEngine.SurfaceBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        Cursor = Cursors.Hand,
                        ToolTip = entry
                    };
                    var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    var img = new Image { Source = icon, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    sp.Children.Add(img);
                    sp.Children.Add(new TextBlock
                    {
                        Text = name,
                        Foreground = ThemeEngine.TextBrush,
                        FontSize = 13.125,
                        TextAlignment = TextAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(0, 4, 0, 0)
                    });
                    tile.Child = sp;
                    tile.MouseLeftButtonUp += (_, _) =>
                    {
                        Win32ShellService.Launch(entry);
                        flyout.CloseSafe();
                    };
                    wrap.Children.Add(tile);
                }
            }
            catch (OperationCanceledException) when (closed.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                status.Text = "Couldn't read this folder.";
                AppLog.Write($"Dock folder preview failed: {ex.GetType().Name}");
                return;
            }
            finally { flyout.Closed -= OnClosed; }
            scroll.Content = wrap;
        }

        private void OpenDockMenu(ContextMenu menu, FrameworkElement anchor)
        {
            CloseDockThumbnails();
            if (_openMenu != null) _openMenu.IsOpen = false;
            _openMenu = menu;
            menu.PlacementTarget = anchor;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            anchor.ContextMenu = menu;
            menu.Closed += (_, _) =>
            {
                if (ReferenceEquals(anchor.ContextMenu, menu)) anchor.ContextMenu = null;
                if (ReferenceEquals(_openMenu, menu)) _openMenu = null;
                _lastHoverUtc = DateTime.UtcNow;
            };
            menu.IsOpen = true;
        }

        private void ShowDockContextMenu(DockItemViewModel item, FrameworkElement anchor)
        {
            var menu = new ContextMenu();
            bool launchable = DockAppMatcher.CanPin(item);
            if (launchable)
            {
                var miLaunch = new MenuItem { Header = $"Open {item.Name}", Icon = EmptyStateCard.MakeIcon("fm-run.png") };
                miLaunch.Click += (_, _) => Win32ShellService.Launch(item.ExecutablePath, item.Arguments, displayName: item.Name);
                menu.Items.Add(miLaunch);

                var miAdmin = new MenuItem { Header = "Run as Administrator", Icon = EmptyStateCard.MakeIcon("fm-sudo.png") };
                miAdmin.Click += (_, _) => Win32ShellService.Launch(item.ExecutablePath, item.Arguments, asAdmin: true, displayName: item.Name);
                menu.Items.Add(miAdmin);
            }

            // App-Specific Jump List Actions
            string exeLow = Path.GetFileNameWithoutExtension(item.ExecutablePath).ToLowerInvariant();
            if (exeLow is "msedge" or "chrome" or "brave")
            {
                var miPriv = new MenuItem { Header = exeLow == "msedge" ? "New InPrivate Window" : "New Incognito Window", Icon = EmptyStateCard.MakeIcon("fm-incognito.png") };
                miPriv.Click += (_, _) => Win32ShellService.Launch(item.ExecutablePath, exeLow == "msedge" ? "--inprivate" : "--incognito");
                menu.Items.Add(miPriv);
            }
            else if (exeLow == "firefox")
            {
                var miPriv = new MenuItem { Header = "New Private Window", Icon = EmptyStateCard.MakeIcon("fm-incognito.png") };
                miPriv.Click += (_, _) => Win32ShellService.Launch(item.ExecutablePath, "-private-window");
                menu.Items.Add(miPriv);
            }
            else if (exeLow == "explorer")
            {
                var miDl = new MenuItem { Header = "Open Downloads", Icon = EmptyStateCard.MakeIcon("fm-downloads.png") };
                miDl.Click += (_, _) => Win32ShellService.OpenFolder(SearchActionService.GetDownloadsFolder());
                menu.Items.Add(miDl);
                var miDocs = new MenuItem { Header = "Open Documents", Icon = EmptyStateCard.MakeIcon("fm-documents.png") };
                miDocs.Click += (_, _) => Win32ShellService.OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
                menu.Items.Add(miDocs);
            }
            else if (exeLow is "wt" or "windowsterminal" or "powershell" or "pwsh" or "cmd")
            {
                var miPs = new MenuItem { Header = "New Admin PowerShell", Icon = EmptyStateCard.MakeIcon("fm-terminal.png") };
                miPs.Click += (_, _) => Win32ShellService.Launch("powershell.exe", "", asAdmin: true);
                menu.Items.Add(miPs);
            }
            else if (exeLow is "code" or "cursor")
            {
                var miNew = new MenuItem { Header = "New Empty Window", Icon = EmptyStateCard.MakeIcon("fm-windows.png") };
                miNew.Click += (_, _) => Win32ShellService.Launch(item.ExecutablePath, "--new-window");
                menu.Items.Add(miNew);
            }

            if (item.IsPinned)
            {
                var pinnedList = ConfigService.Current.PinnedApps;
                int pIdx = FindPinIndex(item);
                if (pIdx > 0)
                {
                    var miLeft = new MenuItem { Header = "Move Left", Icon = EmptyStateCard.MakeIcon("fm-arrow-left.png") };
                    miLeft.Click += (_, _) => { int i = FindPinIndex(item); MovePin(i, i - 1); };
                    menu.Items.Add(miLeft);
                }
                if (pIdx >= 0 && pIdx < pinnedList.Count - 1)
                {
                    var miRight = new MenuItem { Header = "Move Right", Icon = EmptyStateCard.MakeIcon("fm-arrow-right.png") };
                    miRight.Click += (_, _) => { int i = FindPinIndex(item); if (i >= 0) MovePin(i, i + 1); };
                    menu.Items.Add(miRight);
                }

                var miUnpin = new MenuItem { Header = "Unpin from Dock", Icon = EmptyStateCard.MakeIcon("fm-trash.png") };
                miUnpin.Click += (_, _) =>
                {
                    int i = FindPinIndex(item);
                    if (i < 0) return;
                    ConfigService.Current.PinnedApps.RemoveAt(i);
                    CommitPinChange();
                };
                menu.Items.Add(miUnpin);
            }
            else if (launchable)
            {
                var miPin = new MenuItem { Header = "Pin to Dock", Icon = EmptyStateCard.MakeIcon("fm-pin.png") };
                miPin.Click += (_, _) => PinApp(item.Name, item.ExecutablePath, item.Arguments);
                menu.Items.Add(miPin);
            }

            var miTopBar = new MenuItem { Header = "Pin to TopBar Quick-Launch", Icon = EmptyStateCard.MakeIcon("fm-pin.png") };
            miTopBar.Click += (_, _) =>
            {
                if (!ConfigService.Current.TopBarQuickApps.Any(a => DockAppMatcher.SamePin(a, item.ExecutablePath, item.Arguments)))
                {
                    ConfigService.Current.TopBarQuickApps.Add(new PinnedApp { Name = item.Name, ExecutablePath = item.ExecutablePath, Arguments = item.Arguments });
                    ConfigService.Save();
                    foreach (Window w in Application.Current.Windows)
                        if (w is TopBarWindow tb) tb.RenderTopBarQuickApps();
                }
            };
            if (launchable) menu.Items.Add(miTopBar);
            if (item.Windows.Count > 1)
            {
                var miStack = new MenuItem { Header = "Cascade Stack Windows", Icon = EmptyStateCard.MakeIcon("fm-tile.png") };
                miStack.Click += (_, _) => Win32ShellService.CascadeStackWindows(item.Windows);
                menu.Items.Add(miStack);
            }

            if (item.IsRunning)
            {
                if (menu.Items.Count > 0) menu.Items.Add(new Separator());
                var targetWindow = item.Windows.FirstOrDefault(w => w.IsActive) ?? item.Windows.FirstOrDefault();
                var targetHwnd = targetWindow?.Hwnd ?? IntPtr.Zero;
                if (targetHwnd != IntPtr.Zero)
                {
                    var miMaximize = new MenuItem { Header = targetWindow?.IsMaximized == true ? "Restore Window" : "Maximize Window", Icon = EmptyStateCard.MakeIcon("fm-windows.png") };
                    miMaximize.Click += (_, _) => Win32ShellService.MaximizeOrRestoreWindow(targetHwnd);
                    menu.Items.Add(miMaximize);

                    var miPip = new MenuItem { Header = "Pin as Floating PiP", Icon = EmptyStateCard.MakeIcon("fm-pip.png") };
                    miPip.Click += (_, _) => new PipWindow(targetHwnd, item.Name).Show();
                    menu.Items.Add(miPip);

                    var miTop = new MenuItem { Header = "Toggle Always on Top", Icon = EmptyStateCard.MakeIcon("fm-pin.png") };
                    miTop.Click += (_, _) => Win32ShellService.ToggleAlwaysOnTop(targetHwnd);
                    menu.Items.Add(miTop);

                    var miGlass = new MenuItem { Header = "Translucent (85%)", Icon = EmptyStateCard.MakeIcon("fm-ghost.png") };
                    miGlass.Click += (_, _) =>
                    {
                        foreach (var w in item.Windows) Win32ShellService.SetWindowOpacity(w.Hwnd, 85);
                    };
                    menu.Items.Add(miGlass);

                    var miOpaque = new MenuItem { Header = "Opaque (100%)", Icon = EmptyStateCard.MakeIcon("fm-preview.png") };
                    miOpaque.Click += (_, _) =>
                    {
                        foreach (var w in item.Windows) Win32ShellService.SetWindowOpacity(w.Hwnd, 100);
                    };
                    menu.Items.Add(miOpaque);
                }

                var miClose = new MenuItem { Header = item.Windows.Count > 1 ? $"Close All ({item.Windows.Count}) Windows" : "Close Window", Icon = EmptyStateCard.MakeIcon("fm-exit.png") };
                miClose.Click += (_, _) =>
                {
                    foreach (var w in item.Windows.ToList()) Win32ShellService.CloseWindow(w.Hwnd);
                };
                menu.Items.Add(miClose);

                var miKill = new MenuItem { Header = "Force Kill Process", Icon = EmptyStateCard.MakeIcon("fm-kill.png"), Foreground = ThemeEngine.DangerBrush };
                miKill.Click += (_, _) =>
                {
                    int selfPid = Environment.ProcessId;
                    foreach (var pid in item.Windows.Select(w => w.ProcessId).Distinct())
                    {
                        if ((int)pid == selfPid || pid == 0) continue;
                        try { using var pr = System.Diagnostics.Process.GetProcessById((int)pid); pr.Kill(entireProcessTree: true); } catch { }
                    }
                    _ = Dispatcher.BeginInvoke(() => RefreshDock(force: true), DispatcherPriority.Background);
                };
                // Killing these takes down the Windows shell or unrelated apps.
                bool protectedHost = item.Windows.Any(w => w.ProcessName.ToLowerInvariant() is
                    "explorer" or "applicationframehost" or "dwm" or "csrss" or "winlogon" or "sihost" or "svchost");
                if (!protectedHost) menu.Items.Add(miKill);
            }

            if (menu.Items.Count > 0) OpenDockMenu(menu, anchor);
        }

        #region Drag & Drop onto Dock

        private void ResetDockDropHighlight()
        {
            DockPill.BorderBrush = ThemeEngine.BorderBrush;
            DockPill.BorderThickness = new Thickness(ThemeEngine.IsClassicRetroMode ? 2 : 1);
        }

        // Reporting Move to an external source can make it delete the original.
        private static DragDropEffects PickDropEffect(DragDropEffects allowed) =>
            (allowed & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy :
            (allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.None;

        private void DockPill_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("GrouvyaDesktopIcon") ||
                e.Data.GetDataPresent("GrouvyaMenuApp") ||
                e.Data.GetDataPresent("GrouvyaDockItem") ||
                e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var effect = e.Data.GetDataPresent("GrouvyaDockItem")
                    ? (e.Data.GetData("GrouvyaDockItem") is DockItemViewModel d && !d.IsPinned && DockAppMatcher.CanPin(d)
                        ? DragDropEffects.Copy : DragDropEffects.None)
                    : PickDropEffect(e.AllowedEffects);
                if (effect != DragDropEffects.None)
                {
                    DockPill.BorderBrush = ThemeEngine.SuccessBrush;
                    DockPill.BorderThickness = new Thickness(2);
                }
                e.Effects = effect;
                e.Handled = true;
            }
        }

        private void DockPill_DragLeave(object sender, DragEventArgs e) => ResetDockDropHighlight();

        private void DockPill_Drop(object sender, DragEventArgs e)
        {
            ResetDockDropHighlight();
            if (e.Data.GetDataPresent("GrouvyaDesktopIcon") &&
                e.Data.GetData("GrouvyaDesktopIcon") is DesktopIconItem deskItem)
            {
                PinApp(deskItem.Name, deskItem.TargetPath, deskItem.Arguments);
            }
            else if (e.Data.GetDataPresent("GrouvyaMenuApp") &&
                     e.Data.GetData("GrouvyaMenuApp") is AppEntry appItem)
            {
                PinApp(appItem.Name, appItem.TargetPath, appItem.Arguments);
            }
            else if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                     e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                foreach (var f in files)
                {
                    var (target, args) = IconHelper.ResolveShortcut(f);
                    e.Effects = PickDropEffect(e.AllowedEffects);
                    PinApp(DefaultPinName(f), target, args);
                }
            }
            else if (e.Data.GetDataPresent("GrouvyaDockItem") &&
                     e.Data.GetData("GrouvyaDockItem") is DockItemViewModel dockItem &&
                     !dockItem.IsPinned && DockAppMatcher.CanPin(dockItem))
            {
                PinApp(dockItem.Name, dockItem.ExecutablePath, dockItem.Arguments);
            }
        }

        #endregion

        private void BtnFiles_Click(object sender, RoutedEventArgs e) => (Application.Current as App)?.OpenFileManager();
        private void BtnTrash_Click(object sender, RoutedEventArgs e) => Win32ShellService.Launch("explorer.exe", "shell:RecycleBinFolder");
        private void BtnShowDesktop_Click(object sender, RoutedEventArgs e) => Win32ShellService.MinimizeAllWindows();
    }
}
