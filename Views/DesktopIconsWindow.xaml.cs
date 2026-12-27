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

        public DesktopIconsWindow()
        {
            InitializeComponent();
            Closing += (_, e) => { if (!App.IsShuttingDown) e.Cancel = true; };
            SourceInitialized += (_, _) =>
            {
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
            ThemeEngine.ThemeChanged += () => Dispatcher.BeginInvoke(RefreshIcons);
            ApplyDesktopWallpaper();
            RefreshIcons();
        }

        public void ApplyDesktopWallpaper()
        {
            string type = ConfigService.Current.DesktopWallpaperType;
            string src = ConfigService.Current.DesktopWallpaperSource;

            WallpaperImage.Visibility = Visibility.Collapsed;
            WallpaperImage.Source = null;
            try { WallpaperVideo.Stop(); } catch { }
            WallpaperVideo.Source = null;
            WallpaperVideo.Visibility = Visibility.Collapsed;

            if (string.IsNullOrWhiteSpace(src)) return;

            if (type.Equals("Picture", StringComparison.OrdinalIgnoreCase) && File.Exists(src))
            {
                try
                {
                    var bi = new System.Windows.Media.Imaging.BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bi.UriSource = new Uri(src, UriKind.Absolute);
                    bi.EndInit();
                    WallpaperImage.Source = bi;
                    WallpaperImage.Visibility = Visibility.Visible;
                }
                catch { }
            }
            else if (type.Equals("Video", StringComparison.OrdinalIgnoreCase) && File.Exists(src))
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

        private void PositionToWorkArea()
        {
            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            var source = PresentationSource.FromVisual(this);
            double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            // 19.8.3: the desktop layer starts BELOW the Top Bar — the
            // offset used to be a hard-coded 42 DIP (a single-row bar +
            // 2), so with the always-two-rows bar (80 DIP) the first row
            // of icons rendered UNDER the bar. The offset now comes from
            // the shared EffectiveTopBarHeightDip (the bar's published
            // height, two-row default before it publishes) + a 2 DIP
            // margin. Because the window itself starts below the bar, ALL
            // canvas content inherits the offset: the left icon flow, the
            // smart stacks AND the right-side drive column (all use the
            // same canvas origin). Saved icon positions are relative to
            // this window, so they keep their layout — everything simply
            // sits one bar-height lower than in 19.8.2.
            double topOffset = Win32ShellService.EffectiveTopBarHeightDip + 2;
            Left = bounds.Left / scaleX;
            Top = (bounds.Top / scaleY) + topOffset;
            Width = bounds.Width / scaleX;
            Height = Math.Max(200, (bounds.Height / scaleY) - topOffset - 6);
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
            DesktopCanvas.Children.Clear();
            if (!ConfigService.Current.ShowDesktopIcons) return;

            var desktopItems = AppDiscoveryService.GetDesktopItems();
            if (ConfigService.Current.ShowStoreApps)
            {
                // Microsoft Store apps join the desktop with the same treatment as
                // regular desktop items, deduplicated by display name.
                var existingNames = new HashSet<string>(desktopItems.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var storeItem in AppDiscoveryService.GetStoreAppDesktopItems())
                {
                    if (existingNames.Add(storeItem.Name))
                        desktopItems.Add(storeItem);
                }
            }
            var items = SortDesktopItems(desktopItems, ConfigService.Current.DesktopSortBy);
            const double gridW = 94;
            const double gridH = 98;
            const double originX = 18;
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
                bool pruned = false;
                foreach (var f in ConfigService.Current.DesktopFences)
                {
                    int before = f.IconPaths.Count;
                    f.IconPaths.RemoveAll(p => !validPaths.Contains(p));
                    pruned |= f.IconPaths.Count != before;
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
                    Canvas.SetLeft(stackTile, colX);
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
                foreach (var item in items)
                {
                    if (GetActivePositions().TryGetValue(item.FullPath, out var saved))
                    {
                        item.X = ConfigService.Current.SnapDesktopToGrid ? SnapX(saved.X, originX, gridW) : saved.X;
                        item.Y = ConfigService.Current.SnapDesktopToGrid ? SnapY(saved.Y, originY, gridH) : saved.Y;
                    }
                    else
                    {
                        item.X = colX;
                        item.Y = rowY;
                        rowY += gridH;
                        if (rowY > maxHeight)
                        {
                            rowY = originY;
                            colX += gridW;
                        }
                    }

                    var tile = CreateDesktopTile(item);
                    Canvas.SetLeft(tile, item.X);
                    Canvas.SetTop(tile, item.Y);
                    DesktopCanvas.Children.Add(tile);
                }
            }

            // Render Connected Drives, Network Drives, and Network Shares on the RIGHT side
            var drives = AppDiscoveryService.GetDesktopDrivesAndShares(
                ConfigService.Current.ShowConnectedDrivesOnDesktop,
                ConfigService.Current.ShowNetworkDrivesOnDesktop,
                ConfigService.Current.ShowNetworkSharesOnDesktop);

            if (drives.Count > 0)
            {
                double canvasW = Width > 300 ? Width : 1600;
                double rightX = canvasW - gridW - 14;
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
                CornerRadius = new CornerRadius(12),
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
                    FontSize = 9.5,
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
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                // Deterministic two lines max (2 × 14px), then ellipsis — the full
                // category name is always on the tile tooltip.
                LineHeight = 14,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                MaxHeight = 28,
                Margin = new Thickness(0, 4, 0, 0),
                Effect = IconTextShadow
            };

            stack.Children.Add(previewHost);
            stack.Children.Add(lbl);
            card.Child = stack;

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
                FontSize = 13.5,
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
                        Win32ShellService.Launch(item.FullPath, displayName: item.Name);
                        _stackMenu?.CloseSafe();
                    }
                };
                // 19.9.1: fences render in Stacks mode too, and this is
                // how an icon joins one here (a stack has no free tile
                // to drag): right-click a row → Add to Fence ▸ pick the
                // fence. Dragging the row onto a fence also works — the
                // fence accepts this drag's Copy effect (see the fence
                // DragOver). Drives/shares can't be fenced, as in free
                // mode.
                if (!item.IsDriveOrShare && ConfigService.Current.DesktopFences.Count > 0)
                {
                    var rowMenu = new ContextMenu();
                    var miAdd = new MenuItem
                    {
                        Header = "Add to Fence",
                        IsEnabled = !ConfigService.Current.FencesLocked
                    };
                    foreach (var f in ConfigService.Current.DesktopFences)
                    {
                        var capturedFence = f;
                        var miFence = new MenuItem { Header = f.Title };
                        miFence.Click += (_, _) =>
                        {
                            AddIconToFence(capturedFence, item.FullPath);
                            _stackMenu?.CloseSafe();
                        };
                        miAdd.Items.Add(miFence);
                    }
                    rowMenu.Items.Add(miAdd);
                    row.ContextMenu = rowMenu;
                }
                list.Children.Add(row);
            }
            scroll.Content = list;
            panel.Children.Add(scroll);

            _stackMenu = new QuickFlyoutWindow(panel, 300);
            var pt = anchor.PointToScreen(new Point(0, 0));
            var source = PresentationSource.FromVisual(this);
            double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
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
                CornerRadius = new CornerRadius(10),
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
                FontSize = 11.5,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 15,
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
            card.MouseLeftButtonDown += (_, e) =>
            {
                card.BorderBrush = ThemeEngine.AccentBrush;
                _dragStart = e.GetPosition(DesktopCanvas);
                dragActive = false;
                lockNotified = false;
                _lastClickedPath = item.FullPath;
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
                    Win32ShellService.Launch(item.FullPath, displayName: item.Name);
                    _lastClickedPath = "";
                }
            };

            card.MouseMove += (_, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed && !dragActive)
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
                var menu = new ContextMenu();
                var miOpen = new MenuItem { Header = "Open" };
                miOpen.Click += (_, _) => Win32ShellService.Launch(item.FullPath, displayName: item.Name);
                menu.Items.Add(miOpen);

                if (Directory.Exists(item.FullPath))
                {
                    var miEmoji = new MenuItem { Header = "Set Emoji Folder Icon..." };
                    miEmoji.Click += (_, _) => EmojiFolderIconRequested?.Invoke(item.FullPath);
                    menu.Items.Add(miEmoji);
                }
                else if (File.Exists(item.FullPath))
                {
                    bool isEncrypted = item.FullPath.EndsWith(".sde", StringComparison.OrdinalIgnoreCase);
                    var miCrypto = new MenuItem { Header = isEncrypted ? "🔓 Decrypt .sde File..." : "🔒 Encrypt File (AES-256)..." };
                    miCrypto.Click += (_, _) => PromptFileCrypto(item.FullPath, decrypt: isEncrypted);
                    menu.Items.Add(miCrypto);
                }

                bool isShellItem = item.FullPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
                if (!isShellItem)
                {
                    var miQuickLook = new MenuItem { Header = "Quick Look (Space)" };
                    miQuickLook.Click += (_, _) => QuickLookRequested?.Invoke(item.FullPath);
                    menu.Items.Add(miQuickLook);
                }

                var miPin = new MenuItem { Header = "Pin to Dock" };
                miPin.Click += (_, _) => PinToDockRequested?.Invoke(item.Name, item.TargetPath, item.Arguments);
                menu.Items.Add(miPin);

                if (!isShellItem)
                {
                    var miExplorer = new MenuItem { Header = "Show in Explorer" };
                    miExplorer.Click += (_, _) => Win32ShellService.RevealInFileManager(item.FullPath);
                    menu.Items.Add(miExplorer);
                }

                card.ContextMenu = menu;
                menu.IsOpen = true;
            };

            return card;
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
                var fence = new DesktopFence
                {
                    Title = "New Fence",
                    X = SnapX(120 + 36 * (n % 5), 18, 94),
                    Y = SnapY(56 + 36 * (n % 5), 16, 98),
                    Width = 340,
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
            fence.IconPaths = sorted.Select(i => i.FullPath).ToList();
            ConfigService.Save();
            RefreshIcons();
        }

        private void DiscardFence(DesktopFence fence)
        {
            if (ConfigService.Current.FencesLocked) return;
            var ask = MessageBox.Show(
                $"Discard the fence \"{fence.Title}\"?\n\nIts {fence.IconPaths.Count} icon(s) return to the desktop — nothing is deleted.",
                "Smart DE — Discard Fence",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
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
                FontSize = 12.5,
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
                CornerRadius = new CornerRadius(classic ? 10 : 15),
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
                FontSize = 12.5,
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
                    Child = new TextBlock { Text = memberItems.Count.ToString(), FontSize = 9.5, FontWeight = FontWeights.Bold, Foreground = ThemeEngine.TextBrush }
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
                        Child = new TextBlock { Text = glyph, FontSize = 8, FontWeight = FontWeights.Bold, Foreground = ThemeEngine.TextBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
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
                        FontSize = 10,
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
                    FontSize = 11.5,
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
                        root.BorderBrush = ThemeEngine.AccentBrush;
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
                dragOverLogged = false;
            };
            root.Drop += (_, e) =>
            {
                root.BorderBrush = ThemeEngine.BorderBrush;
                dragOverLogged = false;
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
                fence.X = Math.Max(0, fenceStartX + (pos.X - headerDragStart.Value.X));
                fence.Y = Math.Max(0, fenceStartY + (pos.Y - headerDragStart.Value.Y));
                Canvas.SetLeft(root, fence.X);
                Canvas.SetTop(root, fence.Y);
            };
            header.MouseLeftButtonUp += (_, _) =>
            {
                if (headerDragStart == null) return;
                headerDragStart = null;
                header.ReleaseMouseCapture();
                fence.X = SnapX(fence.X, 18, 94);
                fence.Y = SnapY(fence.Y, 16, 98);
                Canvas.SetLeft(root, fence.X);
                Canvas.SetTop(root, fence.Y);
                ConfigService.Save();
            };
            header.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                var menu = new ContextMenu();
                var miRename = new MenuItem { Header = "Rename Fence", IsEnabled = !locked };
                miRename.Click += (_, _) => BeginFenceRename(fence, titleText);
                menu.Items.Add(miRename);
                var miRoll = new MenuItem { Header = fence.IsCollapsed ? "Expand Fence" : "Roll Up Fence" };
                miRoll.Click += (_, _) =>
                {
                    fence.IsCollapsed = !fence.IsCollapsed;
                    scroll.Visibility = fence.IsCollapsed ? Visibility.Collapsed : Visibility.Visible;
                    root.Height = fence.IsCollapsed ? double.NaN : fence.Height;
                    ConfigService.Save();
                };
                menu.Items.Add(miRoll);
                var miOrganise = new MenuItem { Header = "Organise Icons", IsEnabled = !locked };
                miOrganise.Click += (_, _) => OrganiseFence(fence);
                menu.Items.Add(miOrganise);
                menu.Items.Add(new Separator());
                var miLock = new MenuItem
                {
                    Header = "Lock Fences",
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
                var miDiscard = new MenuItem { Header = "Discard Fence", IsEnabled = !locked };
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
                        Math.Max(188, DesktopCanvas.ActualWidth - fence.X));
                    root.Width = fence.Width;
                }
                if (resizeH)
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
                double right = SnapX(fence.X + fence.Width, 18, 94);
                double bottom = SnapY(fence.Y + fence.Height, 16, 98);
                fence.Width = Math.Max(188, right - fence.X);
                fence.Height = Math.Max(150, bottom - fence.Y);
                root.Width = fence.Width;
                root.Height = fence.Height;
                ConfigService.Save();
            };
        }

        private void DesktopCanvas_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            var menu = new ContextMenu();
            var miSmart = new MenuItem
            {
                Header = "Smart Category Stacks",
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

            var miAlign = new MenuItem { Header = "Stack Icons to Grid" };
            miAlign.Click += (_, _) => AlignAllToGrid();
            menu.Items.Add(miAlign);

            var miSnap = new MenuItem { Header = "Auto-Snap to Grid", IsCheckable = true, IsChecked = ConfigService.Current.SnapDesktopToGrid };
            miSnap.Click += (_, _) =>
            {
                ConfigService.Current.SnapDesktopToGrid = !ConfigService.Current.SnapDesktopToGrid;
                ConfigService.Save();
                RefreshIcons();
            };
            menu.Items.Add(miSnap);

            var miSort = new MenuItem { Header = "Sort by" };
            AddSortOption(miSort, "Name", "Name");
            AddSortOption(miSort, "Type", "Type");
            AddSortOption(miSort, "Size", "Size");
            AddSortOption(miSort, "Last Used", "LastUsed");
            AddSortOption(miSort, "Creation Date", "CreationDate");
            menu.Items.Add(miSort);

            menu.Items.Add(new Separator());
            var miRefresh = new MenuItem { Header = "Refresh Desktop Icons" };
            miRefresh.Click += (_, _) => RefreshIcons();
            menu.Items.Add(miRefresh);

            // 19.9.0 (item E): fences — create + global lock, right in the
            // desktop menu (the lock also lives in Settings → Desktop &
            // Dock and in every fence's header menu).
            var miNewFence = new MenuItem
            {
                Header = "New Fence",
                IsEnabled = !ConfigService.Current.FencesLocked
            };
            miNewFence.Click += (_, _) => CreateNewFence();
            menu.Items.Add(miNewFence);

            var miLockFences = new MenuItem
            {
                Header = "Lock Fences",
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

            var miRun = new MenuItem { Header = "Run..." };
            miRun.Click += (_, _) => RunDialogRequested?.Invoke();
            menu.Items.Add(miRun);

            var miTerminalHere = new MenuItem { Header = "Open Terminal Here" };
            miTerminalHere.Click += (_, _) => Win32ShellService.Launch("wt.exe",
                $"-d \"{Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)}\"");
            menu.Items.Add(miTerminalHere);

            var miThemes = new MenuItem { Header = "Billtracker Themes & Settings" };
            miThemes.Click += (_, _) => ThemesSettingsRequested?.Invoke();
            menu.Items.Add(miThemes);

            var miBg = new MenuItem { Header = "Desktop Background" };
            var miBgPic = new MenuItem { Header = "Choose Picture..." };
            miBgPic.Click += (_, _) => PickDesktopBackground("Picture", "Images (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|All Files (*.*)|*.*");
            miBg.Items.Add(miBgPic);

            var miBgVid = new MenuItem { Header = "Choose Video..." };
            miBgVid.Click += (_, _) => PickDesktopBackground("Video", "Videos (*.mp4;*.webm;*.mkv;*.mov;*.wmv;*.avi)|*.mp4;*.webm;*.mkv;*.mov;*.wmv;*.avi|All Files (*.*)|*.*");
            miBg.Items.Add(miBgVid);

            var miBgHtml = new MenuItem { Header = "Choose HTML File..." };
            miBgHtml.Click += (_, _) => PickDesktopBackground("Html", "HTML Files (*.html;*.htm)|*.html;*.htm|All Files (*.*)|*.*");
            miBg.Items.Add(miBgHtml);

            var miBgWeb = new MenuItem { Header = "Enter Web URL..." };
            miBgWeb.Click += (_, _) => PromptWebUrlBackground();
            miBg.Items.Add(miBgWeb);

            var miPresets = new MenuItem { Header = "Live Canvas Presets" };
            foreach (var presetName in WebWallpaperPresets.PresetNames)
            {
                string captured = presetName;
                var miPreset = new MenuItem { Header = captured };
                miPreset.Click += (_, _) =>
                {
                    ConfigService.Current.DesktopWallpaperType = "Webpage";
                    ConfigService.Current.DesktopWallpaperSource = $"preset:{captured}";
                    ConfigService.Save();
                    DesktopWallpaperChanged?.Invoke();
                };
                miPresets.Items.Add(miPreset);
            }
            miBg.Items.Add(miPresets);

            miBg.Items.Add(new Separator());
            var miBgClear = new MenuItem { Header = "Clear / Default Windows Wallpaper" };
            miBgClear.Click += (_, _) =>
            {
                ConfigService.Current.DesktopWallpaperType = "None";
                ConfigService.Current.DesktopWallpaperSource = "";
                ConfigService.Save();
                DesktopWallpaperChanged?.Invoke();
            };
            miBg.Items.Add(miBgClear);
            menu.Items.Add(miBg);

            menu.Items.Add(new Separator());
            var miUser = new MenuItem { Header = "Open User Folder" };
            miUser.Click += (_, _) => Win32ShellService.OpenUserFolder();
            menu.Items.Add(miUser);

            // On-demand File Explorer (19.8.4, Nia's request): Explorer is
            // never auto-started by Smart DE any more — this menu item (and
            // the guaranteed Start Menu entry) is how a window is opened:
            // a deliberate click only, through the hardened Launch path.
            var miExplorer = new MenuItem { Header = "Open File Explorer" };
            miExplorer.Click += (_, _) => Win32ShellService.OpenFolder();
            menu.Items.Add(miExplorer);

            var miSettings = new MenuItem { Header = "Windows Settings" };
            miSettings.Click += (_, _) => Win32ShellService.OpenWindowsSettings();
            menu.Items.Add(miSettings);

            var miControl = new MenuItem { Header = "Control Panel" };
            miControl.Click += (_, _) => Win32ShellService.OpenControlPanel();
            menu.Items.Add(miControl);

            var miGod = new MenuItem { Header = "God Mode" };
            miGod.Click += (_, _) => Win32ShellService.OpenGodMode();
            menu.Items.Add(miGod);

            var miPersonalize = new MenuItem { Header = "Personalize" };
            miPersonalize.Click += (_, _) => Win32ShellService.OpenWindowsSettings("ms-settings:personalization");
            menu.Items.Add(miPersonalize);

            var miDisplay = new MenuItem { Header = "Display Settings" };
            miDisplay.Click += (_, _) => Win32ShellService.OpenWindowsSettings("ms-settings:display");
            menu.Items.Add(miDisplay);

            DesktopCanvas.ContextMenu = menu;
            menu.IsOpen = true;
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
            var root = new Border { Background = ThemeEngine.BlendedBgBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(16) };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = $"{(decrypt ? "Decrypt" : "Encrypt")}: {Path.GetFileName(filePath)}", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(0, 0, 0, 8) });
            var pb = new PasswordBox { Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 0, 10) };
            sp.Children.Add(pb);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCancel = new Button { Content = "Cancel", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
            btnCancel.Click += (_, _) => win.Close();
            var btnOk = new Button { Content = decrypt ? "Decrypt" : "Encrypt", Padding = new Thickness(14, 5, 14, 5), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderBrush = ThemeEngine.AccentBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
            btnOk.Click += (_, _) =>
            {
                string pwd = pb.Password;
                if (string.IsNullOrEmpty(pwd)) return;
                try
                {
                    string outFile = decrypt ? FileCryptoService.DecryptFile(filePath, pwd) : FileCryptoService.EncryptFile(filePath, pwd);
                    NotificationService.AddToast("File Vault", decrypt ? "File Decrypted" : "File Encrypted", Path.GetFileName(outFile));
                    RefreshIcons();
                    win.Close();
                }
                catch (Exception ex)
                {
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
                ConfigService.Save();
                DesktopWallpaperChanged?.Invoke();
            }
        }

        private void PromptWebUrlBackground()
        {
            var win = new Window
            {
                Title = "Set Webpage Desktop Background",
                Width = 440,
                Height = 165,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false
            };

            var root = new Border
            {
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16)
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = "Enter Webpage URL or Local HTML Path:",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(0, 0, 0, 8)
            });
            var tb = new TextBox
            {
                Text = ConfigService.Current.DesktopWallpaperType == "Webpage" ? ConfigService.Current.DesktopWallpaperSource : "https://",
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 12)
            };
            sp.Children.Add(tb);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = new Button
            {
                Content = "Cancel",
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0, 0, 8, 0),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                Cursor = Cursors.Hand
            };
            cancelBtn.Click += (_, _) => win.Close();

            var applyBtn = new Button
            {
                Content = "Apply",
                Padding = new Thickness(14, 5, 14, 5),
                Background = ThemeEngine.AccentBrush,
                Foreground = ThemeEngine.ContrastOnAccentBrush,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            applyBtn.Click += (_, _) =>
            {
                string url = tb.Text.Trim();
                if (!string.IsNullOrEmpty(url))
                {
                    ConfigService.Current.DesktopWallpaperType = "Webpage";
                    ConfigService.Current.DesktopWallpaperSource = url;
                    ConfigService.Save();
                    DesktopWallpaperChanged?.Invoke();
                }
                win.Close();
            };
            tb.KeyDown += (_, ke) =>
            {
                if (ke.Key == Key.Enter) applyBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                else if (ke.Key == Key.Escape) win.Close();
            };
            btnRow.Children.Add(cancelBtn);
            btnRow.Children.Add(applyBtn);
            sp.Children.Add(btnRow);
            root.Child = sp;
            win.Content = root;
            win.Show();
            tb.Focus();
            tb.SelectAll();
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
                if (IconHelper.CreateDesktopShortcut(app.Name, app.TargetPath, app.Arguments))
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

                double x = Math.Max(18, pos.X - 42);
                double y = Math.Max(16, pos.Y - 40);
                if (ConfigService.Current.SnapDesktopToGrid)
                {
                    x = SnapX(x, 18, 94);
                    y = SnapY(y, 16, 98);
                }
                GetActivePositions()[deskItem.FullPath] = new DesktopIconPos { X = x, Y = y };
                ConfigService.Save();
                RefreshIcons();
            }
            else if ((e.Data.GetDataPresent(DataFormats.UnicodeText) || e.Data.GetDataPresent(DataFormats.Text)) &&
                     (e.Data.GetData(DataFormats.UnicodeText) ?? e.Data.GetData(DataFormats.Text)) is string rawText &&
                     !string.IsNullOrWhiteSpace(rawText))
            {
                CreateDesktopUrlOrNote(rawText.Trim());
                RefreshIcons();
            }
        }

        private static void CreateDesktopUrlOrNote(string text)
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    string safeHost = string.Join("_", uri.Host.Split(Path.GetInvalidFileNameChars()));
                    string path = Path.Combine(desktop, $"{safeHost}_{DateTime.Now:HHmmss}.url");
                    File.WriteAllText(path, $"[InternetShortcut]\r\nURL={uri}\r\n");
                }
                else
                {
                    string path = Path.Combine(desktop, $"Note_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
                    File.WriteAllText(path, text);
                }
            }
            catch (Exception ex)
            {
                // 19.9.2: the last silent failure on a drop path — a
                // text drop that couldn't write its .url/.txt file
                // vanished without a trace. Logged now (19.9.1 AppLog
                // pattern); the drop itself stays best-effort.
                AppLog.Write($"Desktop: text drop could not create a file ({ex.GetType().Name}: {ex.Message}).");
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
                child.Opacity = label.Contains(q, StringComparison.OrdinalIgnoreCase) ? 1.0 : 0.22;
            }
        }

        private static string ExtractChildText(DependencyObject obj)
        {
            if (obj is TextBlock tb && !string.IsNullOrEmpty(tb.Text)) return tb.Text;
            int count = VisualTreeHelper.GetChildrenCount(obj);
            for (int i = 0; i < count; i++)
            {
                string t = ExtractChildText(VisualTreeHelper.GetChild(obj, i));
                if (!string.IsNullOrEmpty(t)) return t;
            }
            return "";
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
