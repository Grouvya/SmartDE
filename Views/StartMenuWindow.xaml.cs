using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Models;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class StartMenuWindow : Window
    {
        public event Action<AppEntry>? PinToDockRequested;
        public event Action? DesktopRefreshRequested;
        public event Action? ResourceMonitorRequested;
        public event Action? ThemesSettingsRequested;
        public event Action<string>? QuickLookRequested;
        public event Action? EmojiFolderIconRequested;
        public event Action? BatchRenameRequested;
        public event Action? CommandPaletteRequested;
        public event Action? RunDialogRequested;

        private List<AppEntry> _allApps = new();
        private List<AppEntry> _filtered = new();
        private SpotlightResult? _spotlightAction;
        private string _selectedCategory = "All";
        private Point _dragStart;
        private DateTime _lastDeactivatedUtc = DateTime.MinValue;
        private readonly System.Windows.Threading.DispatcherTimer _searchDebounce;

        private void LoadFooterUser()
        {
            var (user, avatarPath) = Win32ShellService.GetWindowsUserInfo();
            TxtFooterUser.Text = user;
            TxtFooterInitial.Text = string.IsNullOrEmpty(user) ? "U" : user.Substring(0, 1).ToUpperInvariant();
            if (!string.IsNullOrEmpty(avatarPath) && System.IO.File.Exists(avatarPath))
            {
                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(avatarPath, UriKind.Absolute);
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 64;
                    bmp.EndInit();
                    bmp.Freeze();
                    ImgFooterAvatar.Source = bmp;
                    ImgFooterAvatar.Visibility = Visibility.Visible;
                    TxtFooterInitial.Visibility = Visibility.Collapsed;
                }
                catch { }
            }
        }

        public StartMenuWindow()
        {
            InitializeComponent();
            _searchDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
            _searchDebounce.Tick += (_, _) =>
            {
                _searchDebounce.Stop();
                FilterApps(TxtSearch.Text);
            };
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Deactivated += (_, _) => { _lastDeactivatedUtc = DateTime.UtcNow; Hide(); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };

            LoadFooterUser();
            ApplyTheme();
            ThemeEngine.ThemeChanged += () => Dispatcher.Invoke(() =>
            {
                ApplyTheme();
                RenderApps();
            });
        }

        public void OpenMenu(bool focusSearch)
        {
            if (IsVisible || (!focusSearch && (DateTime.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 250))
            {
                Hide();
                return;
            }
            _allApps = AppDiscoveryService.GetAllApps();
            if (!_allApps.Any(a => a.TargetPath == "smartde://emoji-folder-icon"))
            {
                _allApps.Insert(0, new AppEntry
                {
                    Name = "Emoji Folder Icon",
                    TargetPath = "smartde://emoji-folder-icon",
                    Category = "Utilities & Tools",
                    Icon = ColorfulIconHelper.GetIcon("folder")
                });
            }
            if (!_allApps.Any(a => a.TargetPath == "smartde://batch-rename"))
            {
                _allApps.Insert(1, new AppEntry
                {
                    Name = "Batch File Renamer",
                    TargetPath = "smartde://batch-rename",
                    Category = "Utilities & Tools",
                    Icon = ColorfulIconHelper.GetIcon("clipboard")
                });
            }
            if (!_allApps.Any(a => a.TargetPath == "smartde://command-palette"))
            {
                _allApps.Insert(0, new AppEntry
                {
                    Name = "Command Palette",
                    TargetPath = "smartde://command-palette",
                    Category = "Utilities & Tools",
                    Icon = ColorfulIconHelper.GetIcon("search")
                });
            }
            if (!_allApps.Any(a => a.TargetPath == "smartde://run-dialog"))
            {
                _allApps.Insert(1, new AppEntry
                {
                    Name = "Run...",
                    TargetPath = "smartde://run-dialog",
                    Category = "System & Admin",
                    Icon = ColorfulIconHelper.GetIcon("terminal")
                });
            }
            _selectedCategory = "All";
            TxtSearch.Text = "";
            FilterApps("");

            var wa = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            var source = PresentationSource.FromVisual(Application.Current.MainWindow);
            double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            Left = (wa.Left / scaleX) + 16;
            Top = (wa.Top / scaleY) + 46;

            Show();
            UiAnimationHelper.AnimateFlyoutIn(this);
            Activate();
            if (focusSearch) TxtSearch.Focus();
        }

        public void ApplyTheme()
        {
            MenuRoot.Background = ThemeEngine.PanelBgBrush;
            MenuRoot.BorderBrush = ThemeEngine.BorderBrush;
            SearchBoxBorder.Background = ThemeEngine.SurfaceBrush;
            SearchBoxBorder.BorderBrush = ThemeEngine.BorderBrush;
            FooterBorder.BorderBrush = ThemeEngine.BorderBrush;

            var fg = ThemeEngine.TextBrush;
            var fgSec = ThemeEngine.TextSecondaryBrush;
            var surf = ThemeEngine.SurfaceBrush;
            var border = ThemeEngine.BorderBrush;

            TxtSearch.Foreground = fg;
            TxtSearch.CaretBrush = fg;
            TxtSearchPlaceholder.Foreground = fgSec;
            LblQuickSystem.Foreground = fgSec;
            LblAppsHint.Foreground = fgSec;
            TxtFooterUser.Foreground = fg;
            TxtFooterInitial.Foreground = ThemeEngine.ContrastOnAccentBrush;
            FooterAvatarBorder.Background = ThemeEngine.AccentBrush;
            FooterAvatarBorder.BorderBrush = border;

            foreach (var b in new[] { BtnSysUser, BtnSysSettings, BtnSysControl, BtnSysAdminTools, BtnSysGodMode, BtnSysStats, BtnSysThemes,
                BtnPowerLock, BtnPowerSleep, BtnPowerSignOut, BtnPowerRestart, BtnPowerShutdown })
            {
                b.Background = surf;
                b.Foreground = fg;
                b.BorderBrush = border;
            }

            ImgMenuSearch.Source = ColorfulIconHelper.GetIcon("search");
            ImgSysUser.Source = ColorfulIconHelper.GetIcon("folder");
            ImgSysSettings.Source = ColorfulIconHelper.GetIcon("settings");
            ImgSysControl.Source = ColorfulIconHelper.GetIcon("controlpanel");
            ImgSysAdminTools.Source = ColorfulIconHelper.GetIcon("admintools");
            ImgSysGodMode.Source = ColorfulIconHelper.GetIcon("godmode");
            ImgSysStats.Source = ColorfulIconHelper.GetIcon("taskmgr");
            ImgSysThemes.Source = ColorfulIconHelper.GetSettingsLogo();
            BtnSpotlightAction.Background = ThemeEngine.AccentBrush;
            BtnSpotlightAction.Foreground = ThemeEngine.ContrastOnAccentBrush;
            BtnSpotlightAction.BorderBrush = ThemeEngine.AccentBrush;
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            TxtSearchPlaceholder.Visibility = string.IsNullOrEmpty(TxtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            _searchDebounce.Stop();
            _searchDebounce.Start();
        }

        private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (_spotlightAction != null)
                {
                    ExecuteSpotlightAction();
                    return;
                }
                if (_filtered.Count > 0)
                {
                    if (_filtered[0].TargetPath == "smartde://emoji-folder-icon")
                    {
                        Hide();
                        EmojiFolderIconRequested?.Invoke();
                        return;
                    }
                    if (_filtered[0].TargetPath == "smartde://batch-rename")
                    {
                        Hide();
                        BatchRenameRequested?.Invoke();
                        return;
                    }
                    if (_filtered[0].TargetPath == "smartde://command-palette")
                    {
                        Hide();
                        CommandPaletteRequested?.Invoke();
                        return;
                    }
                    if (_filtered[0].TargetPath == "smartde://run-dialog")
                    {
                        Hide();
                        RunDialogRequested?.Invoke();
                        return;
                    }
                    RecordRecentApp(_filtered[0].TargetPath);
                    Win32ShellService.Launch(_filtered[0].TargetPath, _filtered[0].Arguments, displayName: _filtered[0].Name);
                    Hide();
                }
            }
            else if ((e.Key == Key.F3 || (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)) && _filtered.Count > 0)
            {
                QuickLookRequested?.Invoke(_filtered[0].TargetPath);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Hide();
            }
        }

        private void ExecuteSpotlightAction()
        {
            if (_spotlightAction == null) return;
            if (_spotlightAction.IsQrAction)
            {
                var qr = QrCodeHelper.GenerateQr(_spotlightAction.CopyValue, 220);
                if (qr != null)
                {
                    ClipboardService.CopyImageToClipboard(qr);
                    NotificationService.AddToast("QR Generator", "QR Code Copied", _spotlightAction.CopyValue);
                }
            }
            else if (_spotlightAction.IsCopyAction)
            {
                ClipboardService.CopyToClipboard(_spotlightAction.CopyValue);
            }
            else if (_spotlightAction.IsScriptAction)
            {
                SearchActionService.RunQuickScript(_spotlightAction.ScriptShell, _spotlightAction.ScriptCommand);
            }
            else if (_spotlightAction.IsKillProcess && !string.IsNullOrWhiteSpace(_spotlightAction.TargetProcessName))
            {
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    try
                    {
                        if (p.ProcessName.Contains(_spotlightAction.TargetProcessName, StringComparison.OrdinalIgnoreCase))
                            p.Kill(entireProcessTree: true);
                    }
                    catch { }
                }
            }
            else if (!string.IsNullOrEmpty(_spotlightAction.ActionTarget))
            {
                Win32ShellService.Launch(_spotlightAction.ActionTarget, displayName: _spotlightAction.Title);
            }
            Hide();
        }

        private void BtnSpotlightAction_Click(object sender, RoutedEventArgs e) => ExecuteSpotlightAction();

        private void FilterApps(string query)
        {
            _spotlightAction = SearchActionService.EvaluateQuickAction(query);
            if (_spotlightAction != null)
            {
                TxtSpotlightTitle.Text = _spotlightAction.Title;
                TxtSpotlightSub.Text = _spotlightAction.Subtitle;
                BtnSpotlightAction.Visibility = Visibility.Visible;
            }
            else
            {
                BtnSpotlightAction.Visibility = Visibility.Collapsed;
            }

            if (string.IsNullOrWhiteSpace(query))
            {
                _filtered = _allApps;
            }
            else
            {
                string q = query.Trim();
                var appMatches = _allApps
                    .Where(a => a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                                a.Category.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var fileMatches = SearchActionService.SearchLocalFiles(q, 10);
                _filtered = appMatches.Concat(fileMatches).ToList();
            }
            RenderApps();
        }

        private void RenderCategoryChips()
        {
            CategoryChipsPanel.Children.Clear();
            var cats = _allApps
                .Select(a => string.IsNullOrWhiteSpace(a.Category) ? "Applications" : a.Category)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => GetCategoryPriority(c))
                .ThenBy(c => c, StringComparer.OrdinalIgnoreCase)
                .Take(7)
                .ToList();
            cats.Insert(0, "All");

            foreach (var cat in cats)
            {
                bool active = cat.Equals(_selectedCategory, StringComparison.OrdinalIgnoreCase);
                var chip = new Button
                {
                    Content = cat,
                    FontSize = 11,
                    FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold,
                    Padding = new Thickness(9, 3, 9, 3),
                    Margin = new Thickness(0, 0, 5, 4),
                    Background = active ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush,
                    Foreground = active ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
                    BorderBrush = active ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                string captured = cat;
                chip.Click += (_, _) =>
                {
                    _selectedCategory = captured;
                    RenderApps();
                };
                CategoryChipsPanel.Children.Add(chip);
            }
        }

        private void RenderApps()
        {
            RenderCategoryChips();
            AppsCategoriesPanel.Children.Clear();

            if (_selectedCategory.Equals("All", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(TxtSearch.Text))
            {
                var favs = ConfigService.Current.FavoriteApps
                    .Select(p => _allApps.FirstOrDefault(a => a.TargetPath.Equals(p, StringComparison.OrdinalIgnoreCase)))
                    .Where(a => a != null)
                    .Cast<AppEntry>()
                    .Take(12)
                    .ToList();
                if (favs.Count > 0)
                {
                    AppsCategoriesPanel.Children.Add(new TextBlock
                    {
                        Text = "★ Favorites",
                        FontSize = 12,
                        FontWeight = FontWeights.Bold,
                        Foreground = ThemeEngine.AccentBrush,
                        Margin = new Thickness(4, 4, 4, 4)
                    });
                    var favWrap = new WrapPanel { Orientation = Orientation.Horizontal };
                    foreach (var f in favs) favWrap.Children.Add(CreateAppTile(f));
                    AppsCategoriesPanel.Children.Add(favWrap);
                }

                var recents = ConfigService.Current.RecentApps
                    .Select(p => _allApps.FirstOrDefault(a => a.TargetPath.Equals(p, StringComparison.OrdinalIgnoreCase)))
                    .Where(a => a != null)
                    .Cast<AppEntry>()
                    .Take(6)
                    .ToList();
                if (recents.Count > 0)
                {
                    AppsCategoriesPanel.Children.Add(new TextBlock
                    {
                        Text = "Recent",
                        FontSize = 12,
                        FontWeight = FontWeights.Bold,
                        Foreground = ThemeEngine.AccentBrush,
                        Margin = new Thickness(4, 4, 4, 4)
                    });
                    var recentWrap = new WrapPanel { Orientation = Orientation.Horizontal };
                    foreach (var r in recents) recentWrap.Children.Add(CreateAppTile(r));
                    AppsCategoriesPanel.Children.Add(recentWrap);
                }
            }

            var sourceList = _selectedCategory.Equals("All", StringComparison.OrdinalIgnoreCase)
                ? _filtered
                : _filtered.Where(a => (string.IsNullOrWhiteSpace(a.Category) ? "Applications" : a.Category)
                    .Equals(_selectedCategory, StringComparison.OrdinalIgnoreCase)).ToList();

            var groups = sourceList
                .Take(160)
                .GroupBy(a => string.IsNullOrWhiteSpace(a.Category) ? "Applications" : a.Category)
                .OrderBy(g => GetCategoryPriority(g.Key))
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

            foreach (var grp in groups)
            {
                var header = new TextBlock
                {
                    Text = $"{grp.Key} ({grp.Count()})",
                    FontSize = 12,
                    FontWeight = FontWeights.Bold,
                    Foreground = ThemeEngine.AccentBrush,
                    Margin = new Thickness(4, 10, 4, 4)
                };
                AppsCategoriesPanel.Children.Add(header);

                var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
                foreach (var app in grp)
                {
                    wrap.Children.Add(CreateAppTile(app));
                }
                AppsCategoriesPanel.Children.Add(wrap);
            }
        }

        private static int GetCategoryPriority(string category) => category switch
        {
            "System & Admin" => 0,
            "Development" => 1,
            "Internet & Communication" => 2,
            "Media & Creative" => 3,
            "Utilities & Tools" => 4,
            "Games" => 5,
            "Applications" => 99,
            _ => 10
        };

        private Border CreateAppTile(AppEntry app)
        {
            var card = new Border
            {
                Width = 100,
                Height = 88,
                Margin = new Thickness(4),
                Padding = new Thickness(6),
                CornerRadius = new CornerRadius(10),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = $"{app.Name}\nDrag to Desktop or Dock"
            };

            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var img = new Image
            {
                Source = app.Icon,
                Width = 34,
                Height = 34,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            var txt = new TextBlock
            {
                Text = app.Name,
                Foreground = ThemeEngine.TextBrush,
                FontSize = 11,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 30,
                Margin = new Thickness(0, 6, 0, 0)
            };

            stack.Children.Add(img);
            stack.Children.Add(txt);
            card.Child = stack;

            card.MouseEnter += (_, _) =>
            {
                card.Background = ThemeEngine.SurfaceBrush;
                card.BorderBrush = ThemeEngine.BorderBrush;
            };
            card.MouseLeave += (_, _) =>
            {
                card.Background = Brushes.Transparent;
                card.BorderBrush = Brushes.Transparent;
            };

            card.MouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(this);
            card.MouseMove += (_, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed)
                {
                    var pos = e.GetPosition(this);
                    if (Math.Abs(pos.X - _dragStart.X) > 8 || Math.Abs(pos.Y - _dragStart.Y) > 8)
                    {
                        var data = new DataObject();
                        data.SetData("GrouvyaMenuApp", app);
                        DragDrop.DoDragDrop(card, data, DragDropEffects.Copy);
                    }
                }
            };

            card.MouseLeftButtonUp += (_, _) =>
            {
                if (app.TargetPath == "smartde://emoji-folder-icon")
                {
                    Hide();
                    EmojiFolderIconRequested?.Invoke();
                    return;
                }
                if (app.TargetPath == "smartde://batch-rename")
                {
                    Hide();
                    BatchRenameRequested?.Invoke();
                    return;
                }
                if (app.TargetPath == "smartde://command-palette")
                {
                    Hide();
                    CommandPaletteRequested?.Invoke();
                    return;
                }
                if (app.TargetPath == "smartde://run-dialog")
                {
                    Hide();
                    RunDialogRequested?.Invoke();
                    return;
                }
                RecordRecentApp(app.TargetPath);
                Win32ShellService.Launch(app.TargetPath, app.Arguments, displayName: app.Name);
                Hide();
            };

            card.MouseRightButtonUp += (_, _) =>
            {
                var menu = new ContextMenu();
                var miOpen = new MenuItem { Header = "Open" };
                miOpen.Click += (_, _) =>
                {
                    if (app.TargetPath == "smartde://emoji-folder-icon")
                    {
                        Hide();
                        EmojiFolderIconRequested?.Invoke();
                        return;
                    }
                    if (app.TargetPath == "smartde://batch-rename")
                    {
                        Hide();
                        BatchRenameRequested?.Invoke();
                        return;
                    }
                    if (app.TargetPath == "smartde://command-palette")
                    {
                        Hide();
                        CommandPaletteRequested?.Invoke();
                        return;
                    }
                    if (app.TargetPath == "smartde://run-dialog")
                    {
                        Hide();
                        RunDialogRequested?.Invoke();
                        return;
                    }
                    RecordRecentApp(app.TargetPath);
                    Win32ShellService.Launch(app.TargetPath, app.Arguments, displayName: app.Name);
                    Hide();
                };
                menu.Items.Add(miOpen);

                bool isFav = ConfigService.Current.FavoriteApps.Contains(app.TargetPath, StringComparer.OrdinalIgnoreCase);
                var miFav = new MenuItem { Header = isFav ? "☆ Remove from Favorites" : "★ Pin to Favorites" };
                miFav.Click += (_, _) =>
                {
                    if (isFav) ConfigService.Current.FavoriteApps.RemoveAll(p => p.Equals(app.TargetPath, StringComparison.OrdinalIgnoreCase));
                    else ConfigService.Current.FavoriteApps.Add(app.TargetPath);
                    ConfigService.Save();
                    RenderApps();
                };
                menu.Items.Add(miFav);

                if (!app.TargetPath.StartsWith("smartde://", StringComparison.OrdinalIgnoreCase))
                {
                    var miPin = new MenuItem { Header = "Pin to Dock" };
                    miPin.Click += (_, _) => PinToDockRequested?.Invoke(app);
                    menu.Items.Add(miPin);

                    var miDesk = new MenuItem { Header = "Add Shortcut to Desktop" };
                    miDesk.Click += (_, _) =>
                    {
                        if (IconHelper.CreateDesktopShortcut(app.Name, app.TargetPath, app.Arguments))
                            DesktopRefreshRequested?.Invoke();
                    };
                    menu.Items.Add(miDesk);

                    var miAdmin = new MenuItem { Header = "Run as Administrator" };
                    miAdmin.Click += (_, _) => { Win32ShellService.Launch(app.TargetPath, app.Arguments, true, app.Name); Hide(); };
                    menu.Items.Add(miAdmin);
                }

                card.ContextMenu = menu;
                menu.IsOpen = true;
            };

            return card;
        }

        private static void RecordRecentApp(string targetPath)
        {
            if (string.IsNullOrWhiteSpace(targetPath)) return;
            var list = ConfigService.Current.RecentApps;
            list.RemoveAll(p => p.Equals(targetPath, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, targetPath);
            if (list.Count > 6) list.RemoveRange(6, list.Count - 6);
            ConfigService.Save();
        }

        private void BtnSysUser_Click(object sender, RoutedEventArgs e) { Win32ShellService.OpenUserFolder(); Hide(); }
        private void BtnSysSettings_Click(object sender, RoutedEventArgs e) { Win32ShellService.OpenWindowsSettings(); Hide(); }
        private void BtnSysControl_Click(object sender, RoutedEventArgs e) { Win32ShellService.OpenControlPanel(); Hide(); }
        private void BtnSysAdminTools_Click(object sender, RoutedEventArgs e) { Win32ShellService.OpenAdminTools(); Hide(); }
        private void BtnSysAdminTools_RightClick(object sender, MouseButtonEventArgs e)
        {
            var menu = new ContextMenu();
            void AddTool(string label, string exe, string args = "", bool admin = true)
            {
                var mi = new MenuItem { Header = label };
                mi.Click += (_, _) => { Win32ShellService.Launch(exe, args, asAdmin: admin, displayName: label); Hide(); };
                menu.Items.Add(mi);
            }
            AddTool("Open Windows Tools (Control Panel)", "explorer.exe", "shell:::{D20EA4E1-3957-11d2-A40B-0C5020524153}", admin: false);
            menu.Items.Add(new Separator());
            AddTool("Computer Management", "compmgmt.msc");
            AddTool("Device Manager", "devmgmt.msc");
            AddTool("Disk Management", "diskmgmt.msc");
            AddTool("Services", "services.msc");
            AddTool("Event Viewer", "eventvwr.msc");
            AddTool("Task Scheduler", "taskschd.msc");
            AddTool("Registry Editor", "regedit.exe");
            AddTool("Resource Monitor", "resmon.exe");
            AddTool("System Information", "msinfo32.exe", admin: false);
            BtnSysAdminTools.ContextMenu = menu;
            menu.IsOpen = true;
            e.Handled = true;
        }
        private void BtnSysGodMode_Click(object sender, RoutedEventArgs e) { Win32ShellService.OpenGodMode(); Hide(); }
        private void BtnSysStats_Click(object sender, RoutedEventArgs e) { Hide(); ResourceMonitorRequested?.Invoke(); }
        private void BtnSysThemes_Click(object sender, RoutedEventArgs e) { Hide(); ThemesSettingsRequested?.Invoke(); }
        private void BtnPowerLock_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.LockScreen(); }
        private void BtnPowerSleep_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.Sleep(); }
        private void BtnPowerSignOut_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.SignOut(); }
        private void BtnPowerRestart_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.Restart(); }
        private void BtnPowerShutdown_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.Shutdown(); }
    }
}
