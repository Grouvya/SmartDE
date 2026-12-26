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
        private DateTime _lastClickTime;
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
            };
            ThemeEngine.ThemeChanged += () => Dispatcher.Invoke(RefreshIcons);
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
                var miniImg = new Image { Source = gi.Icon, Width = 17, Height = 17, Margin = new Thickness(1) };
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
                    var img = new Image { Source = item.Icon, Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) };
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
                            DragDrop.DoDragDrop(row, data, DragDropEffects.Copy);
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
                Source = item.Icon,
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

            card.MouseLeftButtonDown += (_, e) =>
            {
                card.BorderBrush = ThemeEngine.AccentBrush;
                _dragStart = e.GetPosition(DesktopCanvas);
                var now = DateTime.UtcNow;
                if (_lastClickedPath == item.FullPath && (now - _lastClickTime).TotalMilliseconds < 450)
                {
                    Win32ShellService.Launch(item.FullPath, displayName: item.Name);
                    _lastClickedPath = "";
                }
                else
                {
                    _lastClickedPath = item.FullPath;
                    _lastClickTime = now;
                }
            };

            card.MouseMove += (_, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed)
                {
                    var pos = e.GetPosition(DesktopCanvas);
                    if (Math.Abs(pos.X - _dragStart.X) > 10 || Math.Abs(pos.Y - _dragStart.Y) > 10)
                    {
                        var data = new DataObject();
                        data.SetData("GrouvyaDesktopIcon", item);
                        DragDrop.DoDragDrop(card, data, DragDropEffects.Copy | DragDropEffects.Move);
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
                    miExplorer.Click += (_, _) => Win32ShellService.Launch("explorer.exe", $"/select,\"{item.FullPath}\"");
                    menu.Items.Add(miExplorer);
                }

                card.ContextMenu = menu;
                menu.IsOpen = true;
            };

            return card;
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
            miExplorer.Click += (_, _) => Win32ShellService.Launch("explorer.exe");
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
            miPersonalize.Click += (_, _) => Win32ShellService.Launch("ms-settings:personalization");
            menu.Items.Add(miPersonalize);

            var miDisplay = new MenuItem { Header = "Display Settings" };
            miDisplay.Click += (_, _) => Win32ShellService.Launch("ms-settings:display");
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
            catch { }
        }
    }
}
