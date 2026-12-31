using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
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
        public event Action? ThemesSettingsRequested;
        public event Action<string>? QuickLookRequested;
        public event Action? EmojiFolderIconRequested;
        public event Action? FlipperLoginRequested;
        public event Action? AniviaLightRequested;
        public event Action? HardwareInfoRequested;
        public event Action? BatchRenameRequested;
        public event Action? CommandPaletteRequested;
        public event Action? RunDialogRequested;

        private List<AppEntry> _apps = new();
        private HashSet<AppEntry> _catalog = new();
        private List<AppEntry> _allApps
        {
            get => _apps;
            set { _apps = value; _catalog = new HashSet<AppEntry>(value); }
        }
        private List<AppEntry> _filtered = new();
        private SpotlightResult? _spotlightAction;
        private string _selectedCategory = "All";
        private readonly List<Button> _placeButtons = new();
        private Point _dragStart;
        private DateTime _lastDeactivatedUtc = DateTime.MinValue;
        private readonly System.Windows.Threading.DispatcherTimer _searchDebounce;
        private sealed record MenuSectionHeader(string Text);
        private sealed record MenuNotice(string Text);
        private List<AppEntry> _visibleAppRows = new();
        private bool _staggerOnOpen;
        private int _staggerIndex;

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
            AppsCategoriesPanel.RowFactory = CreateMenuRowControl;
            ContentAwareWindowHelper.Attach(this, preferredWidth: 810, preferredHeight: 696);
            SizeChanged += (_, _) => ApplyMenuWidth();
            Loaded += (_, _) => ApplyMenuWidth();
            _searchDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _searchDebounce.Tick += (_, _) =>
            {
                _searchDebounce.Stop();
                FilterApps(TxtSearch.Text);
            };
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Deactivated += (_, _) => { if (IsVisible) _lastDeactivatedUtc = DateTime.UtcNow; Hide(); };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape && !TxtSearch.IsKeyboardFocusWithin && !AppsCategoriesPanel.IsKeyboardFocusWithin)
                {
                    e.Handled = true;
                    Hide();
                }
            };
            // Typing anywhere in the menu goes to the search box.
            PreviewTextInput += (_, e) =>
            {
                if (TxtSearch.IsKeyboardFocusWithin || string.IsNullOrWhiteSpace(e.Text) || char.IsControl(e.Text[0])) return;
                TxtSearch.Focus();
                TxtSearch.Text += e.Text;
                TxtSearch.CaretIndex = TxtSearch.Text.Length;
                e.Handled = true;
            };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };

            LoadFooterUser();
            BuildPlaces();
            ApplyTheme();
            Action themeHandler =             ThemeEngine.QueueRefresh(this, () =>
            {
                BuildPlaces();
                ApplyTheme();
                RenderApps();
            });
            ThemeEngine.ThemeChanged += themeHandler;
            Action<List<AppEntry>, List<AppEntry>> appsHandler = (allApps, _) => Dispatcher.BeginInvoke(() =>
            {
                _allApps = WithBuiltInSmartDeApps(allApps);
                if (IsVisible) FilterApps(TxtSearch.Text);
            });
            AppDiscoveryService.AppsUpdated += appsHandler;
            Closed += (_, _) =>
            {
                ThemeEngine.ThemeChanged -= themeHandler;
                AppDiscoveryService.AppsUpdated -= appsHandler;
            };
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
                    Icon = ColorfulIconHelper.GetEmojiFolderLogo()
                });
            }
            if (!copy.Any(a => a.TargetPath == "smartde://flipper-login"))
            {
                copy.Insert(1, new AppEntry
                {
                    Name = "Flipper Login",
                    TargetPath = "smartde://flipper-login",
                    Category = "Security & Tools",
                    Icon = ColorfulIconHelper.GetFlipperLogo()
                });
            }
            if (!copy.Any(a => a.TargetPath == "smartde://anivia-light"))
            {
                copy.Insert(2, new AppEntry
                {
                    Name = "Anivia KM180 Light",
                    TargetPath = "smartde://anivia-light",
                    Category = "Utilities & Tools",
                    Icon = ColorfulIconHelper.GetAniviaLightLogo()
                });
            }
            if (!copy.Any(a => a.TargetPath == "smartde://hardware-info"))
            {
                copy.Insert(3, new AppEntry
                {
                    Name = "Hardware Info",
                    TargetPath = "smartde://hardware-info",
                    Category = "System & Admin",
                    Icon = ColorfulIconHelper.GetHardwareInfoLogo()
                });
            }
            if (!copy.Any(a => a.TargetPath == "smartde://batch-rename"))
            {
                copy.Insert(1, new AppEntry
                {
                    Name = "Batch File Renamer",
                    TargetPath = "smartde://batch-rename",
                    Category = "Utilities & Tools",
                    Icon = EmptyStateCard.GetIcon("fm-batch.png")
                });
            }
            if (!copy.Any(a => a.TargetPath == "smartde://run-dialog"))
            {
                copy.Insert(1, new AppEntry
                {
                    Name = "Run...",
                    TargetPath = "smartde://run-dialog",
                    Category = "System & Admin",
                    Icon = EmptyStateCard.GetIcon("fm-run.png")
                });
            }
            return copy;
        }

        internal void Prewarm()
        {
            if (IsLoaded || IsVisible) return;
            if (AppDiscoveryService.TryGetCachedApps() is { } cached)
            {
                _allApps = WithBuiltInSmartDeApps(cached);
                FilterApps("");
            }
            ContentAwareWindowHelper.Prewarm(this);
        }

        private void ApplyMenuWidth()
        {
            double width = ActualWidth > 0 ? ActualWidth : Width;
            if (QuickSystemGrid != null) QuickSystemGrid.Columns = width < 760 ? 3 : 6;
            if (PlacesCol != null) PlacesCol.Width = new GridLength(width < 760 ? 132 : 174);
            if (TxtSearchPlaceholder != null) TxtSearchPlaceholder.TextTrimming = TextTrimming.CharacterEllipsis;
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
            _searchDebounce.Stop();
            FilterApps("");
            _ = System.Threading.Tasks.Task.Run(RefreshDesktopSearchCache);

            var wa = ContentAwareWindowHelper.SizeBelowTopBar(this, Width, Height, 20);
            Left = Math.Clamp(wa.Left + 16, wa.Left + 8, Math.Max(wa.Left + 8, wa.Right - Width - 8));
            Top = wa.Top + 8;

            _staggerOnOpen = MotionSettings.AnimationsEnabled;
            _staggerIndex = 0;
            UiAnimationHelper.AnimateFlyoutIn(this);
            Show();
            Dispatcher.BeginInvoke(() => _staggerOnOpen = false, System.Windows.Threading.DispatcherPriority.ContextIdle);
            if (!Activate()) Win32ShellService.FocusWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            if (focusSearch) TxtSearch.Focus();
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            MenuRoot.Background = ThemeEngine.PanelBgBrush;
            MenuRoot.BorderBrush = ThemeEngine.BorderBrush;
            MenuRoot.BorderThickness = new Thickness(classic ? 2 : 1);
            MenuRoot.CornerRadius = new CornerRadius(classic ? 0 : 16);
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
            LblCategories.Foreground = fgSec;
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

            foreach (var b in new[] { BtnSysUser, BtnSysSettings, BtnSysControl, BtnSysAdminTools, BtnSysThemes,
                BtnSysCmdPalette,
                BtnPowerLock, BtnPowerSleep, BtnPowerSignOut, BtnPowerRestart, BtnPowerShutdown })
            {
                b.Background = surf;
                b.Foreground = fg;
                b.BorderBrush = border;
            }

            // 19.9.0 (item D): the shared icon tint covers these glyph
            // icons too (they come through the same render path).
            ImgMenuSearch.Source = IconTintHelper.Tint(EmptyStateCard.GetIcon("fm-search.png"));
            ImgSysUser.Source = IconTintHelper.Tint(EmptyStateCard.GetIcon("fm-folder.png"));
            ImgSysSettings.Source = IconTintHelper.Tint(EmptyStateCard.GetIcon("fm-sliders.png"));
            ImgSysControl.Source = IconTintHelper.Tint(EmptyStateCard.GetIcon("fm-props.png"));
            ImgSysAdminTools.Source = IconTintHelper.Tint(EmptyStateCard.GetIcon("fm-tools.png"));
            ImgSysThemes.Source = IconTintHelper.Tint(ColorfulIconHelper.GetSettingsLogo());
            ImgSysCmdPalette.Source = IconTintHelper.Tint(EmptyStateCard.GetIcon("fm-run.png"));
            ImgPowerLock.Source = IconTintHelper.Tint(EmptyStateCard.GetIcon("fm-lock.png"));
            ImgPowerSleep.Source = IconTintHelper.Tint(EmptyStateCard.GetIcon("fm-sleep.png"));
            ImgPowerSignOut.Source = IconTintHelper.Tint(EmptyStateCard.GetIcon("fm-logout.png"));
            ImgPowerRestart.Source = IconTintHelper.Tint(EmptyStateCard.GetIcon("fm-sync.png"));
            ImgPowerShutdown.Source = IconTintHelper.Tint(EmptyStateCard.GetIcon("fm-power.png"));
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
            void AddPlace(string label, string iconFile, Action open)
            {
                var btn = new Button
                {
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 0, 0, 2),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                var placeImg = new Image
                {
                    Source = IconTintHelper.Tint(EmptyStateCard.GetIcon(iconFile)),
                    Width = 17,
                    Height = 17,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(placeImg, BitmapScalingMode.HighQuality);
                sp.Children.Add(placeImg);
                sp.Children.Add(new TextBlock { Text = label, FontSize = 15, VerticalAlignment = VerticalAlignment.Center });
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
            AddPlace("Desktop", "fm-desktop.png", () => Win32ShellService.OpenFolder(Folder(Environment.SpecialFolder.DesktopDirectory)));
            AddPlace("Documents", "fm-documents.png", () => Win32ShellService.OpenFolder(Folder(Environment.SpecialFolder.MyDocuments)));
            AddPlace("Downloads", "fm-downloads.png", () => Win32ShellService.OpenFolder(SearchActionService.GetDownloadsFolder()));
            AddPlace("Pictures", "fm-pictures.png", () => Win32ShellService.OpenFolder(Folder(Environment.SpecialFolder.MyPictures)));
            AddPlace("Music", "fm-music.png", () => Win32ShellService.OpenFolder(Folder(Environment.SpecialFolder.MyMusic)));
            AddPlace("This PC", "fm-pc.png", () =>
            {
                if (ConfigService.Current.ReplaceWindowsExplorer)
                    (System.Windows.Application.Current as App)?.OpenFileManager(FileManagerWindow.ThisPcPath);
                else
                    Win32ShellService.Launch("explorer.exe", "shell:MyComputerFolder");
            });
        }

        /// <summary>Several apps can share one executable (wsl.exe, cmd.exe, Update.exe),
        /// so entries with arguments are saved by their shortcut.</summary>
        private static string AppKey(AppEntry app) =>
            !string.IsNullOrEmpty(app.Arguments) && !string.IsNullOrEmpty(app.SourceShortcut) ? app.SourceShortcut : app.TargetPath;

        private AppEntry? FindSavedApp(string key) =>
            _allApps.FirstOrDefault(a => AppKey(a).Equals(key, StringComparison.OrdinalIgnoreCase)) ??
            _allApps.FirstOrDefault(a => a.TargetPath.Equals(key, StringComparison.OrdinalIgnoreCase));

        private bool IsSavedAs(string key, AppEntry app) =>
            AppKey(app).Equals(key, StringComparison.OrdinalIgnoreCase) ||
            (app.TargetPath.Equals(key, StringComparison.OrdinalIgnoreCase) && FindSavedApp(key) is { } match && AppKey(match) == AppKey(app));

        /// <summary>Recent apps have one home in the Places pane.</summary>
        private void RenderMenuRecent()
        {
            MenuRecentPanel.Children.Clear();
            var recents = ConfigService.Current.RecentApps
                .Select(FindSavedApp)
                .Where(a => a != null)
                .Cast<AppEntry>()
                .Distinct()
                .Take(6)
                .ToList();
            var recentVisibility = recents.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            LblMenuRecent.Visibility = recentVisibility;
            if (LblMenuRecent.Parent is UIElement recentHeader) recentHeader.Visibility = recentVisibility;
            foreach (var app in recents)
            {
                var captured = app;
                var btn = new Button
                {
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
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
                    FontSize = 15,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 128
                });
                btn.Content = sp;
                btn.Click += (_, _) => LaunchBuiltInApp(captured);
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
        private void ApplyOpenStagger(FrameworkElement tile)
        {
            if (!_staggerOnOpen || !MotionSettings.AnimationsEnabled || tile == null) return;
            int index = _staggerIndex++;
            if (index > 12) return;
            var trans = new TranslateTransform(0, 8);
            tile.RenderTransform = trans;
            var slide = new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(UiAnimationHelper.StandardMs))
            {
                BeginTime = TimeSpan.FromMilliseconds(index * 20),
                EasingFunction = UiAnimationHelper.SharedEase
            };
            slide.Completed += (_, _) =>
            {
                trans.BeginAnimation(TranslateTransform.YProperty, null);
                tile.RenderTransform = Transform.Identity;
            };
            trans.BeginAnimation(TranslateTransform.YProperty, slide);
        }

        private int _selectedAppIndex = -1;

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            bool empty = string.IsNullOrEmpty(TxtSearch.Text);
            TxtSearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            BtnClearSearch.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            _selectedAppIndex = -1;
            AppsCategoriesPanel.SelectedIndex = -1;
            _searchDebounce.Stop();
            _searchDebounce.Start();
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            TxtSearch.Text = "";
            TxtSearch.Focus();
        }

        private sealed class MenuAppRow
        {
            public List<AppEntry> Apps { get; } = new();
        }

        private void SelectAppAt(int index)
        {
            if (_visibleAppRows.Count == 0) return;
            _selectedAppIndex = (index + _visibleAppRows.Count) % _visibleAppRows.Count;
            AppEntry app = _visibleAppRows[_selectedAppIndex];
            var hostRow = (AppsCategoriesPanel.ItemsSource as System.Collections.IEnumerable)?
                .OfType<MenuAppRow>()
                .FirstOrDefault(r => r.Apps.Contains(app));
            if (hostRow == null) return;
            AppsCategoriesPanel.SelectedItem = hostRow;
            AppsCategoriesPanel.ScrollIntoView(hostRow);
            Dispatcher.BeginInvoke(() =>
            {
                if (AppsCategoriesPanel.ItemContainerGenerator.ContainerFromItem(hostRow) is ListBoxItem container &&
                    container.Content is Grid rowGrid)
                {
                    int col = hostRow.Apps.IndexOf(app);
                    if (col >= 0 && col < rowGrid.Children.Count && rowGrid.Children[col] is Border tile)
                        tile.Focus();
                }
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }

        /// <summary>Moves to the nearest tile in the row above or below; groups can end in a short row.</summary>
        private void MoveSelectionVertically(int direction)
        {
            var rows = (AppsCategoriesPanel.ItemsSource as System.Collections.IEnumerable)?.OfType<MenuAppRow>().ToList();
            if (rows == null || rows.Count == 0) return;
            int start = 0;
            for (int r = 0; r < rows.Count; r++)
            {
                int count = rows[r].Apps.Count;
                if (_selectedAppIndex < start + count)
                {
                    int col = Math.Max(0, _selectedAppIndex - start);
                    int next = r + direction;
                    if (next < 0) { TxtSearch.Focus(); return; }
                    if (next >= rows.Count) return;
                    int nextStart = rows.Take(next).Sum(x => x.Apps.Count);
                    SelectAppAt(nextStart + Math.Min(col, rows[next].Apps.Count - 1));
                    return;
                }
                start += count;
            }
        }

        private void FlushSearch()
        {
            if (!_searchDebounce.IsEnabled) return;
            _searchDebounce.Stop();
            FilterApps(TxtSearch.Text);
        }

        private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is Key.Down or Key.Up or Key.Enter or Key.F3) FlushSearch();
            if (e.Key == Key.Down && _visibleAppRows.Count > 0)
            {
                SelectAppAt(_selectedAppIndex + 1);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Up && _visibleAppRows.Count > 0)
            {
                SelectAppAt(_selectedAppIndex < 0 ? _visibleAppRows.Count - 1 : _selectedAppIndex - 1);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter)
            {
                if (_spotlightAction != null)
                {
                    ExecuteSpotlightAction();
                    e.Handled = true;
                    return;
                }
                var chosen = (_selectedAppIndex >= 0 && _selectedAppIndex < _visibleAppRows.Count)
                    ? _visibleAppRows[_selectedAppIndex]
                    : (_visibleAppRows.Count > 0 ? _visibleAppRows[0] : null);
                if (chosen != null) LaunchBuiltInApp(chosen);
                e.Handled = true;
            }
            else if ((e.Key == Key.F3 || (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)) && (_visibleAppRows.Count > 0 || _filtered.Count > 0))
            {
                var target = (_selectedAppIndex >= 0 && _selectedAppIndex < _visibleAppRows.Count)
                    ? _visibleAppRows[_selectedAppIndex]
                    : (_visibleAppRows.Count > 0 ? _visibleAppRows[0] : _filtered[0]);
                QuickLookRequested?.Invoke(target.TargetPath);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Hide();
            }
        }

        private void LaunchBuiltInApp(AppEntry app)
        {
            string target = app.TargetPath;
            if (target.Equals("smartde://run-dialog", StringComparison.OrdinalIgnoreCase))
            {
                Hide();
                RunDialogRequested?.Invoke();
                return;
            }

            // Files and desktop items from search results have no tile to show under Recent.
            if (FindSavedApp(AppKey(app)) != null) RecordRecentApp(AppKey(app));
            Hide();
            if (target.Equals("smartde://emoji-folder-icon", StringComparison.OrdinalIgnoreCase))
                EmojiFolderIconRequested?.Invoke();
            else if (target.Equals("smartde://flipper-login", StringComparison.OrdinalIgnoreCase))
                FlipperLoginRequested?.Invoke();
            else if (target.Equals("smartde://anivia-light", StringComparison.OrdinalIgnoreCase))
                AniviaLightRequested?.Invoke();
            else if (target.Equals("smartde://hardware-info", StringComparison.OrdinalIgnoreCase))
                HardwareInfoRequested?.Invoke();
            else if (target.Equals("smartde://batch-rename", StringComparison.OrdinalIgnoreCase))
                BatchRenameRequested?.Invoke();
            else if (target.Equals("smartde://command-palette", StringComparison.OrdinalIgnoreCase))
                CommandPaletteRequested?.Invoke();
            else
                Win32ShellService.Launch(target, app.Arguments, displayName: app.Name);
        }

        private void ExecuteSpotlightAction()
        {
            if (_spotlightAction == null) return;
            if (_spotlightAction.IsQrAction)
            {
                var qr = QrCodeHelper.GenerateQr(_spotlightAction.CopyValue, 220);
                if (qr != null)
                {
                    if (ClipboardService.CopyImageToClipboard(qr))
                        NotificationService.AddToast("QR Generator", "QR Code Copied", _spotlightAction.CopyValue);
                    else
                        NotificationService.AddToast("QR Generator", "Copy Failed", "The clipboard is in use by another app. Try again.");
                }
                else NotificationService.AddToast("QR Generator", "Text too long", QrCodeHelper.LengthHint);
            }
            else if (_spotlightAction.IsCopyAction)
            {
                if (ClipboardService.CopyToClipboard(_spotlightAction.CopyValue))
                    NotificationService.AddToast("Start Menu", "Copied", _spotlightAction.CopyValue);
                else
                    NotificationService.AddToast("Start Menu", "Copy Failed", "The clipboard is in use by another app. Try again.");
            }
            else if (_spotlightAction.IsScriptAction)
            {
                SearchActionService.RunQuickScript(_spotlightAction.ScriptShell, _spotlightAction.ScriptCommand);
            }
            else if (_spotlightAction.IsKillProcess && !string.IsNullOrWhiteSpace(_spotlightAction.TargetProcessName))
            {
                var targets = _spotlightAction.KillProcessNames;
                if (targets.Count == 0) return;
                var procs = System.Diagnostics.Process.GetProcesses();
                int selfPid = Environment.ProcessId;
                int killed = 0, failed = 0;
                try
                {
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (p.Id == selfPid || p.Id <= 4 || p.SessionId == 0 || !targets.Contains(p.ProcessName)) continue;
                            if (p.HasExited) continue;
                        }
                        catch { continue; }
                        try
                        {
                            p.Kill(entireProcessTree: true);
                            killed++;
                        }
                        catch (InvalidOperationException) { }
                        catch { failed++; }
                    }
                }
                finally
                {
                    foreach (var p in procs)
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
                if (killed == 0 && failed == 0)
                    NotificationService.AddToast("Start Menu", "No matching processes", string.Join(", ", targets));
                else
                    NotificationService.AddToast("Start Menu", failed > 0 ? "Some processes are still running" : "Processes ended",
                        failed > 0 ? $"Ended {killed}. Windows refused to end {failed}." : $"Ended {string.Join(", ", targets)}.");
            }
            else if (!string.IsNullOrEmpty(_spotlightAction.ActionTarget))
            {
                Win32ShellService.Launch(_spotlightAction.ActionTarget, displayName: _spotlightAction.Title);
            }
            Hide();
        }

        private void BtnSpotlightAction_Click(object sender, RoutedEventArgs e) => ExecuteSpotlightAction();

        private int _fileSearchGeneration;

        private void FilterApps(string query)
        {
            int gen = System.Threading.Interlocked.Increment(ref _fileSearchGeneration);
            try { _spotlightAction = SearchActionService.EvaluateQuickAction(query); }
            catch (Exception ex)
            {
                _spotlightAction = null;
                AppLog.Write($"Start menu quick action failed: {ex.GetType().Name}");
            }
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
                RenderApps();
                return;
            }

            string q = query.Trim();
            // A search covers every app, whichever category was open before.
            _selectedCategory = "All";
            var appMatches = _allApps
                .Select(a => (App: a, Rank: MatchRank(a, q)))
                .Where(x => x.Rank < NoMatch)
                .OrderBy(x => x.Rank)
                .ThenBy(x => GetCategoryPriority(x.App.Category))
                .ThenBy(x => x.App.Name.Length)
                .Select(x => x.App)
                .ToList();
            // An app whose name starts with the query ("G HUB") wins over web search or kill.
            if (_spotlightAction != null && !q.StartsWith('>') &&
                appMatches.Any(a => a.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)) &&
                (_spotlightAction.IsKillProcess || q.StartsWith("g ", StringComparison.OrdinalIgnoreCase)))
            {
                _spotlightAction = null;
                BtnSpotlightAction.Visibility = Visibility.Collapsed;
            }
            _filtered = appMatches.ToList();
            // 19.9.0 (item F): also search INSIDE the desktop groupings (Fences, Stacks, plain desktop items).
            try
            {
                var knownPaths = new HashSet<string>(
                    _filtered.Select(a => a.TargetPath), StringComparer.OrdinalIgnoreCase);
                var knownNames = new HashSet<string>(_filtered.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var de in SearchDesktopCategories(q))
                    if (knownPaths.Add(de.TargetPath) &&
                        !(de.TargetPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && knownNames.Contains(de.Name)))
                        _filtered.Add(de);
            }
            catch { }
            RenderApps();

            // Offload local filesystem search so typing never stalls the WPF UI thread.
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                List<AppEntry> fileMatches;
                try { fileMatches = SearchActionService.SearchLocalFiles(q, 10); }
                catch { return; }
                if (fileMatches.Count == 0 || gen != System.Threading.Volatile.Read(ref _fileSearchGeneration)) return;

                Dispatcher.BeginInvoke(() =>
                {
                    if (gen != System.Threading.Volatile.Read(ref _fileSearchGeneration) || !IsVisible) return;
                    var knownPaths = new HashSet<string>(
                        _filtered.Select(a => a.TargetPath), StringComparer.OrdinalIgnoreCase);
                    bool addedAny = false;
                    foreach (var fm in fileMatches)
                    {
                        if (knownPaths.Add(fm.TargetPath))
                        {
                            _filtered.Add(fm);
                            addedAny = true;
                        }
                    }
                    if (!addedAny) return;
                    // Keep the tile the user already moved to.
                    var selected = _selectedAppIndex >= 0 && _selectedAppIndex < _visibleAppRows.Count ? _visibleAppRows[_selectedAppIndex] : null;
                    RenderApps();
                    if (selected != null && _visibleAppRows.IndexOf(selected) is int idx and >= 0) SelectAppAt(idx);
                });
            });
        }

        private const int NoMatch = 9;

        internal static int MatchRank(AppEntry app, string q)
        {
            const StringComparison ic = StringComparison.OrdinalIgnoreCase;
            string name = app.Name ?? "";
            if (name.Equals(q, ic)) return 0;
            if (name.StartsWith(q, ic)) return 1;
            var words = name.Split(new[] { ' ', '-', '_', '.', '(', ')' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Any(w => w.StartsWith(q, ic))) return 2;
            if (name.Contains(q, ic)) return 3;
            var terms = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (terms.Length > 1 && terms.All(t => name.Contains(t, ic))) return 3;
            if (q.Length >= 2 && terms.Length == 1 && words.Length > 1 &&
                string.Concat(words.Select(w => w[0])).StartsWith(q, ic)) return 4;
            return (app.Category ?? "").Contains(q, ic) ? 5 : NoMatch;
        }

        private static volatile List<DesktopIconItem>? _desktopSearchCache;

        private static void RefreshDesktopSearchCache()
        {
            try { _desktopSearchCache = AppDiscoveryService.GetDesktopItems(); }
            catch { }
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
            var items = new List<DesktopIconItem>(_desktopSearchCache ??= AppDiscoveryService.GetDesktopItems());
            if (ConfigService.Current.ShowStoreApps)
            {
                var names = new HashSet<string>(items.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var si in AppDiscoveryService.GetStoreAppDesktopItems())
                    if (names.Add(si.Name)) items.Add(si);
            }
            var fences = ConfigService.Current.DesktopFences;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items.OrderBy(i => i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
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
                .ToList();
            cats.Insert(0, "All");

            foreach (var cat in cats)
            {
                bool active = cat.Equals(_selectedCategory, StringComparison.OrdinalIgnoreCase);
                var chip = new Button
                {
                    Content = cat,
                    FontSize = 13.75,
                    FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold,
                    Padding = new Thickness(9, 5, 9, 5),
                    Margin = new Thickness(0, 0, 0, 3),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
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
            var renderTimer = System.Diagnostics.Stopwatch.StartNew();
            RenderCategoryChips();
            AppsCategoriesPanel.ItemsSource = null;
            AppsCategoriesPanel.SelectedIndex = -1;
            _selectedAppIndex = -1;
            var rows = new List<object>();
            void AddChunkedApps(IEnumerable<AppEntry> apps)
            {
                MenuAppRow? current = null;
                foreach (var app in apps)
                {
                    if (current == null || current.Apps.Count >= 3)
                    {
                        current = new MenuAppRow();
                        rows.Add(current);
                    }
                    current.Apps.Add(app);
                }
            }

            if (_selectedCategory.Equals("All", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(TxtSearch.Text))
            {
                var favs = ConfigService.Current.FavoriteApps
                    .Select(FindSavedApp)
                    .Where(a => a != null)
                    .Cast<AppEntry>()
                    .Distinct()
                    .Take(12)
                    .ToList();
                if (favs.Count > 0)
                {
                    rows.Add(new MenuSectionHeader("★ Favorites"));
                    AddChunkedApps(favs.Select(CloneAppEntry));
                }

            }

            var sourceList = _selectedCategory.Equals("All", StringComparison.OrdinalIgnoreCase)
                ? _filtered
                : _filtered.Where(a => (string.IsNullOrWhiteSpace(a.Category) ? "Applications" : a.Category)
                    .Equals(_selectedCategory, StringComparison.OrdinalIgnoreCase)).ToList();

            // While searching, keep relevance order so Enter opens the best match.
            bool searching = !string.IsNullOrWhiteSpace(TxtSearch.Text);
            var groups = sourceList
                .GroupBy(a => searching
                    ? (_catalog.Contains(a) ? "Apps" : a.Category)
                    : string.IsNullOrWhiteSpace(a.Category) ? "Applications" : a.Category)
                .OrderBy(g => searching ? 0 : GetCategoryPriority(g.Key))
                .ThenBy(g => searching ? "" : g.Key, StringComparer.OrdinalIgnoreCase);

            if (sourceList.Count == 0)
            {
                rows.Add(new MenuNotice(string.IsNullOrWhiteSpace(TxtSearch.Text)
                    ? "No apps are available yet."
                    : "No matching apps."));
            }

            foreach (var grp in groups)
            {
                rows.Add(new MenuSectionHeader($"{grp.Key} ({grp.Count()})"));
                AddChunkedApps(grp);
            }

            _visibleAppRows = rows.OfType<MenuAppRow>().SelectMany(r => r.Apps).ToList();
            AppsCategoriesPanel.ItemsSource = rows;
            RenderMenuRecent();
            UiPerformanceMonitor.Record("Start Menu virtualized list refresh", renderTimer, 100);
        }

        private FrameworkElement CreateMenuRowControl(object row)
        {
            if (row is MenuAppRow appRow)
            {
                var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                for (int i = 0; i < 3; i++)
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int i = 0; i < appRow.Apps.Count; i++)
                {
                    var tile = CreateAppTile(appRow.Apps[i]);
                    Grid.SetColumn(tile, i);
                    grid.Children.Add(tile);
                }
                return grid;
            }
            if (row is AppEntry app) return CreateAppTile(app);
            string label = row switch
            {
                MenuSectionHeader header => header.Text,
                MenuNotice notice => notice.Text,
                _ => row.ToString() ?? ""
            };
            bool isNotice = row is MenuNotice;
            if (isNotice && !string.IsNullOrWhiteSpace(TxtSearch.Text))
            {
                var emptyWrap = new StackPanel { Margin = new Thickness(6, 14, 6, 10) };
                emptyWrap.Children.Add(EmptyStateCard.Create(
                    "No matching apps",
                    "Check the spelling or try a shorter name.",
                    "⌕",
                    new Thickness(0, 0, 0, 8)));
                var clearBtn = new Button
                {
                    Content = "Clear search",
                    Padding = new Thickness(12, 5, 12, 5),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Background = ThemeEngine.SurfaceBrush,
                    Foreground = ThemeEngine.AccentBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                clearBtn.Click += (_, _) => { TxtSearch.Text = ""; TxtSearch.Focus(); };
                emptyWrap.Children.Add(clearBtn);
                return emptyWrap;
            }
            var text = new TextBlock
            {
                Text = label,
                FontSize = isNotice ? 15 : 15,
                FontWeight = isNotice ? FontWeights.Normal : FontWeights.Bold,
                Foreground = isNotice ? ThemeEngine.TextSecondaryBrush : ThemeEngine.AccentBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = isNotice ? new Thickness(8, 12, 8, 8) : new Thickness(4, 10, 4, 3)
            };
            AutomationProperties.SetName(text, label);
            return text;
        }

        private static AppEntry CloneAppEntry(AppEntry app) => new()
        {
            Name = app.Name,
            SourceShortcut = app.SourceShortcut,
            TargetPath = app.TargetPath,
            Arguments = app.Arguments,
            Category = app.Category,
            MembershipLabel = app.MembershipLabel,
            Icon = app.Icon,
            IsSystemItem = app.IsSystemItem,
            IsNew = app.IsNew
        };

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
                Height = 96,
                Margin = new Thickness(4, 3, 4, 3),
                Padding = new Thickness(8, 10, 8, 8),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Focusable = true,
                ToolTip = $"{app.Name}\nDrag to Desktop or Dock"
            };
            AutomationProperties.SetName(card, app.Name);
            AutomationProperties.SetHelpText(card, $"Launch {app.Name}");

            var tileStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var img = new Image
            {
                Source = IconTintHelper.Tint(app.Icon),
                Width = 34,
                Height = 34,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8)
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);

            var txt = new TextBlock
            {
                Text = app.Name,
                Foreground = ThemeEngine.TextBrush,
                FontSize = 15,
                FontWeight = FontWeights.Medium,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 148,
                HorizontalAlignment = HorizontalAlignment.Center,
                ToolTip = app.Name
            };
            tileStack.Children.Add(img);
            tileStack.Children.Add(txt);

            string badgeText = !string.IsNullOrWhiteSpace(app.MembershipLabel)
                ? app.MembershipLabel
                : app.IsNew ? "NEW" : "";
            if (!string.IsNullOrEmpty(badgeText))
            {
                var badge = new TextBlock
                {
                    Text = badgeText,
                    Foreground = ThemeEngine.AccentBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    FontSize = 11.875,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    MaxWidth = 148,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                AutomationProperties.SetName(badge, badgeText);
                tileStack.Children.Add(badge);
            }
            card.Child = tileStack;
            ApplyOpenStagger(card);

            card.MouseEnter += (_, _) =>
            {
                card.Background = ThemeEngine.SurfaceHoverBrush;
                card.BorderBrush = ThemeEngine.AccentBrush;
            };
            card.MouseLeave += (_, _) =>
            {
                if (card.IsKeyboardFocused) return;
                card.Background = ThemeEngine.SurfaceBrush;
                card.BorderBrush = ThemeEngine.BorderBrush;
            };

            // Only a press that began on this tile can drag or launch it.
            bool pressed = false;
            card.PreviewMouseLeftButtonDown += (_, e) =>
            {
                pressed = true;
                _dragStart = e.GetPosition(this);
            };
            card.MouseLeave += (_, _) => pressed = false;
            card.MouseMove += (_, e) =>
            {
                if (!pressed) return;
                if (e.LeftButton != MouseButtonState.Pressed) { pressed = false; return; }
                var pos = e.GetPosition(this);
                if (Math.Abs(pos.X - _dragStart.X) > 8 || Math.Abs(pos.Y - _dragStart.Y) > 8)
                {
                    pressed = false;
                    var data = new DataObject();
                    data.SetData("GrouvyaMenuApp", app);
                    DragDrop.DoDragDrop(card, data, DragDropEffects.Copy);
                }
            };

            card.PreviewMouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (!pressed) return;
                pressed = false;
                LaunchBuiltInApp(app);
            };
            card.GotKeyboardFocus += (_, _) =>
            {
                int focusedIndex = _visibleAppRows.IndexOf(app);
                if (focusedIndex >= 0) _selectedAppIndex = focusedIndex;
                card.BorderBrush = ThemeEngine.AccentBrush;
                card.Background = ThemeEngine.SurfaceHoverBrush;
            };
            card.LostKeyboardFocus += (_, _) =>
            {
                card.BorderBrush = ThemeEngine.BorderBrush;
                card.Background = ThemeEngine.SurfaceBrush;
            };
            card.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Right)
                {
                    e.Handled = true;
                    SelectAppAt(_selectedAppIndex + 1);
                    return;
                }
                if (e.Key == Key.Left)
                {
                    e.Handled = true;
                    SelectAppAt(_selectedAppIndex < 0 ? _visibleAppRows.Count - 1 : _selectedAppIndex - 1);
                    return;
                }
                if (e.Key == Key.Down)
                {
                    e.Handled = true;
                    MoveSelectionVertically(1);
                    return;
                }
                if (e.Key == Key.Up)
                {
                    e.Handled = true;
                    MoveSelectionVertically(-1);
                    return;
                }
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    TxtSearch.Focus();
                    return;
                }
                if (e.Key == Key.F3)
                {
                    e.Handled = true;
                    QuickLookRequested?.Invoke(app.TargetPath);
                    return;
                }
                if (e.Key == Key.Back)
                {
                    e.Handled = true;
                    TxtSearch.Focus();
                    if (TxtSearch.Text.Length > 0) TxtSearch.Text = TxtSearch.Text[..^1];
                    TxtSearch.CaretIndex = TxtSearch.Text.Length;
                    return;
                }
                if (e.Key is Key.Enter or Key.Space)
                {
                    e.Handled = true;
                    LaunchBuiltInApp(app);
                }
            };

            card.MouseRightButtonUp += (_, _) =>
            {
                var menu = new ContextMenu();
                var miOpen = new MenuItem { Header = "Open", Icon = EmptyStateCard.MakeIcon("fm-run.png") };
                miOpen.Click += (_, _) => LaunchBuiltInApp(app);
                menu.Items.Add(miOpen);

                // Favorites are looked up in the app catalog, so only catalog apps can be pinned.
                if (FindSavedApp(AppKey(app)) != null)
                {
                    bool isFav = ConfigService.Current.FavoriteApps.Any(p => IsSavedAs(p, app));
                    var miFav = new MenuItem { Header = isFav ? "Remove from Favorites" : "Pin to Favorites", Icon = EmptyStateCard.MakeIcon(isFav ? "fm-star-outline.png" : "fm-star.png") };
                    miFav.Click += (_, _) =>
                    {
                        if (isFav) ConfigService.Current.FavoriteApps.RemoveAll(p => IsSavedAs(p, app));
                        else ConfigService.Current.FavoriteApps.Add(AppKey(app));
                        ConfigService.Save();
                        RenderApps();
                    };
                    menu.Items.Add(miFav);
                }

                var miPin = new MenuItem { Header = "Pin to Dock", Icon = EmptyStateCard.MakeIcon("fm-pin.png") };
                miPin.Click += (_, _) => PinToDockRequested?.Invoke(app);
                menu.Items.Add(miPin);

                if (!app.TargetPath.StartsWith("smartde://", StringComparison.OrdinalIgnoreCase))
                {
                    var miTopPin = new MenuItem { Header = "Pin to Top Bar Quick Apps", Icon = EmptyStateCard.MakeIcon("fm-pin.png") };
                    miTopPin.Click += (_, _) =>
                    {
                        if (!ConfigService.Current.TopBarQuickApps.Any(a => a.ExecutablePath.Equals(app.TargetPath, StringComparison.OrdinalIgnoreCase) &&
                                                                             (a.Arguments ?? "") == (app.Arguments ?? "")))
                        {
                            ConfigService.Current.TopBarQuickApps.Add(new PinnedApp { Name = app.Name, ExecutablePath = app.TargetPath, Arguments = app.Arguments });
                            ConfigService.Save();
                            (Application.Current.MainWindow as TopBarWindow)?.RenderTopBarQuickApps();
                        }
                    };
                    menu.Items.Add(miTopPin);

                    if (System.IO.Directory.Exists(app.TargetPath))
                    {
                        var miTerm = new MenuItem { Header = "Open in Terminal", Icon = EmptyStateCard.MakeIcon("fm-terminal.png") };
                        miTerm.Click += (_, _) => { Win32ShellService.Launch("wt.exe", $"-d \"{app.TargetPath}\""); Hide(); };
                        menu.Items.Add(miTerm);
                    }
                    if (System.IO.File.Exists(app.TargetPath))
                    {
                        var miLoc = new MenuItem { Header = "Open File Location", Icon = EmptyStateCard.MakeIcon("fm-folder.png") };
                        miLoc.Click += (_, _) => { Hide(); Win32ShellService.RevealInFileManager(app.TargetPath); };
                        menu.Items.Add(miLoc);
                    }

                    var miDesk = new MenuItem { Header = "Add Shortcut to Desktop", Icon = EmptyStateCard.MakeIcon("fm-desktop.png") };
                    miDesk.Click += (_, _) =>
                    {
                        if (IconHelper.CreateDesktopShortcut(app.Name, app.SourceShortcut ?? app.TargetPath, app.Arguments))
                            DesktopRefreshRequested?.Invoke();
                        else
                            NotificationService.AddToast("Start Menu", "Couldn't create shortcut", app.Name);
                    };
                    menu.Items.Add(miDesk);

                    bool isWslApp = app.TargetPath.StartsWith("wsl-app://", StringComparison.OrdinalIgnoreCase) ||
                                    app.TargetPath.StartsWith("wsl-term://", StringComparison.OrdinalIgnoreCase);
                    var miAdmin = new MenuItem { Header = isWslApp ? "Run with sudo (WSL Password)..." : "Run as Administrator", Icon = EmptyStateCard.MakeIcon("fm-sudo.png") };
                    miAdmin.Click += (_, _) => { Win32ShellService.Launch(app.TargetPath, app.Arguments, true, app.Name); Hide(); };
                    if (!app.TargetPath.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) &&
                        !app.TargetPath.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase) &&
                        !app.TargetPath.StartsWith("wsl-files:", StringComparison.OrdinalIgnoreCase))
                        menu.Items.Add(miAdmin);

                    var miCopyPath = new MenuItem { Header = "Copy Path", Icon = EmptyStateCard.MakeIcon("fm-copy.png") };
                    miCopyPath.Click += (_, _) =>
                    {
                        if (ClipboardService.CopyToClipboard(app.TargetPath))
                            NotificationService.AddToast("Start Menu", "Path Copied", app.TargetPath);
                        else
                            NotificationService.AddToast("Start Menu", "Copy Failed", "The clipboard is in use by another app. Try again.");
                    };
                    menu.Items.Add(miCopyPath);
                }

                card.ContextMenu = menu;
                menu.PlacementTarget = card;
                menu.Closed += (_, _) => { if (ReferenceEquals(card.ContextMenu, menu)) card.ContextMenu = null; };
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
            void AddTool(string label, string exe, string iconFile, string args = "", bool admin = true)
            {
                var mi = new MenuItem { Header = label, Icon = EmptyStateCard.MakeIcon(iconFile) };
                mi.Click += (_, _) => { Win32ShellService.Launch(exe, args, asAdmin: admin, displayName: label); Hide(); };
                menu.Items.Add(mi);
            }
            AddTool("Open Windows Tools (Control Panel)", "explorer.exe", "fm-tools.png", "shell:::{D20EA4E1-3957-11d2-A40B-0C5020524153}", admin: false);
            menu.Items.Add(new Separator());
            AddTool("Computer Management", "compmgmt.msc", "fm-pc.png");
            AddTool("Device Manager", "devmgmt.msc", "fm-cpu.png");
            AddTool("Disk Management", "diskmgmt.msc", "fm-drive.png");
            AddTool("Services", "services.msc", "fm-process.png");
            AddTool("Event Viewer", "eventvwr.msc", "fm-event.png");
            AddTool("Task Scheduler", "taskschd.msc", "fm-clock.png");
            AddTool("Registry Editor", "regedit.exe", "fm-registry.png");
            AddTool("Resource Monitor", "resmon.exe", "fm-chart.png");
            AddTool("System Information", "msinfo32.exe", "fm-props.png", admin: false);
            BtnSysAdminTools.ContextMenu = menu;
            menu.IsOpen = true;
            e.Handled = true;
        }
        // God Mode shortcut removed from 6-tile Quick Access (#3); still accessible via Command Palette / Run.
        private void BtnSysThemes_Click(object sender, RoutedEventArgs e) { Hide(); ThemesSettingsRequested?.Invoke(); }
        private void BtnSysCmdPalette_Click(object sender, RoutedEventArgs e) { Hide(); CommandPaletteRequested?.Invoke(); }
        private void BtnPowerLock_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.LockScreen(); }
        private void BtnPowerSleep_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.Sleep(); }
        private void BtnPowerSignOut_Click(object sender, RoutedEventArgs e)
        {
            Hide();
            if (EmberMessageDialog.Show("Sign out of Windows? Unsaved work in open apps will be lost.",
                "Sign out?", MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "Power", isDanger: true) == MessageBoxResult.Yes)
                Win32ShellService.SignOut();
        }
        private void BtnPowerRestart_Click(object sender, RoutedEventArgs e)
        {
            Hide();
            if (EmberMessageDialog.Show("Restart this PC? Save your work before continuing.",
                "Restart?", MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "Power", isDanger: true) == MessageBoxResult.Yes)
                Win32ShellService.Restart();
        }
        private void BtnPowerShutdown_Click(object sender, RoutedEventArgs e)
        {
            Hide();
            if (EmberMessageDialog.Show("Shut down this PC? Save your work before continuing.",
                "Shut down?", MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "Power", isDanger: true) == MessageBoxResult.Yes)
                Win32ShellService.Shutdown();
        }
    }
}
