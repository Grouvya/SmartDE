using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class ResourceMonitorWindow : Window
    {
        private readonly DispatcherTimer _timer;
        private readonly List<double> _cpuHist = new();
        private readonly List<double> _gpuHist = new();
        private readonly List<double> _ramHist = new();
        private readonly List<double> _netHist = new();
        private List<PortEntry> _cachedPorts = new();
        private string? _portScanError;
        private List<StartupEntry> _cachedStartup = new();
        private bool _portsLoading;
        private bool _startupLoading;
        private bool _topProcsInFlight;
        private bool _statsInFlight;
        private bool _portsReloadQueued;
        private bool _startupReloadQueued;
        private long _hiddenAtTicks;
        private long _lastPortRefreshTicks;
        private string? _diskSignature;
        private List<(int Pid, long Mem, string Name, long Start)> _shownProcs = new();
        private readonly List<TextBlock> _procMemLabels = new();
        private GrouvyaDesktop.Models.SystemStatsSnapshot? _lastStats;
        private const int MaxPoints = 30;
        private const int MaxPortRows = 200;

        public ResourceMonitorWindow()
        {
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this, preferredWidth: 980, preferredHeight: 680);
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
            ApplyTheme();
            Action themeHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) =>
            {
                ThemeEngine.ThemeChanged -= themeHandler;
                _timer?.Stop();
            };

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, _) =>
            {
                RefreshStats();
                if (PanelPorts.Visibility == Visibility.Visible && !_portsLoading &&
                    Environment.TickCount64 - _lastPortRefreshTicks >= 4000)
                {
                    _lastPortRefreshTicks = Environment.TickCount64;
                    RefreshPortsList();
                }
            };
            KeyDown += (_, e) => { if (e.Key == Key.Escape) { Hide(); e.Handled = true; } };
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    if (_hiddenAtTicks != 0 && Environment.TickCount64 - _hiddenAtTicks > 10000)
                    {
                        _cpuHist.Clear(); _gpuHist.Clear(); _ramHist.Clear(); _netHist.Clear();
                    }
                    UiAnimationHelper.AnimatePopIn(this, 160);
                    UpdateUptime();
                    RefreshStats();
                    _timer.Start();
                    if (PanelPorts.Visibility == Visibility.Visible) RefreshPortsList();
                    else if (PanelStartup.Visibility == Visibility.Visible) RefreshStartupList();
                    else if (PanelCleanup.Visibility == Visibility.Visible) _ = RefreshStorageDriveSummaryAsync();
                }
                else
                {
                    _timer.Stop();
                    _hiddenAtTicks = Environment.TickCount64;
                }
            };
        }

        private void UpdateUptime()
        {
            var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            TxtSysUptime.Text = $"Uptime: {(int)up.TotalHours}h {up.Minutes}m  •  {Environment.ProcessorCount} CPUs";
        }

        /// <summary>Keeps the press from reaching the window's DragMove handler, which would swallow the click.</summary>
        private static void MakeClickable(Border card, Action onClick)
        {
            card.Cursor = Cursors.Hand;
            card.MouseLeftButtonDown += (_, e) => { card.Tag = true; e.Handled = true; };
            card.MouseLeave += (_, _) => card.Tag = null;
            card.MouseLeftButtonUp += (_, e) =>
            {
                if (card.Tag is not true) return;
                card.Tag = null;
                e.Handled = true;
                onClick();
            };
        }

        private static void CopyWithToast(string app, string title, string body, string text)
        {
            if (ClipboardService.CopyToClipboard(text)) NotificationService.AddToast(app, title, body);
            else NotificationService.AddToast(app, "Copy Failed", "The clipboard is busy. Try again.");
        }

        private static TextBlock ListNote(string text) => new()
        {
            Text = text,
            Foreground = ThemeEngine.TextSecondaryBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 8, 4, 8)
        };

        private async System.Threading.Tasks.Task EndProcessAsync(int pid, string name, long startTimeTicks = 0)
        {
            if (EmberMessageDialog.Show(this, $"Force {name} (PID {pid}) to close? Unsaved work in it will be lost.",
                "End process?", MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "Resources", isDanger: true) != MessageBoxResult.Yes) return;
            var (ok, error) = await System.Threading.Tasks.Task.Run(() => (PortAndStartupService.TryEndProcess(pid, name, startTimeTicks, out string err), err));
            if (!ok) NotificationService.AddToast("Task Manager", "Cannot End Process", error);
        }

        public void OpenNearTopRight()
        {
            var wa = ContentAwareWindowHelper.SizeBelowTopBar(this, Width, Height, 20);
            Left = Math.Max(wa.Left + 8, wa.Right - Width - 16);
            Top = wa.Top + 8;
            Show();
            Activate();
        }

        public void ApplyTheme()
        {
            RootBorder.Background = ThemeEngine.BlendedBgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;

            var fg = ThemeEngine.TextBrush;
            var fgSec = ThemeEngine.TextSecondaryBrush;
            var surf = ThemeEngine.SurfaceBrush;
            var border = ThemeEngine.BorderBrush;

            TxtTitle.Foreground = fg;
            ImgResTitleIcon.Source = EmptyStateCard.GetIcon("fm-chart.png");
            IconResStats.Source = EmptyStateCard.GetIcon("fm-chart.png");
            IconResPorts.Source = EmptyStateCard.GetIcon("fm-ports.png");
            IconResStartup.Source = EmptyStateCard.GetIcon("fm-rocket.png");
            IconResCleanup.Source = EmptyStateCard.GetIcon("fm-broom.png");
            IconResGpu.Source = EmptyStateCard.GetIcon("fm-gpu.png");
            IconResRam.Source = EmptyStateCard.GetIcon("fm-ram.png");
            IconResNet.Source = EmptyStateCard.GetIcon("fm-network.png");
            IconResDisks.Source = EmptyStateCard.GetIcon("fm-storage-bar.png");
            IconResTopProcs.Source = EmptyStateCard.GetIcon("fm-process.png");
            IconResCopyProcs.Source = EmptyStateCard.GetIcon("fm-copy.png");
            IconResRefreshPorts.Source = EmptyStateCard.GetIcon("fm-sync.png");
            IconResRefreshStartup.Source = EmptyStateCard.GetIcon("fm-sync.png");
            IconResLargeFiles.Source = EmptyStateCard.GetIcon("fm-search.png");
            IconResCleanTemp.Source = EmptyStateCard.GetIcon("fm-broom.png");
            IconResCopySpecs.Source = EmptyStateCard.GetIcon("fm-copy.png");
            IconResTaskMgr.Source = EmptyStateCard.GetIcon("fm-process.png");
            IconResMonitor.Source = EmptyStateCard.GetIcon("fm-chart.png");
            LblCpu.Foreground = fgSec;
            LblGpu.Foreground = fgSec;
            LblRam.Foreground = fgSec;
            LblNet.Foreground = fgSec;
            LblDisks.Foreground = fg;
            TxtCpuName.Foreground = fgSec;
            TxtGpuName.Foreground = fgSec;
            TxtRamDetail.Foreground = fgSec;
            TxtNetAdapter.Foreground = fgSec;

            TxtCpuVal.Foreground = ThemeEngine.AccentBrush;
            TxtGpuVal.Foreground = ThemeEngine.SuccessBrush;
            TxtRamVal.Foreground = ThemeEngine.WarningBrush;
            TxtNetDown.Foreground = ThemeEngine.SuccessBrush;
            TxtNetUp.Foreground = ThemeEngine.AccentBrush;

            bool classic = ThemeEngine.IsClassicRetroMode;
            RootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            RootBorder.CornerRadius = new CornerRadius(classic ? 0 : 16);
            RootBorder.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 5, Opacity = 0.45 };
            foreach (var card in new[] { CardCpu, CardGpu, CardRam, CardNet, CardDisks, CardProcesses, TabPillBar })
            {
                card.Background = surf;
                card.BorderBrush = border;
                card.BorderThickness = new Thickness(classic ? 1.5 : 1);
                card.CornerRadius = new CornerRadius(classic ? 8 : 12);
            }
            StorageSummaryCard.Background = surf;
            StorageSummaryCard.BorderBrush = border;
            foreach (var driveCard in StorageDriveCards.Children.OfType<Border>())
            {
                driveCard.Background = ThemeEngine.InputBrush;
                driveCard.BorderBrush = border;
                if (driveCard.Child is StackPanel driveStack)
                {
                    foreach (var text in driveStack.Children.OfType<TextBlock>()) text.Foreground = fg;
                    foreach (var bar in driveStack.Children.OfType<ProgressBar>()) bar.Foreground = ThemeEngine.AccentBrush;
                }
            }
            ProgCpu.Background = ThemeEngine.BgBrush;
            ProgCpu.Foreground = ThemeEngine.AccentBrush;
            ProgGpu.Background = ThemeEngine.BgBrush;
            ProgGpu.Foreground = ThemeEngine.SuccessBrush;
            ProgRam.Background = ThemeEngine.BgBrush;
            ProgRam.Foreground = ThemeEngine.WarningBrush;

            foreach (var btn in new[] { BtnClose, BtnCopyProcs, BtnTaskMgr, BtnResMon,
                BtnRefreshPorts, BtnRefreshStartup, BtnOpenStartupFolder, BtnScanStorage, BtnScanLargeFiles, BtnCleanTemp, BtnEmptyRecycle, BtnCopySpecs })
            {
                btn.Background = surf;
                btn.Foreground = fg;
                btn.BorderBrush = border;
            }
            UpdateTabButtons(PanelStats.Visibility == Visibility.Visible ? 0 : PanelPorts.Visibility == Visibility.Visible ? 1 : PanelStartup.Visibility == Visibility.Visible ? 2 : 3);
            TxtCleanupStatus.Foreground = fgSec;
            TxtSysUptime.Foreground = fgSec;
            UpdateUptime();
            _diskSignature = null;
            _shownProcs = new();
            if (PanelPorts.Visibility == Visibility.Visible) RenderPortsList();
            if (PanelStartup.Visibility == Visibility.Visible) RenderStartupList();
            TxtPortFilter.Background = surf;
            TxtPortFilter.Foreground = fg;
            TxtPortFilter.BorderBrush = border;
            TxtPortFilterPlaceholder.Foreground = fgSec;
            TxtStartupFilter.Background = surf;
            TxtStartupFilter.Foreground = fg;
            TxtStartupFilter.BorderBrush = border;
            TxtStartupFilterPlaceholder.Foreground = fgSec;
        }

        private void UpdateTabButtons(int activeIdx)
        {
            var tabs = new[] { BtnTabStats, BtnTabPorts, BtnTabStartup, BtnTabCleanup };
            for (int i = 0; i < tabs.Length; i++)
            {
                bool active = i == activeIdx;
                tabs[i].Background = active ? ThemeEngine.AccentBrush : Brushes.Transparent;
                tabs[i].Foreground = active ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
                tabs[i].BorderBrush = active ? ThemeEngine.AccentBrush : Brushes.Transparent;
            }
        }

        private void BtnTabStats_Click(object sender, RoutedEventArgs e)
        {
            PanelStats.Visibility = Visibility.Visible;
            PanelPorts.Visibility = Visibility.Collapsed;
            PanelStartup.Visibility = Visibility.Collapsed;
            PanelCleanup.Visibility = Visibility.Collapsed;
            UpdateTabButtons(0);
            RefreshStats();
        }

        private void BtnTabPorts_Click(object sender, RoutedEventArgs e)
        {
            PanelStats.Visibility = Visibility.Collapsed;
            PanelPorts.Visibility = Visibility.Visible;
            PanelStartup.Visibility = Visibility.Collapsed;
            PanelCleanup.Visibility = Visibility.Collapsed;
            UpdateTabButtons(1);
            RefreshPortsList();
        }

        private void BtnTabStartup_Click(object sender, RoutedEventArgs e)
        {
            PanelStats.Visibility = Visibility.Collapsed;
            PanelPorts.Visibility = Visibility.Collapsed;
            PanelStartup.Visibility = Visibility.Visible;
            PanelCleanup.Visibility = Visibility.Collapsed;
            UpdateTabButtons(2);
            RefreshStartupList();
        }

        private void BtnTabCleanup_Click(object sender, RoutedEventArgs e)
        {
            PanelStats.Visibility = Visibility.Collapsed;
            PanelPorts.Visibility = Visibility.Collapsed;
            PanelStartup.Visibility = Visibility.Collapsed;
            PanelCleanup.Visibility = Visibility.Visible;
            UpdateTabButtons(3);
            _ = RefreshStorageDriveSummaryAsync();
            ScanStorageAsync();
        }

        private async System.Threading.Tasks.Task RefreshStorageDriveSummaryAsync()
        {
            try
            {
                var disks = await System.Threading.Tasks.Task.Run(() => SystemMonitorService.GetDisks(fresh: true));
                StorageDriveCards.Children.Clear();
                if (disks.Count == 0)
                {
                    StorageDriveCards.Children.Add(new TextBlock
                    {
                        Text = "No ready fixed or removable drives were found.",
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        Margin = new Thickness(2)
                    });
                    return;
                }

                foreach (var disk in disks)
                {
                    var cardStack = new StackPanel();
                    cardStack.Children.Add(new TextBlock
                    {
                        Text = $"{disk.Name}  ·  {disk.Label}",
                        FontSize = 14.375,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemeEngine.TextBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    cardStack.Children.Add(new TextBlock
                    {
                        Text = $"{disk.UsedGb:F1} GB used of {disk.TotalGb:F1} GB",
                        FontSize = 13.125,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        Margin = new Thickness(0, 3, 0, 5)
                    });
                    cardStack.Children.Add(new ProgressBar
                    {
                        Minimum = 0,
                        Maximum = 100,
                        Value = Math.Clamp(disk.UsedPercent, 0, 100),
                        Height = 6,
                        Foreground = ThemeEngine.AccentBrush,
                        Background = ThemeEngine.SurfaceBrush
                    });
                    StorageDriveCards.Children.Add(new Border
                    {
                        Width = 215,
                        Background = ThemeEngine.InputBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(9),
                        Margin = new Thickness(0, 0, 8, 4),
                        Child = cardStack
                    });
                }
            }
            catch (Exception ex)
            {
                StorageDriveCards.Children.Clear();
                StorageDriveCards.Children.Add(new TextBlock
                {
                    Text = $"Drive usage could not be read: {ex.Message}",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }

        private void BtnScanStorage_Click(object sender, RoutedEventArgs e)
        {
            _ = RefreshStorageDriveSummaryAsync();
            ScanStorageAsync();
        }

        private int _storageRequest;
        private bool _cleanupRunning;

        private async void ScanStorageAsync()
        {
            if (_cleanupRunning) return;
            int request = ++_storageRequest;
            // async-void guard (19.8.7 sweep): a scan failure must land in the
            // status line, not escape to the app-level handler and leave the
            // window stuck on "Scanning…" forever.
            try { await ScanStorageCoreAsync(request); }
            catch (Exception ex) { if (request == _storageRequest) TxtCleanupStatus.Text = $"Storage scan failed: {ex.Message}"; }
        }

        private async System.Threading.Tasks.Task ScanStorageCoreAsync(int request)
        {
            TxtCleanupStatus.Text = "Scanning user folders and temp storage...";
            CleanupListPanel.Children.Clear();
            var (folders, tempBytes) = await System.Threading.Tasks.Task.Run(() =>
                (StorageCleanupService.GetTopUserFolders(12), StorageCleanupService.GetTempSizeBytes()));
            if (request != _storageRequest) return;

            TxtCleanupStatus.Text = $"Temp files: {StorageCleanupService.FormatBytes(tempBytes)}  •  Top user folders:";
            long maxSz = Math.Max(1, folders.FirstOrDefault()?.SizeBytes ?? 1);
            long totalScanned = Math.Max(1, folders.Sum(f => f.SizeBytes) + tempBytes);

            // Ember Storage Analyzer stacked segment bar + legend (#35)
            string[] segColors = { "#FFAD75", "#88DDC1", "#9EC8E1", "#CAB7F4", "#373B3F" };
            var segGrid = new Grid { Height = 22, Margin = new Thickness(0, 0, 0, 8) };
            var legendWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            var top4 = folders.Take(4).ToList();
            for (int si = 0; si < top4.Count; si++)
            {
                var tf = top4[si];
                var colBrush = ThemeEngine.BrushFromHex(segColors[si % segColors.Length]);
                segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, tf.SizeBytes), GridUnitType.Star) });
                var seg = new Border { Background = colBrush, CornerRadius = new CornerRadius(4), Margin = new Thickness(si == 0 ? 0 : 2, 0, 0, 0), ToolTip = $"{tf.Name}: {StorageCleanupService.FormatBytes(tf.SizeBytes)}" };
                Grid.SetColumn(seg, si);
                segGrid.Children.Add(seg);
                legendWrap.Children.Add(new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 0, 14, 4),
                    Children =
                    {
                        new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = colBrush, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = $"{tf.Name} ({StorageCleanupService.FormatBytes(tf.SizeBytes)})", FontSize = 13.75, Foreground = ThemeEngine.TextSecondaryBrush }
                    }
                });
            }
            if (tempBytes > 0)
            {
                var tmpBrush = ThemeEngine.BrushFromHex(segColors[4]);
                segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, tempBytes), GridUnitType.Star) });
                var tSeg = new Border { Background = tmpBrush, CornerRadius = new CornerRadius(4), Margin = new Thickness(top4.Count > 0 ? 2 : 0, 0, 0, 0), ToolTip = $"Temp: {StorageCleanupService.FormatBytes(tempBytes)}" };
                Grid.SetColumn(tSeg, top4.Count);
                segGrid.Children.Add(tSeg);
            }
            // Add live Available free disk space segment from system drive (#35)
            long availBytes = 0;
            try
            {
                string sysRoot = System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
                var sysDrive = new System.IO.DriveInfo(sysRoot);
                if (sysDrive.IsReady) availBytes = sysDrive.AvailableFreeSpace;
            }
            catch { }
            if (availBytes > 0)
            {
                var avBrush = ThemeEngine.BorderBrush;
                int avCol = segGrid.ColumnDefinitions.Count;
                segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, availBytes), GridUnitType.Star) });
                var avSeg = new Border { Background = avBrush, CornerRadius = new CornerRadius(4), Margin = new Thickness(avCol > 0 ? 2 : 0, 0, 0, 0), ToolTip = $"Available: {StorageCleanupService.FormatBytes(availBytes)}" };
                Grid.SetColumn(avSeg, avCol);
                segGrid.Children.Add(avSeg);
                legendWrap.Children.Add(new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 0, 14, 4),
                    Children =
                    {
                        new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = avBrush, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = $"Available ({StorageCleanupService.FormatBytes(availBytes)})", FontSize = 13.75, Foreground = ThemeEngine.TextSecondaryBrush }
                    }
                });
            }
            if (folders.Count > 0 || tempBytes > 0 || availBytes > 0)
            {
                CleanupListPanel.Children.Add(segGrid);
                CleanupListPanel.Children.Add(legendWrap);
                var findDupBtn = new Button
                {
                    Content = "Find duplicates",
                    Padding = new Thickness(12, 6, 12, 6),
                    Margin = new Thickness(0, 0, 0, 10),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Background = ThemeEngine.SurfaceBrush,
                    Foreground = ThemeEngine.AccentBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = System.Windows.Input.Cursors.Hand
                };
                findDupBtn.Click += (_, _) =>
                {
                    string topPath = folders.FirstOrDefault()?.FullPath ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    (Application.Current as App)?.FindDuplicatesIn(topPath);
                };
                CleanupListPanel.Children.Add(findDupBtn);
            }

            foreach (var f in folders)
            {
                var card = new Border
                {
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 0, 0, 5)
                };
                var sp = new StackPanel();
                var top = new Grid();
                top.Children.Add(new TextBlock { Text = f.Name, FontWeight = FontWeights.SemiBold, FontSize = 15, Foreground = ThemeEngine.TextBrush });
                top.Children.Add(new TextBlock { Text = StorageCleanupService.FormatBytes(f.SizeBytes), FontSize = 14.375, Foreground = ThemeEngine.AccentBrush, HorizontalAlignment = HorizontalAlignment.Right });
                sp.Children.Add(top);

                var bar = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = maxSz,
                    Value = f.SizeBytes,
                    Height = 5,
                    Margin = new Thickness(0, 4, 0, 0),
                    Foreground = ThemeEngine.AccentBrush,
                    Background = ThemeEngine.BgBrush,
                    BorderThickness = new Thickness(0)
                };
                sp.Children.Add(bar);
                card.Child = sp;
                string path = f.FullPath;
                card.ToolTip = path;
                MakeClickable(card, () => Win32ShellService.OpenFolder(path));
                CleanupListPanel.Children.Add(card);
            }
        }

        private async void BtnScanLargeFiles_Click(object sender, RoutedEventArgs e)
        {
            if (_cleanupRunning) return;
            int request = ++_storageRequest;
            try { await ScanLargeFilesCoreAsync(request); }
            catch (Exception ex) { if (request == _storageRequest) TxtCleanupStatus.Text = $"Large-file scan failed: {ex.Message}"; }
        }

        private async System.Threading.Tasks.Task ScanLargeFilesCoreAsync(int request)
        {
            TxtCleanupStatus.Text = "Scanning for files larger than 100 MB...";
            CleanupListPanel.Children.Clear();
            var files = await System.Threading.Tasks.Task.Run(() => StorageCleanupService.GetLargestUserFiles(15, 100L * 1024 * 1024));
            if (request != _storageRequest) return;
            TxtCleanupStatus.Text = $"Showing {files.Count} large file(s) (100 MB or more)";
            foreach (var f in files)
            {
                string pathCopy = f.FullPath;
                var card = new Border { Background = ThemeEngine.SurfaceBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 5) };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.Children.Add(new TextBlock { Text = f.Name, Foreground = ThemeEngine.TextBrush, FontSize = 14.375, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = pathCopy });
                var sz = new TextBlock { Text = StorageCleanupService.FormatBytes(f.SizeBytes), Foreground = ThemeEngine.AccentBrush, FontSize = 14.375, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
                Grid.SetColumn(sz, 1);
                var openBtn = new Button { Content = EmptyStateCard.MakeIconText("Reveal", "fm-folder.png", 11, 4), Padding = new Thickness(8, 3, 8, 3), Background = ThemeEngine.BgBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                openBtn.Click += (_, _) => Win32ShellService.RevealInFileManager(pathCopy);
                Grid.SetColumn(openBtn, 2);
                g.Children.Add(sz);
                g.Children.Add(openBtn);
                card.Child = g;
                CleanupListPanel.Children.Add(card);
            }
            if (files.Count == 0)
                CleanupListPanel.Children.Add(EmptyStateCard.Create("No large files", "No files over 100 MB were found in Downloads, Videos, Desktop, or Documents.", "💾", new Thickness(0, 6, 0, 4)));
        }

        private void SetCleanupRunning(bool running)
        {
            _cleanupRunning = running;
            if (running) ++_storageRequest;
            BtnScanStorage.IsEnabled = BtnScanLargeFiles.IsEnabled =
                BtnCleanTemp.IsEnabled = BtnEmptyRecycle.IsEnabled = !running;
        }

        private async void BtnCleanTemp_Click(object sender, RoutedEventArgs e)
        {
            if (_cleanupRunning || EmberMessageDialog.Show(this,
                "Permanently delete temporary files older than 24 hours from the standard user and Windows temp folders?",
                "Clean temporary files?", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                origin: "Resources", isDanger: true) != MessageBoxResult.Yes) return;
            SetCleanupRunning(true);
            try { await CleanTempCoreAsync(); }
            catch (Exception ex) { TxtCleanupStatus.Text = $"Temp cleanup failed: {ex.Message}"; }
            finally { SetCleanupRunning(false); _ = RefreshStorageDriveSummaryAsync(); }
        }

        private async System.Threading.Tasks.Task CleanTempCoreAsync()
        {
            TxtCleanupStatus.Text = "Cleaning temporary files...";
            var (count, freed) = await System.Threading.Tasks.Task.Run(() => StorageCleanupService.CleanTempFiles());
            TxtCleanupStatus.Text = $"Cleaned {count} temp items ({StorageCleanupService.FormatBytes(freed)} freed).";
            NotificationService.AddToast("Storage Cleanup", "Temp Files Cleaned", $"Freed {StorageCleanupService.FormatBytes(freed)} across {count} items.");
        }

        private async void BtnEmptyRecycle_Click(object sender, RoutedEventArgs e)
        {
            if (_cleanupRunning) return;
            var answer = EmberMessageDialog.Show(
                this,
                "Permanently remove every item in the Windows Recycle Bin? This cannot be undone.",
                "Empty Recycle Bin",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                origin: "Resources",
                isDanger: true);
            if (answer != MessageBoxResult.Yes) return;

            SetCleanupRunning(true);
            TxtCleanupStatus.Text = "Emptying Recycle Bin...";
            try
            {
                bool ok = await System.Threading.Tasks.Task.Run(() => StorageCleanupService.EmptyRecycleBin());
                TxtCleanupStatus.Text = ok ? "Recycle Bin emptied." : "Recycle Bin already empty or permission denied.";
                NotificationService.AddToast(
                    "Recycle Bin",
                    ok ? "Emptied" : "Could Not Empty",
                    ok ? "All items were removed." : "Windows did not empty the Recycle Bin. It may already be empty or access may have been denied.");
            }
            catch (Exception ex)
            {
                TxtCleanupStatus.Text = $"Empty Recycle Bin failed: {ex.Message}";
            }
            finally { SetCleanupRunning(false); _ = RefreshStorageDriveSummaryAsync(); }
        }

        private void BtnRefreshPorts_Click(object sender, RoutedEventArgs e) => RefreshPortsList(reload: true);
        private void TxtPortFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            TxtPortFilterPlaceholder.Visibility = string.IsNullOrEmpty(TxtPortFilter.Text) ? Visibility.Visible : Visibility.Collapsed;
            RenderPortsList();
        }

        private async void RefreshPortsList(bool reload = true)
        {
            try
            {
                if (reload && _portsLoading) { _portsReloadQueued = true; return; }
                if (reload)
                {
                    _portsLoading = true;
                    if (_cachedPorts.Count == 0) RenderPortsList();
                    try
                    {
                        do
                        {
                            _portsReloadQueued = false;
                            var previous = _cachedPorts;
                            var scanned = await System.Threading.Tasks.Task.Run(() => PortAndStartupService.GetListeningPorts());
                            _portScanError = PortAndStartupService.LastPortScanError;
                            // A timed-out scan must not look like every listener disappeared.
                            _cachedPorts = !string.IsNullOrEmpty(_portScanError) && previous.Count > 0
                                ? previous
                                : scanned;
                            _lastPortRefreshTicks = Environment.TickCount64;
                        } while (_portsReloadQueued);
                    }
                    finally
                    {
                        _portsLoading = false;
                    }
                }
                RenderPortsList();
            }
            catch { }
        }

        private void RenderPortsList()
        {
            PortsListPanel.Children.Clear();
            string filter = TxtPortFilter.Text.Trim();
            var ports = _cachedPorts;
            if (!string.IsNullOrEmpty(filter))
            {
                ports = ports.Where(p =>
                    p.Port.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    p.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    p.Pid.ToString() == filter ||
                    $"{p.LocalAddress}:{p.Port}".Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    p.Protocol.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(p => p.Port.ToString() == filter ? 0 : 1).ToList();
            }

            if (!string.IsNullOrEmpty(_portScanError) && ports.Count > 0)
                PortsListPanel.Children.Add(ListNote(_portScanError + " Showing the last successful scan."));
            if (ports.Count == 0)
                PortsListPanel.Children.Add(ListNote(_portsLoading ? "Scanning open ports..."
                    : !string.IsNullOrEmpty(_portScanError) ? _portScanError
                    : filter.Length > 0 ? $"No open ports match \"{filter}\"." : "No open ports were found."));

            foreach (var p in ports.Take(MaxPortRows))
            {
                var card = new Border
                {
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 0, 0, 5)
                };
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var info = new StackPanel();
                info.Children.Add(new TextBlock
                {
                    Text = $"{p.Protocol} :{p.Port}  —  {p.ProcessName} (PID {p.Pid})",
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 15,
                    Foreground = ThemeEngine.TextBrush
                });
                info.Children.Add(new TextBlock
                {
                    Text = $"Address: {p.LocalAddress}:{p.Port}",
                    FontSize = 13.125,
                    Foreground = ThemeEngine.TextSecondaryBrush
                });
                Grid.SetColumn(info, 0);
                row.Children.Add(info);

                var portBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                string endpoint = PortAndStartupService.ConnectableEndpoint(p);
                var copyPortBtn = new Button
                {
                    Content = "Copy",
                    Background = ThemeEngine.BgBrush,
                    Foreground = ThemeEngine.TextBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0, 0, 5, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = $"Copy {endpoint}"
                };
                copyPortBtn.Click += (_, _) => CopyWithToast("Ports", "Endpoint Copied", endpoint, endpoint);
                var killBtn = new Button
                {
                    Content = "Kill",
                    Background = ThemeEngine.DangerBrush,
                    Foreground = ThemeEngine.ContrastOnAccentBrush,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(10, 4, 10, 4),
                    Cursor = Cursors.Hand
                };
                int pid = p.Pid;
                string pName = p.ProcessName;
                long startTicks = p.StartTimeTicks;
                if (PortAndStartupService.IsProtected(pid, pName))
                {
                    killBtn.IsEnabled = false;
                    killBtn.Opacity = 0.4;
                    killBtn.ToolTip = "Protected process";
                    ToolTipService.SetShowOnDisabled(killBtn, true);
                }
                killBtn.Click += async (_, _) =>
                {
                    killBtn.IsEnabled = false;
                    await EndProcessAsync(pid, pName, startTicks);
                    RefreshPortsList();
                };
                portBtns.Children.Add(copyPortBtn);
                portBtns.Children.Add(killBtn);
                Grid.SetColumn(portBtns, 1);
                row.Children.Add(portBtns);

                card.Child = row;
                PortsListPanel.Children.Add(card);
            }
            if (ports.Count > MaxPortRows)
                PortsListPanel.Children.Add(ListNote($"Showing {MaxPortRows} of {ports.Count} ports. Use the filter to find the rest."));
        }

        private void BtnRefreshStartup_Click(object sender, RoutedEventArgs e) => RefreshStartupList(reload: true);
        private void TxtStartupFilter_TextChanged(object sender, TextChangedEventArgs e)
        {
            TxtStartupFilterPlaceholder.Visibility = string.IsNullOrEmpty(TxtStartupFilter.Text) ? Visibility.Visible : Visibility.Collapsed;
            RenderStartupList();
        }
        private void BtnOpenStartupFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                Win32ShellService.OpenFolder(dir);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Startup", "Could Not Open Folder", ex.Message);
            }
        }

        private async void RefreshStartupList(bool reload = true)
        {
            try
            {
                if (reload && _startupLoading) { _startupReloadQueued = true; return; }
                if (reload)
                {
                    _startupLoading = true;
                    try
                    {
                        do
                        {
                            _startupReloadQueued = false;
                            _cachedStartup = await System.Threading.Tasks.Task.Run(() => PortAndStartupService.GetStartupEntries());
                        } while (_startupReloadQueued);
                    }
                    finally
                    {
                        _startupLoading = false;
                    }
                }
                RenderStartupList();
            }
            catch { }
        }

        private void RenderStartupList()
        {
            StartupListPanel.Children.Clear();
            string filter = TxtStartupFilter.Text?.Trim() ?? "";
            var items = _cachedStartup
                .Where(x => string.IsNullOrEmpty(filter)
                         || x.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                         || x.Command.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            if (items.Count == 0)
                StartupListPanel.Children.Add(ListNote(filter.Length > 0 ? $"No startup apps match \"{filter}\"." : "No startup apps were found."));
            foreach (var item in items)
            {
                var card = new Border
                {
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 6, 10, 6),
                    Margin = new Thickness(0, 0, 0, 5)
                };
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var info = new StackPanel();
                info.Children.Add(new TextBlock
                {
                    Text = $"{item.Name}  [{item.Source}]" + (item.DisabledInWindows ? "  •  Disabled in Windows" : ""),
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 15,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = item.DisabledInWindows ? ThemeEngine.TextSecondaryBrush : ThemeEngine.TextBrush
                });
                info.Children.Add(new TextBlock
                {
                    Text = item.Command,
                    ToolTip = item.Command,
                    FontSize = 13.125,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(info, 0);
                row.Children.Add(info);

                var stBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                string capCmd = item.Command;
                var copyCmdBtn = new Button
                {
                    Content = "Copy",
                    Background = ThemeEngine.BgBrush,
                    Foreground = ThemeEngine.TextBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0, 0, 5, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = "Copy Startup Command"
                };
                copyCmdBtn.Click += (_, _) => CopyWithToast("Startup", "Command Copied", capCmd, capCmd);
                stBtns.Children.Add(copyCmdBtn);

                if (item.CanRemove)
                {
                    var remBtn = new Button
                    {
                        Content = "Remove",
                        Background = ThemeEngine.SurfaceBrush,
                        Foreground = ThemeEngine.DangerBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(8, 4, 8, 4),
                        Cursor = Cursors.Hand
                    };
                    var captured = item;
                    remBtn.Click += (_, _) =>
                    {
                        if (EmberMessageDialog.Show(this, $"Remove {captured.Name} from startup?\n\n{captured.Command}",
                            "Remove startup app?", MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "Resources", isDanger: true) != MessageBoxResult.Yes) return;
                        if (!PortAndStartupService.RemoveStartupEntry(captured))
                            NotificationService.AddToast("Startup", "Could Not Remove", $"Windows did not allow removing {captured.Name}.");
                        RefreshStartupList();
                    };
                    stBtns.Children.Add(remBtn);
                }
                Grid.SetColumn(stBtns, 1);
                row.Children.Add(stBtns);

                card.Child = row;
                StartupListPanel.Children.Add(card);
            }
        }

        private async void RefreshStats()
        {
            if (_statsInFlight || !IsVisible) return;
            UpdateUptime();
            if (PanelStats.Visibility != Visibility.Visible) return;
            _statsInFlight = true;
            try
            {
                var snapshot = await System.Threading.Tasks.Task.Run(() => SystemMonitorService.Capture());
                if (IsVisible) RenderStats(snapshot);
            }
            catch (Exception ex)
            {
                AppLog.Write($"Resource monitor sample failed: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                _statsInFlight = false;
            }
        }

        private void RenderStats(GrouvyaDesktop.Models.SystemStatsSnapshot s)
        {
            _lastStats = s;
            TxtCpuVal.Text = $"{s.CpuPercent:F1}%";
            TxtCpuName.Text = s.CpuName;
            ProgCpu.Value = s.CpuPercent;

            TxtGpuVal.Text = $"{s.GpuPercent:F1}%";
            string gpuModeTag = GpuAccelerationService.IsCurrentlyHardwareAccelerated
                ? $"Tier {GpuAccelerationService.HardwareTier} HW • {GpuAccelerationService.TargetFrameRate}Hz"
                : "Software";
            TxtGpuName.Text = $"{s.GpuName}  ({gpuModeTag})";
            ProgGpu.Value = s.GpuPercent;

            TxtRamVal.Text = $"{s.RamPercent:F0}%";
            TxtRamDetail.Text = $"{s.RamUsedGb:F1} GB / {s.RamTotalGb:F1} GB";
            ProgRam.Value = s.RamPercent;

            TxtNetDown.Text = $"↓ {s.NetworkDownMbps:F2} Mbps";
            TxtNetUp.Text = $"↑ {s.NetworkUpMbps:F2} Mbps";
            TxtNetAdapter.Text = s.NetworkAdapterName;

            PushPoint(_cpuHist, s.CpuPercent);
            PushPoint(_gpuHist, s.GpuPercent);
            PushPoint(_ramHist, s.RamPercent);
            PushPoint(_netHist, s.NetworkDownMbps + s.NetworkUpMbps);

            DrawSparkline(CanvasCpu, _cpuHist, ThemeEngine.AccentBrush);
            DrawSparkline(CanvasGpu, _gpuHist, ThemeEngine.SuccessBrush);
            DrawSparkline(CanvasRam, _ramHist, ThemeEngine.WarningBrush);
            DrawSparkline(CanvasNet, _netHist, ThemeEngine.SuccessBrush, autoScale: true);

            RefreshTopProcsAsync();

            // Rebuilding every second drops clicks and closes tooltips.
            string signature = string.Join("|", s.Disks.Select(d => $"{d.Name}:{d.Label}:{d.UsedGb:F0}:{d.TotalGb:F0}:{d.UsedPercent:F0}"));
            if (signature == _diskSignature) return;
            _diskSignature = signature;
            DisksPanel.Children.Clear();
            if (s.Disks.Count == 0)
            {
                DisksPanel.Children.Add(EmptyStateCard.Create(
                    "No ready drives",
                    "No fixed or removable drives are currently available.",
                    "💾"));
            }
            foreach (var d in s.Disks)
            {
                bool isCritical = d.UsedPercent >= 90;
                var card = new Border
                {
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(6, 4, 6, 6),
                    Margin = new Thickness(0, 0, 0, 4),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = $"Click to open {d.Name} in File Explorer"
                };
                string drivePath = d.Name.TrimEnd('\\') + "\\";
                card.MouseEnter += (_, _) => card.Background = ThemeEngine.SurfaceHoverBrush;
                card.MouseLeave += (_, _) => card.Background = Brushes.Transparent;
                MakeClickable(card, () => Win32ShellService.OpenFolder(drivePath));

                var row = new StackPanel();
                var top = new Grid();
                var driveLabelRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var drvIcon = EmptyStateCard.MakeIcon(isCritical ? "fm-warning.png" : "fm-drive.png", 13);
                drvIcon.Margin = new Thickness(0, 0, 6, 0);
                driveLabelRow.Children.Add(drvIcon);
                driveLabelRow.Children.Add(new TextBlock
                {
                    Text = $"{d.Name} ({d.Label})",
                    Foreground = isCritical ? ThemeEngine.DangerBrush : ThemeEngine.TextBrush,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 15,
                    VerticalAlignment = VerticalAlignment.Center
                });
                top.Children.Add(driveLabelRow);
                top.Children.Add(new TextBlock
                {
                    Text = $"{d.UsedGb:F0} / {d.TotalGb:F0} GB ({d.UsedPercent:F0}%)",
                    Foreground = isCritical ? ThemeEngine.DangerBrush : ThemeEngine.TextSecondaryBrush,
                    FontWeight = isCritical ? FontWeights.Bold : FontWeights.Normal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    FontSize = 14.375
                });
                row.Children.Add(top);

                var pb = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = d.UsedPercent,
                    Height = 7,
                    Margin = new Thickness(0, 4, 0, 0),
                    Foreground = isCritical ? ThemeEngine.DangerBrush : ThemeEngine.AccentBrush,
                    Background = ThemeEngine.BgBrush,
                    BorderThickness = new Thickness(0)
                };
                row.Children.Add(pb);
                card.Child = row;
                DisksPanel.Children.Add(card);
            }
        }

        private static List<(int Pid, long Mem, string Name, long Start)> CaptureTopProcesses(int count)
        {
            var list = new List<(int Pid, long Mem, string Name, long Start)>();
            var all = System.Diagnostics.Process.GetProcesses();
            try
            {
                foreach (var p in all)
                {
                    try
                    {
                        long mem = p.WorkingSet64;
                        if (mem > 0)
                        {
                            long start = 0;
                            try { start = p.StartTime.ToUniversalTime().Ticks; } catch { }
                            list.Add((p.Id, mem, p.ProcessName, start));
                        }
                    }
                    catch { }
                }
            }
            finally
            {
                foreach (var p in all)
                {
                    try { p.Dispose(); } catch { }
                }
            }
            return list.OrderByDescending(x => x.Mem).Take(count).ToList();
        }

        private async void RefreshTopProcsAsync()
        {
            if (_topProcsInFlight) return;
            _topProcsInFlight = true;
            try
            {
                var topProcs = await System.Threading.Tasks.Task.Run(() => CaptureTopProcesses(5));
                if (!IsVisible) return;

                // Keep rows in place while the pointer is over them or the same processes remain,
                // so a click lands on the process the user aimed at.
                bool sameSet = _shownProcs.Count == topProcs.Count &&
                    _shownProcs.All(o => topProcs.Any(n => n.Pid == o.Pid && n.Name == o.Name));
                bool shownGone = _shownProcs.Any(o => topProcs.All(n => n.Pid != o.Pid || n.Name != o.Name || n.Start != o.Start));
                if (_shownProcs.Count > 0 && !shownGone && (sameSet || TopProcsPanel.IsMouseOver))
                {
                    for (int i = 0; i < _shownProcs.Count; i++)
                    {
                        var old = _shownProcs[i];
                        var cur = topProcs.FirstOrDefault(n => n.Pid == old.Pid && n.Name == old.Name && n.Start == old.Start);
                        if (cur.Name == null) continue;
                        _shownProcs[i] = cur;
                        _procMemLabels[i].Text = $"{cur.Mem / (1024.0 * 1024):F0} MB";
                    }
                    return;
                }

                _shownProcs = topProcs;
                _procMemLabels.Clear();
                TopProcsPanel.Children.Clear();
                foreach (var tp in topProcs)
                {
                    var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.Children.Add(new TextBlock
                    {
                        Text = tp.Name,
                        FontSize = 14.375,
                        Foreground = ThemeEngine.TextBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    var memTb = new TextBlock
                    {
                        Text = $"{tp.Mem / (1024.0 * 1024):F0} MB",
                        FontFamily = (FontFamily)Application.Current.Resources["MonoFont"],
                        FontSize = 13.75,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 8, 0)
                    };
                    Grid.SetColumn(memTb, 1);
                    row.Children.Add(memTb);
                    _procMemLabels.Add(memTb);
                    int pid = tp.Pid;
                    string pName = tp.Name;
                    var actRow = new StackPanel { Orientation = Orientation.Horizontal };
                    var locBtn = new Button
                    {
                        Content = "Loc",
                        FontSize = 12.5,
                        Padding = new Thickness(6, 2, 6, 2),
                        Margin = new Thickness(0, 0, 4, 0),
                        Background = ThemeEngine.BgBrush,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        Cursor = Cursors.Hand,
                        ToolTip = $"Open {pName} file location"
                    };
                    locBtn.Click += (_, _) =>
                    {
                        string? exePath = null;
                        try
                        {
                            using var pr = System.Diagnostics.Process.GetProcessById(pid);
                            exePath = TrayIconService.QueryProcessPathAndStartTime(pr).ExePath;
                        }
                        catch { }
                        if (!string.IsNullOrEmpty(exePath)) Win32ShellService.RevealInFileManager(exePath);
                        else NotificationService.AddToast("Task Manager", "Cannot Inspect Process", $"The file location of {pName} isn't available.");
                    };
                    var endBtn = new Button
                    {
                        Content = "End",
                        FontSize = 12.5,
                        Padding = new Thickness(7, 2, 7, 2),
                        Background = ThemeEngine.BgBrush,
                        Foreground = ThemeEngine.DangerBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        Cursor = Cursors.Hand
                    };
                    if (PortAndStartupService.IsProtected(pid, pName))
                    {
                        endBtn.IsEnabled = false;
                        endBtn.Opacity = 0.4;
                        endBtn.ToolTip = "Protected process";
                        ToolTipService.SetShowOnDisabled(endBtn, true);
                    }
                    long startTicks = tp.Start;
                    endBtn.Click += async (_, _) =>
                    {
                        await EndProcessAsync(pid, pName, startTicks);
                        _shownProcs = new();
                        RefreshTopProcsAsync();
                    };
                    actRow.Children.Add(locBtn);
                    actRow.Children.Add(endBtn);
                    Grid.SetColumn(actRow, 2);
                    row.Children.Add(actRow);
                    TopProcsPanel.Children.Add(row);
                }
            }
            catch { }
            finally
            {
                _topProcsInFlight = false;
            }
        }

        private static void PushPoint(List<double> list, double v)
        {
            list.Add(v);
            if (list.Count > MaxPoints) list.RemoveAt(0);
        }

        private static void DrawSparkline(Canvas canvas, List<double> data, Brush stroke, bool autoScale = false)
        {
            canvas.Children.Clear();
            if (data.Count < 2) return;
            double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : 210;
            double h = canvas.ActualHeight > 10 ? canvas.ActualHeight : 48;
            double maxVal = autoScale ? Math.Max(1.0, data.Max()) : 100.0;

            var poly = new Polyline
            {
                Stroke = stroke,
                StrokeThickness = 2
            };
            double step = w / (MaxPoints - 1);
            for (int i = 0; i < data.Count; i++)
            {
                double x = i * step;
                double y = h - (Math.Clamp(data[i], 0, maxVal) / maxVal * (h - 4)) - 2;
                poly.Points.Add(new Point(x, y));
            }
            canvas.Children.Add(poly);
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Hide();
        private void BtnCopyProcs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var top5 = (_shownProcs.Count > 0 ? _shownProcs : CaptureTopProcesses(5))
                    .Where(x => !string.IsNullOrEmpty(x.Name))
                    .Select(x => $"{x.Name}: {x.Mem / (1024.0 * 1024):F0} MB");
                string text = string.Join(Environment.NewLine, top5);
                if (text.Length > 0) CopyWithToast("Task Manager", "Top Processes Copied", "Top 5 memory consumers copied.", text);
                else NotificationService.AddToast("Task Manager", "Nothing to Copy", "No process memory list is available yet.");
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Task Manager", "Copy Failed", ex.Message);
            }
        }
        private void BtnCopySpecs_Click(object sender, RoutedEventArgs e)
        {
            var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            var scr = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            string hw = _lastStats is { } s ? $"CPU: {s.CpuName} | GPU: {s.GpuName} | RAM: {s.RamTotalGb:F1} GB | " : "";
            string specs = $"OS: {Environment.OSVersion} | {hw}CPUs: {Environment.ProcessorCount} | Display: {scr.Width}x{scr.Height} | Uptime: {(int)up.TotalHours}h {up.Minutes}m";
            CopyWithToast("System Info", "System Specs Copied", specs, specs);
        }

        private void BtnTaskMgr_Click(object sender, RoutedEventArgs e) => Win32ShellService.OpenTaskManager();
        private void BtnResMon_Click(object sender, RoutedEventArgs e) => Win32ShellService.Launch("resmon.exe");
    }
}
