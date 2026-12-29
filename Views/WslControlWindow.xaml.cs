using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GrouvyaDesktop.Services;
using Microsoft.Win32;

namespace GrouvyaDesktop.Views
{
    public partial class WslControlWindow : Window
    {
        private bool _loading;
        private bool _suppressDeactivateHide;
        private int _detailsGeneration;
        private readonly Action _themeChangedHandler;
        private Button? _activeSectionButton;

        public WslControlWindow()
        {
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this, preferredWidth: 900, preferredHeight: 680);
            ApplyTheme();
            _activeSectionButton ??= NavDistributions;
            ApplyNavigationTheme(ThemeEngine.TextBrush);
            _themeChangedHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += _themeChangedHandler;
            Deactivated += (_, _) => { if (!_suppressDeactivateHide) Hide(); };
            Closing += (_, e) =>
            {
                if (!App.IsShuttingDown)
                {
                    e.Cancel = true;
                    Hide();
                }
            };
            Closed += (_, _) => ThemeEngine.ThemeChanged -= _themeChangedHandler;
        }

        public void OpenAtTopBar(double left)
        {
            var wa = ContentAwareWindowHelper.GetWorkAreaDip(this);
            MaxWidth = Math.Max(480, wa.Width - 16);
            MaxHeight = Math.Max(380, wa.Height - 16);
            Width = Math.Clamp(900, MinWidth, MaxWidth);
            Height = Math.Clamp(680, MinHeight, MaxHeight);
            double safeTop = Math.Max(wa.Top + 4, Win32ShellService.CurrentTopBarHeightDip + 4);
            Height = Math.Min(Height, Math.Max(MinHeight, wa.Bottom - safeTop - 10));
            Left = Math.Clamp(left, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - Width - 8));
            Top = safeTop;
            ApplyTheme();
            var (mem, cpus, mirrored) = WslService.LoadGlobalWslConfig();
            TxtWslRam.Text = mem.ToString();
            TxtWslCpus.Text = cpus.ToString();
            ChkMirroredNet.IsChecked = mirrored;
            Show();
            Activate();
            _ = RefreshAllAsync();
        }

        private void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            RootBorder.Background = ThemeEngine.BlendedBgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            RootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            RootBorder.CornerRadius = new CornerRadius(classic ? 0 : 16);
            WslNavigationRail.Background = ThemeEngine.SurfaceBrush;
            WslNavigationRail.BorderBrush = ThemeEngine.BorderBrush;
            WslNavigationRail.BorderThickness = new Thickness(classic ? 2 : 1);
            WslNavigationRail.CornerRadius = new CornerRadius(classic ? 0 : 12);
            PkgBorder.Background = ThemeEngine.SurfaceBrush;
            PkgBorder.BorderBrush = ThemeEngine.BorderBrush;
            CfgBorder.Background = ThemeEngine.SurfaceBrush;
            CfgBorder.BorderBrush = ThemeEngine.BorderBrush;
            ThemeEngine.ApplyGlassBackdrop(this, rounded: !classic);

            var fg = ThemeEngine.TextBrush;
            TxtHeader.Foreground = fg;
            LblDistro.Foreground = fg;
            LblConfig.Foreground = fg;
            LblRam.Foreground = fg;
            LblCpus.Foreground = fg;
            ChkMirroredNet.Foreground = fg;
            ChkDistroSystemd.Foreground = fg;
            LblDistros.Foreground = fg;
            LblContainers.Foreground = fg;
            LblPorts.Foreground = fg;
            LblServices.Foreground = fg;
            LblUsb.Foreground = fg;
            LblInstallDistro.Foreground = fg;
            LblStartup.Foreground = fg;
            LblEnv.Foreground = fg;
            LblUser.Foreground = fg;
            LblProcs.Foreground = fg;
            LblLogs.Foreground = fg;
            TxtDiag.Foreground = ThemeEngine.TextSecondaryBrush;

            ApplyNavigationTheme(fg);

            IconWslRefresh.Source = EmptyStateCard.GetIcon("fm-sync.png");
            IconWslRestart.Source = EmptyStateCard.GetIcon("fm-power.png");
            IconNavContainers.Source = EmptyStateCard.GetIcon("fm-container.png");
            IconNavPorts.Source = EmptyStateCard.GetIcon("fm-ports.png");
            IconNavServices.Source = EmptyStateCard.GetIcon("fm-sliders.png");
            IconNavUsb.Source = EmptyStateCard.GetIcon("fm-usb.png");
            IconNavPackages.Source = EmptyStateCard.GetIcon("fm-package.png");
            IconNavStartup.Source = EmptyStateCard.GetIcon("fm-rocket.png");
            IconNavEnvironment.Source = EmptyStateCard.GetIcon("fm-env.png");
            IconNavUser.Source = EmptyStateCard.GetIcon("fm-users.png");
            IconNavProcesses.Source = EmptyStateCard.GetIcon("fm-process.png");
            IconNavLogs.Source = EmptyStateCard.GetIcon("fm-logs.png");
            IconNavConfig.Source = EmptyStateCard.GetIcon("fm-props.png");
            IconWslTerm.Source = EmptyStateCard.GetIcon("fm-terminal.png");
            IconWslRoot.Source = EmptyStateCard.GetIcon("fm-sudo.png");
            IconWslFiles.Source = EmptyStateCard.GetIcon("fm-folder.png");
            IconWslExport.Source = EmptyStateCard.GetIcon("fm-export.png");
            IconWslClone.Source = EmptyStateCard.GetIcon("fm-copy.png");
            IconWslCompact.Source = EmptyStateCard.GetIcon("fm-storage-bar.png");
            IconWslGit.Source = EmptyStateCard.GetIcon("fm-git.png");
            IconWslUpdate.Source = EmptyStateCard.GetIcon("fm-sync.png");
            IconWslClean.Source = EmptyStateCard.GetIcon("fm-broom.png");
            IconWslMove.Source = EmptyStateCard.GetIcon("fm-move.png");
            IconWslUnreg.Source = EmptyStateCard.GetIcon("fm-trash.png");
            IconWslAddStartup.Source = EmptyStateCard.GetIcon("fm-plus.png");
            IconWslSetUser.Source = EmptyStateCard.GetIcon("fm-users.png");

            foreach (var tb in new[] { TxtPkgName, TxtWslRam, TxtWslCpus, TxtStartupCmd, TxtEnvKey, TxtEnvVal, TxtDefaultUser, TxtWslLogs })
            {
                tb.Background = ThemeEngine.BgBrush;
                tb.Foreground = fg;
                tb.BorderBrush = ThemeEngine.BorderBrush;
            }
            BtnInstallPkg.Background = ThemeEngine.AccentBrush;
            BtnInstallPkg.Foreground = ThemeEngine.ContrastOnAccentBrush;

            foreach (var b in new[]
            {
                BtnRefreshAll, BtnShutdownAll, BtnClose, BtnOpenTerm, BtnRootTerm, BtnOpenFiles,
                BtnExportDistro, BtnCloneDistro, BtnCompactVhdx, BtnBridgeGit, BtnSaveWslConfig,
                BtnInstallDistro, BtnAddStartup, BtnAddEnv, BtnUpdatePkgs, BtnCleanPkgs, BtnSetDefaultUser,
                BtnMoveDistro, BtnUnregDistro
            })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = fg;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
        }

        private void ApplyNavigationTheme(System.Windows.Media.Brush foreground)
        {
            var navButtons = new[]
            {
                NavDistributions, NavContainers, NavPorts, NavServices, NavUsb, NavPackages,
                NavStartup, NavEnvironment, NavUser, NavProcesses, NavLogs, NavConfig
            };
            foreach (var nav in navButtons)
            {
                bool selected = ReferenceEquals(nav, _activeSectionButton);
                nav.Background = selected ? ThemeEngine.SurfaceHoverBrush : System.Windows.Media.Brushes.Transparent;
                nav.Foreground = selected ? ThemeEngine.AccentBrush : foreground;
                nav.BorderBrush = selected ? ThemeEngine.BorderBrush : System.Windows.Media.Brushes.Transparent;
                nav.BorderThickness = new Thickness(selected ? 1 : 0);
            }
        }

        private void SectionNav_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.Tag is not string targetName ||
                FindName(targetName) is not FrameworkElement target)
                return;

            try
            {
                if (target.Parent is Panel container)
                {
                    foreach (UIElement child in container.Children)
                        child.Visibility = ReferenceEquals(child, target) ? Visibility.Visible : Visibility.Collapsed;
                }
                SectionsScrollViewer.ScrollToTop();
                _activeSectionButton = button;
                ApplyNavigationTheme(ThemeEngine.TextBrush);
            }
            catch (Exception ex)
            {
                AppLog.Write($"WSL section navigation failed for {targetName}: {ex.Message}");
            }
        }

        private static void SetNoDistroState(Panel panel, string title, string detail)
        {
            panel.Children.Clear();
            panel.Children.Add(EmptyStateCard.Create(title, detail, "WSL"));
        }

        private async Task RefreshAllAsync()
        {
            _loading = true;
            try
            {
                var (svcExists, svcRunning, _, svcStatus) = await Task.Run(() => WslService.GetServiceStatus());
                var distros = svcExists && svcRunning
                    ? await Task.Run(() => WslService.GetDistros(forceRefresh: true))
                    : new List<WslDistroInfo>();
                var filtered = distros.Where(d => !d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)).ToList();

                string? current = CmbDistro.SelectedItem as string;
                CmbDistro.Items.Clear();
                foreach (var d in filtered) CmbDistro.Items.Add(d.Name);
                if (filtered.Count > 0)
                {
                    int idx = current != null ? filtered.FindIndex(d => d.Name == current) : filtered.FindIndex(d => d.IsDefault);
                    CmbDistro.SelectedIndex = Math.Max(0, idx);
                }

                DistrosPanel.Children.Clear();
                if (!svcExists || !svcRunning)
                {
                    var svcCard = new StackPanel();
                    svcCard.Children.Add(EmptyStateCard.Create(
                        !svcExists ? "WSL service unavailable" : "WSL service is stopped",
                        !svcExists ? "Windows WSLService was not detected on this system." : $"WSLService status is {svcStatus}. Start the service to load distributions.",
                        "WSL",
                        accentBrushKey: "ThemeWarningBrush",
                        tintBrushKey: "ThemeInfoTintBrush"));
                    if (svcExists && !svcRunning)
                    {
                        var startBtn = new Button
                        {
                            Content = "Start service",
                            Padding = new Thickness(14, 7, 14, 7),
                            Margin = new Thickness(0, 4, 0, 8),
                            HorizontalAlignment = HorizontalAlignment.Left,
                            Background = ThemeEngine.AccentBrush,
                            Foreground = ThemeEngine.ContrastOnAccentBrush,
                            BorderThickness = new Thickness(0),
                            Cursor = System.Windows.Input.Cursors.Hand
                        };
                        startBtn.Click += async (_, _) =>
                        {
                            startBtn.IsEnabled = false;
                            startBtn.Content = "Starting…";
                            await Task.Run(() => WslService.EnsureServiceRunning());
                            await RefreshAllAsync();
                        };
                        svcCard.Children.Add(startBtn);
                    }
                    DistrosPanel.Children.Add(svcCard);
                    return;
                }
                if (filtered.Count == 0)
                {
                    DistrosPanel.Children.Add(EmptyStateCard.Create(
                        "No WSL distributions installed",
                        "Choose a Linux distribution below to install it and begin using WSL.",
                        "WSL",
                        accentBrushKey: "ThemeInfoBrush",
                        tintBrushKey: "ThemeInfoTintBrush"));
                }
                foreach (var d in filtered)
                {
                    var row = new Border
                    {
                        Background = ThemeEngine.SurfaceBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(8, 5, 8, 5),
                        Margin = new Thickness(0, 0, 0, 4)
                    };
                    var dock = new DockPanel();
                    var btnStop = new Button
                    {
                        Content = "Stop",
                        Padding = new Thickness(8, 2, 8, 2),
                        Background = ThemeEngine.BgBrush,
                        Foreground = ThemeEngine.TextBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        Margin = new Thickness(6, 0, 0, 0)
                    };
                    string dName = d.Name;
                    btnStop.Click += async (_, _) =>
                    {
                        try
                        {
                            await Task.Run(() => WslService.TerminateDistro(dName));
                            await RefreshAllAsync();
                        }
                        catch (Exception ex) { NotificationService.AddToast("WSL Control", "Stop Distro Failed", ex.Message); }
                    };
                    DockPanel.SetDock(btnStop, Dock.Right);
                    dock.Children.Add(btnStop);

                    dock.Children.Add(new TextBlock
                    {
                        Text = $"{d.Name}  •  {d.State}  (WSL{d.Version})",
                        Foreground = ThemeEngine.TextBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    row.Child = dock;
                    DistrosPanel.Children.Add(row);
                }
            }
            finally
            {
                _loading = false;
            }

            await RefreshDistroDetailsAsync();
        }

        private async Task RefreshDistroDetailsAsync()
        {
            int gen = System.Threading.Interlocked.Increment(ref _detailsGeneration);
            string? distro = CmbDistro.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(distro))
            {
                TxtDiag.Text = "No WSL distributions installed.";
                TxtWslLogs.Text = "";
                ChkDistroSystemd.IsChecked = false;
                SetNoDistroState(CronPanel, "Select a distribution", "Install or select a WSL distribution to inspect its crontab.");
                SetNoDistroState(ProcessesPanel, "Select a distribution", "Linux processes appear here after you select a running distribution.");
                SetNoDistroState(ContainersPanel, "Select a distribution", "Docker and Podman containers are listed per distribution.");
                SetNoDistroState(PortsPanel, "Select a distribution", "Listening Linux TCP ports appear here when a distribution is selected.");
                SetNoDistroState(ServicesPanel, "Select a distribution", "Systemd services are listed after you select a distribution.");
                SetNoDistroState(UsbPanel, "Select a distribution", "USB devices shared through usbipd appear here for the selected distribution.");
                return;
            }

            var diagTask = Task.Run(() => WslService.GetWslDiagnostics(distro));
            var resTask = Task.Run(() => WslService.GetWslResourceUsage(distro));
            var ipTask = Task.Run(() => WslService.GetWslIpAddress(distro));
            var vhdxTask = Task.Run(() => WslService.GetDistroVhdxInfo(distro));
            var systemdTask = Task.Run(() => WslService.IsDistroSystemdEnabled(distro));
            var userTask = Task.Run(() => WslService.GetWslDefaultUser(distro));
            var cronTask = Task.Run(() => WslService.GetWslCronJobs(distro));
            var procsTask = Task.Run(() => WslService.GetWslProcesses(distro));
            var logsTask = Task.Run(() => WslService.GetWslSystemLogs(distro));
            var onlineTask = CmbOnlineDistro.Items.Count == 0 ? Task.Run(() => WslService.GetOnlineDistros()) : Task.FromResult(new System.Collections.Generic.List<string>());
            var contTask = Task.Run(() => WslService.GetWslContainers(distro));
            var portsTask = Task.Run(() => WslService.GetWslListeningPorts(distro));
            var unitsTask = Task.Run(() => WslService.GetWslSystemdUnits(distro));
            var usbTask = Task.Run(() => WslService.GetUsbDevices());

            string diag = await diagTask;
            var (usedGb, totalGb, load) = await resTask;
            string ip = await ipTask;
            var (_, sizeGb) = await vhdxTask;
            bool systemdEnabled = await systemdTask;
            if (gen != System.Threading.Volatile.Read(ref _detailsGeneration)) return;
            ChkDistroSystemd.IsChecked = systemdEnabled;
            TxtDiag.Text = $"{diag}  |  IP: {(string.IsNullOrEmpty(ip) ? "N/A" : ip)}  |  RAM: {usedGb:F2}/{totalGb:F2} GB  |  Load: {load}  |  Disk: {sizeGb:F2} GB";

            string defaultUser = await userTask;
            if (gen != System.Threading.Volatile.Read(ref _detailsGeneration)) return;
            TxtCurrentDistroUser.Text = string.IsNullOrWhiteSpace(defaultUser)
                ? "Current default user: unavailable"
                : $"Current default user: {defaultUser}";

            var cronJobs = await cronTask;
            if (gen != System.Threading.Volatile.Read(ref _detailsGeneration)) return;
            CronPanel.Children.Clear();
            if (cronJobs.Count == 0)
            {
                CronPanel.Children.Add(EmptyStateCard.Create("No user crontab entries", "Cron entries are read-only here. Add or edit them inside the Linux distribution.", "◷"));
            }
            else
            {
                foreach (var cj in cronJobs)
                    CronPanel.Children.Add(new TextBlock { Text = cj, Foreground = ThemeEngine.TextBrush, FontSize = 14.375 });
            }

            var procs = await procsTask;
            if (gen != System.Threading.Volatile.Read(ref _detailsGeneration)) return;
            ProcessesPanel.Children.Clear();
            if (procs.Count == 0)
            {
                ProcessesPanel.Children.Add(EmptyStateCard.Create("No active Linux processes", "Start a Linux command or service to see it listed here.", "▤"));
            }
            else
            {
                foreach (var (pid, cpu, mem, comm) in procs)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                    var btnKill = new Button
                    {
                        Content = "Kill",
                        Padding = new Thickness(7, 2, 7, 2),
                        Background = ThemeEngine.SurfaceBrush,
                        Foreground = ThemeEngine.TextBrush,
                        BorderBrush = ThemeEngine.BorderBrush
                    };
                    int pId = pid;
                    btnKill.Click += async (_, _) =>
                    {
                        try
                        {
                            await Task.Run(() => WslService.KillWslProcess(distro, pId));
                            await RefreshDistroDetailsAsync();
                        }
                        catch (Exception ex) { NotificationService.AddToast("WSL Control", "Kill Process Failed", ex.Message); }
                    };
                    DockPanel.SetDock(btnKill, Dock.Right);
                    row.Children.Add(btnKill);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"[{pid}] {comm}  (CPU {cpu}% | MEM {mem}%)",
                        Foreground = ThemeEngine.TextBrush,
                        FontSize = 14.375,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    ProcessesPanel.Children.Add(row);
                }
            }

            string sysLogs = await logsTask;
            if (gen != System.Threading.Volatile.Read(ref _detailsGeneration)) return;
            TxtWslLogs.Text = sysLogs;

            var online = await onlineTask;
            if (gen != System.Threading.Volatile.Read(ref _detailsGeneration)) return;
            if (online.Count > 0 && CmbOnlineDistro.Items.Count == 0)
            {
                foreach (var od in online) CmbOnlineDistro.Items.Add(od);
                CmbOnlineDistro.SelectedIndex = 0;
            }
            RenderStartupAndEnvPanels();

            var containers = await contTask;
            if (gen != System.Threading.Volatile.Read(ref _detailsGeneration)) return;
            ContainersPanel.Children.Clear();
            if (containers.Count == 0)
            {
                ContainersPanel.Children.Add(EmptyStateCard.Create("No Docker or Podman containers", "Start a container engine and create a container to see it here.", "□"));
            }
            else
            {
                int runningCount = containers.Count(c => c.Status.StartsWith("Up", StringComparison.OrdinalIgnoreCase));
                int stoppedCount = containers.Count - runningCount;
                ContainersPanel.Children.Add(new TextBlock
                {
                    Text = $"{runningCount} running   ·   {stoppedCount} stopped",
                    FontSize = 14.375,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeEngine.SuccessBrush,
                    Margin = new Thickness(0, 0, 0, 8)
                });
                var colHdr = new Grid { Margin = new Thickness(8, 0, 8, 4) };
                colHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
                colHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star) });
                colHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
                colHdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
                string[] hdrs = { "Container", "Engine", "State", "Action" };
                for (int hi = 0; hi < hdrs.Length; hi++)
                {
                    var h = new TextBlock { Text = hdrs[hi], FontSize = 13.75, Foreground = ThemeEngine.TextSecondaryBrush, FontWeight = FontWeights.SemiBold };
                    Grid.SetColumn(h, hi);
                    colHdr.Children.Add(h);
                }
                ContainersPanel.Children.Add(colHdr);

                foreach (var (eng, id, name, status) in containers)
                {
                    bool running = status.StartsWith("Up", StringComparison.OrdinalIgnoreCase);
                    var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });

                    var nmTb = new TextBlock { Text = name, Foreground = ThemeEngine.TextBrush, FontSize = 15.625, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                    var engTb = new TextBlock { Text = eng, Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 14.375, VerticalAlignment = VerticalAlignment.Center };
                    var stTb = new TextBlock { Text = running ? $"●  {status}" : status, Foreground = running ? ThemeEngine.SuccessBrush : ThemeEngine.TextSecondaryBrush, FontSize = 14.375, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                    var btnAct = new Button
                    {
                        Content = running ? "Stop" : "Start",
                        Padding = new Thickness(10, 4, 10, 4),
                        Background = running ? ThemeEngine.SurfaceBrush : ThemeEngine.AccentBrush,
                        Foreground = running ? ThemeEngine.TextBrush : ThemeEngine.ContrastOnAccentBrush,
                        BorderBrush = running ? ThemeEngine.BorderBrush : ThemeEngine.AccentBrush,
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    string cEng = eng, cId = id;
                    btnAct.Click += async (_, _) =>
                    {
                        try
                        {
                            await Task.Run(() => WslService.ControlWslContainer(distro, cEng, cId, running ? "stop" : "start"));
                            await RefreshDistroDetailsAsync();
                        }
                        catch (Exception ex) { NotificationService.AddToast("WSL Containers", "Action Failed", ex.Message); }
                    };
                    Grid.SetColumn(nmTb, 0);
                    Grid.SetColumn(engTb, 1);
                    Grid.SetColumn(stTb, 2);
                    Grid.SetColumn(btnAct, 3);
                    row.Children.Add(nmTb);
                    row.Children.Add(engTb);
                    row.Children.Add(stTb);
                    row.Children.Add(btnAct);
                    ContainersPanel.Children.Add(new Border
                    {
                        Background = ThemeEngine.SurfaceBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10, 6, 10, 6),
                        Margin = new Thickness(0, 0, 0, 4),
                        Child = row
                    });
                }
            }

            var ports = await portsTask;
            if (gen != System.Threading.Volatile.Read(ref _detailsGeneration)) return;
            PortsPanel.Children.Clear();
            if (ports.Count == 0)
            {
                PortsPanel.Children.Add(EmptyStateCard.Create("No listening TCP ports", "Services listening inside this distribution will appear here.", "↔"));
            }
            else
            {
                foreach (var (port, proc) in ports)
                {
                    var btn = new Button
                    {
                        Content = $"localhost:{port} ({proc})",
                        Padding = new Thickness(8, 3, 8, 3),
                        Margin = new Thickness(0, 0, 6, 6),
                        Background = ThemeEngine.SurfaceBrush,
                        Foreground = ThemeEngine.AccentBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    int pNum = port;
                    btn.Click += (_, _) => Win32ShellService.Launch($"http://localhost:{pNum}");
                    PortsPanel.Children.Add(btn);
                }
            }

            var units = await unitsTask;
            if (gen != System.Threading.Volatile.Read(ref _detailsGeneration)) return;
            ServicesPanel.Children.Clear();
            if (units.Count == 0)
            {
                ServicesPanel.Children.Add(EmptyStateCard.Create("No active systemd services", "Systemd is inactive or no services are currently running.", "≡"));
            }
            else
            {
                foreach (var (unit, state, _) in units.Take(10))
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                    var btnToggle = new Button
                    {
                        Content = state == "running" ? "Stop" : "Start",
                        Padding = new Thickness(7, 2, 7, 2),
                        Background = ThemeEngine.SurfaceBrush,
                        Foreground = ThemeEngine.TextBrush,
                        BorderBrush = ThemeEngine.BorderBrush
                    };
                    string uName = unit;
                    bool shouldStart = state != "running";
                    btnToggle.Click += async (_, _) =>
                    {
                        try
                        {
                            await Task.Run(() => WslService.SetWslSystemdUnitState(distro, uName, shouldStart));
                            await RefreshDistroDetailsAsync();
                        }
                        catch (Exception ex) { NotificationService.AddToast("WSL Services", "Service Toggle Failed", ex.Message); }
                    };
                    DockPanel.SetDock(btnToggle, Dock.Right);
                    row.Children.Add(btnToggle);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{unit} ({state})",
                        Foreground = ThemeEngine.TextBrush,
                        FontSize = 14.375,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    ServicesPanel.Children.Add(row);
                }
            }

            var usbs = await usbTask;
            if (gen != System.Threading.Volatile.Read(ref _detailsGeneration)) return;
            UsbPanel.Children.Clear();
            if (usbs.Count == 0)
            {
                UsbPanel.Children.Add(EmptyStateCard.Create("No usbipd devices found", "Connect a USB device and share it with this distribution using usbipd.", "⌁"));
            }
            else
            {
                foreach (var (busId, dev, state) in usbs)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                    bool attached = state.Contains("Attached", StringComparison.OrdinalIgnoreCase);
                    var btn = new Button
                    {
                        Content = attached ? "Detach" : "Attach",
                        Padding = new Thickness(7, 2, 7, 2),
                        Background = ThemeEngine.SurfaceBrush,
                        Foreground = ThemeEngine.TextBrush,
                        BorderBrush = ThemeEngine.BorderBrush
                    };
                    string bid = busId;
                    btn.Click += async (_, _) =>
                    {
                        try
                        {
                            var (ok, msg) = await Task.Run(() => WslService.SetUsbWslAttached(bid, !attached));
                            if (!ok) NotificationService.AddToast("WSL USB", "usbipd Error", msg);
                            await RefreshDistroDetailsAsync();
                        }
                        catch (Exception ex) { NotificationService.AddToast("WSL USB", "usbipd Error", ex.Message); }
                    };
                    DockPanel.SetDock(btn, Dock.Right);
                    row.Children.Add(btn);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"[{busId}] {dev} ({state})",
                        Foreground = ThemeEngine.TextBrush,
                        FontSize = 14.375,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                    UsbPanel.Children.Add(row);
                }
            }
        }

        private void CmbDistro_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_loading) _ = RefreshDistroDetailsAsync();
        }

        private void BtnRefreshAll_Click(object sender, RoutedEventArgs e) => _ = RefreshAllAsync();

        private void BtnShutdownAll_Click(object sender, RoutedEventArgs e)
        {
            WslService.ShutdownAll();
            NotificationService.AddToast("WSL Control", "WSLg Restarted / Shut Down", "All WSL instances were shut down cleanly.");
            _ = RefreshAllAsync();
        }

        private void BtnOpenTerm_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is string d)
                WslService.LaunchWslTerminalInFolder("~", d);
        }

        private void BtnOpenFiles_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is string d)
                Win32ShellService.OpenFolder(WslService.GetWslUncRoot(d), forceBuiltIn: true);
        }

        private async void BtnExportDistro_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d) return;
            try
            {
                var dlg = new SaveFileDialog
                {
                    FileName = $"{d}-backup-{DateTime.Now:yyyyMMdd}.tar",
                    Filter = "TAR Archive (*.tar)|*.tar"
                };
                bool? picked;
                _suppressDeactivateHide = true;
                try { picked = dlg.ShowDialog(this); }
                finally { _suppressDeactivateHide = false; }
                if (picked != true) return;
                NotificationService.AddToast("WSL Backup", "Exporting Snapshot", $"Exporting {d}...");
                var (ok, msg) = await Task.Run(() => WslService.ExportDistroSnapshot(d, dlg.FileName));
                NotificationService.AddToast("WSL Backup", ok ? "Snapshot Exported" : "Export Failed", msg);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Backup", "Export Failed", ex.Message);
            }
        }

        private async void BtnCloneDistro_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d) return;
            try
            {
                string cloneName = $"{d}-Clone-{DateTime.Now:HHmm}";
                string installDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SmartDE_WSL", cloneName);
                NotificationService.AddToast("WSL Clone", "Cloning Distro", $"Cloning {d} to {cloneName}...");
                var (ok, msg) = await Task.Run(() => WslService.CloneDistro(d, cloneName, installDir));
                NotificationService.AddToast("WSL Clone", ok ? "Distro Cloned" : "Clone Failed", msg);
                if (ok) await RefreshAllAsync();
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Clone", "Clone Failed", ex.Message);
            }
        }

        private async void BtnCompactVhdx_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d) return;
            BtnCompactVhdx.IsEnabled = false;
            try
            {
                NotificationService.AddToast("WSL Disk", "Compacting VHDX", $"Trimming & compacting {d}...");
                var (ok, msg) = await Task.Run(() => WslService.CompactDistroVhdx(d));
                NotificationService.AddToast("WSL Disk", ok ? "Disk Compacted" : "Compact Info", msg);
                await RefreshAllAsync();
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Disk", "Compact Failed", ex.Message);
            }
            finally
            {
                BtnCompactVhdx.IsEnabled = true;
            }
        }

        private async void BtnBridgeGit_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d) return;
            try
            {
                var (ok, msg) = await Task.Run(() => WslService.EnableGitCredentialBridge(d));
                NotificationService.AddToast("WSL Git Bridge", ok ? "Git Bridged" : "Bridge Failed", msg);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Git Bridge", "Bridge Failed", ex.Message);
            }
        }

        private async void BtnSaveWslConfig_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                int mem = int.TryParse(TxtWslRam.Text, out int m) ? m : 8;
                int cpus = int.TryParse(TxtWslCpus.Text, out int c) ? c : 4;
                bool mirrored = ChkMirroredNet.IsChecked == true;
                bool systemd = ChkDistroSystemd.IsChecked == true;
                string? distro = CmbDistro.SelectedItem as string;
                var result = await Task.Run(() => WslService.SaveGlobalWslConfig(mem, cpus, mirrored, distro, systemd));
                NotificationService.AddToast(
                    "WSL Config",
                    result.Success ? "Saved .wslconfig" : "Save Incomplete",
                    result.Message + " Restart WSL to apply changes.");
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Config", "Save Failed", ex.Message);
            }
        }

        private async void BtnInstallPkg_Click(object sender, RoutedEventArgs e)
        {
            string? distro = CmbDistro.SelectedItem as string;
            string pkg = TxtPkgName.Text.Trim();
            if (string.IsNullOrWhiteSpace(distro) || string.IsNullOrWhiteSpace(pkg)) return;
            BtnInstallPkg.IsEnabled = false;
            BtnInstallPkg.Content = "Installing...";
            try
            {
                var (ok, msg) = await Task.Run(() => WslService.InstallLinuxPackage(distro, pkg));
                if (ok)
                {
                    TxtPkgName.Text = "";
                    _ = Task.Run(() => AppDiscoveryService.GetAllApps(forceRefresh: true));
                }
                NotificationService.AddToast("WSL Package Manager", ok ? "Package Installed" : "Install Failed", msg);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Package Manager", "Install Failed", ex.Message);
            }
            finally
            {
                BtnInstallPkg.IsEnabled = true;
                BtnInstallPkg.Content = "Install Package";
            }
        }

        private void RenderStartupAndEnvPanels()
        {
            StartupPanel.Children.Clear();
            foreach (var entry in ConfigService.Current.WslStartupCommands.ToList())
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                var btnDel = new Button
                {
                    Content = "Remove",
                    Padding = new Thickness(7, 2, 7, 2),
                    Background = ThemeEngine.SurfaceBrush,
                    Foreground = ThemeEngine.TextBrush,
                    BorderBrush = ThemeEngine.BorderBrush
                };
                string captured = entry;
                btnDel.Click += (_, _) =>
                {
                    ConfigService.Current.WslStartupCommands.Remove(captured);
                    ConfigService.Save();
                    RenderStartupAndEnvPanels();
                };
                DockPanel.SetDock(btnDel, Dock.Right);
                row.Children.Add(btnDel);
                row.Children.Add(new TextBlock { Text = entry, Foreground = ThemeEngine.TextBrush, FontSize = 14.375, VerticalAlignment = VerticalAlignment.Center });
                StartupPanel.Children.Add(row);
            }

            EnvPanel.Children.Clear();
            foreach (var kv in ConfigService.Current.WslSharedEnvVars.ToList())
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                var btnDel = new Button
                {
                    Content = "Remove",
                    Padding = new Thickness(7, 2, 7, 2),
                    Background = ThemeEngine.SurfaceBrush,
                    Foreground = ThemeEngine.TextBrush,
                    BorderBrush = ThemeEngine.BorderBrush
                };
                string k = kv.Key;
                btnDel.Click += async (_, _) =>
                {
                    try
                    {
                        ConfigService.Current.WslSharedEnvVars.Remove(k);
                        ConfigService.Save();
                        RenderStartupAndEnvPanels();
                        await Task.Run(() => WslService.SyncSharedEnvToWsl());
                    }
                    catch (Exception ex)
                    {
                        NotificationService.AddToast("WSL Env Sync", "Sync Failed", ex.Message);
                    }
                };
                DockPanel.SetDock(btnDel, Dock.Right);
                row.Children.Add(btnDel);
                row.Children.Add(new TextBlock { Text = $"{kv.Key}={kv.Value}", Foreground = ThemeEngine.TextBrush, FontSize = 14.375, VerticalAlignment = VerticalAlignment.Center });
                EnvPanel.Children.Add(row);
            }
        }

        private async void BtnInstallDistro_Click(object sender, RoutedEventArgs e)
        {
            if (CmbOnlineDistro.SelectedItem is not string d) return;
            BtnInstallDistro.IsEnabled = false;
            BtnInstallDistro.Content = $"Installing {d}…";
            DistrosPanel.Children.Insert(0, new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.AccentBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 8),
                Child = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = $"Installing {d}…", FontSize = 16.25, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush },
                        new ProgressBar { Height = 5, IsIndeterminate = true, Margin = new Thickness(0, 8, 0, 0), Background = ThemeEngine.BorderBrush, Foreground = ThemeEngine.AccentBrush }
                    }
                }
            });
            try
            {
                var (ok, msg) = await System.Threading.Tasks.Task.Run(() => WslService.InstallOnlineDistro(d));
                NotificationService.AddToast("WSL Installer", ok ? $"{d} installed" : "Installation failed", ok ? $"{d} is ready." : msg);
                if (ok) await RefreshAllAsync();
                else
                {
                    DistrosPanel.Children.Insert(0, EmptyStateCard.Create("Installation failed", $"{d} could not be installed. Check your connection and refresh.", "WSL", accentBrushKey: "ThemeDangerBrush", tintBrushKey: "ThemeDangerTintBrush"));
                }
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Installer", "Installation failed", ex.Message);
                DistrosPanel.Children.Insert(0, EmptyStateCard.Create("Installation failed", ex.Message, "WSL", accentBrushKey: "ThemeDangerBrush", tintBrushKey: "ThemeDangerTintBrush"));
            }
            finally
            {
                BtnInstallDistro.Content = "Install";
                BtnInstallDistro.IsEnabled = true;
            }
        }

        private void BtnAddStartup_Click(object sender, RoutedEventArgs e)
        {
            string? distro = CmbDistro.SelectedItem as string;
            string cmd = TxtStartupCmd.Text.Trim();
            if (string.IsNullOrWhiteSpace(distro) || string.IsNullOrWhiteSpace(cmd)) return;
            ConfigService.Current.WslStartupCommands.Add($"{distro}|{cmd}");
            ConfigService.Save();
            TxtStartupCmd.Text = "";
            RenderStartupAndEnvPanels();
        }

        private async void BtnAddEnv_Click(object sender, RoutedEventArgs e)
        {
            string k = TxtEnvKey.Text.Trim();
            string v = TxtEnvVal.Text.Trim();
            if (string.IsNullOrWhiteSpace(k)) return;
            try
            {
                ConfigService.Current.WslSharedEnvVars[k] = v;
                ConfigService.Save();
                TxtEnvKey.Text = "";
                TxtEnvVal.Text = "";
                RenderStartupAndEnvPanels();
                await Task.Run(() => WslService.SyncSharedEnvToWsl());
                NotificationService.AddToast("WSL Env Sync", "Synced Env Vars", $"Synced {k} across WSL distros.");
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Env Sync", "Sync Failed", ex.Message);
            }
        }

        private void BtnRootTerm_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is string d)
                WslService.LaunchWslRootTerminal(d);
        }

        private async void BtnUpdatePkgs_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d) return;
            BtnUpdatePkgs.IsEnabled = false;
            try
            {
                NotificationService.AddToast("WSL Updates", "Updating Packages", $"Updating packages in {d}...");
                var (ok, msg) = await Task.Run(() => WslService.UpdateAndCleanPackages(d, cleanOnly: false));
                NotificationService.AddToast("WSL Updates", ok ? "Update Complete" : "Update Failed", msg);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Updates", "Update Failed", ex.Message);
            }
            finally
            {
                BtnUpdatePkgs.IsEnabled = true;
            }
        }

        private async void BtnCleanPkgs_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d) return;
            BtnCleanPkgs.IsEnabled = false;
            try
            {
                var (ok, msg) = await Task.Run(() => WslService.UpdateAndCleanPackages(d, cleanOnly: true));
                NotificationService.AddToast("WSL Cleanup", ok ? "Cleanup Complete" : "Cleanup Failed", msg);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Cleanup", "Cleanup Failed", ex.Message);
            }
            finally
            {
                BtnCleanPkgs.IsEnabled = true;
            }
        }

        private async void BtnSetDefaultUser_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d) return;
            string user = TxtDefaultUser.Text.Trim();
            if (string.IsNullOrEmpty(user)) return;
            try
            {
                var (ok, msg) = await Task.Run(() => WslService.SetDefaultDistroUser(d, user));
                NotificationService.AddToast("WSL User", ok ? "Default User Updated" : "Update Failed", msg);
                if (ok) await RefreshDistroDetailsAsync();
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL User", "Update Failed", ex.Message);
            }
        }

        private async void BtnMoveDistro_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d) return;
            try
            {
                var dlg = new OpenFolderDialog { Title = $"Select destination folder for {d}" };
                bool? picked;
                _suppressDeactivateHide = true;
                try { picked = dlg.ShowDialog(this); }
                finally { _suppressDeactivateHide = false; }
                if (picked != true) return;
                NotificationService.AddToast("WSL Move", "Moving Distro", $"Moving {d} to {dlg.FolderName}...");
                var (ok, msg) = await Task.Run(() => WslService.MoveDistroToFolder(d, dlg.FolderName));
                NotificationService.AddToast("WSL Move", ok ? "Distro Moved" : "Move Failed", msg);
                await RefreshAllAsync();
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Move", "Move Failed", ex.Message);
            }
        }

        private async void BtnUnregDistro_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d) return;
            try
            {
                MessageBoxResult confirm;
                _suppressDeactivateHide = true;
                try
                {
                    confirm = EmberMessageDialog.Show(this, $"Permanently unregister and delete '{d}'?", "Confirm Unregister WSL Distro",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "WSL Control", isDanger: true);
                }
                finally { _suppressDeactivateHide = false; }
                if (confirm != MessageBoxResult.Yes) return;
                var (ok, msg) = await Task.Run(() => WslService.UnregisterDistro(d));
                NotificationService.AddToast("WSL Unregister", ok ? "Distro Removed" : "Failed", msg);
                await RefreshAllAsync();
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Unregister", "Failed", ex.Message);
            }
        }

        private async void RunConnectorDiagAsync(string label, Func<string, (bool Ok, string Output, string Error)> action)
        {
            if (CmbDistro.SelectedItem is not string d) return;
            ConnectorActionsPanel.Children.Clear();
            ConnectorActionsPanel.Visibility = Visibility.Collapsed;
            TxtConnectorDiag.Text = $"Running {label} in {d}...";
            try
            {
                var (ok, output, error) = await Task.Run(() => action(d));
                TxtConnectorDiag.Text = ok
                    ? (string.IsNullOrWhiteSpace(output) ? $"{label}: OK" : output.Trim())
                    : $"{label} failed: {(string.IsNullOrWhiteSpace(error) ? output : error).Trim()}";
                if (ok && !string.IsNullOrWhiteSpace(output))
                {
                    if (label == "Ports") PopulatePortActionRows(output);
                    else if (label == "Services") PopulateServiceActionRows(d, output);
                }
            }
            catch (Exception ex)
            {
                TxtConnectorDiag.Text = $"{label} error: {ex.Message}";
            }
        }

        private void PopulatePortActionRows(string json)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) return;
                int shown = 0;
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (shown >= 8) break;
                    int port = el.TryGetProperty("port", out var pEl) ? pEl.GetInt32() : 0;
                    string proc = el.TryGetProperty("process", out var prEl) ? prEl.GetString() ?? "" : "";
                    string proto = el.TryGetProperty("proto", out var ptEl) ? ptEl.GetString() ?? "tcp" : "tcp";
                    if (port <= 0) continue;
                    if (!proto.Equals("tcp", StringComparison.OrdinalIgnoreCase)) continue;
                    if (port is 22 or 53 or 123 or 323 or 5353) continue;

                    var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                    var openBtn = new Button
                    {
                        Content = $"Open :{port}",
                        Padding = new Thickness(8, 3, 8, 3),
                        BorderThickness = new Thickness(1),
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    int capturedPort = port;
                    openBtn.Click += (_, _) => Win32ShellService.Launch($"http://localhost:{capturedPort}/");
                    DockPanel.SetDock(openBtn, Dock.Right);
                    row.Children.Add(openBtn);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{proto.ToUpperInvariant()} :{port}{(string.IsNullOrWhiteSpace(proc) ? "" : $"  ({proc})")}",
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 12.5
                    });
                    ConnectorActionsPanel.Children.Add(row);
                    shown++;
                }
                if (shown > 0) ConnectorActionsPanel.Visibility = Visibility.Visible;
            }
            catch { }
        }

        private void PopulateServiceActionRows(string distro, string json)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) return;
                int shown = 0;
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (shown >= 8) break;
                    string unit = el.TryGetProperty("unit", out var uEl) ? uEl.GetString() ?? "" : "";
                    string desc = el.TryGetProperty("description", out var dEl) ? dEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(unit)) continue;

                    var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                    var btns = new StackPanel { Orientation = Orientation.Horizontal };
                    string capturedUnit = unit;
                    var restartBtn = new Button { Content = "Restart", Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 4, 0), BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand };
                    restartBtn.Click += (_, _) => RunConnectorDiagAsync($"Restart {capturedUnit}", x => WslService.ControlConnectorService(x, "restart", capturedUnit));
                    var stopBtn = new Button { Content = "Stop", Padding = new Thickness(7, 2, 7, 2), BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand };
                    stopBtn.Click += (_, _) => RunConnectorDiagAsync($"Stop {capturedUnit}", x => WslService.ControlConnectorService(x, "stop", capturedUnit));
                    btns.Children.Add(restartBtn);
                    btns.Children.Add(stopBtn);
                    DockPanel.SetDock(btns, Dock.Right);
                    row.Children.Add(btns);
                    row.Children.Add(new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(desc) ? unit : $"{unit} — {desc}",
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        FontSize = 12.5
                    });
                    ConnectorActionsPanel.Children.Add(row);
                    shown++;
                }
                if (shown > 0) ConnectorActionsPanel.Visibility = Visibility.Visible;
            }
            catch { }
        }

        private void BtnConnDoctor_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Doctor", WslService.GetConnectorDoctorJson);

        private void BtnConnGpu_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("GPU Info", WslService.GetConnectorGpuInfoJson);

        private void BtnConnEnv_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Env Check", WslService.GetConnectorEnvCheckJson);

        private void BtnConnPorts_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Ports", WslService.GetConnectorPortsJson);

        private void BtnConnUpdates_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Updates", WslService.GetConnectorUpdatesJson);

        private void BtnConnClean_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Clean Preview", d => WslService.RunConnectorClean(d, dryRun: true));

        private void BtnConnSyncFonts_Click(object sender, RoutedEventArgs e)
        {
            double scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            int dpi = Math.Clamp((int)Math.Round(96 * scale), 72, 384);
            RunConnectorDiagAsync("Sync Fonts", d => WslService.SyncFontsToWsl(d, dpi));
        }

        private void BtnConnHandlers_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Link Handlers", WslService.InstallConnectorHandlers);

        private void BtnConnSyncGit_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Sync Git", d => WslService.SyncGitToWsl(d));

        private void BtnConnMetrics_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Metrics", WslService.GetConnectorMetricsJson);

        private void BtnConnServices_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Services", WslService.GetConnectorServicesJson);

        private void BtnConnAudio_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Audio", WslService.GetConnectorAudioJson);

        private void BtnConnLogs_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Journal Logs", d => WslService.GetConnectorLogsJson(d, "", 50));

        private void BtnConnBackupInfo_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Backup Info", WslService.GetConnectorBackupInfoJson);

        private void BtnConnCheckVersion_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Connector Version", d =>
            {
                string installed = WslService.GetConnectorVersion(d);
                if (string.IsNullOrWhiteSpace(installed))
                    return (false, "", "Connector not installed in this distro.");
                bool outdated = WslService.IsConnectorOutdated(d);
                if (outdated)
                    NotificationService.AddToast("WSL Connector", $"Update available in {d}", $"Installed {installed} → bundled {WslService.BundledConnectorVersion}. Click Upgrade Connector.");
                return (true, $"Installed: {installed}\nBundled: {WslService.BundledConnectorVersion}\nStatus: {(outdated ? "Update available" : "Up to date")}", "");
            });

        private void BtnConnCleanRun_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d) return;
            MessageBoxResult confirm;
            _suppressDeactivateHide = true;
            try
            {
                confirm = EmberMessageDialog.Show(this,
                    $"Clean package caches, thumbnail caches, and old journal logs in '{d}'?",
                    "Confirm WSL Cleanup",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, origin: "WSL Control");
            }
            finally { _suppressDeactivateHide = false; }
            if (confirm != MessageBoxResult.Yes) return;
            RunConnectorDiagAsync("Clean Cache", x => WslService.RunConnectorClean(x, dryRun: false));
        }

        private void BtnConnUpgrade_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Upgrade Connector", d =>
            {
                var (ok, msg) = WslService.InstallConnectorInDistro(d);
                return (ok, msg, ok ? "" : msg);
            });

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Hide();
    }
}
