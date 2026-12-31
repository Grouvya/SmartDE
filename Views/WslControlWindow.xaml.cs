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
        private int _connectorGeneration;
        private bool _refreshing, _refreshAgain, _keepStopped, _distroBusy, _onlineLoading;
        private string? _systemdDistro;
        private bool _systemdLoaded;
        private DateTime _hiddenAtUtc;
        private Border? _installProgress;
        private readonly System.Collections.Generic.Dictionary<string, Action> _markRunning = new();
        private readonly System.Collections.Generic.Dictionary<Button, (object Content, TextBlock? Label, string Text)> _busyButtons = new();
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
            ChkDistroSystemd.IsEnabled = false;
            Deactivated += (_, _) =>
            {
                if (_suppressDeactivateHide) return;
                _hiddenAtUtc = DateTime.UtcNow;
                Hide();
            };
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
            // Clicking the top bar button deactivates (and hides) this window just before the click arrives.
            if (IsVisible || (DateTime.UtcNow - _hiddenAtUtc).TotalMilliseconds < 300)
            {
                Hide();
                return;
            }
            var wa = ContentAwareWindowHelper.SizeBelowTopBar(this, Width, Height, 16);
            Left = Math.Clamp(left, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - Width - 8));
            Top = wa.Top + 8;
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
            TxtCurrentDistroUser.Foreground = fg;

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

            foreach (var tb in new[] { TxtPkgName, TxtWslRam, TxtWslCpus, TxtStartupCmd, TxtEnvKey, TxtEnvVal, TxtDefaultUser, TxtWslLogs, TxtConnectorDiag })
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

        private static TextBlock? FindLabel(object? content) => content switch
        {
            TextBlock t => t,
            Panel p => p.Children.OfType<TextBlock>().LastOrDefault(),
            _ => null
        };

        // Keeps the icon and label that XAML put inside the button.
        private void SetBusy(Button button, string? busyText)
        {
            if (busyText != null)
            {
                var label = FindLabel(button.Content);
                _busyButtons.TryAdd(button, (button.Content, label, label?.Text ?? ""));
                if (label != null) label.Text = busyText; else button.Content = busyText;
                button.IsEnabled = false;
            }
            else
            {
                if (_busyButtons.Remove(button, out var saved))
                {
                    if (saved.Label != null) saved.Label.Text = saved.Text; else button.Content = saved.Content;
                }
                button.IsEnabled = true;
            }
        }

        private bool BeginDistroOperation()
        {
            if (_distroBusy)
            {
                NotificationService.AddToast("WSL Control", "Please wait", "Another distribution operation is still running.");
                return false;
            }
            _distroBusy = true;
            return true;
        }

        private async Task LoadOnlineDistrosAsync()
        {
            if (_onlineLoading || CmbOnlineDistro.Items.Count > 0) return;
            _onlineLoading = true;
            try
            {
                var online = await Task.Run(() => WslService.GetOnlineDistros());
                foreach (var od in online) CmbOnlineDistro.Items.Add(od);
                if (online.Count > 0) CmbOnlineDistro.SelectedIndex = 0;
            }
            catch (Exception ex) { AppLog.Write($"WSL online list failed: {ex.Message}"); }
            finally { _onlineLoading = false; }
        }

        private async Task RefreshAllAsync(bool keepStopped = false)
        {
            _keepStopped = keepStopped;
            if (_refreshing) { _refreshAgain = true; return; }
            _refreshing = true;
            try
            {
                do
                {
                    _refreshAgain = false;
                    await RefreshAllCoreAsync();
                } while (_refreshAgain);
            }
            catch (Exception ex)
            {
                AppLog.Write($"WSL refresh failed: {ex}");
                TxtDiag.Text = $"Could not load WSL information: {ex.Message}";
            }
            finally { _refreshing = false; }
        }

        private async Task RefreshAllCoreAsync()
        {
            RenderStartupAndEnvPanels();
            _loading = true;
            bool serviceUp = false;
            try
            {
                var (svcExists, svcRunning, _, svcStatus) = await Task.Run(() => WslService.GetServiceStatus());
                // WSLService starts on demand, and wsl.exe can start it without elevation.
                var distros = svcExists
                    ? await Task.Run(() => WslService.GetDistros(forceRefresh: true))
                    : new List<WslDistroInfo>();
                if (svcExists && !svcRunning)
                    svcRunning = distros.Count > 0 || (await Task.Run(() => WslService.GetServiceStatus())).IsRunning;
                serviceUp = svcExists && svcRunning;
                if (serviceUp) _ = LoadOnlineDistrosAsync();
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
                _markRunning.Clear();
                if (_installProgress != null) DistrosPanel.Children.Add(_installProgress);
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
                        "Open the Packages section to choose and install a Linux distribution.",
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
                    bool stopped = d.State.Equals("Stopped", StringComparison.OrdinalIgnoreCase);
                    var btnStop = new Button
                    {
                        Content = stopped ? "Start" : "Stop",
                        Padding = new Thickness(8, 2, 8, 2),
                        Background = ThemeEngine.BgBrush,
                        Foreground = ThemeEngine.TextBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        Margin = new Thickness(6, 0, 0, 0)
                    };
                    string dName = d.Name;
                    var stateText = new TextBlock
                    {
                        Text = $"{d.Name}  •  {d.State}  (WSL{d.Version})",
                        Foreground = ThemeEngine.TextBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    string dVersion = d.Version;
                    _markRunning[dName] = () =>
                    {
                        stopped = false;
                        btnStop.Content = "Stop";
                        stateText.Text = $"{dName}  •  Running  (WSL{dVersion})";
                    };
                    btnStop.Click += async (_, _) =>
                    {
                        btnStop.IsEnabled = false;
                        try
                        {
                            if (stopped)
                            {
                                string user = await Task.Run(() => WslService.GetWslDefaultUser(dName));
                                if (string.IsNullOrWhiteSpace(user))
                                {
                                    NotificationService.AddToast("WSL Control", "Start Distro Failed", $"{dName} did not start.");
                                    return;
                                }
                                if (!Equals(CmbDistro.SelectedItem, dName))
                                {
                                    _loading = true;
                                    CmbDistro.SelectedItem = dName;
                                    _loading = false;
                                    ResetConnectorPanel();
                                }
                                await RefreshAllAsync();
                                return;
                            }
                            bool stoppedOk = await Task.Run(() => WslService.TerminateDistro(dName));
                            if (!stoppedOk)
                            {
                                NotificationService.AddToast("WSL Control", "Stop Distro Failed", $"{dName} is still running.");
                                await RefreshAllAsync();
                                return;
                            }
                            // Loading details would boot the distro again.
                            await RefreshAllAsync(keepStopped: Equals(CmbDistro.SelectedItem, dName));
                        }
                        catch (Exception ex) { NotificationService.AddToast("WSL Control", stopped ? "Start Distro Failed" : "Stop Distro Failed", ex.Message); }
                        finally { btnStop.IsEnabled = true; }
                    };
                    DockPanel.SetDock(btnStop, Dock.Right);
                    dock.Children.Add(btnStop);

                    dock.Children.Add(stateText);
                    row.Child = dock;
                    DistrosPanel.Children.Add(row);
                }
            }
            finally
            {
                _loading = false;
            }

            if (serviceUp) await RefreshDistroDetailsAsync(_keepStopped);
            else
            {
                await RefreshDistroDetailsAsync();
                TxtDiag.Text = "The WSL service is not available.";
            }
        }

        private async Task RefreshDistroDetailsAsync(bool keepStopped = false)
        {
            int gen = System.Threading.Interlocked.Increment(ref _detailsGeneration);
            string? distro = CmbDistro.SelectedItem as string;
            _systemdDistro = null;
            ChkDistroSystemd.IsEnabled = false;
            if (string.IsNullOrWhiteSpace(distro) || keepStopped)
            {
                string title = keepStopped && distro != null ? $"{distro} is stopped" : "Select a distribution";
                TxtDiag.Text = keepStopped && distro != null ? $"{distro} is stopped. Click Refresh to start it again." : "No WSL distributions installed.";
                TxtWslLogs.Text = "";
                TxtCurrentDistroUser.Text = "Current default user: unavailable";
                ChkDistroSystemd.IsChecked = false;
                SetNoDistroState(CronPanel, title, "Install or select a WSL distribution to inspect its crontab.");
                SetNoDistroState(ProcessesPanel, title, "Linux processes appear here after you select a running distribution.");
                SetNoDistroState(ContainersPanel, title, "Docker and Podman containers are listed per distribution.");
                SetNoDistroState(PortsPanel, title, "Listening Linux TCP ports appear here when a distribution is selected.");
                SetNoDistroState(ServicesPanel, title, "Systemd services are listed after you select a distribution.");
                SetNoDistroState(UsbPanel, title, "USB devices shared through usbipd appear here for the selected distribution.");
                return;
            }

            TxtDiag.Text = $"Checking {distro}...";
            var diagTask = Task.Run(() => WslService.GetWslDiagnostics(distro));
            var resTask = Task.Run(() => WslService.GetWslResourceUsage(distro));
            var ipTask = Task.Run(() => WslService.GetWslIpAddress(distro));
            var vhdxTask = Task.Run(() => WslService.GetDistroVhdxInfo(distro));
            var systemdTask = Task.Run(() => WslService.TryGetDistroSystemdEnabled(distro));
            var userTask = Task.Run(() => WslService.GetWslDefaultUser(distro));
            var cronTask = Task.Run(() => WslService.GetWslCronJobs(distro));
            var procsTask = Task.Run(() => WslService.GetWslProcesses(distro));
            var logsTask = Task.Run(() => WslService.GetWslSystemLogs(distro));
            var contTask = Task.Run(() => WslService.GetWslContainers(distro));
            var portsTask = Task.Run(() => WslService.GetWslListeningPorts(distro));
            var unitsTask = Task.Run(() => WslService.GetWslSystemdUnits(distro));
            var usbTask = Task.Run(() => WslService.GetUsbDevices());

            string diag = await diagTask;
            var (usedGb, totalGb, load) = await resTask;
            string ip = await ipTask;
            var (_, sizeGb) = await vhdxTask;
            bool? systemdEnabled = await systemdTask;
            if (gen != System.Threading.Volatile.Read(ref _detailsGeneration)) return;
            if (totalGb > 0 && _markRunning.TryGetValue(distro, out var markRunning)) markRunning();
            _systemdLoaded = systemdEnabled ?? false;
            _systemdDistro = systemdEnabled.HasValue ? distro : null;
            ChkDistroSystemd.IsChecked = _systemdLoaded;
            ChkDistroSystemd.IsEnabled = systemdEnabled.HasValue;
            string ram = totalGb > 0 ? $"{usedGb:F2}/{totalGb:F2} GB  |  Load: {load}" : "N/A";
            string disk = sizeGb > 0 ? $"{sizeGb:F2} GB" : "N/A";
            TxtDiag.Text = $"{diag}  |  IP: {(string.IsNullOrEmpty(ip) ? "N/A" : ip)}  |  RAM: {ram}  |  Disk: {disk}";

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
                            btnKill.IsEnabled = false;
                            if (!await Task.Run(() => WslService.KillWslProcess(distro, pId)))
                                NotificationService.AddToast("WSL Control", "Kill Process Failed", $"Process {pId} could not be stopped or has already exited.");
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
            TxtWslLogs.Text = string.IsNullOrWhiteSpace(sysLogs) ? "No system logs available." : sysLogs;
            TxtWslLogs.ScrollToEnd();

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
                            btnAct.IsEnabled = false;
                            if (!await Task.Run(() => WslService.ControlWslContainer(distro, cEng, cId, running ? "stop" : "start")))
                                NotificationService.AddToast("WSL Containers", "Action Failed", $"{cEng} could not {(running ? "stop" : "start")} container {cId}.");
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
                foreach (var (unit, state, description) in units.OrderBy(u => u.State == "failed" ? 0 : 1))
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
                            btnToggle.IsEnabled = false;
                            if (!await Task.Run(() => WslService.SetWslSystemdUnitState(distro, uName, shouldStart)))
                                NotificationService.AddToast("WSL Services", "Service Toggle Failed", $"Could not {(shouldStart ? "start" : "stop")} {uName}.");
                            await RefreshDistroDetailsAsync();
                        }
                        catch (Exception ex) { NotificationService.AddToast("WSL Services", "Service Toggle Failed", ex.Message); }
                    };
                    DockPanel.SetDock(btnToggle, Dock.Right);
                    row.Children.Add(btnToggle);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{unit} ({state})",
                        ToolTip = string.IsNullOrWhiteSpace(description) ? null : description,
                        TextTrimming = TextTrimming.CharacterEllipsis,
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
                            btn.IsEnabled = false;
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
            if (_loading) return;
            ResetConnectorPanel();
            foreach (var panel in new Panel[] { CronPanel, ProcessesPanel, ContainersPanel, PortsPanel, ServicesPanel, UsbPanel })
                panel.Children.Clear();
            TxtWslLogs.Text = "";
            TxtCurrentDistroUser.Text = "Current default user: loading...";
            _ = RefreshDistroDetailsAsync();
        }

        private void BtnRefreshAll_Click(object sender, RoutedEventArgs e) => _ = RefreshAllAsync();

        private async void BtnShutdownAll_Click(object sender, RoutedEventArgs e)
        {
            if (!BeginDistroOperation()) return;
            BtnShutdownAll.IsEnabled = false;
            try
            {
                bool ok = await Task.Run(() => WslService.ShutdownAll());
                NotificationService.AddToast("WSL Control", ok ? "WSLg Restarted" : "WSL Shutdown Failed",
                    ok ? "All WSL instances were shut down. Restarting the selected distribution." : "WSL did not shut down cleanly.");
                await RefreshAllAsync();
            }
            catch (Exception ex) { NotificationService.AddToast("WSL Control", "WSL Shutdown Failed", ex.Message); }
            finally { _distroBusy = false; BtnShutdownAll.IsEnabled = true; }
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
                if (picked != true || !BeginDistroOperation()) return;
                NotificationService.AddToast("WSL Backup", "Exporting Snapshot", $"Exporting {d}...");
                string target = dlg.FileName;
                (bool ok, string msg) result;
                try { result = await Task.Run(() => WslService.ExportDistroSnapshot(d, target)); }
                finally { _distroBusy = false; }
                var (ok, msg) = result;
                NotificationService.AddToast("WSL Backup", ok ? "Snapshot Exported" : "Export Failed", msg);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Backup", "Export Failed", ex.Message);
            }
        }

        private async void BtnCloneDistro_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d || !BeginDistroOperation()) return;
            try
            {
                string cloneName = $"{d}-Clone-{DateTime.Now:yyyyMMdd-HHmmss}";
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
            finally { _distroBusy = false; }
        }

        private async void BtnCompactVhdx_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d || !BeginDistroOperation()) return;
            BtnCompactVhdx.IsEnabled = false;
            try
            {
                NotificationService.AddToast("WSL Disk", "Compacting VHDX", $"Trimming & compacting {d}...");
                var (ok, msg) = await Task.Run(() => WslService.CompactDistroVhdx(d));
                NotificationService.AddToast("WSL Disk", ok ? "Disk Compacted" : "Compact Failed", msg);
                await RefreshAllAsync(keepStopped: ok);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Disk", "Compact Failed", ex.Message);
            }
            finally
            {
                _distroBusy = false;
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
                if (!int.TryParse(TxtWslRam.Text.Trim(), out int mem) || mem < 1 || mem > 1024)
                {
                    NotificationService.AddToast("WSL Config", "Invalid Memory Limit", "Enter a whole number of gigabytes between 1 and 1024.");
                    return;
                }
                if (!int.TryParse(TxtWslCpus.Text.Trim(), out int cpus) || cpus < 1 || cpus > Environment.ProcessorCount)
                {
                    NotificationService.AddToast("WSL Config", "Invalid Processor Count", $"Enter a number between 1 and {Environment.ProcessorCount}.");
                    return;
                }
                bool mirrored = ChkMirroredNet.IsChecked == true;
                bool systemd = ChkDistroSystemd.IsChecked == true;
                // Only touch /etc/wsl.conf when its current value was read and the user changed it.
                string? distro = systemd != _systemdLoaded && Equals(_systemdDistro, CmbDistro.SelectedItem) ? _systemdDistro : null;
                BtnSaveWslConfig.IsEnabled = false;
                var result = await Task.Run(() => WslService.SaveGlobalWslConfig(mem, cpus, mirrored, distro, systemd));
                if (result.Success && distro != null && distro == _systemdDistro) _systemdLoaded = systemd;
                NotificationService.AddToast(
                    "WSL Config",
                    result.Success ? "Saved .wslconfig" : "Save Incomplete",
                    result.Success ? result.Message + " Restart WSL to apply changes." : result.Message);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Config", "Save Failed", ex.Message);
            }
            finally { BtnSaveWslConfig.IsEnabled = true; }
        }

        private async void BtnInstallPkg_Click(object sender, RoutedEventArgs e)
        {
            string? distro = CmbDistro.SelectedItem as string;
            string pkg = TxtPkgName.Text.Trim();
            if (string.IsNullOrWhiteSpace(distro) || string.IsNullOrWhiteSpace(pkg)) return;
            SetBusy(BtnInstallPkg, "Installing...");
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
                SetBusy(BtnInstallPkg, null);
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
                int sep = entry.IndexOf('|');
                row.Children.Add(new TextBlock { Text = sep > 0 ? $"{entry[..sep]}:  {entry[(sep + 1)..]}" : entry, ToolTip = entry, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = ThemeEngine.TextBrush, FontSize = 14.375, VerticalAlignment = VerticalAlignment.Center });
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
                        string? distro = CmbDistro.SelectedItem as string;
                        await Task.Run(() => WslService.SyncSharedEnvToWsl(distro, includeRunning: true));
                    }
                    catch (Exception ex)
                    {
                        NotificationService.AddToast("WSL Env Sync", "Sync Failed", ex.Message);
                    }
                };
                DockPanel.SetDock(btnDel, Dock.Right);
                row.Children.Add(btnDel);
                row.Children.Add(new TextBlock { Text = $"{kv.Key}={kv.Value}", TextTrimming = TextTrimming.CharacterEllipsis, Foreground = ThemeEngine.TextBrush, FontSize = 14.375, VerticalAlignment = VerticalAlignment.Center });
                EnvPanel.Children.Add(row);
            }
        }

        private async void BtnInstallDistro_Click(object sender, RoutedEventArgs e)
        {
            if (CmbOnlineDistro.SelectedItem is not string d)
            {
                NotificationService.AddToast("WSL Installer", "No Distribution List", "The list of available distributions is not loaded. Check your connection and try again.");
                await LoadOnlineDistrosAsync();
                return;
            }
            if (CmbDistro.Items.Cast<string>().Contains(d, StringComparer.OrdinalIgnoreCase))
            {
                NotificationService.AddToast("WSL Installer", "Already Installed", $"{d} is already installed.");
                return;
            }
            SetBusy(BtnInstallDistro, $"Installing {d}…");
            _installProgress = new Border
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
            };
            DistrosPanel.Children.Insert(0, _installProgress);
            try
            {
                var (ok, msg) = await System.Threading.Tasks.Task.Run(() => WslService.InstallOnlineDistro(d));
                NotificationService.AddToast("WSL Installer", ok ? $"Installing {d}" : "Installation failed", msg);
                if (ok)
                {
                    // Setup continues in its own window; wait for the distro to be registered.
                    for (int i = 0; i < 180; i++)
                    {
                        await Task.Delay(5000);
                        var now = await Task.Run(() => WslService.GetDistros(forceRefresh: true));
                        var found = now.FirstOrDefault(x => x.Name.Equals(d, StringComparison.OrdinalIgnoreCase));
                        if (found != null && !found.State.Equals("Installing", StringComparison.OrdinalIgnoreCase))
                        {
                            NotificationService.AddToast("WSL Installer", $"{d} installed", $"{d} is ready.");
                            break;
                        }
                    }
                    ClearInstallProgress();
                    await RefreshAllAsync();
                }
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
                ClearInstallProgress();
                SetBusy(BtnInstallDistro, null);
            }
        }

        private void ClearInstallProgress()
        {
            if (_installProgress != null) DistrosPanel.Children.Remove(_installProgress);
            _installProgress = null;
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
            if (!WslService.IsValidEnvName(k))
            {
                NotificationService.AddToast("WSL Env Sync", "Invalid Variable Name", "Use letters, digits and underscores, and do not start with a digit.");
                return;
            }
            try
            {
                ConfigService.Current.WslSharedEnvVars[k] = v;
                ConfigService.Save();
                TxtEnvKey.Text = "";
                TxtEnvVal.Text = "";
                RenderStartupAndEnvPanels();
                string? distro = CmbDistro.SelectedItem as string;
                int synced = await Task.Run(() => WslService.SyncSharedEnvToWsl(distro, includeRunning: true));
                NotificationService.AddToast("WSL Env Sync", synced > 0 ? "Synced Env Vars" : "Saved Env Var",
                    synced > 0 ? $"Synced {k} to {synced} WSL distro(s). New terminal sessions will see it." : $"Saved {k}, but no WSL distro could be updated right now.");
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
                if (ok) { TxtDefaultUser.Text = ""; await RefreshDistroDetailsAsync(); }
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
                if (picked != true || !BeginDistroOperation()) return;
                string target = dlg.FolderName;
                NotificationService.AddToast("WSL Move", "Moving Distro", $"Moving {d} to {target}...");
                (bool ok, string msg) result;
                try { result = await Task.Run(() => WslService.MoveDistroToFolder(d, target)); }
                finally { _distroBusy = false; }
                var (ok, msg) = result;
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
                if (confirm != MessageBoxResult.Yes || !BeginDistroOperation()) return;
                (bool ok, string msg) result;
                try { result = await Task.Run(() => WslService.UnregisterDistro(d)); }
                finally { _distroBusy = false; }
                var (ok, msg) = result;
                ResetConnectorPanel();
                NotificationService.AddToast("WSL Unregister", ok ? "Distro Removed" : "Failed", msg);
                await RefreshAllAsync();
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Unregister", "Failed", ex.Message);
            }
        }

        private void ResetConnectorPanel()
        {
            _connectorGeneration++;
            ConnectorActionsPanel.Children.Clear();
            ConnectorActionsPanel.Visibility = Visibility.Collapsed;
            TxtConnectorDiag.Text = "Select a connector tool above to run diagnostics in the selected distro.";
        }

        private static string FormatConnectorOutput(string label, string output)
        {
            string text = output.Trim();
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (root.ValueKind == System.Text.Json.JsonValueKind.Array && root.GetArrayLength() == 0)
                    return label == "Services" ? "No running systemd services found." : $"{label}: nothing found.";
                if (label == "Journal Logs" && root.ValueKind == System.Text.Json.JsonValueKind.Object &&
                    root.TryGetProperty("lines", out var lines) && lines.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    if (lines.GetArrayLength() > 0) return string.Join(Environment.NewLine, lines.EnumerateArray().Select(l => l.ToString()));
                    return root.TryGetProperty("error", out var err) ? err.ToString() : "No journal entries found.";
                }
            }
            catch (System.Text.Json.JsonException) { }
            return text;
        }

        private async void RunConnectorDiagAsync(string label, Func<string, (bool Ok, string Output, string Error)> action, string? forDistro = null)
        {
            if ((forDistro ?? CmbDistro.SelectedItem as string) is not string d)
            {
                TxtConnectorDiag.Text = "Select a WSL distribution first.";
                return;
            }
            int gen = ++_connectorGeneration;
            ConnectorActionsPanel.Children.Clear();
            ConnectorActionsPanel.Visibility = Visibility.Collapsed;
            TxtConnectorDiag.Text = $"Running {label} in {d}...";
            try
            {
                var (ok, output, error) = await Task.Run(() => action(d));
                if (gen != _connectorGeneration) return;
                TxtConnectorDiag.Text = ok
                    ? (string.IsNullOrWhiteSpace(output) ? $"{label}: OK" : FormatConnectorOutput(label, output))
                    : $"{label} failed: {(string.IsNullOrWhiteSpace(error) ? output : error).Trim()}";
                if (ok && !string.IsNullOrWhiteSpace(output))
                {
                    if (label == "Ports") PopulatePortActionRows(output);
                    else if (label == "Services") PopulateServiceActionRows(d, output);
                }
            }
            catch (Exception ex)
            {
                if (gen == _connectorGeneration) TxtConnectorDiag.Text = $"{label} error: {ex.Message}";
            }
        }

        private void PopulatePortActionRows(string json)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) return;
                var shown = new System.Collections.Generic.HashSet<int>();
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (shown.Count >= 8) break;
                    int port = el.TryGetProperty("port", out var pEl) ? pEl.GetInt32() : 0;
                    string proc = el.TryGetProperty("process", out var prEl) ? prEl.GetString() ?? "" : "";
                    string proto = el.TryGetProperty("proto", out var ptEl) ? ptEl.GetString() ?? "tcp" : "tcp";
                    if (port <= 0) continue;
                    if (!proto.Equals("tcp", StringComparison.OrdinalIgnoreCase)) continue;
                    if (port is 22 or 53 or 123 or 323 or 5353 || !shown.Add(port)) continue;

                    var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                    var openBtn = new Button
                    {
                        Content = $"Open :{port}",
                        Padding = new Thickness(8, 3, 8, 3),
                        BorderThickness = new Thickness(1),
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    int capturedPort = port;
                    openBtn.Click += (_, _) =>
                    {
                        if (WslService.IsLocalPortOpen(capturedPort))
                            Win32ShellService.Launch($"http://localhost:{capturedPort}/");
                        else
                            TxtConnectorDiag.Text = $"localhost:{capturedPort} is not reachable from Windows.";
                    };
                    DockPanel.SetDock(openBtn, Dock.Right);
                    row.Children.Add(openBtn);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{proto.ToUpperInvariant()} :{port}{(string.IsNullOrWhiteSpace(proc) ? "" : $"  ({proc})")}",
                        VerticalAlignment = VerticalAlignment.Center,
                        Foreground = ThemeEngine.TextBrush,
                        FontSize = 12.5
                    });
                    ConnectorActionsPanel.Children.Add(row);
                }
                if (shown.Count > 0) ConnectorActionsPanel.Visibility = Visibility.Visible;
            }
            catch { }
        }

        private static bool IsCoreService(string unit) =>
            new[] { "systemd-", "dbus", "user@", "user-runtime-dir@", "polkit", "getty@", "accounts-daemon", "wsl-" }
                .Any(p => unit.StartsWith(p, StringComparison.Ordinal));

        private void PopulateServiceActionRows(string distro, string json)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) return;
                int shown = 0;
                // Prefer services people manage by hand over core system ones.
                var ordered = doc.RootElement.EnumerateArray()
                    .Where(el => !el.TryGetProperty("sub", out var sub) || sub.GetString() == "running")
                    .OrderBy(el => el.TryGetProperty("unit", out var u) && IsCoreService(u.GetString() ?? "") ? 1 : 0);
                foreach (var el in ordered)
                {
                    if (shown >= 8) break;
                    string unit = el.TryGetProperty("unit", out var uEl) ? uEl.GetString() ?? "" : "";
                    string desc = el.TryGetProperty("description", out var dEl) ? dEl.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(unit)) continue;

                    var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                    var btns = new StackPanel { Orientation = Orientation.Horizontal };
                    string capturedUnit = unit;
                    var restartBtn = new Button { Content = "Restart", Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 4, 0), BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand };
                    restartBtn.Click += (_, _) => RunConnectorDiagAsync($"Restart {capturedUnit}", x => WslService.ControlConnectorService(x, "restart", capturedUnit), distro);
                    var stopBtn = new Button { Content = "Stop", Padding = new Thickness(7, 2, 7, 2), BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand };
                    stopBtn.Click += (_, _) => RunConnectorDiagAsync($"Stop {capturedUnit}", x => WslService.ControlConnectorService(x, "stop", capturedUnit), distro);
                    btns.Children.Add(restartBtn);
                    btns.Children.Add(stopBtn);
                    DockPanel.SetDock(btns, Dock.Right);
                    row.Children.Add(btns);
                    row.Children.Add(new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(desc) ? unit : $"{unit} — {desc}",
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Foreground = ThemeEngine.TextBrush,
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

        private void BtnConnRepair_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Repair", WslService.RepairConnectorDoctor);

        private void BtnConnCapabilities_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Capabilities", WslService.GetConnectorCapabilitiesJson);

        private void BtnConnClipboard_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Linux Clipboard", WslService.ReadLinuxClipboard);

        private void BtnConnPushClipboard_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Send Clipboard", d =>
            {
                string text = "";
                try { if (System.Windows.Clipboard.ContainsText()) text = System.Windows.Clipboard.GetText(); } catch { }
                if (string.IsNullOrEmpty(text)) return (false, "", "The Windows clipboard has no text to send.");
                return WslService.WriteLinuxClipboard(d, text);
            });

        private void BtnConnOpenPort_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Open Port", d =>
            {
                var ports = WslService.GetConnectorPortsJson(d);
                if (!ports.Ok) return ports;
                int port = 0;
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(ports.Json);
                    if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                    {
                        foreach (var item in doc.RootElement.EnumerateArray())
                        {
                            if (item.TryGetProperty("port", out var p) && p.TryGetInt32(out int found) && found > 0)
                            {
                                port = found;
                                break;
                            }
                        }
                    }
                }
                catch { }
                if (port <= 0) return (false, ports.Json, "No listening TCP port was found.");
                var expose = WslService.GetConnectorExposeJson(d, port);
                bool reachable = WslService.IsLocalPortOpen(port);
                if (reachable) Win32ShellService.Launch($"http://localhost:{port}/");
                return (reachable, expose.Json + (reachable ? $"\nOpened http://localhost:{port}/" : $"\nlocalhost:{port} is not reachable from Windows."), reachable ? "" : "The port is not reachable from Windows.");
            });

        private void BtnConnAppearance_Click(object sender, RoutedEventArgs e)
        {
            double scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            int factor = Math.Max(1, (int)Math.Round(scale));
            string layout = "us";
            try
            {
                var lang = Win32ShellService.GetInputLanguages().FirstOrDefault(l => l.IsCurrent) ?? Win32ShellService.GetInputLanguages().FirstOrDefault();
                if (lang != null) layout = WslService.KeyboardLayoutFromShortCode(lang.ShortCode);
            }
            catch { }
            RunConnectorDiagAsync("Sync Look", d => WslService.SyncAppearanceToWsl(d, layout, factor));
        }

        private void BtnConnFollowLogs_Click(object sender, RoutedEventArgs e)
            => RunConnectorDiagAsync("Follow Logs", d => WslService.FollowConnectorLogs(d));

        private void BtnConnReveal_Click(object sender, RoutedEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d)
            {
                TxtConnectorDiag.Text = "Select a WSL distribution first.";
                return;
            }
            var (ok, message) = WslService.RevealDistroPath(d);
            TxtConnectorDiag.Text = ok ? $"Opened {message}" : message;
        }

        private void Window_DragOver(object sender, System.Windows.DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_Drop(object sender, System.Windows.DragEventArgs e)
        {
            if (CmbDistro.SelectedItem is not string d || e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] files)
            {
                TxtConnectorDiag.Text = "Select a WSL distribution, then drop files to copy them in.";
                return;
            }
            var (ok, message) = WslService.CopyDroppedFilesToDistro(d, files);
            TxtConnectorDiag.Text = message;
            if (!ok) NotificationService.AddToast("WSL", "Drop failed", message);
        }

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
                    return (false, "", "Connector not installed in this distro. Click Upgrade Connector to install it.");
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
            RunConnectorDiagAsync("Clean Cache", x => WslService.RunConnectorClean(x, dryRun: false), d);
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
