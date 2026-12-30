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
        private HashSet<IntPtr> _knownHwnds = new();
        private bool _firstWindowScan = true;
        private int _dockTickCount = 0;
        private bool _windowScanInFlight;
        private bool _forceWindowScanQueued;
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
                hwndSrc?.AddHook(DockWndProc);
            };
            Loaded += (_, _) => PositionDockToBottom();

            // 19.9.0: cursor-driven continuous dock magnification.
            AppIconsPanel.MouseMove += AppIconsPanel_MouseMove;
            AppIconsPanel.MouseLeave += (_, _) => ResetDockMagnification();

            ApplyTheme();
            Action themeHandler = ThemeEngine.QueueRefresh(this, () =>
            {
                ApplyTheme();
                RefreshDock(force: true);
            });
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) =>
            {
                ThemeEngine.ThemeChanged -= themeHandler;
                _refreshTimer?.Stop();
                _autoHideTimer?.Stop();
                _previewHideTimer?.Stop();
                CloseDockThumbnails();
            };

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
                BtnTrash.ContextMenu = m;
                m.IsOpen = true;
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

            Left = _screenBounds.Left / _scaleX;
            Width = _screenBounds.Width / _scaleX;
            Height = 82;
            Top = (_screenBounds.Bottom / _scaleY) - Height;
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
            if (msg == Win32ShellService.AppBarCallbackMessage &&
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
                Dispatcher.BeginInvoke(ApplyDockAppBar);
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

            bool atBottomEdge = pt.Y >= bounds.Bottom - 6;
            bool atBottomCorner = pt.Y >= bounds.Bottom - 28 &&
                                  (pt.X <= bounds.Left + 70 || pt.X >= bounds.Right - 70);

            bool overDock = false;
            if (_isDockShown && !atBottomEdge && !atBottomCorner && DockPill.IsVisible)
            {
                try
                {
                    var topLeft = DockPill.PointToScreen(new Point(0, -16));
                    double wPx = DockPill.ActualWidth * _scaleX;
                    double hPx = (DockPill.ActualHeight + 24) * _scaleY;
                    overDock = pt.X >= topLeft.X - 10 && pt.X <= topLeft.X + wPx + 10 &&
                               pt.Y >= topLeft.Y && pt.Y <= topLeft.Y + hPx;
                }
                catch { }
            }

            if (atBottomEdge || atBottomCorner || overDock || (_stackFlyout != null && _stackFlyout.IsVisible))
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
            var existing = ConfigService.Current.PinnedApps.FirstOrDefault(p =>
                p.ExecutablePath.Equals(exePath, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                ConfigService.Current.PinnedApps.Add(new PinnedApp
                {
                    Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(exePath) : name,
                    ExecutablePath = exePath,
                    Arguments = arguments
                });
                ConfigService.Save();
                RefreshDock(force: true);
                PinnedAppsChanged?.Invoke();
            }
        }

        public void UnpinApp(string exePath)
        {
            ConfigService.Current.PinnedApps.RemoveAll(p =>
                p.ExecutablePath.Equals(exePath, StringComparison.OrdinalIgnoreCase));
            ConfigService.Save();
            RefreshDock(force: true);
            PinnedAppsChanged?.Invoke();
        }

        private bool? _lastTrashHasItems;
        private bool _trashProbeRunning, _audioProbeRunning;
        private int _trashGeneration;

        public void RefreshDock(bool force)
        {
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
                    _audioPids = await Task.Run(() => AudioService.GetAudioSessions()
                        .Where(s => !s.IsMuted && s.VolumePercent > 0 && s.ProcessId > 0)
                        .Select(s => s.ProcessId).ToHashSet());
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

        private async Task ScanDockWindowsAsync(bool force)
        {
            var waitTimer = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var openWindows = await Task.Run(() =>
                {
                    UiPerformanceMonitor.Record("Dock worker queue", waitTimer, 250);
                    var scanTimer = System.Diagnostics.Stopwatch.StartNew();
                    var windows = Win32ShellService.GetOpenWindows(forceRefresh: force);
                    UiPerformanceMonitor.Record("Dock window enumeration", scanTimer, 250);
                    waitTimer.Restart();
                    return windows;
                });
                UiPerformanceMonitor.Record("Dock UI dispatch", waitTimer, 250);
                if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                    ApplyDockWindowSnapshot(openWindows, force);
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

        private void ApplyDockWindowSnapshot(List<RunningWindowInfo> openWindows, bool force)
        {
            if (_taskbarRevealedForUac &&
                !openWindows.Any(w => Win32ShellService.IsUacOrCredentialWindow(w.Hwnd, w.ProcessName)))
            {
                _taskbarRevealedForUac = false;
                if (ConfigService.Current.UseWindowsShellIntegration)
                    Win32ShellService.SetWindowsTaskbarVisible(false);
            }

            ApplyAppSnapRulesForNewWindows(openWindows);
            var pinned = ConfigService.Current.PinnedApps
                .Where(p => p != null)
                .Select(p => (App: p, Icon: TryGetPinnedIcon(p)))
                .ToList();
            var sig = string.Join("|", openWindows.Select(w =>
                          $"{w.Hwnd}:{w.ProcessId}:{w.ExecutablePath}:{w.IsActive}:{w.IsMinimized}:{_audioPids.Contains(w.ProcessId)}:{w.Icon != null}"))
                      + "#" + string.Join(",", pinned.Select(p =>
                          $"{p.App.ExecutablePath}:{p.App.Name}:{p.App.IconPath}:{p.App.Arguments}:{p.Icon != null}"));

            if (!force && sig == _lastSignature) return;
            _lastSignature = sig;

            var dockItems = new List<DockItemViewModel>();
            var matchedWindows = new HashSet<IntPtr>();

            // 1. Pinned apps
            foreach (var pinEntry in pinned)
            {
                var pin = pinEntry.App;
                var wins = openWindows.Where(w => PinnedAppMatchesWindow(pin, w))
                    .ToList();

                foreach (var w in wins) matchedWindows.Add(w.Hwnd);

                dockItems.Add(new DockItemViewModel
                {
                    Id = pin.ExecutablePath,
                    Name = pin.Name,
                    ExecutablePath = pin.ExecutablePath,
                    Arguments = pin.Arguments,
                    IsPinned = true,
                    IsActive = wins.Any(w => w.IsActive),
                    Icon = wins.Select(w => w.Icon).FirstOrDefault(icon => icon != null)
                           ?? pinEntry.Icon
                           ?? ColorfulIconHelper.GetAppLogo(),
                    Windows = wins
                });
            }

            // 2. Unpinned running apps grouped by process
            var unpinnedGroups = openWindows
                .Where(w => !matchedWindows.Contains(w.Hwnd))
                .GroupBy(w => string.IsNullOrEmpty(w.ExecutablePath) ? w.ProcessName : w.ExecutablePath, StringComparer.OrdinalIgnoreCase);

            foreach (var grp in unpinnedGroups)
            {
                var windows = grp.ToList();
                var first = windows[0];
                dockItems.Add(new DockItemViewModel
                {
                    Id = grp.Key,
                    Name = string.IsNullOrWhiteSpace(first.ProcessName) ? first.Title : first.ProcessName,
                    ExecutablePath = string.IsNullOrWhiteSpace(first.ExecutablePath) ? first.ProcessName : first.ExecutablePath,
                    IsPinned = false,
                    IsActive = windows.Any(w => w.IsActive),
                    Icon = windows.Select(w => w.Icon).FirstOrDefault(icon => icon != null)
                           ?? ColorfulIconHelper.GetAppLogo(),
                    Windows = windows
                });
            }

            _items = dockItems;
            RenderIcons();
        }

        private static ImageSource? TryGetPinnedIcon(PinnedApp pin)
        {
            if (!string.IsNullOrWhiteSpace(pin.IconPath))
            {
                var custom = IconHelper.GetIconForPath(pin.IconPath);
                if (custom != null) return custom;
            }
            return IconHelper.GetIconForPath(pin.ExecutablePath);
        }

        private static HashSet<string> GetPinnedProcessAliases(PinnedApp pin)
        {
            var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            static string BaseName(string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return "";
                string clean = value.Trim().Trim('"', '\'');
                return Path.GetFileNameWithoutExtension(clean);
            }

            void Add(string? value)
            {
                string alias = BaseName(value);
                if (!string.IsNullOrWhiteSpace(alias)) aliases.Add(alias);
            }

            Add(pin.ExecutablePath);
            Add(pin.Name);

            // Squirrel/Update.exe shortcuts launch a different process from the
            // executable pinned in the dock (for example Update.exe --processStart
            // Discord.exe). Include that actual app process so an open instance is
            // grouped and restored instead of being treated as a launch-only pin.
            foreach (Match match in Regex.Matches(pin.Arguments ?? "",
                         """(?i)(?:^|\s)--process[-]?start(?:=|\s+)(?:"(?<quoted>[^"]+)"|(?<bare>[^\s]+))"""))
            {
                Add(match.Groups["quoted"].Success ? match.Groups["quoted"].Value : match.Groups["bare"].Value);
            }

            if (pin.ExecutablePath.StartsWith("shell:AppsFolder\\", StringComparison.OrdinalIgnoreCase))
            {
                string appId = pin.ExecutablePath.Substring("shell:AppsFolder\\".Length);
                int separator = appId.LastIndexOf('!');
                if (separator >= 0 && separator + 1 < appId.Length) Add(appId[(separator + 1)..]);
            }
            return aliases;
        }

        private static bool PinnedAppMatchesWindow(PinnedApp pin, RunningWindowInfo window)
        {
            if (!string.IsNullOrWhiteSpace(pin.ExecutablePath) &&
                pin.ExecutablePath.Equals(window.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                return true;
            return GetPinnedProcessAliases(pin).Contains(window.ProcessName);
        }

        private void ApplyAppSnapRulesForNewWindows(List<RunningWindowInfo> openWindows)
        {
            if (_firstWindowScan)
            {
                _firstWindowScan = false;
                _knownHwnds = openWindows.Select(w => w.Hwnd).ToHashSet();
                return;
            }

            var rules = ConfigService.Current.AppSnapRules;
            if (rules.Count > 0)
            {
                foreach (var w in openWindows)
                {
                    if (_knownHwnds.Contains(w.Hwnd)) continue;
                    var rule = rules.FirstOrDefault(r =>
                        !string.IsNullOrWhiteSpace(r.ProcessName) &&
                        w.ProcessName.Contains(r.ProcessName, StringComparison.OrdinalIgnoreCase));
                    if (rule != null)
                    {
                        switch (rule.SnapZone)
                        {
                            case "Left": Win32ShellService.SnapWindowLeft(w.Hwnd); break;
                            case "Right": Win32ShellService.SnapWindowRight(w.Hwnd); break;
                            case "Maximize": Win32ShellService.MaximizeOrRestoreWindow(w.Hwnd); break;
                            case "TopLeft": Win32ShellService.SnapWindowZone(w.Hwnd, 0, 0, 0.5, 0.5); break;
                            case "TopRight": Win32ShellService.SnapWindowZone(w.Hwnd, 0.5, 0, 0.5, 0.5); break;
                            case "OneThirdLeft": Win32ShellService.SnapWindowZone(w.Hwnd, 0, 0, 0.34, 1.0); break;
                            case "TwoThirdsRight": Win32ShellService.SnapWindowZone(w.Hwnd, 0.34, 0, 0.66, 1.0); break;
                        }
                    }
                }
            }
            _knownHwnds = openWindows.Select(w => w.Hwnd).ToHashSet();
        }

        private void RenderIcons()
        {
            AppIconsPanel.Children.Clear();
            for (int i = 0; i < _items.Count; i++)
            {
                AppIconsPanel.Children.Add(CreateDockButton(_items[i], i));
            }
        }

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
                    if (_previewWin != null && !_previewWin.IsMouseOver)
                        CloseDockThumbnails();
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
            if (_previewWin != null && ReferenceEquals(_previewItem, item))
                return;

            CloseDockThumbnails();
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
                            if (_previewWin != null && ReferenceEquals(_previewItem, item))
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
                    double left = Math.Clamp(cx - win.ActualWidth / 2.0, wa.Left / sx + 8, (wa.Right / sx) - win.ActualWidth - 8);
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

        private static object BuildDockItemToolTip(DockItemViewModel item)
        {
            if (item.Windows.Count == 0)
                return item.Name;

            var panel = new StackPanel { MaxWidth = 260 };
            panel.Children.Add(new TextBlock
            {
                Text = item.Windows.Count > 1 ? $"{item.Name} ({item.Windows.Count} windows)" : item.Name,
                FontWeight = FontWeights.Bold,
                FontSize = 15,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(0, 0, 0, 3)
            });

            foreach (var w in item.Windows.Take(4))
            {
                string title = string.IsNullOrWhiteSpace(w.Title) ? item.Name : w.Title;
                panel.Children.Add(new TextBlock
                {
                    Text = $"• {title}",
                    FontSize = 13.75,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            if (item.Windows.Count > 4)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = $"+{item.Windows.Count - 4} more",
                    FontSize = 13.125,
                    Foreground = ThemeEngine.AccentBrush,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }

            return new ToolTip
            {
                Background = ThemeEngine.BgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 7, 10, 7),
                Content = panel
            };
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
                ToolTip = BuildDockItemToolTip(item)
            };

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
            if (item.Windows.Any(w => _audioPids.Contains(w.ProcessId)))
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
                        Width = item.IsActive ? 15 : 6,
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
                ScheduleHideDockThumbnails();
            };

            // Click & Drag
            bool didDrag = false;
            container.MouseLeftButtonDown += (_, e) =>
            {
                _dragStart = e.GetPosition(this);
                didDrag = false;
            };
            container.MouseMove += (_, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed && !didDrag)
                {
                    var pos = e.GetPosition(this);
                    if (Math.Abs(pos.X - _dragStart.X) > 8 || Math.Abs(pos.Y - _dragStart.Y) > 8)
                    {
                        didDrag = true;
                        var data = new DataObject();
                        data.SetData("GrouvyaDockItem", item);
                        DragDrop.DoDragDrop(container, data, DragDropEffects.Copy | DragDropEffects.Move);
                    }
                }
            };
            container.MouseLeftButtonUp += (_, e) =>
            {
                if (didDrag)
                {
                    didDrag = false;
                    e.Handled = true;
                    return;
                }
                _ = HandleDockItemClickAsync(item, container);
            };
            container.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowDockContextMenu(item, container); };

            // Drop files onto Dock app icon OR reorder pinned Dock icons
            container.DragOver += (_, e) =>
            {
                if (item.IsPinned && e.Data.GetDataPresent("GrouvyaDockItem"))
                {
                    e.Effects = DragDropEffects.Move;
                    container.Background = ThemeEngine.AccentBrush;
                    e.Handled = true;
                    return;
                }
                if (!Directory.Exists(item.ExecutablePath) &&
                    (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent("GrouvyaDesktopIcon")))
                {
                    e.Effects = DragDropEffects.Copy;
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
                if (item.IsPinned && e.Data.GetDataPresent("GrouvyaDockItem") &&
                    e.Data.GetData("GrouvyaDockItem") is DockItemViewModel dragged && dragged.IsPinned)
                {
                    var pins = ConfigService.Current.PinnedApps;
                    int fromIdx = pins.FindIndex(p => p.ExecutablePath.Equals(dragged.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                    int toIdx = pins.FindIndex(p => p.ExecutablePath.Equals(item.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                    if (fromIdx >= 0 && toIdx >= 0 && fromIdx != toIdx)
                    {
                        var moved = pins[fromIdx];
                        pins.RemoveAt(fromIdx);
                        pins.Insert(toIdx, moved);
                        ConfigService.Save();
                        RefreshDock(force: true);
                    }
                    e.Handled = true;
                    return;
                }

                if (Directory.Exists(item.ExecutablePath)) return;

                // Packaged (Store) apps are activated by AUMID and cannot
                // receive a dropped file as a command-line argument — ignore
                // file drops on them instead of attempting a broken launch.
                if (item.ExecutablePath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return;

                if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                    e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                {
                    Win32ShellService.Launch(item.ExecutablePath, $"\"{files[0]}\"", displayName: item.Name);
                    e.Handled = true;
                }
                else if (e.Data.GetDataPresent("GrouvyaDesktopIcon") &&
                         e.Data.GetData("GrouvyaDesktopIcon") is DesktopIconItem deskItem)
                {
                    Win32ShellService.Launch(item.ExecutablePath, $"\"{deskItem.FullPath}\"", displayName: item.Name);
                    e.Handled = true;
                }
            };

            container.MouseDown += (_, me) =>
            {
                if (me.ChangedButton == MouseButton.Middle && !string.IsNullOrEmpty(item.ExecutablePath))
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

        private static void SetDockIconScale(Border container, double scale, bool animate)
        {
            var (icon, reflection) = GetDockIconImages(container);
            if (icon?.RenderTransform is TransformGroup tg && tg.Children.Count >= 2 &&
                tg.Children[0] is ScaleTransform st && tg.Children[1] is TranslateTransform tt)
            {
                double lift = -(scale - 1.0) * 14;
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
            try
            {
                if (Directory.Exists(item.ExecutablePath))
                {
                    OpenFolderStackPopup(item.Name, item.ExecutablePath, anchor);
                    return;
                }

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
                    var scanned = await Task.Run(() => Win32ShellService.GetOpenWindows(forceRefresh: true, includeIcons: false));
                    var pin = ConfigService.Current.PinnedApps.FirstOrDefault(p =>
                        p.ExecutablePath.Equals(item.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                    var processNames = pin != null
                        ? GetPinnedProcessAliases(pin)
                        : item.Windows.Select(w => w.ProcessName)
                            .Where(n => !string.IsNullOrWhiteSpace(n))
                            .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    string targetProcess = Path.GetFileNameWithoutExtension(item.ExecutablePath);
                    if (!string.IsNullOrWhiteSpace(targetProcess)) processNames.Add(targetProcess);

                    liveWindows = scanned.Where(w =>
                        (!string.IsNullOrWhiteSpace(item.ExecutablePath) &&
                         !item.ExecutablePath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) &&
                         w.ExecutablePath.Equals(item.ExecutablePath, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(w.ProcessName) && processNames.Contains(w.ProcessName)))
                        .ToList();
                }
                item.Windows = liveWindows;
                item.IsActive = liveWindows.Any(w => w.IsActive);

                if (liveWindows.Count == 0)
                {
                    if (anchor is Border b && b.Child is Grid g && g.Children.Count > 0 && g.Children[0] is Image img)
                        UiAnimationHelper.AnimateDockBounce(img);
                    bool staleWindowWasSystemHost = item.ExecutablePath.Contains("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
                    if (item.IsPinned || (!staleWindowWasSystemHost && File.Exists(item.ExecutablePath)))
                        Win32ShellService.Launch(item.ExecutablePath, item.Arguments, displayName: item.Name);
                    else
                        RefreshDock(force: true);
                    return;
                }

                if (liveWindows.Count == 1)
                {
                    var targetWin = liveWindows[0];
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

                _stackFlyout = new QuickFlyoutWindow(panel, 310);
                _stackFlyout.Loaded += (_, _) =>
                {
                    foreach (var (slot, hwnd) in slots)
                    {
                        var tid = DwmThumbnailHelper.AttachThumbnail(_stackFlyout, hwnd, slot);
                        if (tid != IntPtr.Zero) thumbIds.Add(tid);
                    }
                };
                _stackFlyout.Closed += (_, _) =>
                {
                    foreach (var tid in thumbIds) DwmThumbnailHelper.DetachThumbnail(tid);
                };

                var pt = PresentationSource.FromVisual(anchor) != null
                    ? anchor.PointToScreen(new Point(0, 0))
                    : new Point(_screenBounds.Left + (_screenBounds.Width / 2.0), _screenBounds.Bottom - 82 * _scaleY);
                double minStackTop = Math.Max(48, Win32ShellService.EffectiveTopBarHeightDip + 4);
                _stackFlyout.ShowAt((pt.X / _scaleX) - 120, Math.Max(minStackTop, (pt.Y / _scaleY) - 360));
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

        private void OpenFolderStackPopup(string folderName, string folderPath, FrameworkElement anchor)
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
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(folderPath).Take(36))
                {
                    bool isDir = Directory.Exists(entry);
                    string name = isDir ? Path.GetFileName(entry) : Path.GetFileNameWithoutExtension(entry);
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
                    var img = new Image { Source = IconHelper.GetIconForPath(entry, isDir), Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center };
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
                        _stackFlyout?.CloseSafe();
                    };
                    wrap.Children.Add(tile);
                }
            }
            catch { }
            scroll.Content = wrap;
            panel.Children.Add(scroll);

            var openBtn = new Button
            {
                Content = EmptyStateCard.MakeIconText("Open Folder in Explorer", "fm-folder.png", 13),
                Margin = new Thickness(0, 8, 0, 0),
                Padding = new Thickness(8, 6, 8, 6),
                Background = ThemeEngine.AccentBrush,
                Foreground = ThemeEngine.ContrastOnAccentBrush,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            openBtn.Click += (_, _) =>
            {
                Win32ShellService.OpenFolder(folderPath);
                _stackFlyout?.CloseSafe();
            };
            panel.Children.Add(openBtn);

            _stackFlyout = new QuickFlyoutWindow(panel, 310);
            var pt = PresentationSource.FromVisual(anchor) != null
                ? anchor.PointToScreen(new Point(0, 0))
                : new Point(_screenBounds.Left + (_screenBounds.Width / 2.0), _screenBounds.Bottom - 82 * _scaleY);
            double minStackTop = Math.Max(48, Win32ShellService.EffectiveTopBarHeightDip + 4);
            _stackFlyout.ShowAt((pt.X / _scaleX) - 120, Math.Max(minStackTop, (pt.Y / _scaleY) - 340));
        }

        private void ShowDockContextMenu(DockItemViewModel item, FrameworkElement anchor)
        {
            var menu = new ContextMenu();
            var miLaunch = new MenuItem { Header = $"Open {item.Name}", Icon = EmptyStateCard.MakeIcon("fm-run.png") };
            miLaunch.Click += (_, _) => Win32ShellService.Launch(item.ExecutablePath, item.Arguments, displayName: item.Name);
            menu.Items.Add(miLaunch);

            var miAdmin = new MenuItem { Header = "Run as Administrator", Icon = EmptyStateCard.MakeIcon("fm-sudo.png") };
            miAdmin.Click += (_, _) => Win32ShellService.Launch(item.ExecutablePath, item.Arguments, asAdmin: true, displayName: item.Name);
            menu.Items.Add(miAdmin);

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
                miDl.Click += (_, _) => Win32ShellService.OpenFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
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
                int pIdx = pinnedList.FindIndex(p => p.ExecutablePath.Equals(item.ExecutablePath, StringComparison.OrdinalIgnoreCase));
                if (pIdx > 0)
                {
                    var miLeft = new MenuItem { Header = "Move Left", Icon = EmptyStateCard.MakeIcon("fm-arrow-left.png") };
                    miLeft.Click += (_, _) =>
                    {
                        (pinnedList[pIdx - 1], pinnedList[pIdx]) = (pinnedList[pIdx], pinnedList[pIdx - 1]);
                        ConfigService.Save();
                        RefreshDock(true);
                    };
                    menu.Items.Add(miLeft);
                }
                if (pIdx >= 0 && pIdx < pinnedList.Count - 1)
                {
                    var miRight = new MenuItem { Header = "Move Right", Icon = EmptyStateCard.MakeIcon("fm-arrow-right.png") };
                    miRight.Click += (_, _) =>
                    {
                        (pinnedList[pIdx], pinnedList[pIdx + 1]) = (pinnedList[pIdx + 1], pinnedList[pIdx]);
                        ConfigService.Save();
                        RefreshDock(true);
                        PinnedAppsChanged?.Invoke();
                    };
                    menu.Items.Add(miRight);
                }

                var miUnpin = new MenuItem { Header = "Unpin from Dock", Icon = EmptyStateCard.MakeIcon("fm-trash.png") };
                miUnpin.Click += (_, _) => UnpinApp(item.ExecutablePath);
                menu.Items.Add(miUnpin);
            }
            else
            {
                var miPin = new MenuItem { Header = "Pin to Dock", Icon = EmptyStateCard.MakeIcon("fm-pin.png") };
                miPin.Click += (_, _) => PinApp(item.Name, item.ExecutablePath, item.Arguments);
                menu.Items.Add(miPin);
            }

            var miTopBar = new MenuItem { Header = "Pin to TopBar Quick-Launch", Icon = EmptyStateCard.MakeIcon("fm-pin.png") };
            miTopBar.Click += (_, _) =>
            {
                if (!ConfigService.Current.TopBarQuickApps.Any(a => a.ExecutablePath.Equals(item.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                {
                    ConfigService.Current.TopBarQuickApps.Add(new PinnedApp { Name = item.Name, ExecutablePath = item.ExecutablePath, Arguments = item.Arguments });
                    ConfigService.Save();
                    foreach (Window w in Application.Current.Windows)
                        if (w is TopBarWindow tb) tb.RenderTopBarQuickApps();
                }
            };
            menu.Items.Add(miTopBar);

            if (item.Windows.Count > 1)
            {
                var miStack = new MenuItem { Header = "Cascade Stack Windows", Icon = EmptyStateCard.MakeIcon("fm-tile.png") };
                miStack.Click += (_, _) => Win32ShellService.CascadeStackWindows(item.Windows);
                menu.Items.Add(miStack);
            }

            if (item.IsRunning)
            {
                menu.Items.Add(new Separator());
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
                menu.Items.Add(miKill);
            }

            anchor.ContextMenu = menu;
            menu.IsOpen = true;
        }

        #region Drag & Drop onto Dock

        private void ResetDockDropHighlight()
        {
            DockPill.BorderBrush = ThemeEngine.BorderBrush;
            DockPill.BorderThickness = new Thickness(1);
        }

        private void DockPill_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent("GrouvyaDesktopIcon") ||
                e.Data.GetDataPresent("GrouvyaMenuApp") ||
                e.Data.GetDataPresent("GrouvyaDockItem") ||
                e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                DockPill.BorderBrush = ThemeEngine.SuccessBrush;
                DockPill.BorderThickness = new Thickness(2);
                e.Effects = DragDropEffects.Copy | DragDropEffects.Move;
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
                    PinApp(Path.GetFileNameWithoutExtension(f), target, args);
                }
            }
            else if (e.Data.GetDataPresent("GrouvyaDockItem") &&
                     e.Data.GetData("GrouvyaDockItem") is DockItemViewModel dockItem &&
                     !dockItem.IsPinned)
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
