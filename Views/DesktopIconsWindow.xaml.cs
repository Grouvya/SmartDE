using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using GrouvyaDesktop.Models;
using GrouvyaDesktop.Services;
using Path = System.IO.Path;

namespace GrouvyaDesktop.Views
{
    public partial class DesktopIconsWindow : Window
    {
        public event Action<string, string, string>? PinToDockRequested;
        public event Action? ThemesSettingsRequested;
        public event Action<string>? QuickLookRequested;
        public event Action<string>? EmojiFolderIconRequested;
        public event Action? DesktopWallpaperChanged;
        public event Action? RunDialogRequested;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private static readonly IntPtr HWND_BOTTOM = new(1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;

        private Point _dragStart;
        private string _lastClickedPath = "";
        private QuickFlyoutWindow? _stackMenu;
        private int _iconRefreshGeneration;
        private int _iconScanInFlight;

        public DesktopIconsWindow()
        {
            InitializeComponent();
            Closing += (_, e) => { if (!App.IsShuttingDown) e.Cancel = true; };
            SourceInitialized += (_, _) =>
            {
                GpuAccelerationService.AttachWindow(this);
                Win32ShellService.PinToAllWorkspaces(this);
                PositionToWorkArea();
                SendToBottom();
                RefreshIcons();
            };
            Activated += (_, _) => SendToBottom();
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Space && !string.IsNullOrEmpty(_lastClickedPath))
                {
                    QuickLookRequested?.Invoke(_lastClickedPath);
                    e.Handled = true;
                }
                else if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
                {
                    DesktopSearchBar.Background = ThemeEngine.PanelBgBrush;
                    DesktopSearchBar.BorderBrush = ThemeEngine.AccentBrush;
                    TxtDesktopSearch.Foreground = ThemeEngine.TextBrush;
                    TxtDesktopSearch.CaretBrush = ThemeEngine.TextBrush;
                    BtnCloseDesktopSearch.Foreground = ThemeEngine.TextSecondaryBrush;
                    DesktopSearchBar.Visibility = Visibility.Visible;
                    TxtDesktopSearch.Focus();
                    TxtDesktopSearch.SelectAll();
                    e.Handled = true;
                }
            };
            Action themeHandler = ThemeEngine.QueueRefresh(this, () =>
            {
                RefreshIcons();
                ApplyWallpaperThemeTint();
            });
            ThemeEngine.ThemeChanged += themeHandler;
            Action<List<AppEntry>, List<AppEntry>> appsHandler = (_, _) => Dispatcher.BeginInvoke(() =>
            {
                if (!App.IsShuttingDown && ConfigService.Current.ShowDesktopIcons)
                    RefreshIcons();
            });
            AppDiscoveryService.AppsUpdated += appsHandler;
            Action gpuHandler = () => Dispatcher.BeginInvoke(() =>
                GpuAccelerationService.ApplyStaticSurfaceCache(WallpaperImage));
            GpuAccelerationService.SettingsChanged += gpuHandler;
            Closed += (_, _) =>
            {
                _wallpaperRequest++;
                ThemeEngine.ThemeChanged -= themeHandler;
                AppDiscoveryService.AppsUpdated -= appsHandler;
                GpuAccelerationService.SettingsChanged -= gpuHandler;
            };
            StartDesktopWatchers();
            ApplyDesktopWallpaper();
            RefreshIcons();
        }

        private int _wallpaperRequest;

        internal static System.Windows.Media.Imaging.BitmapImage DecodeWallpaper(string src)
        {
            using var file = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.StreamSource = file;
            image.EndInit();
            image.Freeze();
            return image;
        }

        public async void ApplyDesktopWallpaper()
        {
            int request = ++_wallpaperRequest;
            if (_placedScreen != null && GetTargetScreen()?.DeviceName != _placedScreen)
            {
                PositionToWorkArea();
                RefreshIcons();
            }
            string type = ConfigService.Current.DesktopWallpaperType;
            string src = ConfigService.Current.DesktopWallpaperSource;
            bool picture = string.Equals(type, "Picture", StringComparison.OrdinalIgnoreCase);
            bool video = string.Equals(type, "Video", StringComparison.OrdinalIgnoreCase);
            System.Windows.Media.Imaging.BitmapImage? image = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(src))
                {
                    if (picture) image = await System.Threading.Tasks.Task.Run(() => DecodeWallpaper(src));
                    else if (video && !await System.Threading.Tasks.Task.Run(() => File.Exists(src)))
                        throw new FileNotFoundException();
                }
            }
            catch (Exception ex)
            {
                if (request == _wallpaperRequest)
                {
                    AppLog.Write($"Wallpaper load failed: {ex.GetType().Name}");
                    NotificationService.AddToast("Desktop", "Wallpaper Failed", "The selected wallpaper could not be loaded. The previous desktop image was kept.");
                }
                return;
            }
            if (request != _wallpaperRequest || App.IsShuttingDown) return;
            bool isDefaultWallpaper = image != null && SmartDeDefaultWallpaperService.IsBuiltInWallpaper(src);
            _showDefaultWallpaperWatermark = isDefaultWallpaper;
            DefaultWallpaperWatermark.Visibility = isDefaultWallpaper ? Visibility.Visible : Visibility.Collapsed;
            WallpaperThemeTint.Visibility = isDefaultWallpaper ? Visibility.Visible : Visibility.Collapsed;
            ApplyWallpaperThemeTint();

            WallpaperImage.Source = image;
            WallpaperImage.Visibility = image != null ? Visibility.Visible : Visibility.Collapsed;
            try { WallpaperVideo.Stop(); } catch { }
            WallpaperVideo.Source = null;
            WallpaperVideo.Visibility = Visibility.Collapsed;

            if (string.IsNullOrWhiteSpace(src)) return;

            if (image != null)
            {
                GpuAccelerationService.ApplyStaticSurfaceCache(WallpaperImage);
            }
            else if (video)
            {
                try
                {
                    WallpaperVideo.IsMuted = ConfigService.Current.DesktopWallpaperMuted;
                    WallpaperVideo.Source = new Uri(src, UriKind.Absolute);
                    WallpaperVideo.Visibility = Visibility.Visible;
                    WallpaperVideo.Play();
                }
                catch { }
            }
        }

        private bool _showDefaultWallpaperWatermark;

        private void ApplyWallpaperThemeTint()
        {
            if (!_showDefaultWallpaperWatermark) return;

            Color accent = ThemeEngine.AccentBrush.Color;
            Color surface = ThemeEngine.SurfaceBrush.Color;
            var tint = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.15),
                EndPoint = new Point(1, 0.85)
            };
            tint.GradientStops.Add(new GradientStop(Color.FromArgb(52, accent.R, accent.G, accent.B), 0));
            tint.GradientStops.Add(new GradientStop(Color.FromArgb(24, surface.R, surface.G, surface.B), 0.5));
            tint.GradientStops.Add(new GradientStop(Color.FromArgb(46, accent.R, accent.G, accent.B), 1));
            WallpaperThemeTint.Fill = tint;
            DefaultWallpaperWatermark.BorderBrush = new SolidColorBrush(Color.FromArgb(180, accent.R, accent.G, accent.B));
        }

        private void WallpaperVideo_MediaEnded(object sender, RoutedEventArgs e)
        {
            try
            {
                WallpaperVideo.Position = TimeSpan.Zero;
                WallpaperVideo.Play();
            }
            catch { }
        }

        private void WallpaperVideo_MediaFailed(object? sender, ExceptionRoutedEventArgs e)
        {
            try
            {
                WallpaperVideo.Stop();
                WallpaperVideo.Source = null;
                WallpaperVideo.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

        private string? _placedScreen;

        private static System.Windows.Forms.Screen? GetTargetScreen()
            => System.Windows.Forms.Screen.PrimaryScreen;

        public void PositionToWorkArea()
        {
            var targetScreen = GetTargetScreen();
            _placedScreen = targetScreen?.DeviceName;

            var bounds = targetScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            var work = targetScreen?.WorkingArea ?? bounds;
            bool primary = targetScreen?.Primary ?? true;
            double scale = MonitorPlacement.GetScale(bounds);
            int topPx = (int)Math.Round(((primary ? Win32ShellService.EffectiveTopBarHeightDip : 48) + 2) * scale);
            int bottomPx = Math.Max(0, bounds.Bottom - work.Bottom);
            if (primary && !ConfigService.Current.AutoHideDock) bottomPx = Math.Max(bottomPx, (int)Math.Round(82 * scale));
            if (!primary) bottomPx = Math.Max(bottomPx, (int)Math.Round(80 * scale));
            int top = Math.Max(bounds.Top + topPx, work.Top);
            int bottom = Math.Min(work.Bottom, bounds.Bottom - bottomPx);
            MonitorPlacement.Place(this, new System.Drawing.Rectangle(bounds.Left, top, bounds.Width, Math.Max(1, bottom - top)));
        }

        private void SendToBottom()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch { }
        }

        private int _workspaceIndex = 1;

        private Dictionary<string, DesktopIconPos> GetActivePositions()
        {
            if (_workspaceIndex <= 1) return ConfigService.Current.DesktopIconPositions;
            if (!ConfigService.Current.WorkspaceIconPositions.TryGetValue(_workspaceIndex, out var map))
            {
                map = ConfigService.Current.DesktopIconPositions.ToDictionary(
                    kv => kv.Key,
                    kv => new DesktopIconPos { X = kv.Value.X, Y = kv.Value.Y });
                ConfigService.Current.WorkspaceIconPositions[_workspaceIndex] = map;
            }
            return map;
        }

        public void SetWorkspace(int wsIndex)
        {
            _workspaceIndex = Math.Max(1, wsIndex);
            RefreshIcons();
        }

        public void RefreshIcons()
        {
            int generation = System.Threading.Interlocked.Increment(ref _iconRefreshGeneration);
            if (!ConfigService.Current.ShowDesktopIcons)
            {
                DesktopCanvas.Children.Clear();
                return;
            }

            // Desktop, Store and network-drive icon discovery can call into
            // Explorer and touch slow or disconnected paths. Keep that work off
            // the WPF dispatcher and coalesce refresh bursts into one scan.
            if (System.Threading.Interlocked.CompareExchange(ref _iconScanInFlight, 1, 0) != 0) return;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var desktopItems = AppDiscoveryService.GetDesktopItems();
                    if (ConfigService.Current.ShowStoreApps)
                    {
                        var existingNames = new HashSet<string>(desktopItems.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
                        foreach (var storeItem in AppDiscoveryService.GetStoreAppDesktopItems())
                            if (existingNames.Add(storeItem.Name)) desktopItems.Add(storeItem);
                    }

                    var drives = AppDiscoveryService.GetDesktopDrivesAndShares(
                        ConfigService.Current.ShowConnectedDrivesOnDesktop,
                        ConfigService.Current.ShowNetworkDrivesOnDesktop,
                        ConfigService.Current.ShowNetworkSharesOnDesktop);

                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!App.IsShuttingDown && generation == System.Threading.Volatile.Read(ref _iconRefreshGeneration))
                            RenderDesktopItems(desktopItems, drives);
                    }));
                }
                catch (Exception ex)
                {
                    AppLog.Write($"Desktop icon scan failed: {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    System.Threading.Volatile.Write(ref _iconScanInFlight, 0);
                    if (!App.IsShuttingDown && generation != System.Threading.Volatile.Read(ref _iconRefreshGeneration))
                        Dispatcher.BeginInvoke(new Action(RefreshIcons));
                }
            });
        }

        private void RenderDesktopItems(List<DesktopIconItem> desktopItems, List<DesktopIconItem> drives)
        {
            DesktopCanvas.Children.Clear();
            if (!ConfigService.Current.ShowDesktopIcons) return;
            var items = SortDesktopItems(desktopItems, ConfigService.Current.DesktopSortBy);
            const double gridW = 94;
            const double gridH = 98;
            GetWidgetReservedLanes(out double widgetLeftLane, out double widgetRightLane);
            double originX = 18 + widgetLeftLane;
            double safeRight = Math.Max(originX + gridW, Width - 14 - widgetRightLane);
            int driveColumns = 0;
            if (drives.Count > 0)
            {
                double previewMaxHeight = Height > 200 ? Height - 96 : 750;
                int rowsPerColumn = Math.Max(1, (int)Math.Floor((previewMaxHeight - 16) / gridH) + 1);
                driveColumns = (int)Math.Ceiling(drives.Count / (double)rowsPerColumn);
            }
            double iconRight = Math.Max(originX + gridW, safeRight - driveColumns * gridW);
            double maxIconX = Math.Max(originX, iconRight - gridW);
            const double originY = 16;
            double maxHeight = Height > 200 ? Height - 96 : 750;

            // 19.9.0 (item E): desktop fences render UNDER the free icons
            // (added to the canvas first) and their member icons are
            // partitioned out of the free flow.
            // 19.9.1: the 19.9.0 build skipped fences entirely in Smart
            // Category Stacks mode — CreateNewFence wrote the fence to
            // config and refreshed, but this block never ran, so on a
            // Stacks desktop creating a fence was a silent no-op (Nia's
            // bug report). Fences now render in BOTH modes: members are
            // partitioned out of the stack groups exactly as they were
            // partitioned out of the free flow, and the fence elements
            // (move/resize/rename/drag in/out) work the same — in
            // Stacks mode icons join a fence from the stack menu's
            // right-click "Add to Fence" instead of a tile drag.
            if (ConfigService.Current.DesktopFences.Count > 0)
            {
                var validPaths = new HashSet<string>(items.Select(i => i.FullPath), StringComparer.OrdinalIgnoreCase);
                bool desktopAccessible = Directory.Exists(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
                bool pruned = false;
                foreach (var f in ConfigService.Current.DesktopFences)
                {
                    double oldX = f.X;
                    double oldY = f.Y;
                    double oldWidth = f.Width;
                    double maxFenceWidth = Math.Max(188, safeRight - originX - 12);
                    f.Width = double.IsFinite(f.Width) ? Math.Clamp(f.Width, 188, maxFenceWidth) : Math.Min(340, maxFenceWidth);
                    f.X = Math.Clamp(f.X, originX, Math.Max(originX, safeRight - f.Width - 12));
                    double maxFenceY = Math.Max(0, (Height > 200 ? Height : 750) - 80);
                    f.Y = double.IsFinite(f.Y) ? Math.Clamp(f.Y, 0, maxFenceY) : 56;
                    double oldHeight = f.Height;
                    double maxFenceHeight = Math.Max(150, (Height > 200 ? Height : 750) - f.Y);
                    f.Height = double.IsFinite(f.Height) ? Math.Clamp(f.Height, 150, maxFenceHeight) : 230;
                    pruned |= Math.Abs(oldX - f.X) > 0.1;
                    pruned |= Math.Abs(oldY - f.Y) > 0.1;
                    pruned |= Math.Abs(oldWidth - f.Width) > 0.1;
                    pruned |= Math.Abs(oldHeight - f.Height) > 0.1;
                    // Never wipe Store/virtual/temporarily-unmounted fence members; only prune real desktop files that no longer exist.
                    if (desktopAccessible)
                    {
                        int before = f.IconPaths.Count;
                        f.IconPaths.RemoveAll(p =>
                            !validPaths.Contains(p) &&
                            Path.IsPathRooted(p) &&
                            !p.StartsWith(@"\\", StringComparison.Ordinal) &&
                            !File.Exists(p) && !Directory.Exists(p));
                        pruned |= f.IconPaths.Count != before;
                    }
                }
                if (pruned) ConfigService.Save();

                var fencedPaths = new HashSet<string>(
                    ConfigService.Current.DesktopFences.SelectMany(f => f.IconPaths),
                    StringComparer.OrdinalIgnoreCase);
                foreach (var fence in ConfigService.Current.DesktopFences)
                {
                    var memberItems = fence.IconPaths
                        .Select(p => items.FirstOrDefault(i => i.FullPath.Equals(p, StringComparison.OrdinalIgnoreCase)))
                        .Where(i => i != null)
                        .Cast<DesktopIconItem>()
                        .ToList();
                    var fenceEl = CreateFenceElement(fence, memberItems);
                    Canvas.SetLeft(fenceEl, fence.X);
                    Canvas.SetTop(fenceEl, fence.Y);
                    DesktopCanvas.Children.Add(fenceEl);
                }
                items = items.Where(i => !fencedPaths.Contains(i.FullPath)).ToList();
            }

            double colX = originX;
            double rowY = originY;

            if (ConfigService.Current.UseSmartDesktopCategories)
            {
                var groups = items
                    .GroupBy(i => string.IsNullOrWhiteSpace(i.Category) ? "Files" : i.Category)
                    .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

                foreach (var grp in groups)
                {
                    var stackTile = CreateSmartStackTile(grp.Key, grp.ToList());
                    Canvas.SetLeft(stackTile, Math.Min(colX, maxIconX));
                    Canvas.SetTop(stackTile, rowY);
                    DesktopCanvas.Children.Add(stackTile);

                    rowY += gridH;
                    if (rowY > maxHeight)
                    {
                        rowY = originY;
                        colX += gridW;
                    }
                }
            }
            else
            {
                var occupied = new List<Point>();
                var placed = new HashSet<DesktopIconItem>();
                bool Taken(double x, double y) => occupied.Any(p => Math.Abs(p.X - x) < gridW * 0.6 && Math.Abs(p.Y - y) < gridH * 0.6);
                void Advance()
                {
                    rowY += gridH;
                    if (rowY > maxHeight)
                    {
                        rowY = originY;
                        colX += gridW;
                    }
                }
                // Claim saved positions first so auto-placed icons flow around them.
                foreach (var item in items)
                {
                    if (!GetActivePositions().TryGetValue(item.FullPath, out var saved) || saved == null) continue;
                    bool snap = ConfigService.Current.SnapDesktopToGrid;
                    double x = Math.Clamp(snap ? SnapX(saved.X, originX, gridW) : saved.X, originX, maxIconX);
                    double y = snap ? SnapY(saved.Y, originY, gridH) : saved.Y;
                    if (Height > 200 && y > Height - 40) continue;
                    if (snap && Taken(x, y)) continue;
                    item.X = x;
                    item.Y = y;
                    if (Math.Abs(item.X - saved.X) > 0.1) saved.X = item.X;
                    occupied.Add(new Point(x, y));
                    placed.Add(item);
                }
                foreach (var item in items)
                {
                    if (!placed.Contains(item))
                    {
                        while (Taken(colX, rowY)) Advance();
                        item.X = colX;
                        item.Y = rowY;
                        occupied.Add(new Point(colX, rowY));
                        Advance();
                    }

                    var tile = CreateDesktopTile(item);
                    Canvas.SetLeft(tile, item.X);
                    Canvas.SetTop(tile, item.Y);
                    DesktopCanvas.Children.Add(tile);
                }
            }

            // Render Connected Drives, Network Drives, and Network Shares on the RIGHT side
            if (drives.Count > 0)
            {
                double canvasW = Width > 300 ? Width : 1600;
                double rightX = safeRight - gridW;
                double rightY = originY;

                foreach (var d in drives)
                {
                    d.X = rightX;
                    d.Y = rightY;
                    rightY += gridH;
                    if (rightY > maxHeight)
                    {
                        rightY = originY;
                        rightX -= gridW;
                    }

                    var tile = CreateDesktopTile(d);
                    Canvas.SetLeft(tile, d.X);
                    Canvas.SetTop(tile, d.Y);
                    DesktopCanvas.Children.Add(tile);
                }
            }
        }

        private void GetWidgetReservedLanes(out double left, out double right)
        {
            left = 0;
            right = 0;
            if (!ConfigService.Current.ShowDesktopWidgets || !ConfigService.Current.WidgetsIconPhobic) return;
            double reserve = Math.Min(Math.Max(292, ConfigService.Current.WidgetsPanelWidth + 24), Math.Max(292, Width - 250));
            if (ConfigService.Current.WidgetsPanelDockSide.Equals("Left", StringComparison.OrdinalIgnoreCase)) left = reserve;
            else if (ConfigService.Current.WidgetsPanelDockSide.Equals("Right", StringComparison.OrdinalIgnoreCase)) right = reserve;
        }

        private double SafeDesktopLeftX()
        {
            GetWidgetReservedLanes(out double left, out _);
            return 18 + left;
        }

        private double SafeDesktopRightX()
        {
            GetWidgetReservedLanes(out _, out double right);
            double width = DesktopCanvas.ActualWidth > 200 ? DesktopCanvas.ActualWidth : Width;
            return Math.Max(SafeDesktopLeftX() + 94, width - 14 - right);
        }

        private double ClampDesktopIconX(double x)
        {
            double minX = SafeDesktopLeftX();
            double maxX = Math.Max(minX, SafeDesktopRightX() - 94);
            return Math.Clamp(x, minX, maxX);
        }

        private double ClampFenceX(double x, double fenceWidth)
        {
            double minX = SafeDesktopLeftX();
            double maxX = Math.Max(minX, SafeDesktopRightX() - fenceWidth - 12);
            return Math.Clamp(x, minX, maxX);
        }

        private double ClampFenceY(double y)
        {
            double maxY = Math.Max(0, (Height > 200 ? Height : 750) - 80);
            return Math.Clamp(y, 0, maxY);
        }

        private static double SnapX(double x, double originX, double gridW)
            => Math.Max(originX, originX + Math.Round((x - originX) / gridW) * gridW);

        private static double SnapY(double y, double originY, double gridH)
            => Math.Max(originY, originY + Math.Round((y - originY) / gridH) * gridH);

        private static List<DesktopIconItem> SortDesktopItems(List<DesktopIconItem> items, string sortBy)
        {
            return sortBy switch
            {
                "Type" => items.OrderByDescending(i => i.IsDirectory)
                               .ThenBy(i => i.Extension, StringComparer.OrdinalIgnoreCase)
                               .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                "Size" => items.OrderByDescending(i => i.SizeBytes)
                               .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                "LastUsed" => items.OrderByDescending(i => i.LastUsed)
                                   .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                "CreationDate" => items.OrderByDescending(i => i.CreationDate)
                                       .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                _ => items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList()
            };
        }

        private void ApplySort(string sortBy)
        {
            ConfigService.Current.DesktopSortBy = sortBy;
            GetActivePositions().Clear();
            ConfigService.Save();
            RefreshIcons();
        }

        private void AlignAllToGrid()
        {
            ConfigService.Current.SnapDesktopToGrid = true;
            GetActivePositions().Clear();
            ConfigService.Save();
            RefreshIcons();
        }

        private static readonly System.Windows.Media.Effects.DropShadowEffect IconTextShadow = CreateFrozenShadow();

        private static System.Windows.Media.Effects.DropShadowEffect CreateFrozenShadow()
        {
            var e = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 4,
                ShadowDepth = 1,
                Opacity = 0.9
            };
            e.Freeze();
            return e;
        }

        private Border CreateSmartStackTile(string category, List<DesktopIconItem> groupItems)
        {
            var card = new Border
            {
                Width = 86,
                // Fixed height (fits the 98px grid cell): the label can no longer
                // grow the tile and overlap the tile below it.
                Height = 92,
                Padding = new Thickness(6),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 12),
                Background = ThemeEngine.GlassTileBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = $"{category} ({groupItems.Count} items)\nClick to open stack menu"
            };

            var stack = new StackPanel();
            var previewHost = new Grid
            {
                Width = 52,
                Height = 44,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            var miniGrid = new System.Windows.Controls.Primitives.UniformGrid
            {
                Columns = 2,
                Rows = 2,
                Width = 40,
                Height = 40,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            foreach (var gi in groupItems.Take(4))
            {
                var miniImg = new Image { Source = IconTintHelper.Tint(gi.Icon), Width = 17, Height = 17, Margin = new Thickness(1) };
                RenderOptions.SetBitmapScalingMode(miniImg, BitmapScalingMode.HighQuality);
                miniGrid.Children.Add(miniImg);
            }
            previewHost.Children.Add(miniGrid);

            var countBadge = new Border
            {
                MinWidth = 17,
                Height = 17,
                CornerRadius = new CornerRadius(8.5),
                Background = ThemeEngine.AccentBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4, 0, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = groupItems.Count.ToString(),
                    FontSize = 11.875,
                    FontWeight = FontWeights.Bold,
                    Foreground = ThemeEngine.ContrastOnAccentBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            previewHost.Children.Add(countBadge);

            var lbl = new TextBlock
            {
                Text = category,
                Foreground = Brushes.White,
                FontSize = 13.75,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                // Deterministic two lines max (2 × 14px), then ellipsis — the full
                // category name is always on the tile tooltip.
                LineHeight = 17.5,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                MaxHeight = 28,
                Margin = new Thickness(0, 4, 0, 0),
                Effect = IconTextShadow
            };

            stack.Children.Add(previewHost);
            stack.Children.Add(lbl);
            card.Child = stack;
            card.Tag = string.Join(" ", groupItems.Select(i => i.Name));

            card.MouseEnter += (_, _) =>
            {
                card.Background = ThemeEngine.SurfaceHoverBrush;
                card.BorderBrush = ThemeEngine.AccentBrush;
            };
            card.MouseLeave += (_, _) =>
            {
                card.Background = ThemeEngine.GlassTileBrush;
                card.BorderBrush = ThemeEngine.BorderBrush;
            };
            card.MouseLeftButtonUp += (_, _) => OpenSmartStackMenu(category, groupItems, card);

            return card;
        }

        private void OpenSmartStackMenu(string category, List<DesktopIconItem> groupItems, FrameworkElement anchor)
        {
            _stackMenu?.CloseSafe();
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = $"{category} ({groupItems.Count})",
                FontSize = 16.875,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var scroll = new ScrollViewer { MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var list = new StackPanel();
            foreach (var item in groupItems)
            {
                var row = new Border
                {
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(0, 2, 0, 2),
                    CornerRadius = new CornerRadius(8),
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = "Click to open • Drag onto Dock to pin"
                };

                var sp = new StackPanel { Orientation = Orientation.Horizontal, IsHitTestVisible = false };
                if (item.Icon != null)
                {
                    var img = new Image { Source = IconTintHelper.Tint(item.Icon), Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    sp.Children.Add(img);
                }
                sp.Children.Add(new TextBlock
                {
                    Text = item.Name,
                    Foreground = ThemeEngine.TextBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 220
                });
                row.Child = sp;

                Point start = default;
                bool dragged = false;
                row.MouseEnter += (_, _) => row.Background = ThemeEngine.SurfaceHoverBrush;
                row.MouseLeave += (_, _) => row.Background = ThemeEngine.SurfaceBrush;
                row.MouseLeftButtonDown += (_, e) => { dragged = false; start = e.GetPosition(row); };
                row.MouseMove += (_, e) =>
                {
                    if (e.LeftButton == MouseButtonState.Pressed && !dragged)
                    {
                        var pos = e.GetPosition(row);
                        if (Math.Abs(pos.X - start.X) > 6 || Math.Abs(pos.Y - start.Y) > 6)
                        {
                            dragged = true;
                            var data = new DataObject();
                            data.SetData("GrouvyaDesktopIcon", item);
                            // 19.9.2: logged like the tile drag (same
                            // format; Copy only — the fence accepts it
                            // since 19.9.1).
                            AppLog.Write($"Drag: '{item.Name}' drag started from a stack row (format GrouvyaDesktopIcon, effect Copy).");
                            var rowResult = DragDrop.DoDragDrop(row, data, DragDropEffects.Copy);
                            AppLog.Write($"Drag: '{item.Name}' stack-row drag ended with effect {rowResult}.");
                        }
                    }
                };
                row.MouseLeftButtonUp += (_, _) =>
                {
                    if (!dragged)
                    {
                        OpenDesktopItemNative(item);
                        _stackMenu?.CloseSafe();
                    }
                };
                row.MouseRightButtonUp += (_, args) =>
                {
                    args.Handled = true;
                    if (!item.FullPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                    {
                        var clickPt = NativeShellContextMenuService.GetCurrentCursorPos();
                        _stackMenu?.CloseSafe();
                        Dispatcher.BeginInvoke(() =>
                        {
                            var extras = BuildSmartDeItemNativeExtras(item, fromStackMenu: true);
                            if (NativeShellContextMenuService.ShowForItems(this, new[] { item.FullPath }, extras, clickPt,
                                new NativeMenuHost { OnRename = !item.IsDriveOrShare && Path.IsPathRooted(item.FullPath) ? () => PromptRenameDesktopItem(item) : null }))
                            {
                                RefreshIcons();
                                return;
                            }
                            var fallbackMenu = BuildDesktopItemContextMenu(item, fromStackMenu: false);
                            fallbackMenu.IsOpen = true;
                        });
                        return;
                    }
                    var rowMenu = BuildDesktopItemContextMenu(item, fromStackMenu: true);
                    if (_stackMenu != null)
                    {
                        var flyout = _stackMenu;
                        flyout.SuppressCloseOnDeactivate = true;
                        rowMenu.Closed += (_, _) => flyout.SuppressCloseOnDeactivate = false;
                    }
                    row.ContextMenu = rowMenu;
                    rowMenu.PlacementTarget = row;
                    rowMenu.IsOpen = true;
                };
                list.Children.Add(row);
            }
            scroll.Content = list;
            panel.Children.Add(scroll);

            _stackMenu = new QuickFlyoutWindow(panel, 300);
            var source = PresentationSource.FromVisual(this);
            double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            var pt = PresentationSource.FromVisual(anchor) != null
                ? anchor.PointToScreen(new Point(0, 0))
                : new Point(Left * scaleX + 120, Top * scaleY + 120);
            _stackMenu.ShowAt((pt.X / scaleX) + 92, pt.Y / scaleY);
        }

        private static bool TryGetDriveUsage(string path, out double usedFraction, out string caption)
        {
            usedFraction = 0;
            caption = "";
            try
            {
                string? root = Path.GetPathRoot(path);
                if (string.IsNullOrEmpty(root)) return false;
                var di = new DriveInfo(root);
                if (!di.IsReady || di.TotalSize <= 0) return false;
                usedFraction = 1.0 - (double)di.AvailableFreeSpace / di.TotalSize;
                string label = string.IsNullOrWhiteSpace(di.VolumeLabel) ? root.TrimEnd('\\') : $"{di.VolumeLabel} ({root.TrimEnd('\\')})";
                caption = $"{label} — {FormatBytes(di.AvailableFreeSpace)} free of {FormatBytes(di.TotalSize)}";
                return true;
            }
            catch { return false; }
        }

        private static string FormatBytes(long bytes)
            => bytes >= (1L << 30) ? $"{bytes / (double)(1L << 30):F1} GB" : $"{bytes / (double)(1L << 20):F0} MB";

        private Border CreateDesktopTile(DesktopIconItem item)
        {
            bool isDrive = item.IsDriveOrShare;
            var card = new Border
            {
                Width = 84,
                // Fixed heights keep every grid row aligned (cell is 98px).
                Height = isDrive ? 96 : 92,
                Padding = new Thickness(6),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                Background = isDrive ? ThemeEngine.GlassTileBrush : Brushes.Transparent,
                BorderBrush = isDrive ? ThemeEngine.BorderBrush : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Tag = item,
                ToolTip = item.Name
            };

            var stack = new StackPanel();
            var img = new Image
            {
                // 19.9.0 (item D): the shared icon tint covers desktop
                // icons too — including inside fences, which reuse this
                // same tile builder.
                Source = IconTintHelper.Tint(item.Icon),
                Width = isDrive ? 36 : 40,
                Height = isDrive ? 36 : 40,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            var lbl = new TextBlock
            {
                Text = item.Name,
                Foreground = Brushes.White,
                FontSize = 14.375,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 18.75,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                MaxHeight = 30,
                Effect = IconTextShadow
            };

            var lblPill = new Border
            {
                Background = ThemeEngine.ScrimBrush,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(5, 2, 5, 2),
                Margin = new Thickness(0, 4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = lbl
            };

            stack.Children.Add(img);
            stack.Children.Add(lblPill);

            // Drives get the glass tile treatment plus a capacity bar (used/total).
            if (isDrive && TryGetDriveUsage(item.FullPath, out double usedFrac, out string capTip))
            {
                var fill = new Border
                {
                    Width = Math.Max(2, 56 * usedFrac),
                    Height = 5,
                    CornerRadius = new CornerRadius(2.5),
                    Background = usedFrac > 0.9 ? ThemeEngine.DangerBrush : ThemeEngine.AccentBrush,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                var track = new Border
                {
                    Width = 56,
                    Height = 5,
                    CornerRadius = new CornerRadius(2.5),
                    Background = ThemeEngine.ScrimBrush,
                    Margin = new Thickness(0, 4, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = fill
                };
                stack.Children.Add(track);
                card.ToolTip = capTip;
            }
            card.Child = stack;

            card.MouseEnter += (_, _) =>
            {
                card.Background = ThemeEngine.SurfaceHoverBrush;
                card.BorderBrush = ThemeEngine.BorderBrush;
            };
            card.MouseLeave += (_, _) =>
            {
                card.Background = isDrive ? ThemeEngine.GlassTileBrush : Brushes.Transparent;
                card.BorderBrush = isDrive ? ThemeEngine.BorderBrush : Brushes.Transparent;
            };

            // 19.9.2: per-press drag state for this tile. dragActive is
            // the re-entrancy guard (MouseMove keeps firing after a
            // cancelled drag while the button is still down — without
            // it DoDragDrop restarted instantly); lockNotified makes
            // the locked-fence refusal audible exactly once per press
            // instead of silent (19.9.1 only made fence CREATION
            // audible — a locked drag looked exactly like broken
            // dragging, which is what Nia reported).
            bool dragActive = false;
            bool lockNotified = false;
            bool pressed = false;
            card.MouseLeftButtonUp += (_, _) => pressed = false;
            card.MouseLeftButtonDown += (_, e) =>
            {
                pressed = true;
                card.BorderBrush = ThemeEngine.AccentBrush;
                _dragStart = e.GetPosition(DesktopCanvas);
                dragActive = false;
                lockNotified = false;
                _lastClickedPath = item.FullPath;
                if (Application.Current is App app) app.FollowQuickLookSelection(item.FullPath);
                // 19.9.2: double-click detection via ClickCount, not
                // the old manual 450 ms timer. The timer LAUNCHED the
                // app when the user pressed-and-dragged within 450 ms
                // of a previous click on the same tile — the app
                // opened in the middle of the drag gesture, which
                // reads as "dragging is broken". ClickCount==2 is a
                // genuine double-click; a press-drag after a single
                // click is ClickCount==1 and now just drags.
                if (e.ClickCount == 2)
                {
                    OpenDesktopItemNative(item);
                    _lastClickedPath = "";
                }
            };

            card.MouseMove += (_, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed) pressed = false;
                if (pressed && !dragActive)
                {
                    // 19.9.0 (item E): while fences are locked, a fenced
                    // icon cannot be dragged out (or anywhere).
                    // 19.9.2: the refusal is logged + toasted once per
                    // press — never a silent no-op again.
                    if (ConfigService.Current.FencesLocked && GetFenceForPath(item.FullPath) != null)
                    {
                        if (!lockNotified)
                        {
                            lockNotified = true;
                            AppLog.Write($"Drag: '{item.Name}' drag refused — fences are LOCKED.");
                            NotificationService.AddToast("Fences", "Fences are locked",
                                "Unlock fences (Settings → Desktop & Dock, or the desktop menu) to move icons in or out of fences.");
                        }
                        return;
                    }
                    var pos = e.GetPosition(DesktopCanvas);
                    if (Math.Abs(pos.X - _dragStart.X) > 10 || Math.Abs(pos.Y - _dragStart.Y) > 10)
                    {
                        dragActive = true;
                        pressed = false;
                        var data = new DataObject();
                        data.SetData("GrouvyaDesktopIcon", item);
                        var owner = GetFenceForPath(item.FullPath);
                        AppLog.Write($"Drag: '{item.Name}' drag started from {(owner != null ? $"fence '{owner.Title}'" : "the desktop")} (format GrouvyaDesktopIcon, effects Copy|Move).");
                        var result = DragDrop.DoDragDrop(card, data, DragDropEffects.Copy | DragDropEffects.Move);
                        AppLog.Write($"Drag: '{item.Name}' drag ended with effect {result}.");
                    }
                }
            };

            card.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (!item.FullPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                {
                    var clickPt = NativeShellContextMenuService.GetCurrentCursorPos();
                    Dispatcher.BeginInvoke(() =>
                    {
                        var extras = BuildSmartDeItemNativeExtras(item, fromStackMenu: false);
                        if (NativeShellContextMenuService.ShowForItems(this, new[] { item.FullPath }, extras, clickPt,
                                new NativeMenuHost { OnRename = !item.IsDriveOrShare && Path.IsPathRooted(item.FullPath) ? () => PromptRenameDesktopItem(item) : null }))
                        {
                            RefreshIcons();
                            return;
                        }
                        var fallback = BuildDesktopItemContextMenu(item, fromStackMenu: false);
                        card.ContextMenu = fallback;
                        fallback.PlacementTarget = card;
                        fallback.IsOpen = true;
                    });
                    return;
                }

                var menu = BuildDesktopItemContextMenu(item, fromStackMenu: false);
                card.ContextMenu = menu;
                menu.PlacementTarget = card;
                menu.IsOpen = true;
            };

            return card;
        }

        private void OpenDesktopItemNative(DesktopIconItem item)
        {
            if (Directory.Exists(item.FullPath) && ConfigService.Current.ReplaceWindowsExplorer)
            {
                Win32ShellService.OpenFolder(item.FullPath);
                return;
            }
            NativeShellContextMenuService.InvokeDefaultVerb(this, item.FullPath, item.Name);
        }

        private ContextMenu BuildDesktopItemContextMenu(DesktopIconItem item, bool fromStackMenu)
        {
            static MenuItem Mk(string header, Action action, string? iconFile = null)
            {
                var mi = new MenuItem { Header = header };
                if (!string.IsNullOrEmpty(iconFile))
                    mi.Icon = EmptyStateCard.MakeIcon(iconFile);
                mi.Click += (_, _) => action();
                return mi;
            }

            void CloseStackIfNeeded() { if (fromStackMenu) _stackMenu?.CloseSafe(); }

            var menu = new ContextMenu();
            bool isShellItem = item.FullPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
            bool isDir = !isShellItem && Directory.Exists(item.FullPath);
            bool isFile = !isShellItem && !isDir && File.Exists(item.FullPath);

            menu.Items.Add(Mk("Open", () => { CloseStackIfNeeded(); OpenDesktopItemNative(item); }, "fm-run.png"));

            if (isDir)
            {
                menu.Items.Add(Mk("Open in Smart DE Files", () => { CloseStackIfNeeded(); Win32ShellService.OpenFolder(item.FullPath, forceBuiltIn: true); }, "fm-folder.png"));
                menu.Items.Add(Mk("Open in Terminal", () =>
                {
                    CloseStackIfNeeded();
                    try { using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("wt.exe", $"-d \"{item.FullPath}\"") { UseShellExecute = true }); }
                    catch { Win32ShellService.Launch("powershell.exe", $"-NoExit -Command \"Set-Location -LiteralPath '{item.FullPath.Replace("'", "''")}'\""); }
                }, "fm-terminal.png"));
                if (ConfigService.Current.EnableWslDesktopIntegration)
                {
                    menu.Items.Add(Mk("Open in WSL Terminal", () => { CloseStackIfNeeded(); WslService.LaunchWslTerminalInFolder(item.FullPath); }, "fm-wsl.png"));
                    menu.Items.Add(Mk("Link Folder into WSL (~)", async () =>
                    {
                        CloseStackIfNeeded();
                        try
                        {
                            var (ok, msg) = await System.Threading.Tasks.Task.Run(() =>
                            {
                                var distros = WslService.GetDistros().Where(d => !d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)).ToList();
                                string? target = distros.FirstOrDefault(d => d.IsDefault)?.Name ?? distros.FirstOrDefault()?.Name;
                                if (string.IsNullOrWhiteSpace(target)) return (false, "No WSL distro found.");
                                return WslService.CreateWslSymlink(target, item.FullPath);
                            });
                            NotificationService.AddToast("WSL Symlink", ok ? "Folder Linked" : "Link Failed", msg);
                        }
                        catch (Exception ex)
                        {
                            NotificationService.AddToast("WSL Symlink", "Link Failed", ex.Message);
                        }
                    }, "fm-wsl.png"));
                }
                menu.Items.Add(Mk("Set Emoji Folder Icon...", () => { CloseStackIfNeeded(); EmojiFolderIconRequested?.Invoke(item.FullPath); }, "fm-star.png"));
            }
            else if (isFile)
            {
                menu.Items.Add(Mk("Open With...", () =>
                {
                    CloseStackIfNeeded();
                    try { using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL \"{item.FullPath}\"") { UseShellExecute = true }); }
                    catch { }
                }, "fm-app.png"));
                menu.Items.Add(Mk("Run as Administrator", () => { CloseStackIfNeeded(); Win32ShellService.Launch(item.FullPath, asAdmin: true, displayName: item.Name); }, "fm-sudo.png"));
                menu.Items.Add(Mk("Edit in Notepad", () => { CloseStackIfNeeded(); Win32ShellService.Launch("notepad.exe", $"\"{item.FullPath}\""); }, "fm-rename.png"));

                if (ConfigService.Current.EnableWslDesktopIntegration)
                {
                    var wslOpenMenu = new MenuItem { Header = "Open in WSL Linux App", Icon = EmptyStateCard.MakeIcon("fm-wsl.png") };
                    wslOpenMenu.Items.Add(new MenuItem { Header = "Loading WSL apps...", IsEnabled = false });
                    bool wslAppsLoaded = false;
                    wslOpenMenu.SubmenuOpened += async (_, _) =>
                    {
                        if (wslAppsLoaded) return;
                        wslAppsLoaded = true;
                        try
                        {
                            var wslApps = await System.Threading.Tasks.Task.Run(() =>
                                WslService.GetAllWslApps().Where(a => !a.IsTerminal).Take(12).ToList());
                            wslOpenMenu.Items.Clear();
                            if (wslApps.Count == 0)
                            {
                                wslOpenMenu.Items.Add(new MenuItem { Header = "(No WSL GUI apps found)", IsEnabled = false });
                            }
                            else
                            {
                                foreach (var wa in wslApps)
                                {
                                    var captured = wa;
                                    wslOpenMenu.Items.Add(Mk($"{captured.Name} ({captured.Distro})", () =>
                                    {
                                        CloseStackIfNeeded();
                                        var (_, wslFile) = WslService.WindowsPathToWsl(item.FullPath);
                                        WslService.LaunchWslApp(captured.Distro, $"{captured.Exec} \"{wslFile}\"", isTerminal: false);
                                    }, "fm-wsl.png"));
                                }
                            }
                        }
                        catch
                        {
                            wslOpenMenu.Items.Clear();
                            wslOpenMenu.Items.Add(new MenuItem { Header = "(Failed to load WSL apps)", IsEnabled = false });
                        }
                    };
                    menu.Items.Add(wslOpenMenu);
                }

                bool isEncrypted = item.FullPath.EndsWith(".sde", StringComparison.OrdinalIgnoreCase);
                menu.Items.Add(Mk(isEncrypted ? "Decrypt .sde File..." : "Encrypt File (AES-256)...", () =>
                {
                    CloseStackIfNeeded();
                    PromptFileCrypto(item.FullPath, decrypt: isEncrypted);
                }, "fm-lock.png"));
            }

            if (!isShellItem)
            {
                menu.Items.Add(Mk("Quick Look (Space)", () => { CloseStackIfNeeded(); QuickLookRequested?.Invoke(item.FullPath); }, "fm-quicklook.png"));
                menu.Items.Add(Mk("Open in VS Code", () =>
                {
                    CloseStackIfNeeded();
                    try { using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("code", $"\"{item.FullPath}\"") { UseShellExecute = true }); }
                    catch (Exception ex) { NotificationService.AddToast("VS Code", "Launch Failed", ex.Message); }
                }, "fm-code.png"));
            }

            menu.Items.Add(new Separator());
            menu.Items.Add(Mk("Pin to Dock", () => { CloseStackIfNeeded(); PinToDockRequested?.Invoke(item.Name, item.TargetPath, item.Arguments); }, "fm-pin.png"));

            if (!isShellItem && !item.IsDriveOrShare)
            {
                bool isPinnedQa = ConfigService.Current.FileManagerBookmarks.Any(b => string.Equals(b, item.FullPath, StringComparison.OrdinalIgnoreCase));
                menu.Items.Add(Mk(isPinnedQa ? "Unpin from Quick Access" : "Pin to Quick Access", () =>
                {
                    CloseStackIfNeeded();
                    if (isPinnedQa) ConfigService.Current.FileManagerBookmarks.RemoveAll(b => string.Equals(b, item.FullPath, StringComparison.OrdinalIgnoreCase));
                    else ConfigService.Current.FileManagerBookmarks.Add(item.FullPath);
                    ConfigService.Save();
                    NotificationService.AddToast("Quick Access", isPinnedQa ? "Unpinned" : "Pinned", item.Name);
                }, "fm-pin.png"));

                if (ConfigService.Current.DesktopFences.Count > 0)
                {
                    var miAddFence = new MenuItem { Header = "Add to Fence", Icon = EmptyStateCard.MakeIcon("fm-grid.png"), IsEnabled = !ConfigService.Current.FencesLocked };
                    foreach (var f in ConfigService.Current.DesktopFences)
                    {
                        var capturedFence = f;
                        miAddFence.Items.Add(Mk(f.Title, () => { AddIconToFence(capturedFence, item.FullPath); CloseStackIfNeeded(); }, "fm-plus.png"));
                    }
                    menu.Items.Add(miAddFence);
                }
            }

            if (!isShellItem && !item.IsDriveOrShare && (isDir || isFile))
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(Mk("Cut", () => { SetDesktopClipboardFiles(new[] { item.FullPath }, cut: true); CloseStackIfNeeded(); }, "fm-cut.png"));
                menu.Items.Add(Mk("Copy", () => { SetDesktopClipboardFiles(new[] { item.FullPath }, cut: false); CloseStackIfNeeded(); }, "fm-copy.png"));
                menu.Items.Add(Mk("Copy as Path", () =>
                {
                    if (ClipboardService.CopyToClipboard($"\"{item.FullPath}\""))
                        NotificationService.AddToast("Desktop", "Path Copied", item.FullPath);
                    else
                        NotificationService.AddToast("Desktop", "Copy Failed", "The clipboard is in use by another app. Try again.");
                    CloseStackIfNeeded();
                }, "fm-copy.png"));

                if (isFile)
                {
                    menu.Items.Add(Mk("Compute SHA-256 Hash", () =>
                    {
                        CloseStackIfNeeded();
                        string p = item.FullPath;
                        _ = System.Threading.Tasks.Task.Run(() =>
                        {
                            try
                            {
                                using var fs = File.OpenRead(p);
                                string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs)).ToLowerInvariant();
                                Dispatcher.BeginInvoke(() =>
                                {
                                    if (ClipboardService.CopyToClipboard(hash))
                                        NotificationService.AddToast("SHA-256 Copied", Path.GetFileName(p), hash[..Math.Min(16, hash.Length)] + "…");
                                    else
                                        NotificationService.AddToast("SHA-256", "Copy Failed", "The clipboard is in use by another app. Try again.");
                                });
                            }
                            catch (Exception ex)
                            {
                                Dispatcher.BeginInvoke(() => NotificationService.AddToast("SHA-256 Failed", Path.GetFileName(p), ex.Message));
                            }
                        });
                    }, "fm-hash.png"));
                }

                bool isZip = isFile && item.FullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
                menu.Items.Add(Mk(isZip ? "Extract Here" : "Compress to ZIP", () =>
                {
                    CloseStackIfNeeded();
                    string src = item.FullPath;
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            string parent = Path.GetDirectoryName(src) ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                            if (isZip)
                            {
                                string destDir = GetUniqueDesktopDestinationPath(parent, Path.GetFileNameWithoutExtension(src));
                                var (entries, bytes) = SafeArchiveHelper.Measure(src);
                                if (SafeArchiveHelper.ExceedsDefaultLimits(entries, bytes) &&
                                    Dispatcher.Invoke(() => EmberMessageDialog.Show(null,
                                        $"This archive expands to {StorageCleanupService.FormatBytes(bytes)} in {entries:N0} items. Extract it only if you trust its source.",
                                        "Large Archive", MessageBoxButton.YesNo, MessageBoxImage.Warning)) != MessageBoxResult.Yes)
                                    return;
                                SafeArchiveHelper.SafeExtractToDirectory(src, destDir, false,
                                    Math.Max(bytes, SafeArchiveHelper.DefaultMaxTotalUncompressedBytes),
                                    Math.Max(entries, SafeArchiveHelper.DefaultMaxEntryCount));
                                Dispatcher.BeginInvoke(() => { RefreshIcons(); NotificationService.AddToast("ZIP", "Extracted", Path.GetFileName(destDir)); });
                            }
                            else
                            {
                                string zipPath = GetUniqueDesktopDestinationPath(parent, Path.GetFileNameWithoutExtension(src) + ".zip");
                                SafeArchiveHelper.CreateZip(zipPath, new[] { src }, includeRoot: false);
                                Dispatcher.BeginInvoke(() => { RefreshIcons(); NotificationService.AddToast("ZIP", "Compressed", Path.GetFileName(zipPath)); });
                            }
                        }
                        catch (Exception ex)
                        {
                            Dispatcher.BeginInvoke(() => NotificationService.AddToast("ZIP Failed", item.Name, ex.Message));
                        }
                    });
                }, "fm-zip.png"));

                menu.Items.Add(Mk("Rename...", () => { CloseStackIfNeeded(); PromptRenameDesktopItem(item); }, "fm-rename.png"));
                menu.Items.Add(Mk("Delete to Recycle Bin", () =>
                {
                    CloseStackIfNeeded();
                    try
                    {
                        RecycleBinHelper.Recycle(item.FullPath);
                        RefreshIcons();
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { NotificationService.AddToast("Delete Failed", item.Name, ex.Message); }
                }, "fm-trash.png"));
            }

            if (!isShellItem)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(Mk("Show in Smart DE Files", () => { CloseStackIfNeeded(); Win32ShellService.RevealInFileManager(item.FullPath); }, "fm-folder.png"));
                menu.Items.Add(Mk("Reveal in Windows Explorer", () => { CloseStackIfNeeded(); Win32ShellService.Launch("explorer.exe", $"/select,\"{item.FullPath}\""); }, "fm-folder.png"));
                menu.Items.Add(Mk("Windows Native Menu (Shift+Right-Click)...", () =>
                {
                    CloseStackIfNeeded();
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (NativeShellContextMenuService.ShowForItems(this, new[] { item.FullPath }))
                            RefreshIcons();
                    });
                }, "fm-windows.png"));
                menu.Items.Add(Mk("Properties", () => { CloseStackIfNeeded(); Win32ShellService.ShowFileProperties(item.FullPath); }, "fm-props.png"));
            }

            return menu;
        }

        private static void SetDesktopClipboardFiles(IEnumerable<string> paths, bool cut)
        {
            if (!ClipboardService.CopyFilesToClipboard(paths, cut))
                NotificationService.AddToast("Desktop", cut ? "Cut Failed" : "Copy Failed", "The clipboard is in use by another app. Try again.");
        }

        private void PromptRenameDesktopItem(DesktopIconItem item)
        {
            string oldName = Path.GetFileName(item.FullPath.TrimEnd('\\'));
            string oldExt = item.IsDirectory ? "" : Path.GetExtension(oldName);
            // Like Explorer, hide the extension of shortcuts so it can't be lost.
            string hiddenExt = oldExt.ToLowerInvariant() is ".lnk" or ".url" ? oldExt : "";
            var win = new Window
            {
                Title = "Rename",
                Width = 360,
                Height = 155,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true
            };
            var root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 12),
                Background = ThemeEngine.PanelBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16)
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = $"Rename \"{oldName}\"", FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(0, 0, 0, 8) });
            var tb = new TextBox { Text = oldName[..^hiddenExt.Length], Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, CaretBrush = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, Padding = new Thickness(6, 4, 6, 4) };
            sp.Children.Add(tb);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var btnCancel = new Button { Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush };
            {
                var cSp = new StackPanel { Orientation = Orientation.Horizontal };
                var cImg = EmptyStateCard.MakeIcon("fm-close.png", 11); cImg.Margin = new Thickness(0, 0, 5, 0);
                cSp.Children.Add(cImg); cSp.Children.Add(new TextBlock { Text = "Cancel", VerticalAlignment = VerticalAlignment.Center });
                btnCancel.Content = cSp;
            }
            btnCancel.Click += (_, _) => win.Close();
            var btnOk = new Button { Padding = new Thickness(12, 4, 12, 4), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderThickness = new Thickness(0) };
            {
                var oSp = new StackPanel { Orientation = Orientation.Horizontal };
                var oImg = EmptyStateCard.MakeIcon("fm-rename.png", 11); oImg.Margin = new Thickness(0, 0, 5, 0);
                oSp.Children.Add(oImg); oSp.Children.Add(new TextBlock { Text = "Rename", VerticalAlignment = VerticalAlignment.Center });
                btnOk.Content = oSp;
            }
            void Commit()
            {
                string next = tb.Text.Trim();
                if (string.IsNullOrWhiteSpace(next)) { win.Close(); return; }
                if (hiddenExt.Length > 0 && !next.EndsWith(hiddenExt, StringComparison.OrdinalIgnoreCase)) next += hiddenExt;
                if (next == oldName) { win.Close(); return; }
                if (next.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    NotificationService.AddToast("Rename Failed", oldName, "File name contains invalid characters.");
                    return;
                }
                try
                {
                    string parent = Path.GetDirectoryName(item.FullPath.TrimEnd('\\')) ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    string dest = Path.Combine(parent, next);
                    if (Directory.Exists(item.FullPath)) Directory.Move(item.FullPath, dest);
                    else if (File.Exists(item.FullPath)) File.Move(item.FullPath, dest);
                    else throw new FileNotFoundException("This item no longer exists.");
                    MoveDesktopItemState(item.FullPath, dest);
                    RefreshIcons();
                    win.Close();
                }
                catch (Exception ex) { NotificationService.AddToast("Rename Failed", oldName, ex.Message); }
            }
            btnOk.Click += (_, _) => Commit();
            tb.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) Commit(); else if (ke.Key == Key.Escape) win.Close(); };
            btns.Children.Add(btnCancel);
            btns.Children.Add(btnOk);
            sp.Children.Add(btns);
            root.Child = sp;
            win.Content = root;
            win.Loaded += (_, _) =>
            {
                win.Activate();
                tb.Focus();
                tb.Select(0, hiddenExt.Length > 0 || oldExt.Length == tb.Text.Length ? tb.Text.Length : tb.Text.Length - oldExt.Length);
            };
            win.ShowDialog();
        }

        /// <summary>Keeps a renamed item's position and fence membership.</summary>
        private static void MoveDesktopItemState(string oldPath, string newPath)
        {
            var cfg = ConfigService.Current;
            bool changed = false;
            foreach (var map in cfg.WorkspaceIconPositions.Values.Append(cfg.DesktopIconPositions))
            {
                if (map == null) continue;
                string? key = map.Keys.FirstOrDefault(k => k.Equals(oldPath, StringComparison.OrdinalIgnoreCase));
                if (key == null) continue;
                var pos = map[key];
                map.Remove(key);
                map[newPath] = pos;
                changed = true;
            }
            foreach (var fence in cfg.DesktopFences)
            {
                int i = fence.IconPaths.FindIndex(p => p.Equals(oldPath, StringComparison.OrdinalIgnoreCase));
                if (i < 0) continue;
                fence.IconPaths[i] = newPath;
                changed = true;
            }
            if (changed) ConfigService.Save();
        }

        private readonly List<FileSystemWatcher> _desktopWatchers = new();
        private System.Windows.Threading.DispatcherTimer? _desktopWatchTimer;

        private void StartDesktopWatchers()
        {
            _desktopWatchTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _desktopWatchTimer.Tick += (_, _) =>
            {
                // Don't rebuild tiles under an active drag or click.
                if (Mouse.LeftButton == MouseButtonState.Pressed) return;
                _desktopWatchTimer.Stop();
                if (!App.IsShuttingDown && ConfigService.Current.ShowDesktopIcons) RefreshIcons();
            };
            void Schedule() => Dispatcher.BeginInvoke(() => { _desktopWatchTimer.Stop(); _desktopWatchTimer.Start(); });
            foreach (var kind in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory })
            {
                try
                {
                    string dir = Environment.GetFolderPath(kind);
                    if (!Directory.Exists(dir)) continue;
                    var w = new FileSystemWatcher(dir)
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Attributes,
                        InternalBufferSize = 32768
                    };
                    w.Created += (_, _) => Schedule();
                    w.Deleted += (_, _) => Schedule();
                    w.Changed += (_, _) => Schedule();
                    w.Error += (_, _) => Schedule();
                    w.Renamed += (_, e) =>
                    {
                        Dispatcher.BeginInvoke(() => { if (!App.IsShuttingDown) MoveDesktopItemState(e.OldFullPath, e.FullPath); });
                        Schedule();
                    };
                    w.EnableRaisingEvents = true;
                    _desktopWatchers.Add(w);
                }
                catch (Exception ex) { AppLog.Write($"Desktop watcher unavailable: {ex.Message}"); }
            }
            Closed += (_, _) =>
            {
                foreach (var w in _desktopWatchers) w.Dispose();
                _desktopWatchers.Clear();
                _desktopWatchTimer.Stop();
            };
        }

        // ── 19.9.0 (item E): desktop fences ─────────────────────────────
        // A fence is a titled container rendered on this same canvas,
        // under the free icons. Membership lives ONLY in
        // DesktopConfig.DesktopFences[].IconPaths (full paths) — the
        // desktop layout, drag in/out and search all read it from there,
        // so there is no second membership store to drift.

        private static DesktopFence? GetFenceForPath(string fullPath)
            => ConfigService.Current.DesktopFences.FirstOrDefault(f =>
                f.IconPaths.Any(p => p.Equals(fullPath, StringComparison.OrdinalIgnoreCase)));

        private void CreateNewFence()
        {
            // 19.9.1: every step is logged and a failure raises a toast.
            // In 19.9.0 this chain had no logging and no feedback at
            // all, so when creation no-opped (Stacks mode) or failed,
            // it did so invisibly.
            if (ConfigService.Current.FencesLocked)
            {
                AppLog.Write("Fences: create requested but fences are LOCKED — nothing created.");
                NotificationService.AddToast("Fences", "Fences are locked",
                    "Unlock fences (Settings → Desktop & Dock, or the desktop menu) to create a new fence.");
                return;
            }
            try
            {
                int n = ConfigService.Current.DesktopFences.Count;
                double maxFenceWidth = Math.Max(188, SafeDesktopRightX() - SafeDesktopLeftX() - 12);
                var fence = new DesktopFence
                {
                    Title = "New Fence",
                    X = ClampFenceX(SnapX(SafeDesktopLeftX() + 102 + 36 * (n % 5), SafeDesktopLeftX(), 94), Math.Min(340, maxFenceWidth)),
                    Y = SnapY(56 + 36 * (n % 5), 16, 98),
                    Width = Math.Min(340, maxFenceWidth),
                    Height = 230
                };
                ConfigService.Current.DesktopFences.Add(fence);
                ConfigService.Save();
                AppLog.Write($"Fences: created '{fence.Title}' at ({fence.X:0},{fence.Y:0}) {fence.Width:0}×{fence.Height:0}; " +
                             $"total fences now {ConfigService.Current.DesktopFences.Count}; " +
                             $"desktop mode: {(ConfigService.Current.UseSmartDesktopCategories ? "Smart Category Stacks" : "free icons")}.");
                RefreshIcons();
            }
            catch (Exception ex)
            {
                AppLog.Write($"Fences: CREATE FAILED ({ex.GetType().Name}: {ex.Message}).");
                NotificationService.AddToast("Fences", "Couldn't create the fence",
                    "Something went wrong creating the fence — details are in the app log (Settings → View App Log).");
            }
        }

        private void AddIconToFence(DesktopFence fence, string fullPath)
        {
            if (ConfigService.Current.FencesLocked) return;
            var current = GetFenceForPath(fullPath);
            if (current == fence) return;
            current?.IconPaths.RemoveAll(p => p.Equals(fullPath, StringComparison.OrdinalIgnoreCase));
            if (!fence.IconPaths.Any(p => p.Equals(fullPath, StringComparison.OrdinalIgnoreCase)))
                fence.IconPaths.Add(fullPath);
            ConfigService.Save();
            AppLog.Write($"Fences: '{System.IO.Path.GetFileName(fullPath)}' added to fence '{fence.Title}' (now {fence.IconPaths.Count} icon(s)).");
            RefreshIcons();
        }

        // 19.9.2: reposition an icon inside its own fence. Fence
        // content is a WrapPanel flow over the membership list, so
        // "position" = index in IconPaths. The drop point (in content
        // panel coordinates — GetPosition accounts for the fence's
        // ScrollViewer offset) is converted to a flow index using the
        // fixed tile cell (84×92, the CreateDesktopTile size).
        private void ReorderIconInFence(DesktopFence fence, DesktopIconItem item, Point dropPoint, Panel contentPanel)
        {
            int oldIndex = fence.IconPaths.FindIndex(p => p.Equals(item.FullPath, StringComparison.OrdinalIgnoreCase));
            if (oldIndex < 0) return;
            const double cellW = 84;
            const double cellH = 92;
            double panelW = contentPanel.ActualWidth > 0 ? contentPanel.ActualWidth : Math.Max(cellW, fence.Width - 8);
            int cols = Math.Max(1, (int)(panelW / cellW));
            int col = Math.Clamp((int)(Math.Max(0, dropPoint.X) / cellW), 0, cols - 1);
            int row = Math.Max(0, (int)(Math.Max(0, dropPoint.Y) / cellH));
            int newIndex = Math.Clamp(row * cols + col, 0, fence.IconPaths.Count - 1);
            if (newIndex == oldIndex)
            {
                AppLog.Write($"Drag: '{item.Name}' dropped back onto its own slot in fence '{fence.Title}' (index {oldIndex}) — no change.");
                return;
            }
            fence.IconPaths.RemoveAt(oldIndex);
            if (newIndex > oldIndex) newIndex--;
            fence.IconPaths.Insert(Math.Clamp(newIndex, 0, fence.IconPaths.Count), item.FullPath);
            ConfigService.Save();
            AppLog.Write($"Drag: '{item.Name}' repositioned inside fence '{fence.Title}' (index {oldIndex} → {newIndex}).");
            RefreshIcons();
        }

        private void OrganiseFence(DesktopFence fence)
        {
            if (ConfigService.Current.FencesLocked) return;
            // The desktop's own sort convention (SortDesktopItems with the
            // current DesktopSortBy) applied to the fence's membership
            // order; the WrapPanel grid flow does the tidy arranging.
            var all = AppDiscoveryService.GetDesktopItems();
            if (ConfigService.Current.ShowStoreApps)
            {
                var names = new HashSet<string>(all.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var si in AppDiscoveryService.GetStoreAppDesktopItems())
                    if (names.Add(si.Name)) all.Add(si);
            }
            var members = fence.IconPaths
                .Select(p => all.FirstOrDefault(i => i.FullPath.Equals(p, StringComparison.OrdinalIgnoreCase)))
                .Where(i => i != null)
                .Cast<DesktopIconItem>()
                .ToList();
            var sorted = SortDesktopItems(members, ConfigService.Current.DesktopSortBy);
            var kept = new HashSet<string>(sorted.Select(i => i.FullPath), StringComparer.OrdinalIgnoreCase);
            var unresolved = fence.IconPaths.Where(p => !kept.Contains(p)).ToList();
            fence.IconPaths = sorted.Select(i => i.FullPath).Concat(unresolved).ToList();
            ConfigService.Save();
            RefreshIcons();
        }

        private void DiscardFence(DesktopFence fence)
        {
            if (ConfigService.Current.FencesLocked) return;
            var ask = EmberMessageDialog.Show(
                this,
                $"Discard the fence \"{fence.Title}\"?\n\nIts {fence.IconPaths.Count} icon(s) return to the desktop — nothing is deleted.",
                "Smart DE — Discard Fence",
                MessageBoxButton.YesNo, MessageBoxImage.Question, origin: "Desktop");
            if (ask != MessageBoxResult.Yes) return;
            ConfigService.Current.DesktopFences.Remove(fence);
            ConfigService.Save();
            RefreshIcons();
        }

        private void BeginFenceRename(DesktopFence fence, TextBlock titleText)
        {
            if (ConfigService.Current.FencesLocked) return;
            if (titleText.Parent is not Grid headerGrid) return;
            var box = new TextBox
            {
                Text = fence.Title,
                FontSize = 15.625,
                FontWeight = FontWeights.SemiBold,
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.AccentBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4, 1, 4, 1)
            };
            int idx = headerGrid.Children.IndexOf(titleText);
            headerGrid.Children.Remove(titleText);
            Grid.SetColumn(box, 0);
            headerGrid.Children.Insert(idx, box);
            box.Focus();
            box.SelectAll();
            bool done = false;
            void Commit()
            {
                if (done) return;
                done = true;
                string t = box.Text.Trim();
                fence.Title = string.IsNullOrWhiteSpace(t) ? "Fence" : t;
                ConfigService.Save();
                RefreshIcons();
            }
            box.KeyDown += (_, ke) =>
            {
                if (ke.Key == Key.Enter) Commit();
                else if (ke.Key == Key.Escape) { done = true; RefreshIcons(); }
            };
            box.LostFocus += (_, _) => Commit();
        }

        private Border CreateFenceElement(DesktopFence fence, List<DesktopIconItem> memberItems)
        {
            bool locked = ConfigService.Current.FencesLocked;
            bool classic = ThemeEngine.IsClassicRetroMode;
            var root = new Border
            {
                Width = fence.Width,
                Height = fence.IsCollapsed ? double.NaN : fence.Height,
                CornerRadius = new CornerRadius(classic ? 0 : 15),
                Background = ThemeEngine.PanelBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(classic ? 2 : 1),
                Tag = fence,
                AllowDrop = true,
                Effect = classic
                    ? ThemeEngine.CreateClassicShadowEffect()
                    : new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 18,
                        ShadowDepth = 4,
                        Opacity = 0.36
                    }
            };
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.Child = grid;

            // Header (title + count pill) — drag handle, rename target, menu host.
            var header = new Border
            {
                Background = classic ? ThemeEngine.BrushFromHex("#F3B755") : ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(0, 0, 0, classic ? 2 : 1),
                CornerRadius = new CornerRadius(classic ? 8 : 15, classic ? 8 : 15, 0, 0),
                Padding = new Thickness(14, 9, 14, 9),
                Cursor = locked ? Cursors.Arrow : Cursors.SizeAll
            };
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titleText = new TextBlock
            {
                Text = fence.Title,
                FontSize = 15.625,
                FontWeight = FontWeights.SemiBold,
                Foreground = classic ? Brushes.Black : ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            headerGrid.Children.Add(titleText);
            if (classic)
            {
                var retroDots = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                retroDots.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1.2),
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(0, 0, 6, 0),
                    Child = new TextBlock { Text = memberItems.Count.ToString(), FontSize = 11.875, FontWeight = FontWeights.Bold, Foreground = ThemeEngine.TextBrush }
                });
                foreach (var glyph in new[] { "○", "○", "✕" })
                {
                    retroDots.Children.Add(new Border
                    {
                        Width = 14,
                        Height = 14,
                        CornerRadius = new CornerRadius(7),
                        Background = ThemeEngine.SurfaceBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1.2),
                        Margin = new Thickness(2, 0, 0, 0),
                        Child = new TextBlock { Text = glyph, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = ThemeEngine.TextBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    });
                }
                Grid.SetColumn(retroDots, 1);
                headerGrid.Children.Add(retroDots);
            }
            else
            {
                var countPill = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = ThemeEngine.AccentBrush,
                    Padding = new Thickness(7, 1.5, 7, 1.5),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = memberItems.Count.ToString("D2"),
                        FontSize = 12.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = ThemeEngine.ContrastOnAccentBrush
                    }
                };
                Grid.SetColumn(countPill, 1);
                headerGrid.Children.Add(countPill);
            }
            header.Child = headerGrid;
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            // Content: the fence's icons, same tiles as the free desktop.
            var contentPanel = new WrapPanel { Margin = new Thickness(4) };
            if (memberItems.Count == 0)
            {
                contentPanel.Children.Add(new TextBlock
                {
                    Text = locked ? "" : "Drop icons here",
                    FontSize = 14.375,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    Margin = new Thickness(8)
                });
            }
            foreach (var mi in memberItems)
                contentPanel.Children.Add(CreateDesktopTile(mi));
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = contentPanel,
                Visibility = fence.IsCollapsed ? Visibility.Collapsed : Visibility.Visible
            };
            Grid.SetRow(scroll, 1);
            grid.Children.Add(scroll);

            // Drag IN — membership change (never while locked). A locked
            // fence still CLAIMS the drag (Effects=None, Handled) so the
            // canvas behind it can't mistake the drop for a drag-out or a
            // free repositioning.
            // 19.9.2: every accept/refuse/drop outcome is logged (once
            // per drag for DragOver — the flag resets on DragLeave and
            // Drop). In 19.9.1 all of these paths were silent, so a
            // refused drop was indistinguishable from a broken one.
            bool dragOverLogged = false;
            root.DragOver += (_, e) =>
            {
                if (e.Data.GetDataPresent("GrouvyaDesktopIcon"))
                {
                    if (locked)
                    {
                        e.Effects = DragDropEffects.None;
                        if (!dragOverLogged)
                        {
                            dragOverLogged = true;
                            AppLog.Write($"Drag: fence '{fence.Title}' REFUSED a drag-over — fences are LOCKED.");
                        }
                    }
                    else
                    {
                        // Free-desktop tiles offer Move; stack-menu rows
                        // (19.9.1, Stacks mode) offer Copy only — accept
                        // whichever the source allows or the drop is
                        // refused before it starts.
                        e.Effects = (e.AllowedEffects & DragDropEffects.Move) != 0
                            ? DragDropEffects.Move
                            : DragDropEffects.Copy;
                        root.BorderBrush = ThemeEngine.SuccessBrush;
                        root.BorderThickness = new Thickness(2);
                        root.ToolTip = $"Add to {fence.Title}";
                        if (!dragOverLogged)
                        {
                            dragOverLogged = true;
                            AppLog.Write($"Drag: fence '{fence.Title}' accepting drag-over (effect {e.Effects}, allowed {e.AllowedEffects}).");
                        }
                    }
                    e.Handled = true;
                }
                else if (!dragOverLogged)
                {
                    dragOverLogged = true;
                    AppLog.Write($"Drag: fence '{fence.Title}' drag-over without the GrouvyaDesktopIcon format — not a desktop-icon drag, ignored.");
                }
            };
            root.DragLeave += (_, _) =>
            {
                root.BorderBrush = ThemeEngine.BorderBrush;
                root.BorderThickness = new Thickness(1);
                root.ToolTip = null;
                dragOverLogged = false;
            };
            root.Drop += (_, e) =>
            {
                root.BorderBrush = ThemeEngine.BorderBrush;
                root.BorderThickness = new Thickness(1);
                root.ToolTip = null;
                dragOverLogged = false;
                // Let external file drops bubble up to the desktop handler.
                if (!e.Data.GetDataPresent("GrouvyaDesktopIcon") && e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                e.Handled = true;
                if (locked)
                {
                    AppLog.Write($"Drag: drop on fence '{fence.Title}' refused — fences are LOCKED.");
                    return;
                }
                if (!e.Data.GetDataPresent("GrouvyaDesktopIcon"))
                {
                    AppLog.Write($"Drag: drop on fence '{fence.Title}' ignored — no GrouvyaDesktopIcon payload.");
                    return;
                }
                if (e.Data.GetData("GrouvyaDesktopIcon") is not DesktopIconItem di)
                {
                    AppLog.Write($"Drag: drop on fence '{fence.Title}' ignored — payload was not a DesktopIconItem.");
                    return;
                }
                if (di.IsDriveOrShare)
                {
                    AppLog.Write($"Drag: drop on fence '{fence.Title}' refused — drives/shares can't be fenced ('{di.Name}').");
                    return;
                }
                if (GetFenceForPath(di.FullPath) == fence)
                {
                    // 19.9.2: the icon already lives in THIS fence —
                    // this drop is a REPOSITION inside the fence. In
                    // 19.9.0/19.9.1 AddIconToFence early-returned here,
                    // so dragging an icon inside its own fence was a
                    // silent no-op: the icon snapped back and nothing
                    // could be rearranged (Nia: "I can't drag icons
                    // inside of fences"). Now the drop point picks the
                    // icon's new slot in the membership order (the
                    // WrapPanel flow renders membership order), which
                    // is saved and re-rendered like any membership
                    // change.
                    ReorderIconInFence(fence, di, e.GetPosition(contentPanel), contentPanel);
                }
                else
                {
                    AddIconToFence(fence, di.FullPath);
                }
            };

            // Header: move-drag (snap on release), double-click rename,
            // right-click menu.
            Point? headerDragStart = null;
            double fenceStartX = 0, fenceStartY = 0;
            header.MouseLeftButtonDown += (_, e) =>
            {
                if (locked) return;
                if (e.ClickCount == 2)
                {
                    BeginFenceRename(fence, titleText);
                    e.Handled = true;
                    return;
                }
                headerDragStart = e.GetPosition(DesktopCanvas);
                fenceStartX = fence.X;
                fenceStartY = fence.Y;
                header.CaptureMouse();
                e.Handled = true;
            };
            header.MouseMove += (_, e) =>
            {
                if (headerDragStart == null || e.LeftButton != MouseButtonState.Pressed) return;
                var pos = e.GetPosition(DesktopCanvas);
                fence.X = ClampFenceX(fenceStartX + (pos.X - headerDragStart.Value.X), fence.Width);
                fence.Y = ClampFenceY(fenceStartY + (pos.Y - headerDragStart.Value.Y));
                Canvas.SetLeft(root, fence.X);
                Canvas.SetTop(root, fence.Y);
            };
            header.MouseLeftButtonUp += (_, _) =>
            {
                if (headerDragStart == null) return;
                headerDragStart = null;
                header.ReleaseMouseCapture();
                fence.X = ClampFenceX(SnapX(fence.X, SafeDesktopLeftX(), 94), fence.Width);
                fence.Y = ClampFenceY(SnapY(fence.Y, 16, 98));
                Canvas.SetLeft(root, fence.X);
                Canvas.SetTop(root, fence.Y);
                ConfigService.Save();
            };
            header.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                var menu = new ContextMenu();
                var miRename = new MenuItem { Header = "Rename Fence", Icon = EmptyStateCard.MakeIcon("fm-rename.png"), IsEnabled = !locked };
                miRename.Click += (_, _) => BeginFenceRename(fence, titleText);
                menu.Items.Add(miRename);
                var miRoll = new MenuItem { Header = fence.IsCollapsed ? "Expand Fence" : "Roll Up Fence", Icon = EmptyStateCard.MakeIcon("fm-windows.png") };
                miRoll.Click += (_, _) =>
                {
                    fence.IsCollapsed = !fence.IsCollapsed;
                    scroll.Visibility = fence.IsCollapsed ? Visibility.Collapsed : Visibility.Visible;
                    root.Height = fence.IsCollapsed ? double.NaN : fence.Height;
                    ConfigService.Save();
                };
                menu.Items.Add(miRoll);
                var miOrganise = new MenuItem { Header = "Organise Icons", Icon = EmptyStateCard.MakeIcon("fm-grid.png"), IsEnabled = !locked };
                miOrganise.Click += (_, _) => OrganiseFence(fence);
                menu.Items.Add(miOrganise);
                menu.Items.Add(new Separator());
                var miLock = new MenuItem
                {
                    Header = "Lock Fences",
                    Icon = EmptyStateCard.MakeIcon("fm-lock.png"),
                    IsCheckable = true,
                    IsChecked = ConfigService.Current.FencesLocked
                };
                miLock.Click += (_, _) =>
                {
                    ConfigService.Current.FencesLocked = !ConfigService.Current.FencesLocked;
                    ConfigService.Save();
                    RefreshIcons();
                };
                menu.Items.Add(miLock);
                menu.Items.Add(new Separator());
                var miDiscard = new MenuItem { Header = "Discard Fence", Icon = EmptyStateCard.MakeIcon("fm-trash.png"), IsEnabled = !locked };
                miDiscard.Click += (_, _) => DiscardFence(fence);
                menu.Items.Add(miDiscard);
                header.ContextMenu = menu;
                menu.IsOpen = true;
            };

            // Resize handles (unlocked only): right edge, bottom edge,
            // bottom-right corner. Live during the drag; the outer edge
            // snaps to the icon-grid lattice on release.
            if (!locked)
            {
                var hitBrush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
                hitBrush.Freeze();
                var rightEdge = new Border
                {
                    Width = 7,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Background = hitBrush,
                    Cursor = Cursors.SizeWE
                };
                Grid.SetRowSpan(rightEdge, 2);
                grid.Children.Add(rightEdge);
                var bottomEdge = new Border
                {
                    Height = 7,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Background = hitBrush,
                    Cursor = Cursors.SizeNS
                };
                Grid.SetRowSpan(bottomEdge, 2);
                grid.Children.Add(bottomEdge);
                var corner = new Border
                {
                    Width = 16,
                    Height = 16,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Background = hitBrush,
                    Cursor = Cursors.SizeNWSE
                };
                Grid.SetRowSpan(corner, 2);
                grid.Children.Add(corner);
                AttachFenceResize(rightEdge, fence, root, resizeW: true, resizeH: false);
                AttachFenceResize(bottomEdge, fence, root, resizeW: false, resizeH: true);
                AttachFenceResize(corner, fence, root, resizeW: true, resizeH: true);
            }

            return root;
        }

        private void AttachFenceResize(FrameworkElement handle, DesktopFence fence, Border root, bool resizeW, bool resizeH)
        {
            Point? start = null;
            double startW = 0, startH = 0;
            handle.MouseLeftButtonDown += (_, e) =>
            {
                if (ConfigService.Current.FencesLocked) return;
                start = e.GetPosition(DesktopCanvas);
                startW = fence.Width;
                startH = fence.Height;
                handle.CaptureMouse();
                e.Handled = true;
            };
            handle.MouseMove += (_, e) =>
            {
                if (start == null || e.LeftButton != MouseButtonState.Pressed) return;
                var pos = e.GetPosition(DesktopCanvas);
                if (resizeW)
                {
                    fence.Width = Math.Clamp(startW + (pos.X - start.Value.X), 188,
                        Math.Max(188, SafeDesktopRightX() - fence.X - 12));
                    root.Width = fence.Width;
                }
                if (resizeH && !fence.IsCollapsed)
                {
                    fence.Height = Math.Clamp(startH + (pos.Y - start.Value.Y), 150,
                        Math.Max(150, DesktopCanvas.ActualHeight - fence.Y));
                    root.Height = fence.Height;
                }
            };
            handle.MouseLeftButtonUp += (_, _) =>
            {
                if (start == null) return;
                start = null;
                handle.ReleaseMouseCapture();
                double right = Math.Min(SafeDesktopRightX() - 12, SnapX(fence.X + fence.Width, SafeDesktopLeftX(), 94));
                double bottom = SnapY(fence.Y + fence.Height, 16, 98);
                fence.Width = Math.Max(188, right - fence.X);
                if (!fence.IsCollapsed)
                    fence.Height = Math.Clamp(bottom - fence.Y, 150, Math.Max(150, (Height > 200 ? Height : 750) - fence.Y));
                root.Width = fence.Width;
                root.Height = fence.IsCollapsed ? double.NaN : fence.Height;
                ConfigService.Save();
            };
        }

        private List<NativeMenuExtraItem> BuildSmartDeItemNativeExtras(DesktopIconItem item, bool fromStackMenu)
        {
            void CloseStackIfNeeded() { if (fromStackMenu) _stackMenu?.CloseSafe(); }
            bool isDir = Directory.Exists(item.FullPath);
            bool isFile = !isDir && File.Exists(item.FullPath);

            var top = new List<NativeMenuExtraItem>();
            var tools = new List<NativeMenuExtraItem>();

            // Quick 1-click Smart DE items directly in the native menu
            if (isDir)
                top.Add(NativeMenuExtraItem.Item("Open in Smart DE Files", () => { CloseStackIfNeeded(); Win32ShellService.OpenFolder(item.FullPath, forceBuiltIn: true); }));
            else
                top.Add(NativeMenuExtraItem.Item("Quick Look Preview (Space)", () => { CloseStackIfNeeded(); QuickLookRequested?.Invoke(item.FullPath); }));

            if (ConfigService.Current.EnableWslDesktopIntegration && isDir)
                top.Add(NativeMenuExtraItem.Item("Open in WSL Terminal", () => { CloseStackIfNeeded(); WslService.LaunchWslTerminalInFolder(item.FullPath); }));

            top.Add(NativeMenuExtraItem.Item("Pin to Smart DE Dock", () => { CloseStackIfNeeded(); PinToDockRequested?.Invoke(item.Name, item.TargetPath, item.Arguments); }));

            // Smart DE Tools submenu with every custom feature
            if (isDir)
            {
                tools.Add(NativeMenuExtraItem.Item("Quick Look Preview (Space)", () => { CloseStackIfNeeded(); QuickLookRequested?.Invoke(item.FullPath); }));
                tools.Add(NativeMenuExtraItem.Item("Set Emoji Folder Icon...", () => { CloseStackIfNeeded(); EmojiFolderIconRequested?.Invoke(item.FullPath); }));
                if (ConfigService.Current.EnableWslDesktopIntegration)
                {
                    tools.Add(NativeMenuExtraItem.Item("Link Folder into WSL (~)", async () =>
                    {
                        CloseStackIfNeeded();
                        try
                        {
                            var (ok, msg) = await System.Threading.Tasks.Task.Run(() =>
                            {
                                var distros = WslService.GetDistros().Where(d => !d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)).ToList();
                                string? target = distros.FirstOrDefault(d => d.IsDefault)?.Name ?? distros.FirstOrDefault()?.Name;
                                if (string.IsNullOrWhiteSpace(target)) return (false, "No WSL distro found.");
                                return WslService.CreateWslSymlink(target, item.FullPath);
                            });
                            NotificationService.AddToast("WSL Symlink", ok ? "Folder Linked" : "Link Failed", msg);
                        }
                        catch (Exception ex) { NotificationService.AddToast("WSL Symlink", "Link Failed", ex.Message); }
                    }));
                }
            }
            else if (isFile)
            {
                if (ConfigService.Current.EnableWslDesktopIntegration)
                {
                    var wslApps = WslService.GetCachedWslAppsNonBlocking().Where(a => !a.IsTerminal).Take(12).ToList();
                    if (wslApps.Count > 0)
                    {
                        var wslSub = new List<NativeMenuExtraItem>();
                        foreach (var wa in wslApps)
                        {
                            var captured = wa;
                            wslSub.Add(NativeMenuExtraItem.Item($"{captured.Name} ({captured.Distro})", () =>
                            {
                                CloseStackIfNeeded();
                                var (_, wslFile) = WslService.WindowsPathToWsl(item.FullPath);
                                WslService.LaunchWslApp(captured.Distro, $"{captured.Exec} \"{wslFile}\"", isTerminal: false);
                            }));
                        }
                        tools.Add(NativeMenuExtraItem.Submenu("Open in WSL Linux App", wslSub));
                    }
                }

                bool isEncrypted = item.FullPath.EndsWith(".sde", StringComparison.OrdinalIgnoreCase);
                tools.Add(NativeMenuExtraItem.Item(isEncrypted ? "Decrypt .sde File..." : "Encrypt File (AES-256)...", () =>
                {
                    CloseStackIfNeeded();
                    PromptFileCrypto(item.FullPath, decrypt: isEncrypted);
                }));
                tools.Add(NativeMenuExtraItem.Item("Compute SHA-256 Hash", () =>
                {
                    CloseStackIfNeeded();
                    string p = item.FullPath;
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            using var fs = File.OpenRead(p);
                            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs)).ToLowerInvariant();
                            Dispatcher.BeginInvoke(() =>
                            {
                                if (ClipboardService.CopyToClipboard(hash))
                                    NotificationService.AddToast("SHA-256 Copied", Path.GetFileName(p), hash[..Math.Min(16, hash.Length)] + "…");
                                else
                                    NotificationService.AddToast("SHA-256", "Copy Failed", "The clipboard is in use by another app. Try again.");
                            });
                        }
                        catch (Exception ex) { Dispatcher.BeginInvoke(() => NotificationService.AddToast("SHA-256 Failed", Path.GetFileName(p), ex.Message)); }
                    });
                }));
            }

            if (!item.IsDriveOrShare)
            {
                bool isPinnedQa = ConfigService.Current.FileManagerBookmarks.Any(b => string.Equals(b, item.FullPath, StringComparison.OrdinalIgnoreCase));
                tools.Add(NativeMenuExtraItem.Item(isPinnedQa ? "Unpin from Quick Access" : "Pin to Quick Access", () =>
                {
                    CloseStackIfNeeded();
                    if (isPinnedQa) ConfigService.Current.FileManagerBookmarks.RemoveAll(b => string.Equals(b, item.FullPath, StringComparison.OrdinalIgnoreCase));
                    else ConfigService.Current.FileManagerBookmarks.Add(item.FullPath);
                    ConfigService.Save();
                    NotificationService.AddToast("Quick Access", isPinnedQa ? "Unpinned" : "Pinned", item.Name);
                }));

                if (ConfigService.Current.DesktopFences.Count > 0)
                {
                    var fenceSub = ConfigService.Current.DesktopFences
                        .Select(f => { var cf = f; return NativeMenuExtraItem.Item(f.Title, () => { AddIconToFence(cf, item.FullPath); CloseStackIfNeeded(); }); })
                        .ToList();
                    tools.Add(NativeMenuExtraItem.Submenu("Add to Desktop Fence", fenceSub, disabled: ConfigService.Current.FencesLocked));
                }
            }

            tools.Add(NativeMenuExtraItem.Separator());
            tools.Add(NativeMenuExtraItem.Item("Show in Smart DE Files", () => { CloseStackIfNeeded(); Win32ShellService.RevealInFileManager(item.FullPath); }));
            tools.Add(NativeMenuExtraItem.Item("Open in VS Code", () =>
            {
                CloseStackIfNeeded();
                try { using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("code", $"\"{item.FullPath}\"") { UseShellExecute = true }); }
                catch (Exception ex) { NotificationService.AddToast("VS Code", "Launch Failed", ex.Message); }
            }));
            tools.Add(NativeMenuExtraItem.Item("Copy as Path", () =>
            {
                if (ClipboardService.CopyToClipboard($"\"{item.FullPath}\""))
                    NotificationService.AddToast("Desktop", "Path Copied", item.FullPath);
                else
                    NotificationService.AddToast("Desktop", "Copy Failed", "The clipboard is in use by another app. Try again.");
                CloseStackIfNeeded();
            }));

            top.Add(NativeMenuExtraItem.Submenu("Smart DE Tools", tools));
            return top;
        }

        private static bool SafeHasClipboardContent()
        {
            try { return Clipboard.ContainsFileDropList() || Clipboard.ContainsText() || Clipboard.ContainsImage(); }
            catch { return false; }
        }

        private List<NativeMenuExtraItem> BuildSmartDeDesktopNativeExtras(string desktopDir)
        {
            var top = new List<NativeMenuExtraItem>();
            top.Add(NativeMenuExtraItem.Item("New Desktop Fence", () => CreateNewFence(), disabled: ConfigService.Current.FencesLocked));
            top.Add(NativeMenuExtraItem.Item("Smart DE Themes & Settings...", () => ThemesSettingsRequested?.Invoke()));
            if (ConfigService.Current.EnableWslDesktopIntegration)
                top.Add(NativeMenuExtraItem.Item("Open Desktop in WSL Terminal", () => WslService.LaunchWslTerminalInFolder(desktopDir)));

            var sortSub = new List<NativeMenuExtraItem>
            {
                NativeMenuExtraItem.Item("Name", () => { ConfigService.Current.DesktopSortBy = "Name"; ConfigService.Save(); RefreshIcons(); }, isChecked: ConfigService.Current.DesktopSortBy == "Name"),
                NativeMenuExtraItem.Item("Type", () => { ConfigService.Current.DesktopSortBy = "Type"; ConfigService.Save(); RefreshIcons(); }, isChecked: ConfigService.Current.DesktopSortBy == "Type"),
                NativeMenuExtraItem.Item("Size", () => { ConfigService.Current.DesktopSortBy = "Size"; ConfigService.Save(); RefreshIcons(); }, isChecked: ConfigService.Current.DesktopSortBy == "Size"),
                NativeMenuExtraItem.Item("Last Used", () => { ConfigService.Current.DesktopSortBy = "LastUsed"; ConfigService.Save(); RefreshIcons(); }, isChecked: ConfigService.Current.DesktopSortBy == "LastUsed"),
                NativeMenuExtraItem.Item("Creation Date", () => { ConfigService.Current.DesktopSortBy = "CreationDate"; ConfigService.Save(); RefreshIcons(); }, isChecked: ConfigService.Current.DesktopSortBy == "CreationDate")
            };

            var bgSub = new List<NativeMenuExtraItem>
            {
                NativeMenuExtraItem.Item("Choose Picture...", () => PickDesktopBackground("Picture", "Images (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|All Files (*.*)|*.*")),
                NativeMenuExtraItem.Item("Choose Video...", () => PickDesktopBackground("Video", "Videos (*.mp4;*.webm;*.mkv;*.mov;*.wmv;*.avi)|*.mp4;*.webm;*.mkv;*.mov;*.wmv;*.avi|All Files (*.*)|*.*")),
                NativeMenuExtraItem.Separator(),
                NativeMenuExtraItem.Item("Clear / Default Windows Wallpaper", () =>
                {
                    ConfigService.Current.DesktopWallpaperType = "None";
                    ConfigService.Current.DesktopWallpaperSource = "";
                    ConfigService.Current.DesktopWallpaperClearedByUser = true;
                    ConfigService.Save();
                    DesktopWallpaperChanged?.Invoke();
                })
            };

            var smartSub = new List<NativeMenuExtraItem>
            {
                NativeMenuExtraItem.Item("Smart Category Stacks", () => { ConfigService.Current.UseSmartDesktopCategories = !ConfigService.Current.UseSmartDesktopCategories; ConfigService.Save(); RefreshIcons(); }, isChecked: ConfigService.Current.UseSmartDesktopCategories),
                NativeMenuExtraItem.Item("Stack Icons to Grid", () => AlignAllToGrid()),
                NativeMenuExtraItem.Item("Auto-Snap to Grid", () => { ConfigService.Current.SnapDesktopToGrid = !ConfigService.Current.SnapDesktopToGrid; ConfigService.Save(); RefreshIcons(); }, isChecked: ConfigService.Current.SnapDesktopToGrid),
                NativeMenuExtraItem.Submenu("Sort Desktop Icons", sortSub),
                NativeMenuExtraItem.Item("Lock Fences", () => { ConfigService.Current.FencesLocked = !ConfigService.Current.FencesLocked; ConfigService.Save(); RefreshIcons(); }, isChecked: ConfigService.Current.FencesLocked),
                NativeMenuExtraItem.Item("Refresh Desktop Icons", () => RefreshIcons()),
                NativeMenuExtraItem.Separator(),
                NativeMenuExtraItem.Submenu("Desktop Background (Video / Live)", bgSub),
                NativeMenuExtraItem.Item("Open Smart DE Files", () => Win32ShellService.OpenFolder(desktopDir, forceBuiltIn: true)),
                NativeMenuExtraItem.Item("Open Terminal Here", () => Win32ShellService.Launch("wt.exe", $"-d \"{desktopDir}\"")),
                NativeMenuExtraItem.Item("Run...", () => RunDialogRequested?.Invoke()),
                NativeMenuExtraItem.Separator()
            };

            if (SafeHasClipboardContent())
                smartSub.Insert(0, NativeMenuExtraItem.Item("Paste to Desktop (Smart DE)", () => PasteClipboardToDesktop(desktopDir)));

            top.Add(NativeMenuExtraItem.Submenu("Smart DE Desktop", smartSub));
            return top;
        }

        private void DesktopCanvas_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            e.Handled = true;
            var clickPt = NativeShellContextMenuService.GetCurrentCursorPos();
            Dispatcher.BeginInvoke(() =>
            {
                var extras = BuildSmartDeDesktopNativeExtras(desktopDir);
                if (NativeShellContextMenuService.ShowForFolderBackground(this, desktopDir, extras, isTrueDesktop: true, screenPt: clickPt))
                {
                    RefreshIcons();
                    return;
                }
                ShowFallbackDesktopCanvasMenu(desktopDir);
            });
        }

        private void ShowFallbackDesktopCanvasMenu(string desktopDir)
        {
            var menu = new ContextMenu();
            var miNew = new MenuItem { Header = "New", Icon = EmptyStateCard.MakeIcon("fm-plus.png") };
            var miNewFolder = new MenuItem { Header = "Folder", Icon = EmptyStateCard.MakeIcon("fm-folder.png") };
            miNewFolder.Click += (_, _) => CreateNewDesktopItem(desktopDir, isFolder: true, defaultName: "New Folder", content: null);
            miNew.Items.Add(miNewFolder);
            var miNewTxt = new MenuItem { Header = "Text Document (.txt)", Icon = EmptyStateCard.MakeIcon("fm-file.png") };
            miNewTxt.Click += (_, _) => CreateNewDesktopItem(desktopDir, isFolder: false, defaultName: "New Text Document.txt", content: "");
            miNew.Items.Add(miNewTxt);
            var miNewMd = new MenuItem { Header = "Markdown Note (.md)", Icon = EmptyStateCard.MakeIcon("fm-rename.png") };
            miNewMd.Click += (_, _) => CreateNewDesktopItem(desktopDir, isFolder: false, defaultName: "New Note.md", content: "# Note\n\n");
            miNew.Items.Add(miNewMd);
            var miNewPs1 = new MenuItem { Header = "PowerShell Script (.ps1)", Icon = EmptyStateCard.MakeIcon("fm-terminal.png") };
            miNewPs1.Click += (_, _) => CreateNewDesktopItem(desktopDir, isFolder: false, defaultName: "script.ps1", content: "# PowerShell script\n");
            miNew.Items.Add(miNewPs1);
            menu.Items.Add(miNew);

            if (SafeHasClipboardContent())
            {
                var miPaste = new MenuItem { Header = "Paste to Desktop", Icon = EmptyStateCard.MakeIcon("fm-paste.png") };
                miPaste.Click += (_, _) => PasteClipboardToDesktop(desktopDir);
                menu.Items.Add(miPaste);
            }

            menu.Items.Add(new Separator());
            var miSmart = new MenuItem
            {
                Header = "Smart Category Stacks",
                Icon = EmptyStateCard.MakeIcon("fm-tile.png"),
                IsCheckable = true,
                IsChecked = ConfigService.Current.UseSmartDesktopCategories
            };
            miSmart.Click += (_, _) =>
            {
                ConfigService.Current.UseSmartDesktopCategories = !ConfigService.Current.UseSmartDesktopCategories;
                ConfigService.Save();
                RefreshIcons();
            };
            menu.Items.Add(miSmart);

            var miAlign = new MenuItem { Header = "Stack Icons to Grid", Icon = EmptyStateCard.MakeIcon("fm-grid.png") };
            miAlign.Click += (_, _) => AlignAllToGrid();
            menu.Items.Add(miAlign);

            var miSnap = new MenuItem { Header = "Auto-Snap to Grid", Icon = EmptyStateCard.MakeIcon("fm-grid.png"), IsCheckable = true, IsChecked = ConfigService.Current.SnapDesktopToGrid };
            miSnap.Click += (_, _) =>
            {
                ConfigService.Current.SnapDesktopToGrid = !ConfigService.Current.SnapDesktopToGrid;
                ConfigService.Save();
                RefreshIcons();
            };
            menu.Items.Add(miSnap);

            var miSort = new MenuItem { Header = "Sort by", Icon = EmptyStateCard.MakeIcon("fm-filter.png") };
            AddSortOption(miSort, "Name", "Name");
            AddSortOption(miSort, "Type", "Type");
            AddSortOption(miSort, "Size", "Size");
            AddSortOption(miSort, "Last Used", "LastUsed");
            AddSortOption(miSort, "Creation Date", "CreationDate");
            menu.Items.Add(miSort);

            menu.Items.Add(new Separator());
            var miRefresh = new MenuItem { Header = "Refresh Desktop Icons", Icon = EmptyStateCard.MakeIcon("fm-sync.png") };
            miRefresh.Click += (_, _) => RefreshIcons();
            menu.Items.Add(miRefresh);

            // 19.9.0 (item E): fences — create + global lock, right in the
            // desktop menu (the lock also lives in Settings → Desktop &
            // Dock and in every fence's header menu).
            var miNewFence = new MenuItem
            {
                Header = "New Fence",
                Icon = EmptyStateCard.MakeIcon("fm-plus.png"),
                IsEnabled = !ConfigService.Current.FencesLocked
            };
            miNewFence.Click += (_, _) => CreateNewFence();
            menu.Items.Add(miNewFence);

            var miLockFences = new MenuItem
            {
                Header = "Lock Fences",
                Icon = EmptyStateCard.MakeIcon("fm-lock.png"),
                IsCheckable = true,
                IsChecked = ConfigService.Current.FencesLocked
            };
            miLockFences.Click += (_, _) =>
            {
                ConfigService.Current.FencesLocked = !ConfigService.Current.FencesLocked;
                ConfigService.Save();
                RefreshIcons();
            };
            menu.Items.Add(miLockFences);

            var miRun = new MenuItem { Header = "Run...", Icon = EmptyStateCard.MakeIcon("fm-run.png") };
            miRun.Click += (_, _) => RunDialogRequested?.Invoke();
            menu.Items.Add(miRun);

            var miTerminalHere = new MenuItem { Header = "Open Terminal Here", Icon = EmptyStateCard.MakeIcon("fm-terminal.png") };
            miTerminalHere.Click += (_, _) => Win32ShellService.Launch("wt.exe",
                $"-d \"{desktopDir}\"");
            menu.Items.Add(miTerminalHere);

            if (ConfigService.Current.EnableWslDesktopIntegration)
            {
                var miWslHere = new MenuItem { Header = "Open Desktop in WSL Terminal", Icon = EmptyStateCard.MakeIcon("fm-wsl.png") };
                miWslHere.Click += (_, _) => WslService.LaunchWslTerminalInFolder(desktopDir);
                menu.Items.Add(miWslHere);
            }

            var miThemes = new MenuItem { Header = "Billtracker Themes & Settings", Icon = EmptyStateCard.MakeIcon("fm-palette.png") };
            miThemes.Click += (_, _) => ThemesSettingsRequested?.Invoke();
            menu.Items.Add(miThemes);

            var miBg = new MenuItem { Header = "Desktop Background", Icon = EmptyStateCard.MakeIcon("fm-pictures.png") };
            var miBgPic = new MenuItem { Header = "Choose Picture...", Icon = EmptyStateCard.MakeIcon("fm-pictures.png") };
            miBgPic.Click += (_, _) => PickDesktopBackground("Picture", "Images (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|All Files (*.*)|*.*");
            miBg.Items.Add(miBgPic);

            var miBgVid = new MenuItem { Header = "Choose Video...", Icon = EmptyStateCard.MakeIcon("fm-video.png") };
            miBgVid.Click += (_, _) => PickDesktopBackground("Video", "Videos (*.mp4;*.webm;*.mkv;*.mov;*.wmv;*.avi)|*.mp4;*.webm;*.mkv;*.mov;*.wmv;*.avi|All Files (*.*)|*.*");
            miBg.Items.Add(miBgVid);

            miBg.Items.Add(new Separator());
            var miBgClear = new MenuItem { Header = "Clear / Default Windows Wallpaper", Icon = EmptyStateCard.MakeIcon("fm-restore.png") };
            miBgClear.Click += (_, _) =>
            {
                ConfigService.Current.DesktopWallpaperType = "None";
                ConfigService.Current.DesktopWallpaperSource = "";
                ConfigService.Current.DesktopWallpaperClearedByUser = true;
                ConfigService.Save();
                DesktopWallpaperChanged?.Invoke();
            };
            miBg.Items.Add(miBgClear);
            menu.Items.Add(miBg);

            // On-demand File Explorer (19.8.4, Nia's request): Explorer is
            // never auto-started by Smart DE any more — this menu item (and
            // the guaranteed Start Menu entry) is how a window is opened:
            // a deliberate click only, through the hardened Launch path.
            var miExplorer = new MenuItem { Header = "Open File Explorer", Icon = EmptyStateCard.MakeIcon("fm-folder.png") };
            miExplorer.Click += (_, _) => Win32ShellService.OpenFolder();
            menu.Items.Add(miExplorer);

            var miPersonalize = new MenuItem { Header = "Personalize", Icon = EmptyStateCard.MakeIcon("fm-swatches.png") };
            miPersonalize.Click += (_, _) => Win32ShellService.OpenWindowsSettings("ms-settings:personalization");
            menu.Items.Add(miPersonalize);

            var miDisplay = new MenuItem { Header = "Display Settings", Icon = EmptyStateCard.MakeIcon("fm-props.png") };
            miDisplay.Click += (_, _) => Win32ShellService.OpenWindowsSettings("ms-settings:display");
            menu.Items.Add(miDisplay);

            menu.Items.Add(new Separator());
            var miNativeBg = new MenuItem { Header = "Windows Native Desktop Menu (Shift+Right-Click)...", Icon = EmptyStateCard.MakeIcon("fm-desktop.png") };
            miNativeBg.Click += (_, _) =>
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (NativeShellContextMenuService.ShowForFolderBackground(this, desktopDir))
                        RefreshIcons();
                });
            };
            menu.Items.Add(miNativeBg);

            DesktopCanvas.ContextMenu = menu;
            menu.IsOpen = true;
        }

        private void CreateNewDesktopItem(string desktopDir, bool isFolder, string defaultName, string? content)
        {
            try
            {
                string baseName = isFolder ? defaultName : Path.GetFileNameWithoutExtension(defaultName);
                string ext = isFolder ? "" : Path.GetExtension(defaultName);
                string dest = Path.Combine(desktopDir, defaultName);
                int idx = 2;
                while (Directory.Exists(dest) || File.Exists(dest))
                    dest = Path.Combine(desktopDir, $"{baseName} ({idx++}){ext}");
                if (isFolder) Directory.CreateDirectory(dest);
                else FileClipboard.SaveText(desktopDir, Path.GetFileName(dest), content ?? "");
                RefreshIcons();
            }
            catch (Exception ex) { NotificationService.AddToast("Desktop", "Create Failed", ex.Message); }
        }

        private void PasteClipboardToDesktop(string desktopDir)
        {
            try
            {
                if (FileClipboard.TryRead(out var files, out var isMove))
                {
                    TransferToDesktop(files, desktopDir, isMove);
                }
                else if (Clipboard.ContainsImage())
                {
                    var img = Clipboard.GetImage();
                    if (img != null)
                    {
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(img));
                        FileClipboard.SaveNew(desktopDir, $"Pasted_{DateTime.Now:yyyyMMdd_HHmmss}.png", enc.Save);
                        RefreshIcons();
                    }
                }
                else if (Clipboard.ContainsText())
                {
                    string txt = Clipboard.GetText();
                    if (!string.IsNullOrWhiteSpace(txt))
                    {
                        CreateDesktopUrlOrNote(txt);
                        RefreshIcons();
                    }
                }
            }
            catch (Exception ex) { NotificationService.AddToast("Desktop Paste", "Paste Failed", ex.Message); }
        }

        private void TransferToDesktop(IEnumerable<string> files, string desktopDir, bool isMove)
        {
                    var sources = files.ToList();
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            string destRootFull = Path.GetFullPath(desktopDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                            foreach (string src in sources)
                            {
                                string srcFull = Path.GetFullPath(src.TrimEnd('\\', '/'));
                                string name = Path.GetFileName(srcFull);
                                if (string.IsNullOrWhiteSpace(name)) continue;
                                string normalizedSource = srcFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                                string normalizedDestinationRoot = destRootFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                                if (Directory.Exists(srcFull) &&
                                    (string.Equals(normalizedDestinationRoot, normalizedSource, StringComparison.OrdinalIgnoreCase) ||
                                     normalizedDestinationRoot.StartsWith(normalizedSource + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                                    continue;

                                string dest = Path.Combine(desktopDir, name);
                                if (isMove && string.Equals(srcFull, dest, StringComparison.OrdinalIgnoreCase))
                                    continue; // Cut + Paste onto same Desktop folder is a no-op.
                                int n = 2;
                                while (File.Exists(dest) || Directory.Exists(dest))
                                    dest = Path.Combine(desktopDir, $"{Path.GetFileNameWithoutExtension(name)} ({n++}){Path.GetExtension(name)}");
                                if (Directory.Exists(srcFull))
                                {
                                    if (isMove) Microsoft.VisualBasic.FileIO.FileSystem.MoveDirectory(srcFull, dest);
                                    else Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(srcFull, dest);
                                }
                                else if (File.Exists(srcFull))
                                {
                                    if (isMove) File.Move(srcFull, dest);
                                    else File.Copy(srcFull, dest);
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Dispatcher.BeginInvoke(() => NotificationService.AddToast("Desktop Paste", "Paste Failed", ex.Message));
                        }
                        finally { Dispatcher.BeginInvoke(RefreshIcons); }
                    });
        }

        private static DragDropEffects FileDropEffect(DragEventArgs e)
        {
            bool canCopy = e.AllowedEffects.HasFlag(DragDropEffects.Copy);
            bool canMove = e.AllowedEffects.HasFlag(DragDropEffects.Move);
            if (canMove && (!canCopy || (e.KeyStates & DragDropKeyStates.ShiftKey) != 0)) return DragDropEffects.Move;
            return canCopy ? DragDropEffects.Copy : DragDropEffects.None;
        }

        private static string GetUniqueDesktopDestinationPath(string directory, string name)
        {
            string candidate = Path.Combine(directory, name);
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;

            string stem = Path.GetFileNameWithoutExtension(name);
            string extension = Path.GetExtension(name);
            for (int index = 1; ; index++)
            {
                candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
        }

        private void PromptFileCrypto(string filePath, bool decrypt)
        {
            var win = new Window
            {
                Title = decrypt ? "Decrypt File" : "Encrypt File (AES-256)",
                Width = 380,
                Height = 160,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false
            };
            var root = new Border { Background = ThemeEngine.BlendedBgBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 14), Padding = new Thickness(16) };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = $"{(decrypt ? "Decrypt" : "Encrypt")}: {Path.GetFileName(filePath)}", FontSize = 16.25, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(0, 0, 0, 8) });
            var pb = new PasswordBox { Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 0, 10) };
            sp.Children.Add(pb);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCancel = new Button { Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
            {
                var cSp = new StackPanel { Orientation = Orientation.Horizontal };
                var cImg = EmptyStateCard.MakeIcon("fm-close.png", 11); cImg.Margin = new Thickness(0, 0, 5, 0);
                cSp.Children.Add(cImg); cSp.Children.Add(new TextBlock { Text = "Cancel", VerticalAlignment = VerticalAlignment.Center });
                btnCancel.Content = cSp;
            }
            btnCancel.Click += (_, _) => win.Close();
            var btnOk = new Button { Padding = new Thickness(14, 5, 14, 5), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderBrush = ThemeEngine.AccentBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
            {
                var oSp = new StackPanel { Orientation = Orientation.Horizontal };
                var oImg = EmptyStateCard.MakeIcon(decrypt ? "fm-unlock.png" : "fm-lock.png", 11); oImg.Margin = new Thickness(0, 0, 5, 0);
                oSp.Children.Add(oImg); oSp.Children.Add(new TextBlock { Text = decrypt ? "Decrypt" : "Encrypt", VerticalAlignment = VerticalAlignment.Center });
                btnOk.Content = oSp;
            }
            btnOk.Click += async (_, _) =>
            {
                string pwd = pb.Password;
                if (string.IsNullOrEmpty(pwd)) return;
                btnOk.IsEnabled = false;
                btnCancel.IsEnabled = false;
                try
                {
                    string outFile = await System.Threading.Tasks.Task.Run(() =>
                        decrypt ? FileCryptoService.DecryptFile(filePath, pwd) : FileCryptoService.EncryptFile(filePath, pwd));
                    NotificationService.AddToast("File Vault", decrypt ? "File Decrypted" : "File Encrypted", Path.GetFileName(outFile));
                    RefreshIcons();
                    win.Close();
                }
                catch (Exception ex)
                {
                    btnOk.IsEnabled = true;
                    btnCancel.IsEnabled = true;
                    NotificationService.AddToast("File Vault Error", "Operation Failed", ex.Message);
                }
            };
            btns.Children.Add(btnCancel);
            btns.Children.Add(btnOk);
            sp.Children.Add(btns);
            root.Child = sp;
            win.Content = root;
            win.Show();
            pb.Focus();
        }

        private void PickDesktopBackground(string mode, string filter)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = $"Select Desktop {mode} Background",
                Filter = filter
            };
            if (dlg.ShowDialog() == true)
            {
                if (mode == "Html")
                {
                    ConfigService.Current.DesktopWallpaperType = "Webpage";
                    ConfigService.Current.DesktopWallpaperSource = new Uri(dlg.FileName).AbsoluteUri;
                }
                else
                {
                    ConfigService.Current.DesktopWallpaperType = mode;
                    ConfigService.Current.DesktopWallpaperSource = dlg.FileName;
                }
                ConfigService.Current.SyncWindowsBackgroundWithTheme = false;
                ConfigService.Save();
                DesktopWallpaperChanged?.Invoke();
            }
        }

        private void AddSortOption(MenuItem parent, string header, string sortKey)
        {
            var mi = new MenuItem
            {
                Header = header,
                IsCheckable = true,
                IsChecked = ConfigService.Current.DesktopSortBy == sortKey
            };
            mi.Click += (_, _) => ApplySort(sortKey);
            parent.Items.Add(mi);
        }

        private void DesktopCanvas_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) && !e.Data.GetDataPresent("GrouvyaDesktopIcon") &&
                !e.Data.GetDataPresent("GrouvyaMenuApp") && !e.Data.GetDataPresent("GrouvyaDockItem"))
            {
                e.Effects = FileDropEffect(e);
                e.Handled = true;
                return;
            }
            if (e.Data.GetDataPresent("GrouvyaMenuApp") ||
                e.Data.GetDataPresent("GrouvyaDockItem") ||
                e.Data.GetDataPresent("GrouvyaDesktopIcon") ||
                e.Data.GetDataPresent(DataFormats.UnicodeText) ||
                e.Data.GetDataPresent(DataFormats.Text))
            {
                e.Effects = DragDropEffects.Copy | DragDropEffects.Move;
                e.Handled = true;
            }
        }

        private void DesktopCanvas_Drop(object sender, DragEventArgs e)
        {
            var pos = e.GetPosition(DesktopCanvas);

            if (e.Data.GetDataPresent("GrouvyaMenuApp") &&
                e.Data.GetData("GrouvyaMenuApp") is AppEntry app)
            {
                if (IconHelper.CreateDesktopShortcut(app.Name, app.SourceShortcut ?? app.TargetPath, app.Arguments))
                    RefreshIcons();
            }
            else if (e.Data.GetDataPresent("GrouvyaDockItem") &&
                     e.Data.GetData("GrouvyaDockItem") is DockItemViewModel dockItem)
            {
                if (IconHelper.CreateDesktopShortcut(dockItem.Name, dockItem.ExecutablePath, dockItem.Arguments))
                    RefreshIcons();
            }
            else if (e.Data.GetDataPresent("GrouvyaDesktopIcon") &&
                     e.Data.GetData("GrouvyaDesktopIcon") is DesktopIconItem deskItem &&
                     !deskItem.IsDriveOrShare)
            {
                // 19.9.0 (item E): dropping a fenced icon onto the open
                // desktop drags it OUT of its fence — membership ends, the
                // drop point becomes its free position. (While fences are
                // locked the drag can't start, so this never runs then.)
                var owner = GetFenceForPath(deskItem.FullPath);
                if (owner != null)
                {
                    owner.IconPaths.RemoveAll(p => p.Equals(deskItem.FullPath, StringComparison.OrdinalIgnoreCase));
                    // 19.9.2: drag-out is logged like every other fence
                    // membership change (AddIconToFence already was).
                    AppLog.Write($"Drag: '{deskItem.Name}' dragged OUT of fence '{owner.Title}' onto the desktop.");
                }

                double x = ClampDesktopIconX(pos.X - 42);
                double y = Math.Max(16, pos.Y - 40);
                if (ConfigService.Current.SnapDesktopToGrid)
                {
                    x = ClampDesktopIconX(SnapX(x, SafeDesktopLeftX(), 94));
                    y = SnapY(y, 16, 98);
                }
                GetActivePositions()[deskItem.FullPath] = new DesktopIconPos { X = x, Y = y };
                ConfigService.Save();
                RefreshIcons();
            }
            else if (!e.Data.GetDataPresent("GrouvyaDesktopIcon") &&
                     e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] dropped)
            {
                e.Handled = true;
                var effect = FileDropEffect(e);
                // Never report a move: this transfer runs in the background, so the source must not delete anything.
                e.Effects = effect == DragDropEffects.None ? effect : e.AllowedEffects & DragDropEffects.Copy;
                if (effect != DragDropEffects.None && dropped.Length > 0)
                    TransferToDesktop(dropped, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), effect == DragDropEffects.Move);
            }
            else if ((e.Data.GetDataPresent(DataFormats.UnicodeText) || e.Data.GetDataPresent(DataFormats.Text)) &&
                     (e.Data.GetData(DataFormats.UnicodeText) ?? e.Data.GetData(DataFormats.Text)) is string rawText &&
                     !string.IsNullOrWhiteSpace(rawText))
            {
                e.Handled = true;
                e.Effects = DragDropEffects.None;
                if (e.AllowedEffects.HasFlag(DragDropEffects.Copy) && CreateDesktopUrlOrNote(rawText))
                {
                    e.Effects = DragDropEffects.Copy;
                    RefreshIcons();
                }
            }
        }

        private static bool CreateDesktopUrlOrNote(string text)
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string trimmed = text.Trim();
                if (!trimmed.Contains('\n') && !trimmed.Contains('\r') &&
                    Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    string safeHost = string.Join("_", uri.Host.Split(Path.GetInvalidFileNameChars()));
                    FileClipboard.SaveText(desktop, $"{safeHost}_{DateTime.Now:HHmmss}.url",
                        $"[InternetShortcut]\r\nURL={uri.AbsoluteUri}\r\n");
                }
                else
                {
                    FileClipboard.SaveText(desktop, $"Note_{DateTime.Now:yyyyMMdd_HHmmss}.txt", text);
                }
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Write($"Desktop: text drop could not create a file ({ex.GetType().Name}: {ex.Message}).");
                NotificationService.AddToast("Desktop", "Could not save text", ex.Message);
                return false;
            }
        }

        private void TxtDesktopSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = (TxtDesktopSearch.Text ?? "").Trim();
            foreach (UIElement child in DesktopCanvas.Children)
            {
                if (string.IsNullOrEmpty(q))
                {
                    child.Opacity = 1.0;
                    continue;
                }
                string label = ExtractChildText(child);
                if (child is FrameworkElement fe && fe.Tag is string extra && extra.Length > 0)
                    label += " " + extra;
                child.Opacity = label.Contains(q, StringComparison.OrdinalIgnoreCase) ? 1.0 : 0.22;
            }
        }

        private static string ExtractChildText(DependencyObject obj)
        {
            var sb = new System.Text.StringBuilder();
            CollectChildText(obj, sb);
            return sb.ToString();
        }

        private static void CollectChildText(DependencyObject obj, System.Text.StringBuilder sb)
        {
            if (obj is TextBlock tb && !string.IsNullOrEmpty(tb.Text))
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(tb.Text);
            }
            if (obj is not (Visual or System.Windows.Media.Media3D.Visual3D)) return;
            int count = VisualTreeHelper.GetChildrenCount(obj);
            for (int i = 0; i < count; i++)
                CollectChildText(VisualTreeHelper.GetChild(obj, i), sb);
        }

        private void TxtDesktopSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CloseDesktopSearch();
                e.Handled = true;
            }
        }

        private void BtnCloseDesktopSearch_Click(object sender, RoutedEventArgs e) => CloseDesktopSearch();

        private void CloseDesktopSearch()
        {
            TxtDesktopSearch.Text = "";
            DesktopSearchBar.Visibility = Visibility.Collapsed;
            foreach (UIElement child in DesktopCanvas.Children)
                child.Opacity = 1.0;
        }
    }
}
