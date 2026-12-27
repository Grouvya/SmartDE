using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
        private readonly List<Button> _placeButtons = new();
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
            ContentAwareWindowHelper.Attach(this, preferredWidth: 740, preferredHeight: 620);
            _searchDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            _searchDebounce.Tick += (_, _) =>
            {
                _searchDebounce.Stop();
                FilterApps(TxtSearch.Text);
            };
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Deactivated += (_, _) => { _lastDeactivatedUtc = DateTime.UtcNow; Hide(); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };

            LoadFooterUser();
            BuildPlaces();
            ApplyTheme();
            ThemeEngine.ThemeChanged += () => Dispatcher.BeginInvoke(() =>
            {
                ApplyTheme();
                RenderApps();
            });
            AppDiscoveryService.AppsUpdated += (allApps, _) => Dispatcher.BeginInvoke(() =>
            {
                _allApps = WithBuiltInSmartDeApps(allApps);
                if (IsVisible) FilterApps(TxtSearch.Text);
            });
        }

        private static List<AppEntry> WithBuiltInSmartDeApps(List<AppEntry> list)
        {
            var copy = new List<AppEntry>(list);
            if (!copy.Any(a => a.TargetPath == "smartde://emoji-folder-icon"))
            {
                copy.Insert(0, new AppEntry
                {
                    Name = "Emoji Folder Icon",
                    TargetPath = "smartde://emoji-folder-icon",
                    Category = "Utilities & Tools",
                    Icon = ColorfulIconHelper.GetIcon("folder")
                });
            }
            if (!copy.Any(a => a.TargetPath == "smartde://batch-rename"))
            {
                copy.Insert(1, new AppEntry
                {
                    Name = "Batch File Renamer",
                    TargetPath = "smartde://batch-rename",
                    Category = "Utilities & Tools",
                    Icon = ColorfulIconHelper.GetIcon("clipboard")
                });
            }
            if (!copy.Any(a => a.TargetPath == "smartde://command-palette"))
            {
                copy.Insert(0, new AppEntry
                {
                    Name = "Command Palette",
                    TargetPath = "smartde://command-palette",
                    Category = "Utilities & Tools",
                    Icon = ColorfulIconHelper.GetIcon("search")
                });
            }
            if (!copy.Any(a => a.TargetPath == "smartde://run-dialog"))
            {
                copy.Insert(1, new AppEntry
                {
                    Name = "Run...",
                    TargetPath = "smartde://run-dialog",
                    Category = "System & Admin",
                    Icon = ColorfulIconHelper.GetIcon("terminal")
                });
            }
            return copy;
        }

        public void OpenMenu(bool focusSearch)
        {
            if (IsVisible || (!focusSearch && (DateTime.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 250))
            {
                Hide();
                return;
            }
            var cached = AppDiscoveryService.TryGetCachedApps();
            if (cached != null)
            {
                _allApps = WithBuiltInSmartDeApps(cached);
            }
            else
            {
                _allApps = WithBuiltInSmartDeApps(new List<AppEntry>());
                _ = System.Threading.Tasks.Task.Run(() => AppDiscoveryService.GetAllApps()).ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully)
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            _allApps = WithBuiltInSmartDeApps(t.Result);
                            FilterApps(TxtSearch.Text);
                        });
                    }
                });
            }
            _selectedCategory = "All";
            TxtSearch.Text = "";
            FilterApps("");

            var wa = ContentAwareWindowHelper.GetWorkAreaDip(this);
            MaxWidth = Math.Max(500, wa.Width - 20);
            MaxHeight = Math.Max(380, wa.Height - 20);
            Width = Math.Clamp(Width, MinWidth, MaxWidth);
            double topY = Math.Max(wa.Top + 4, Win32ShellService.CurrentTopBarHeightDip + 4);
            Height = Math.Clamp(Height, MinHeight, Math.Max(MinHeight, wa.Bottom - topY - 12));
            Left = Math.Clamp(wa.Left + 16, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - Width - 8));
            Top = topY;

            UiAnimationHelper.AnimateFlyoutIn(this);
            Show();
            Activate();
            if (focusSearch) TxtSearch.Focus();
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            MenuRoot.Background = ThemeEngine.PanelBgBrush;
            MenuRoot.BorderBrush = ThemeEngine.BorderBrush;
            MenuRoot.BorderThickness = new Thickness(classic ? 2 : 1);
            MenuRoot.CornerRadius = new CornerRadius(classic ? 10 : 16);
            MenuRoot.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 5, Opacity = 0.45 };
            SearchBoxBorder.Background = classic ? ThemeEngine.BrushFromHex("#74B9DA") : ThemeEngine.SurfaceBrush;
            SearchBoxBorder.BorderBrush = ThemeEngine.BorderBrush;
            SearchBoxBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            SearchBoxBorder.CornerRadius = new CornerRadius(classic ? 8 : 12);
            PlacesPane.BorderThickness = new Thickness(classic ? 2 : 1);
            PlacesPane.CornerRadius = new CornerRadius(classic ? 8 : 12);
            FooterBorder.BorderBrush = ThemeEngine.BorderBrush;

            var fg = ThemeEngine.TextBrush;
            var fgSec = ThemeEngine.TextSecondaryBrush;
            var surf = ThemeEngine.SurfaceBrush;
            var border = ThemeEngine.BorderBrush;

            TxtSearch.Foreground = fg;
            TxtSearch.CaretBrush = fg;
            TxtSearchPlaceholder.Foreground = fgSec;
            BtnClearSearch.Foreground = fgSec;
            LblQuickSystem.Foreground = fgSec;
            LblAppsHint.Foreground = fgSec;
            PlacesPane.Background = surf;
            PlacesPane.BorderBrush = border;
            LblPlaces.Foreground = fgSec;
            LblMenuRecent.Foreground = fgSec;
            foreach (var b in _placeButtons)
            {
                b.Background = Brushes.Transparent;
                b.Foreground = fg;
                b.BorderBrush = Brushes.Transparent;
            }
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

            // 19.9.0 (item D): the shared icon tint covers these glyph
            // icons too (they come through the same render path).
            ImgMenuSearch.Source = IconTintHelper.Tint(ColorfulIconHelper.GetIcon("search"));
            ImgSysUser.Source = IconTintHelper.Tint(ColorfulIconHelper.GetIcon("folder"));
            ImgSysSettings.Source = IconTintHelper.Tint(ColorfulIconHelper.GetIcon("settings"));
            ImgSysControl.Source = IconTintHelper.Tint(ColorfulIconHelper.GetIcon("controlpanel"));
            ImgSysAdminTools.Source = IconTintHelper.Tint(ColorfulIconHelper.GetIcon("admintools"));
            ImgSysGodMode.Source = IconTintHelper.Tint(ColorfulIconHelper.GetIcon("godmode"));
            ImgSysStats.Source = IconTintHelper.Tint(ColorfulIconHelper.GetIcon("taskmgr"));
            ImgSysThemes.Source = IconTintHelper.Tint(ColorfulIconHelper.GetSettingsLogo());
            BtnSpotlightAction.Background = ThemeEngine.AccentBrush;
            BtnSpotlightAction.Foreground = ThemeEngine.ContrastOnAccentBrush;
            BtnSpotlightAction.BorderBrush = ThemeEngine.AccentBrush;
        }

        // ── 19.9.0: right pane (Places + Recent), search glow, stagger ──

        /// <summary>
        /// The Places column: the standard Known Folders this menu
        /// already knows. No new data sources — just a second home for
        /// them beside the app browser. (19.9.1: User Folder / Windows
        /// Settings / Control Panel are NOT repeated here — they live
        /// in the Quick System strip at the top of this same window.)
        /// </summary>
        /// <summary>19.9.0 (item D): live re-render after the icon tint
        /// changes — re-themes, rebuilds the places column (its icons are
        /// baked at build time) and re-renders the app grid.</summary>
        public void RefreshMenuVisuals()
        {
            BuildPlaces();
            ApplyTheme();
            RenderApps();
        }

        private void BuildPlaces()
        {
            // Idempotent: safe to re-run for live tint/theme refreshes.
            PlacesPanel.Children.Clear();
            _placeButtons.Clear();
            void AddPlace(string label, string iconKey, Action open)
            {
                var btn = new Button
                {
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 0, 0, 2),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new Image
                {
                    Source = IconTintHelper.Tint(ColorfulIconHelper.GetIcon(iconKey)),
                    Width = 17,
                    Height = 17,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                sp.Children.Add(new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
                btn.Content = sp;
                btn.Click += (_, _) => { open(); Hide(); };
                _placeButtons.Add(btn);
                PlacesPanel.Children.Add(btn);
            }

            string Folder(Environment.SpecialFolder kind) => Environment.GetFolderPath(kind);
            // 19.9.1 dedup: "User Folder", "Windows Settings" and
            // "Control Panel" were listed here AND as tiles in this
            // same window's Quick System strip (BtnSysUser /
            // BtnSysSettings / BtnSysControl) — two controls for one
            // action in one surface. The strip (top of the menu, one
            // click, no scrolling) is the survivor; Places is now
            // purely the folder places the strip doesn't have.
            AddPlace("Desktop", "folder", () => Win32ShellService.OpenFolder(Folder(Environment.SpecialFolder.DesktopDirectory)));
            AddPlace("Documents", "folder", () => Win32ShellService.OpenFolder(Folder(Environment.SpecialFolder.MyDocuments)));
            AddPlace("Downloads", "folder", () => Win32ShellService.OpenFolder(System.IO.Path.Combine(Folder(Environment.SpecialFolder.UserProfile), "Downloads")));
            AddPlace("Pictures", "folder", () => Win32ShellService.OpenFolder(Folder(Environment.SpecialFolder.MyPictures)));
            AddPlace("Music", "folder", () => Win32ShellService.OpenFolder(Folder(Environment.SpecialFolder.MyMusic)));
            AddPlace("This PC", "folder", () =>
            {
                if (ConfigService.Current.ReplaceWindowsExplorer)
                    (System.Windows.Application.Current as App)?.OpenFileManager(FileManagerWindow.ThisPcPath);
                else
                    Win32ShellService.Launch("explorer.exe", "shell:MyComputerFolder");
            });
        }

        /// <summary>Recent apps as compact rows in the right pane — the
        /// same RecentApps data the main area already renders as tiles.</summary>
        private void RenderMenuRecent()
        {
            MenuRecentPanel.Children.Clear();
            var recents = ConfigService.Current.RecentApps
                .Select(p => _allApps.FirstOrDefault(a => a.TargetPath.Equals(p, StringComparison.OrdinalIgnoreCase)))
                .Where(a => a != null)
                .Cast<AppEntry>()
                .Take(6)
                .ToList();
            LblMenuRecent.Visibility = recents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var app in recents)
            {
                var captured = app;
                var btn = new Button
                {
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(8, 4, 8, 4),
                    Margin = new Thickness(0, 0, 0, 2),
                    BorderThickness = new Thickness(1),
                    Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent,
                    Foreground = ThemeEngine.TextBrush,
                    Cursor = Cursors.Hand
                };
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                if (captured.Icon != null)
                    sp.Children.Add(new Image { Source = IconTintHelper.Tint(captured.Icon), Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(new TextBlock
                {
                    Text = captured.Name,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 128
                });
                btn.Content = sp;
                btn.Click += (_, _) =>
                {
                    RecordRecentApp(captured.TargetPath);
                    Win32ShellService.Launch(captured.TargetPath, captured.Arguments, displayName: captured.Name);
                    Hide();
                };
                MenuRecentPanel.Children.Add(btn);
            }
        }

        /// <summary>Search-box focus glow (19.9.0): the border animates to
        /// the theme accent and a soft accent shadow fades in; on blur both
        /// return to rest. With animations off the states snap.</summary>
        private void AnimateSearchGlow(bool focused)
        {
            try
            {
                var accent = ThemeEngine.ParseColor(ThemeEngine.AccentHex);
                if (focused)
                {
                    var brush = new SolidColorBrush(ThemeEngine.ParseColor(ThemeEngine.GetPalette().Border));
                    SearchBoxBorder.BorderBrush = brush;
                    var effect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = accent,
                        BlurRadius = 16,
                        ShadowDepth = 0,
                        Opacity = 0
                    };
                    SearchBoxBorder.Effect = effect;
                    if (MotionSettings.AnimationsEnabled)
                    {
                        var dur = TimeSpan.FromMilliseconds(UiAnimationHelper.StandardMs);
                        brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(accent, dur));
                        effect.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, new DoubleAnimation(0.55, dur));
                    }
                    else
                    {
                        brush.Color = accent;
                        effect.Opacity = 0.55;
                    }
                }
                else
                {
                    if (SearchBoxBorder.Effect is System.Windows.Media.Effects.DropShadowEffect eff)
                    {
                        if (MotionSettings.AnimationsEnabled)
                            eff.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty,
                                new DoubleAnimation(0, TimeSpan.FromMilliseconds(150)));
                        else
                            SearchBoxBorder.Effect = null;
                    }
                    SearchBoxBorder.BorderBrush = ThemeEngine.BorderBrush;
                }
            }
            catch { }
        }

        private void TxtSearch_GotFocus(object sender, RoutedEventArgs e) => AnimateSearchGlow(true);
        private void TxtSearch_LostFocus(object sender, RoutedEventArgs e) => AnimateSearchGlow(false);

        /// <summary>Open stagger (19.9.0): on menu open only, app tiles
        /// fade/slide in ~20 ms apart (total capped). Typing, filtering and
        /// theme re-renders never stagger — the flag is set only by
        /// OpenMenu and consumed here.</summary>
        private void ApplyOpenStagger()
        {
        }

        private int _selectedAppIndex = -1;
        private readonly List<(Border Tile, Models.AppEntry App)> _renderedAppTiles = new();

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            bool empty = string.IsNullOrEmpty(TxtSearch.Text);
            TxtSearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            BtnClearSearch.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            _selectedAppIndex = -1;
            _searchDebounce.Stop();
            _searchDebounce.Start();
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            TxtSearch.Text = "";
            TxtSearch.Focus();
        }

        private void UpdateSelectedTileVisual()
        {
            for (int i = 0; i < _renderedAppTiles.Count; i++)
            {
                bool sel = i == _selectedAppIndex;
                _renderedAppTiles[i].Tile.BorderBrush = sel ? ThemeEngine.AccentBrush : Brushes.Transparent;
                _renderedAppTiles[i].Tile.Background = sel ? ThemeEngine.SurfaceHoverBrush : Brushes.Transparent;
            }
            if (_selectedAppIndex >= 0 && _renderedAppTiles.Count > _selectedAppIndex)
                _renderedAppTiles[_selectedAppIndex].Tile.BringIntoView();
        }

        private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down && _renderedAppTiles.Count > 0)
            {
                _selectedAppIndex = (_selectedAppIndex + 1) % _renderedAppTiles.Count;
                UpdateSelectedTileVisual();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Up && _renderedAppTiles.Count > 0)
            {
                _selectedAppIndex = _selectedAppIndex <= 0 ? _renderedAppTiles.Count - 1 : _selectedAppIndex - 1;
                UpdateSelectedTileVisual();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter)
            {
                if (_spotlightAction != null)
                {
                    ExecuteSpotlightAction();
                    return;
                }
                var chosen = (_selectedAppIndex >= 0 && _selectedAppIndex < _renderedAppTiles.Count)
                    ? _renderedAppTiles[_selectedAppIndex].App
                    : (_filtered.Count > 0 ? _filtered[0] : null);
                if (chosen != null)
                {
                    if (chosen.TargetPath == "smartde://emoji-folder-icon")
                    {
                        Hide();
                        EmojiFolderIconRequested?.Invoke();
                        return;
                    }
                    if (chosen.TargetPath == "smartde://batch-rename")
                    {
                        Hide();
                        BatchRenameRequested?.Invoke();
                        return;
                    }
                    if (chosen.TargetPath == "smartde://command-palette")
                    {
                        Hide();
                        CommandPaletteRequested?.Invoke();
                        return;
                    }
                    if (chosen.TargetPath == "smartde://run-dialog")
                    {
                        Hide();
                        RunDialogRequested?.Invoke();
                        return;
                    }
                    RecordRecentApp(chosen.TargetPath);
                    Win32ShellService.Launch(chosen.TargetPath, chosen.Arguments, displayName: chosen.Name);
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
                var procs = System.Diagnostics.Process.GetProcesses();
                try
                {
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (p.ProcessName.Contains(_spotlightAction.TargetProcessName, StringComparison.OrdinalIgnoreCase))
                                p.Kill(entireProcessTree: true);
                        }
                        catch { }
                    }
                }
                finally
                {
                    foreach (var p in procs)
                    {
                        try { p.Dispose(); } catch { }
                    }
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
                // 19.9.0 (item F): also search INSIDE the desktop
                // groupings (Fences, Stacks, plain desktop items),
                // deduped against everything already found by target path.
                try
                {
                    var knownPaths = new HashSet<string>(
                        _filtered.Select(a => a.TargetPath), StringComparer.OrdinalIgnoreCase);
                    foreach (var de in SearchDesktopCategories(q))
                        if (knownPaths.Add(de.TargetPath))
                            _filtered.Add(de);
                }
                catch { }
            }
            RenderApps();
        }

        /// <summary>19.9.0 (item F): search inside the desktop groupings —
        /// Fences (by member name AND by fence title, so searching a
        /// fence's name surfaces its icons), Smart Category Stacks
        /// (DesktopIconItem.Category) and plain desktop items. Membership
        /// is read from the SAME model the desktop renders
        /// (DesktopConfig.DesktopFences + item.Category) — no parallel
        /// index — so icons inside a collapsed/closed grouping are found
        /// exactly like visible ones. Results carry a MembershipLabel and
        /// launch through the normal tile path (TargetPath is the item's
        /// real path). Desktop item enumeration is the cached
        /// AppDiscoveryService list; the extra pass only runs for
        /// non-empty queries and is capped.</summary>
        private static List<AppEntry> SearchDesktopCategories(string q)
        {
            var results = new List<AppEntry>();
            var items = AppDiscoveryService.GetDesktopItems();
            if (ConfigService.Current.ShowStoreApps)
            {
                var names = new HashSet<string>(items.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var si in AppDiscoveryService.GetStoreAppDesktopItems())
                    if (names.Add(si.Name)) items.Add(si);
            }
            var fences = ConfigService.Current.DesktopFences;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                if (item.IsDriveOrShare) continue;
                var fence = fences.FirstOrDefault(f =>
                    f.IconPaths.Any(p => p.Equals(item.FullPath, StringComparison.OrdinalIgnoreCase)));
                bool nameMatch = item.Name.Contains(q, StringComparison.OrdinalIgnoreCase);
                bool fenceMatch = fence != null && fence.Title.Contains(q, StringComparison.OrdinalIgnoreCase);
                bool stackMatch = !string.IsNullOrWhiteSpace(item.Category) &&
                                  item.Category.Contains(q, StringComparison.OrdinalIgnoreCase);
                if (!nameMatch && !fenceMatch && !stackMatch) continue;
                if (!seen.Add(item.FullPath)) continue;
                string label = fence != null ? $"in Fence: {fence.Title}"
                    : !string.IsNullOrWhiteSpace(item.Category) ? $"in Stack: {item.Category}"
                    : "on Desktop";
                results.Add(new AppEntry
                {
                    Name = item.Name,
                    TargetPath = item.FullPath,
                    Category = "Desktop",
                    MembershipLabel = label,
                    Icon = item.Icon
                });
                if (results.Count >= 24) break;
            }
            return results;
        }

        private void RenderCategoryChips()
        {
            CategoryChipsPanel.Children.Clear();
            var cats = _allApps
                .Select(a => string.IsNullOrWhiteSpace(a.Category) ? "Applications" : a.Category)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => GetCategoryPriority(c))
                .ThenBy(c => c, StringComparer.OrdinalIgnoreCase)
                .Take(12)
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
            _renderedAppTiles.Clear();
            _selectedAppIndex = -1;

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

            RenderMenuRecent();
            ApplyOpenStagger();
        }

        private static int GetCategoryPriority(string category) => category switch
        {
            "System & Admin" => 0,
            "Development" => 1,
            "Internet & Communication" => 2,
            "Media & Creative" => 3,
            "Utilities & Tools" => 4,
            "Games" => 5,
            "WSL Linux Apps" => 6,
            "Applications" => 99,
            _ => 10
        };

        private Border CreateAppTile(AppEntry app)
        {
            var card = new Border
            {
                Width = 106,
                MinHeight = 88,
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
                // 19.9.0 (item D): shared icon tint — Start Menu tiles.
                Source = IconTintHelper.Tint(app.Icon),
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
                MaxHeight = 34,
                Margin = new Thickness(0, 6, 0, 0)
            };

            stack.Children.Add(img);
            stack.Children.Add(txt);
            // 19.9.0 (item F): membership label for results that live
            // inside a desktop grouping ("in Fence: Games" etc.).
            if (!string.IsNullOrEmpty(app.MembershipLabel))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = app.MembershipLabel,
                    Foreground = ThemeEngine.AccentBrush,
                    FontSize = 9.5,
                    TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 92,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
            else if (app.IsNew)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = "NEW",
                    Foreground = ThemeEngine.AccentBrush,
                    FontSize = 8.5,
                    FontWeight = FontWeights.Bold,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
            card.Child = stack;
            _renderedAppTiles.Add((card, app));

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

                    var miTopPin = new MenuItem { Header = "Pin to Top Bar Quick Apps" };
                    miTopPin.Click += (_, _) =>
                    {
                        if (!ConfigService.Current.TopBarQuickApps.Any(a => a.ExecutablePath.Equals(app.TargetPath, StringComparison.OrdinalIgnoreCase)))
                        {
                            ConfigService.Current.TopBarQuickApps.Add(new PinnedApp { Name = app.Name, ExecutablePath = app.TargetPath, Arguments = app.Arguments });
                            ConfigService.Save();
                            (Application.Current.MainWindow as TopBarWindow)?.RenderTopBarQuickApps();
                        }
                    };
                    menu.Items.Add(miTopPin);

                    if (System.IO.Directory.Exists(app.TargetPath))
                    {
                        var miTerm = new MenuItem { Header = "Open in Terminal" };
                        miTerm.Click += (_, _) => { Win32ShellService.Launch("wt.exe", $"-d \"{app.TargetPath}\""); Hide(); };
                        menu.Items.Add(miTerm);
                    }
                    if (System.IO.File.Exists(app.TargetPath))
                    {
                        var miLoc = new MenuItem { Header = "Open File Location" };
                        miLoc.Click += (_, _) => Win32ShellService.Launch("explorer.exe", $"/select,\"{app.TargetPath}\"");
                        menu.Items.Add(miLoc);
                    }

                    var miDesk = new MenuItem { Header = "Add Shortcut to Desktop" };
                    miDesk.Click += (_, _) =>
                    {
                        if (IconHelper.CreateDesktopShortcut(app.Name, app.TargetPath, app.Arguments))
                            DesktopRefreshRequested?.Invoke();
                    };
                    menu.Items.Add(miDesk);

                    bool isWslApp = app.TargetPath.StartsWith("wsl-app://", StringComparison.OrdinalIgnoreCase) ||
                                    app.TargetPath.StartsWith("wsl-term://", StringComparison.OrdinalIgnoreCase);
                    var miAdmin = new MenuItem { Header = isWslApp ? "Run with sudo (WSL Password)..." : "Run as Administrator" };
                    miAdmin.Click += (_, _) => { Win32ShellService.Launch(app.TargetPath, app.Arguments, true, app.Name); Hide(); };
                    menu.Items.Add(miAdmin);

                    var miCopyPath = new MenuItem { Header = "Copy Path" };
                    miCopyPath.Click += (_, _) =>
                    {
                        ClipboardService.CopyToClipboard(app.TargetPath);
                        NotificationService.AddToast("Start Menu", "Path Copied", app.TargetPath);
                    };
                    menu.Items.Add(miCopyPath);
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
