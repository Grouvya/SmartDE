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
        private const int MaxPoints = 30;

        public ResourceMonitorWindow()
        {
            InitializeComponent();
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
            ApplyTheme();
            ThemeEngine.ThemeChanged += () => Dispatcher.Invoke(ApplyTheme);

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (_, _) => RefreshStats();
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    UiAnimationHelper.AnimatePopIn(this, 160);
                    RefreshStats();
                    _timer.Start();
                }
                else
                {
                    _timer.Stop();
                }
            };
        }

        public void OpenNearTopRight()
        {
            var wa = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            var source = PresentationSource.FromVisual(Application.Current.MainWindow);
            double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            Left = (wa.Right / scaleX) - Width - 16;
            Top = (wa.Top / scaleY) + 46;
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
            ImgResTitleIcon.Source = ColorfulIconHelper.GetIcon("taskmgr");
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

            foreach (var card in new[] { CardCpu, CardGpu, CardRam, CardNet, CardDisks, TabPillBar })
            {
                card.Background = surf;
                card.BorderBrush = border;
            }
            ProgCpu.Background = ThemeEngine.BgBrush;
            ProgCpu.Foreground = ThemeEngine.AccentBrush;
            ProgGpu.Background = ThemeEngine.BgBrush;
            ProgGpu.Foreground = ThemeEngine.SuccessBrush;
            ProgRam.Background = ThemeEngine.BgBrush;
            ProgRam.Foreground = ThemeEngine.WarningBrush;

            foreach (var btn in new[] { BtnClose, BtnTaskMgr, BtnResMon,
                BtnRefreshPorts, BtnRefreshStartup, BtnOpenStartupFolder, BtnScanStorage, BtnScanLargeFiles, BtnCleanTemp, BtnEmptyRecycle, BtnCopySpecs })
            {
                btn.Background = surf;
                btn.Foreground = fg;
                btn.BorderBrush = border;
            }
            UpdateTabButtons(PanelStats.Visibility == Visibility.Visible ? 0 : PanelPorts.Visibility == Visibility.Visible ? 1 : PanelStartup.Visibility == Visibility.Visible ? 2 : 3);
            TxtCleanupStatus.Foreground = fgSec;
            TxtSysUptime.Foreground = fgSec;
            var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            TxtSysUptime.Text = $"Uptime: {(int)up.TotalHours}h {up.Minutes}m  •  {Environment.ProcessorCount} CPUs";
            TxtPortFilter.Background = surf;
            TxtPortFilter.Foreground = fg;
            TxtPortFilter.BorderBrush = border;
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
            ScanStorageAsync();
        }

        private void BtnScanStorage_Click(object sender, RoutedEventArgs e) => ScanStorageAsync();

        private async void ScanStorageAsync()
        {
            // async-void guard (19.8.7 sweep): a scan failure must land in the
            // status line, not escape to the app-level handler and leave the
            // window stuck on "Scanning…" forever.
            try { await ScanStorageCoreAsync(); }
            catch (Exception ex) { TxtCleanupStatus.Text = $"Storage scan failed: {ex.Message}"; }
        }

        private async System.Threading.Tasks.Task ScanStorageCoreAsync()
        {
            TxtCleanupStatus.Text = "Scanning user folders and temp storage...";
            CleanupListPanel.Children.Clear();
            var (folders, tempBytes) = await System.Threading.Tasks.Task.Run(() =>
                (StorageCleanupService.GetTopUserFolders(12), StorageCleanupService.GetTempSizeBytes()));

            TxtCleanupStatus.Text = $"Temp files: {StorageCleanupService.FormatBytes(tempBytes)}  •  Top user folders:";
            long maxSz = Math.Max(1, folders.FirstOrDefault()?.SizeBytes ?? 1);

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
                top.Children.Add(new TextBlock { Text = f.Name, FontWeight = FontWeights.SemiBold, FontSize = 12, Foreground = ThemeEngine.TextBrush });
                top.Children.Add(new TextBlock { Text = StorageCleanupService.FormatBytes(f.SizeBytes), FontSize = 11.5, Foreground = ThemeEngine.AccentBrush, HorizontalAlignment = HorizontalAlignment.Right });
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
                card.MouseLeftButtonUp += (_, _) => Win32ShellService.Launch("explorer.exe", path);
                card.Cursor = Cursors.Hand;
                CleanupListPanel.Children.Add(card);
            }
        }

        private async void BtnScanLargeFiles_Click(object sender, RoutedEventArgs e)
        {
            try { await ScanLargeFilesCoreAsync(); }
            catch (Exception ex) { TxtCleanupStatus.Text = $"Large-file scan failed: {ex.Message}"; }
        }

        private async System.Threading.Tasks.Task ScanLargeFilesCoreAsync()
        {
            TxtCleanupStatus.Text = "Scanning for files larger than 100 MB...";
            CleanupListPanel.Children.Clear();
            var files = await System.Threading.Tasks.Task.Run(() => StorageCleanupService.GetLargestUserFiles(15, 100L * 1024 * 1024));
            TxtCleanupStatus.Text = $"Found {files.Count} large file(s) (>100 MB):";
            foreach (var f in files)
            {
                string pathCopy = f.FullPath;
                var card = new Border { Background = ThemeEngine.SurfaceBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 5) };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.Children.Add(new TextBlock { Text = f.Name, Foreground = ThemeEngine.TextBrush, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = pathCopy });
                var sz = new TextBlock { Text = StorageCleanupService.FormatBytes(f.SizeBytes), Foreground = ThemeEngine.AccentBrush, FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
                Grid.SetColumn(sz, 1);
                var openBtn = new Button { Content = "Reveal", Padding = new Thickness(8, 3, 8, 3), Background = ThemeEngine.BgBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                openBtn.Click += (_, _) => Win32ShellService.Launch("explorer.exe", $"/select,\"{pathCopy}\"");
                Grid.SetColumn(openBtn, 2);
                g.Children.Add(sz);
                g.Children.Add(openBtn);
                card.Child = g;
                CleanupListPanel.Children.Add(card);
            }
            if (files.Count == 0)
                CleanupListPanel.Children.Add(new TextBlock { Text = "No files >100 MB found in Downloads/Videos/Desktop/Documents.", Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(4) });
        }

        private async void BtnCleanTemp_Click(object sender, RoutedEventArgs e)
        {
            try { await CleanTempCoreAsync(); }
            catch (Exception ex) { TxtCleanupStatus.Text = $"Temp cleanup failed: {ex.Message}"; }
        }

        private async System.Threading.Tasks.Task CleanTempCoreAsync()
        {
            TxtCleanupStatus.Text = "Cleaning temporary files...";
            var (count, freed) = await System.Threading.Tasks.Task.Run(() => StorageCleanupService.CleanTempFiles());
            TxtCleanupStatus.Text = $"Cleaned {count} temp items ({StorageCleanupService.FormatBytes(freed)} freed).";
            NotificationService.AddToast("Storage Cleanup", "Temp Files Cleaned", $"Freed {StorageCleanupService.FormatBytes(freed)} across {count} items.");
        }

        private void BtnEmptyRecycle_Click(object sender, RoutedEventArgs e)
        {
            bool ok = StorageCleanupService.EmptyRecycleBin();
            TxtCleanupStatus.Text = ok ? "Recycle Bin emptied." : "Recycle Bin already empty or permission denied.";
        }

        private void BtnRefreshPorts_Click(object sender, RoutedEventArgs e) => RefreshPortsList();
        private void TxtPortFilter_TextChanged(object sender, TextChangedEventArgs e) => RefreshPortsList();

        private void RefreshPortsList()
        {
            PortsListPanel.Children.Clear();
            string filter = TxtPortFilter.Text.Trim();
            var ports = PortAndStartupService.GetListeningPorts();
            if (!string.IsNullOrEmpty(filter))
            {
                ports = ports.Where(p =>
                    p.Port.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    p.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    p.Protocol.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            foreach (var p in ports.Take(80))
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
                    FontSize = 12,
                    Foreground = ThemeEngine.TextBrush
                });
                info.Children.Add(new TextBlock
                {
                    Text = $"Address: {p.LocalAddress}:{p.Port}",
                    FontSize = 10.5,
                    Foreground = ThemeEngine.TextSecondaryBrush
                });
                Grid.SetColumn(info, 0);
                row.Children.Add(info);

                var killBtn = new Button
                {
                    Content = "Kill",
                    Background = ThemeEngine.DangerBrush,
                    Foreground = ThemeEngine.ContrastOnAccentBrush,
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(10, 4, 10, 4),
                    Cursor = Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center
                };
                int pid = p.Pid;
                killBtn.Click += (_, _) =>
                {
                    PortAndStartupService.KillProcess(pid);
                    RefreshPortsList();
                };
                Grid.SetColumn(killBtn, 1);
                row.Children.Add(killBtn);

                card.Child = row;
                PortsListPanel.Children.Add(card);
            }
        }

        private void BtnRefreshStartup_Click(object sender, RoutedEventArgs e) => RefreshStartupList();
        private void BtnOpenStartupFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                Win32ShellService.Launch("explorer.exe", dir);
            }
            catch { }
        }

        private void RefreshStartupList()
        {
            StartupListPanel.Children.Clear();
            var items = PortAndStartupService.GetStartupEntries();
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
                    Text = $"{item.Name}  [{item.Source}]",
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12,
                    Foreground = ThemeEngine.TextBrush
                });
                info.Children.Add(new TextBlock
                {
                    Text = item.Command,
                    FontSize = 10.5,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(info, 0);
                row.Children.Add(info);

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
                        Cursor = Cursors.Hand,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var captured = item;
                    remBtn.Click += (_, _) =>
                    {
                        PortAndStartupService.RemoveStartupEntry(captured);
                        RefreshStartupList();
                    };
                    Grid.SetColumn(remBtn, 1);
                    row.Children.Add(remBtn);
                }

                card.Child = row;
                StartupListPanel.Children.Add(card);
            }
        }

        private void RefreshStats()
        {
            var s = SystemMonitorService.Capture();

            TxtCpuVal.Text = $"{s.CpuPercent:F1}%";
            TxtCpuName.Text = s.CpuName;
            ProgCpu.Value = s.CpuPercent;

            TxtGpuVal.Text = $"{s.GpuPercent:F1}%";
            TxtGpuName.Text = s.GpuName;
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

            DrawSparkline(CanvasCpu, _cpuHist, ThemeEngine.AccentBrush);
            DrawSparkline(CanvasGpu, _gpuHist, ThemeEngine.SuccessBrush);
            DrawSparkline(CanvasRam, _ramHist, ThemeEngine.WarningBrush);

            DisksPanel.Children.Clear();
            foreach (var d in s.Disks)
            {
                var row = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
                var top = new Grid();
                top.Children.Add(new TextBlock
                {
                    Text = $"{d.Name} ({d.Label})",
                    Foreground = ThemeEngine.TextBrush,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 12
                });
                top.Children.Add(new TextBlock
                {
                    Text = $"{d.UsedGb:F0} / {d.TotalGb:F0} GB ({d.UsedPercent:F0}%)",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    FontSize = 11.5
                });
                row.Children.Add(top);

                var pb = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = d.UsedPercent,
                    Height = 7,
                    Margin = new Thickness(0, 4, 0, 0),
                    Foreground = d.UsedPercent > 88 ? ThemeEngine.DangerBrush : ThemeEngine.AccentBrush,
                    Background = ThemeEngine.BgBrush,
                    BorderThickness = new Thickness(0)
                };
                row.Children.Add(pb);
                DisksPanel.Children.Add(row);
            }
        }

        private static void PushPoint(List<double> list, double v)
        {
            list.Add(v);
            if (list.Count > MaxPoints) list.RemoveAt(0);
        }

        private static void DrawSparkline(Canvas canvas, List<double> data, Brush stroke)
        {
            canvas.Children.Clear();
            if (data.Count < 2) return;
            double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : 210;
            double h = canvas.ActualHeight > 10 ? canvas.ActualHeight : 48;

            var poly = new Polyline
            {
                Stroke = stroke,
                StrokeThickness = 2
            };
            double step = w / (MaxPoints - 1);
            for (int i = 0; i < data.Count; i++)
            {
                double x = i * step;
                double y = h - (Math.Clamp(data[i], 0, 100) / 100.0 * (h - 4)) - 2;
                poly.Points.Add(new Point(x, y));
            }
            canvas.Children.Add(poly);
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Hide();
        private void BtnCopySpecs_Click(object sender, RoutedEventArgs e)
        {
            var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            var scr = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            string specs = $"OS: {Environment.OSVersion} | CPUs: {Environment.ProcessorCount} | Display: {scr.Width}x{scr.Height} | Uptime: {(int)up.TotalHours}h {up.Minutes}m";
            ClipboardService.CopyToClipboard(specs);
            NotificationService.AddToast("System Info", "System Specs Copied", specs);
        }

        private void BtnTaskMgr_Click(object sender, RoutedEventArgs e) => Win32ShellService.OpenTaskManager();
        private void BtnResMon_Click(object sender, RoutedEventArgs e) => Win32ShellService.Launch("resmon.exe");
    }
}
