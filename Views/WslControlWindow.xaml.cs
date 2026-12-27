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
        private readonly Action _themeChangedHandler;

        public WslControlWindow()
        {
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this, preferredWidth: 660, preferredHeight: 700);
            ApplyTheme();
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
            Width = Math.Clamp(660, MinWidth, MaxWidth);
            Height = Math.Clamp(700, MinHeight, MaxHeight);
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
            RootBorder.Background = ThemeEngine.BgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            PkgBorder.Background = ThemeEngine.SurfaceBrush;
            PkgBorder.BorderBrush = ThemeEngine.BorderBrush;
            CfgBorder.Background = ThemeEngine.SurfaceBrush;
            CfgBorder.BorderBrush = ThemeEngine.BorderBrush;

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

        private async Task RefreshAllAsync()
        {
            _loading = true;
            try
            {
                var distros = await Task.Run(() => WslService.GetDistros(forceRefresh: true));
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
                        await Task.Run(() => WslService.TerminateDistro(dName));
                        await RefreshAllAsync();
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
            string? distro = CmbDistro.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(distro)) return;

            var diagTask = Task.Run(() => WslService.GetWslDiagnostics(distro));
            var resTask = Task.Run(() => WslService.GetWslResourceUsage(distro));
            var ipTask = Task.Run(() => WslService.GetWslIpAddress(distro));
            var vhdxTask = Task.Run(() => WslService.GetDistroVhdxInfo(distro));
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
            TxtDiag.Text = $"{diag}  |  IP: {(string.IsNullOrEmpty(ip) ? "N/A" : ip)}  |  RAM: {usedGb:F2}/{totalGb:F2} GB  |  Load: {load}  |  Disk: {sizeGb:F2} GB";

            var cronJobs = await cronTask;
            CronPanel.Children.Clear();
            if (cronJobs.Count == 0)
            {
                CronPanel.Children.Add(new TextBlock { Text = "No user crontab entries.", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 11.5 });
            }
            else
            {
                foreach (var cj in cronJobs)
                    CronPanel.Children.Add(new TextBlock { Text = cj, Foreground = ThemeEngine.TextBrush, FontSize = 11.5 });
            }

            var procs = await procsTask;
            ProcessesPanel.Children.Clear();
            if (procs.Count == 0)
            {
                ProcessesPanel.Children.Add(new TextBlock { Text = "No active Linux processes.", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 11.5 });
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
                        await Task.Run(() => WslService.KillWslProcess(distro, pId));
                        await RefreshDistroDetailsAsync();
                    };
                    DockPanel.SetDock(btnKill, Dock.Right);
                    row.Children.Add(btnKill);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"[{pid}] {comm}  (CPU {cpu}% | MEM {mem}%)",
                        Foreground = ThemeEngine.TextBrush,
                        FontSize = 11.5,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    ProcessesPanel.Children.Add(row);
                }
            }

            TxtWslLogs.Text = await logsTask;

            var online = await onlineTask;
            if (online.Count > 0 && CmbOnlineDistro.Items.Count == 0)
            {
                foreach (var od in online) CmbOnlineDistro.Items.Add(od);
                CmbOnlineDistro.SelectedIndex = 0;
            }
            RenderStartupAndEnvPanels();

            var containers = await contTask;
            ContainersPanel.Children.Clear();
            if (containers.Count == 0)
            {
                ContainersPanel.Children.Add(new TextBlock { Text = "No Docker/Podman containers detected.", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 11.5 });
            }
            else
            {
                foreach (var (eng, id, name, status) in containers)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
                    bool running = status.StartsWith("Up", StringComparison.OrdinalIgnoreCase);
                    var btnAct = new Button
                    {
                        Content = running ? "Stop" : "Start",
                        Padding = new Thickness(7, 2, 7, 2),
                        Background = ThemeEngine.SurfaceBrush,
                        Foreground = ThemeEngine.TextBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        Margin = new Thickness(4, 0, 0, 0)
                    };
                    string cEng = eng, cId = id;
                    btnAct.Click += async (_, _) =>
                    {
                        await Task.Run(() => WslService.ControlWslContainer(distro, cEng, cId, running ? "stop" : "start"));
                        await RefreshDistroDetailsAsync();
                    };
                    DockPanel.SetDock(btnAct, Dock.Right);
                    row.Children.Add(btnAct);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"[{eng}] {name} — {status}",
                        Foreground = ThemeEngine.TextBrush,
                        FontSize = 11.5,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    ContainersPanel.Children.Add(row);
                }
            }

            var ports = await portsTask;
            PortsPanel.Children.Clear();
            if (ports.Count == 0)
            {
                PortsPanel.Children.Add(new TextBlock { Text = "No listening TCP ports.", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 11.5 });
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
            ServicesPanel.Children.Clear();
            if (units.Count == 0)
            {
                ServicesPanel.Children.Add(new TextBlock { Text = "Systemd not active or no running services.", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 11.5 });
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
                        await Task.Run(() => WslService.SetWslSystemdUnitState(distro, uName, shouldStart));
                        await RefreshDistroDetailsAsync();
                    };
                    DockPanel.SetDock(btnToggle, Dock.Right);
                    row.Children.Add(btnToggle);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{unit} ({state})",
                        Foreground = ThemeEngine.TextBrush,
                        FontSize = 11.5,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    ServicesPanel.Children.Add(row);
                }
            }

            var usbs = await usbTask;
            UsbPanel.Children.Clear();
            if (usbs.Count == 0)
            {
                UsbPanel.Children.Add(new TextBlock { Text = "No usbipd USB devices found.", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 11.5 });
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
                        var (ok, msg) = await Task.Run(() => WslService.SetUsbWslAttached(bid, !attached));
                        if (!ok) NotificationService.AddToast("WSL USB", "usbipd Error", msg);
                        await RefreshDistroDetailsAsync();
                    };
                    DockPanel.SetDock(btn, Dock.Right);
                    row.Children.Add(btn);
                    row.Children.Add(new TextBlock
                    {
                        Text = $"[{busId}] {dev} ({state})",
                        Foreground = ThemeEngine.TextBrush,
                        FontSize = 11.5,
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
                await Task.Run(() => WslService.SaveGlobalWslConfig(mem, cpus, mirrored, distro, systemd));
                NotificationService.AddToast("WSL Config", "Saved .wslconfig", "Saved global .wslconfig and /etc/wsl.conf (restart WSL to apply).");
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
                row.Children.Add(new TextBlock { Text = entry, Foreground = ThemeEngine.TextBrush, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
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
                    ConfigService.Current.WslSharedEnvVars.Remove(k);
                    ConfigService.Save();
                    RenderStartupAndEnvPanels();
                    await Task.Run(() => WslService.SyncSharedEnvToWsl());
                };
                DockPanel.SetDock(btnDel, Dock.Right);
                row.Children.Add(btnDel);
                row.Children.Add(new TextBlock { Text = $"{kv.Key}={kv.Value}", Foreground = ThemeEngine.TextBrush, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
                EnvPanel.Children.Add(row);
            }
        }

        private async void BtnInstallDistro_Click(object sender, RoutedEventArgs e)
        {
            if (CmbOnlineDistro.SelectedItem is not string d) return;
            BtnInstallDistro.IsEnabled = false;
            try
            {
                var (ok, msg) = await System.Threading.Tasks.Task.Run(() => WslService.InstallOnlineDistro(d));
                NotificationService.AddToast("WSL Installer", ok ? "Installing Distro" : "Install Failed", msg);
            }
            finally
            {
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
            ConfigService.Current.WslSharedEnvVars[k] = v;
            ConfigService.Save();
            TxtEnvKey.Text = "";
            TxtEnvVal.Text = "";
            RenderStartupAndEnvPanels();
            await Task.Run(() => WslService.SyncSharedEnvToWsl());
            NotificationService.AddToast("WSL Env Sync", "Synced Env Vars", $"Synced {k} across WSL distros.");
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
                    confirm = MessageBox.Show(this, $"Permanently unregister and delete '{d}'?", "Confirm Unregister WSL Distro",
                        MessageBoxButton.YesNo, MessageBoxImage.Warning);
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

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Hide();
    }
}
