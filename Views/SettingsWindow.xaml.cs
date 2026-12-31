using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GrouvyaDesktop.Services;
using Microsoft.Win32;

namespace GrouvyaDesktop.Views
{
    public partial class SettingsWindow : Window
    {
        private sealed record SettingSearchHit(int TabIndex, string Section, string Label, string SearchText, FrameworkElement Target);
        private readonly List<SettingSearchHit> _settingsSearchHits = new();
        private List<SettingSearchHit>? _settingsSearchIndex;
        private readonly System.Windows.Threading.DispatcherTimer _settingsSearchDebounce;
        public event Action? DesktopIconsToggled;
        public event Action? IconTintChanged;
        public event Action? DesktopWidgetsToggled;
        public event Action? TraySettingsChanged;
        public event Action? NextWallpaperRequested;
        public event Action? DesktopWallpaperChanged;
        private bool _initializing = true;
        private int _activeTabIndex = 0;

        public SettingsWindow()
        {
            InitializeComponent();
            foreach (var box in HotkeyBoxes)
            {
                box.GotKeyboardFocus += (_, _) => HotkeyService.SetSuspended(true);
                box.LostKeyboardFocus += (_, _) => HotkeyService.SetSuspended(false);
            }
            Deactivated += (_, _) => HotkeyService.SetSuspended(false);
            Activated += (_, _) => { if (Array.Exists(HotkeyBoxes, b => b.IsKeyboardFocused)) HotkeyService.SetSuspended(true); };
            IsVisibleChanged += (_, _) => { if (!IsVisible) HotkeyService.SetSuspended(false); };
            Closed += (_, _) => HotkeyService.SetSuspended(false);
            _settingsSearchDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
            _settingsSearchDebounce.Tick += (_, _) =>
            {
                _settingsSearchDebounce.Stop();
                SearchSettings(TxtSettingsSearch.Text?.Trim() ?? "");
            };
            ContentAwareWindowHelper.Attach(this);
            SizeChanged += (_, _) => ApplySettingsWidth();
            Loaded += (_, _) =>
            {
                ApplySettingsWidth();
                ApplySettingsCardDensity(ConfigService.Current.CompactSettingsLayout);
            };
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };

            SliderTransparency.Value = ConfigService.Current.TransparencyPercent;
            SliderImageBlend.Value = ConfigService.Current.BackgroundImageBlendPercent;
            ChkUseCustomColors.IsChecked = ConfigService.Current.UseCustomColors;
            ChkWindowsShellIntegration.IsChecked = ConfigService.Current.UseWindowsShellIntegration;
            ChkReplaceExplorer.IsChecked = ConfigService.Current.ReplaceWindowsExplorer;
            ChkWslSmartDeChrome.IsChecked = false;
            ChkWslSmartDeChrome.IsEnabled = false;
            TabTray.IsVisibleChanged += (_, _) =>
            {
                if (!TabTray.IsVisible) return;
                BuildTraySettingsList();
                LoadConnectorDistros();
            };
            ChkSnapAssist.IsChecked = ConfigService.Current.EnableSnapAssist;
            ChkWindowAnimations.IsChecked = ConfigService.Current.EnableWindowAnimations;
            ChkGpuAcceleration.IsChecked = ConfigService.Current.EnableGpuAcceleration;
            ChkGpuSurfaceCaching.IsChecked = ConfigService.Current.EnableGpuSurfaceCaching;
            ChkHighRefreshRateUi.IsChecked = ConfigService.Current.EnableHighRefreshRateUi;
            ChkWslGpuAcceleration.IsChecked = ConfigService.Current.EnableWslGpuAcceleration;
            InitGpuPreferenceUi();
            ChkAutoGameMode.IsChecked = ConfigService.Current.AutoGameModeOnFullscreen;
            ChkHotCorners.IsChecked = ConfigService.Current.EnableHotCorners;
            string[] cornerActions = { "None", "StartMenu", "Notifications", "QuickSettings", "Terminal", "PrivacyMode" };
            foreach (var cmb in new[] { CmbCornerTL, CmbCornerTR, CmbCornerBL, CmbCornerBR })
            {
                foreach (var act in cornerActions) cmb.Items.Add(act);
            }
            CmbCornerTL.SelectedItem = ConfigService.Current.HotCornerTopLeft;
            CmbCornerTR.SelectedItem = ConfigService.Current.HotCornerTopRight;
            CmbCornerBL.SelectedItem = ConfigService.Current.HotCornerBottomLeft;
            CmbCornerBR.SelectedItem = ConfigService.Current.HotCornerBottomRight;
            ChkStyleWindows.IsChecked = ConfigService.Current.StyleWindowsWithTheme;
            ChkBlockWinKey.IsChecked = ConfigService.Current.BlockWinKeyMenu;
            ChkTopBarCpu.IsChecked = ConfigService.Current.ShowTopBarCpu;
            ChkTopBarRam.IsChecked = ConfigService.Current.ShowTopBarRam;
            ChkTopBarNetSpeed.IsChecked = ConfigService.Current.ShowTopBarNetSpeed;
            ChkAutoAudioDuck.IsChecked = ConfigService.Current.EnableAutoAudioDucking;
            ChkMinimizeOthersOnFocus.IsChecked = ConfigService.Current.MinimizeOthersOnFocus;
            ChkCompactTopBar.IsChecked = ConfigService.Current.CompactTopBar;
            ChkCompactSettingsLayout.IsChecked = ConfigService.Current.CompactSettingsLayout;
            ApplySettingsCardDensity(ConfigService.Current.CompactSettingsLayout);
            var screens = System.Windows.Forms.Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
                CmbWallpaperMonitor.Items.Add($"Display {i + 1}{(screens[i].Primary ? " (Primary)" : "")}");
            if (CmbWallpaperMonitor.Items.Count > 0)
                CmbWallpaperMonitor.SelectedIndex = Math.Clamp(ConfigService.Current.WallpaperMonitorIndex, 0, CmbWallpaperMonitor.Items.Count - 1);
            RenderScheduledTasks();
            RenderTextSnippets();
            ChkShowDesktopIcons.IsChecked = ConfigService.Current.ShowDesktopIcons;
            ChkShowStoreApps.IsChecked = ConfigService.Current.ShowStoreApps;
            ChkLockFences.IsChecked = ConfigService.Current.FencesLocked;
            SliderIconTintStrength.Value = Math.Clamp(ConfigService.Current.IconTintStrength, 0, 100);
            LblIconTintStrength.Text = $"Strength: {Math.Clamp(ConfigService.Current.IconTintStrength, 0, 100)}%";
            BuildIconTintSwatches();
            ChkMonochromeIcons.IsChecked = ConfigService.Current.UseMonochromeIcons;
            ChkClassicRetroMode.IsChecked = ConfigService.Current.ClassicRetroMode;
            ChkClassicRetroDark.IsChecked = ConfigService.Current.ClassicRetroDark;
            ChkClassicRetroDark.IsEnabled = ConfigService.Current.ClassicRetroMode;
            ChkSyncWindowsBgWithTheme.IsChecked = ConfigService.Current.SyncWindowsBackgroundWithTheme;
            ChkAiAbstractBg.IsChecked = ConfigService.Current.EnableAiAbstractBg;
            TxtAiBgPrompt.Text = ConfigService.Current.AiAbstractBgPrompt;
            LoadAiBgControls();
            AiBackgroundGeneratorService.FavoriteAutoCycled += () => Dispatcher.BeginInvoke(() =>
            {
                _initializing = true;
                try { LoadAiBgControls(); }
                finally { _initializing = false; }
            });
            ChkWallpaperMute.IsChecked = ConfigService.Current.DesktopWallpaperMuted;
            ChkAutoThemeSchedule.IsChecked = ConfigService.Current.EnableAutoThemeSchedule;
            foreach (var k in ThemeEngine.Palettes.Keys)
            {
                CmbDayTheme.Items.Add(k);
                CmbNightTheme.Items.Add(k);
            }
            CmbDayTheme.SelectedItem = ConfigService.Current.DayThemeName;
            CmbNightTheme.SelectedItem = ConfigService.Current.NightThemeName;
            ChkSlideshow.IsChecked = ConfigService.Current.EnableWallpaperSlideshow;
            ChkSmartDesktopStacks.IsChecked = ConfigService.Current.UseSmartDesktopCategories;
            ChkDesktopWidgets.IsChecked = ConfigService.Current.ShowDesktopWidgets;
            ChkAutoHideDock.IsChecked = ConfigService.Current.AutoHideDock;
            if (CmbDockSize.Items.Count == 0)
                foreach (var sz in new[] { "Compact (40px)", "Normal (50px)", "Large (60px)" }) CmbDockSize.Items.Add(sz);
            CmbDockSize.SelectedIndex = ConfigService.Current.DockIconSize <= 42 ? 0 : (ConfigService.Current.DockIconSize >= 58 ? 2 : 1);
            ChkDesktopConnectedDrives.IsChecked = ConfigService.Current.ShowConnectedDrivesOnDesktop;
            ChkDesktopNetworkDrives.IsChecked = ConfigService.Current.ShowNetworkDrivesOnDesktop;
            ChkDesktopNetworkShares.IsChecked = ConfigService.Current.ShowNetworkSharesOnDesktop;
            ApplyWindowsShellIntegrationControlState();
            _initializing = false;

            BuildThemeButtons();
            BuildAccentButtons();
            InitSnapRulesUi();
            InitWindowRulesAndScriptsUi();
            InitWindowLayoutStyleUi();
            // SyncControlsFromConfig refreshes the service status on every show.
            ApplyTheme();
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.1.0";
            TxtTitle.Text = $"Smart DE Settings (v{ver})";
            UpdateDesktopWallpaperStatus();
            ShowSettingsTab(0);
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    SyncControlsFromConfig();
                    _initializing = true;
                    try { LoadAiBgControls(); }
                    finally { _initializing = false; }
                    UiAnimationHelper.AnimateFadeIn(this, 140);
                }
            };
            Action themeHandler = ThemeEngine.QueueRefresh(this, () =>
            {
                ApplyTheme();
                BuildThemeButtons();
                BuildAccentButtons();
            });
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) =>
            {
                ThemeEngine.ThemeChanged -= themeHandler;
                _settingsSearchDebounce?.Stop();
                _sliderSaveTimer.Stop();
            };
        }

        private void BuildThemeButtons()
        {
            ThemesPanel.Children.Clear();
            foreach (var kv in ThemeEngine.Palettes)
            {
                var p = kv.Value;
                bool selected = !ThemeEngine.UseCustomColors && ThemeEngine.CurrentTheme == p.Name;
                bool surfLight = ThemeEngine.RelativeLuminance(ThemeEngine.ParseColor(p.Surface)) > 0.34;
                var surfFg = surfLight ? Brushes.Black : Brushes.White;
                var btn = new Button
                {
                    Margin = new Thickness(4),
                    Padding = new Thickness(10, 7, 10, 7),
                    Background = ThemeEngine.BrushFromHex(p.Surface),
                    Foreground = surfFg,
                    BorderBrush = selected ? ThemeEngine.AccentBrush : ThemeEngine.BrushFromHex(p.Border),
                    BorderThickness = new Thickness(selected ? 2 : 1),
                    Cursor = Cursors.Hand
                };

                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                var swatchRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
                foreach (var hex in new[] { p.Bg, p.Surface, p.Text })
                {
                    swatchRow.Children.Add(new Border
                    {
                        Width = 10,
                        Height = 14,
                        CornerRadius = new CornerRadius(2),
                        Background = ThemeEngine.BrushFromHex(hex),
                        BorderBrush = ThemeEngine.BrushFromHex(p.Border),
                        BorderThickness = new Thickness(0.5),
                        Margin = new Thickness(0, 0, 1.5, 0)
                    });
                }
                sp.Children.Add(swatchRow);
                sp.Children.Add(new TextBlock { Text = p.Name, FontSize = 15, Foreground = surfFg, VerticalAlignment = VerticalAlignment.Center });
                btn.Content = sp;

                string name = p.Name;
                btn.Click += (_, _) =>
                {
                    _initializing = true;
                    ChkUseCustomColors.IsChecked = false;
                    _initializing = false;
                    ConfigService.Current.UseCustomColors = false;
                    ConfigService.Current.ThemeName = name;
                    ConfigService.Save();
                    ThemeEngine.SetCustomColors(false);
                    ThemeEngine.SetTheme(name);
                };
                ThemesPanel.Children.Add(btn);
            }
        }

        private void BuildAccentButtons()
        {
            AccentsPanel.Children.Clear();
            foreach (var kv in ThemeEngine.BilltrackerAccents)
            {
                bool selected = ThemeEngine.AccentHex.Equals(kv.Value, StringComparison.OrdinalIgnoreCase);
                var btn = new Button
                {
                    Margin = new Thickness(4),
                    Padding = new Thickness(8, 6, 8, 6),
                    Background = ThemeEngine.SurfaceBrush,
                    Foreground = ThemeEngine.TextBrush,
                    BorderBrush = selected ? ThemeEngine.BrushFromHex(kv.Value) : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(selected ? 2 : 1),
                    Cursor = Cursors.Hand
                };

                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new Border
                {
                    Width = 14,
                    Height = 14,
                    CornerRadius = new CornerRadius(7),
                    Background = ThemeEngine.BrushFromHex(kv.Value),
                    BorderBrush = selected ? Brushes.White : Brushes.Transparent,
                    BorderThickness = new Thickness(selected ? 1.5 : 0),
                    Margin = new Thickness(0, 0, 6, 0)
                });
                sp.Children.Add(new TextBlock { Text = kv.Key, FontSize = 14.375 });
                btn.Content = sp;

                string hex = kv.Value;
                btn.Click += (_, _) =>
                {
                    ConfigService.Current.AccentColor = hex;
                    ConfigService.Save();
                    ThemeEngine.SetTheme(ThemeEngine.CurrentTheme, hex);
                };
                AccentsPanel.Children.Add(btn);
            }
        }

        private void UpdateColorSwatchButton(Button btn, string label, string hex)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(new Border
            {
                Width = 13,
                Height = 13,
                CornerRadius = new CornerRadius(6.5),
                Background = ThemeEngine.BrushFromHex(hex),
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 5, 0)
            });
            sp.Children.Add(new TextBlock { Text = label, FontSize = 13.75, VerticalAlignment = VerticalAlignment.Center });
            btn.Content = sp;
            btn.Background = ThemeEngine.SurfaceBrush;
            btn.Foreground = ThemeEngine.TextBrush;
            btn.BorderBrush = ThemeEngine.BorderBrush;
        }

        public void ApplyTheme()
        {
            RootBorder.Background = ThemeEngine.BlendedBgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;

            var fg = ThemeEngine.TextBrush;
            TxtTitle.Foreground = fg;
            LblThemes.Foreground = fg;
            LblPresets.Foreground = fg;
            foreach (var b in new[] { BtnPresetMinimal, BtnPresetProd, BtnPresetGlass })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = fg;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
            LblAccents.Foreground = fg;
            LblIconTint.Foreground = fg;
            LblIconTintStrength.Foreground = fg;
            LblIconTintNote.Foreground = ThemeEngine.TextSecondaryBrush;
            LblPictureBlend.Foreground = fg;
            TxtPicturePath.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtPicturePath.Text = string.IsNullOrWhiteSpace(ThemeEngine.BackgroundImagePath)
                ? "Smart DE default wallpaper"
                : Path.GetFileName(ThemeEngine.BackgroundImagePath);
            UpdateWallpaperPreview();
            LblImageBlend.Foreground = fg;
            LblImageBlend.Text = $"Picture Blend: {ThemeEngine.BackgroundImageBlendPercent}%";
            LblTransparency.Foreground = fg;
            LblTransparency.Text = $"Transparency: {ThemeEngine.TransparencyPercent}% ({100 - ThemeEngine.TransparencyPercent}% Opacity)";
            LblTools.Foreground = fg;
            LblAiAbstractBg.Foreground = fg;
            bool classic = ThemeEngine.IsClassicRetroMode;
            ChkMonochromeIcons.Foreground = fg;
            ChkClassicRetroMode.Foreground = fg;
            ChkClassicRetroDark.Foreground = fg;
            ChkSyncWindowsBgWithTheme.Foreground = fg;
            TxtTitle.Foreground = ThemeEngine.IsClassicRetroMode && !ThemeEngine.IsClassicRetroDark ? Brushes.Black : fg;
            var appVer = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            TxtAboutSub.Text = appVer != null ? $"Version {appVer.Major}.{appVer.Minor}.{appVer.Build}  ·  About Grouvya!" : "About Grouvya!";
            RootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            RootBorder.CornerRadius = new CornerRadius(classic ? 0 : 16);
            RootBorder.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.48 };
            HeaderStrip.Background = classic ? ThemeEngine.BrushFromHex("#74B9DA") : ThemeEngine.SurfaceBrush;
            HeaderStrip.BorderBrush = ThemeEngine.BorderBrush;
            HeaderStrip.BorderThickness = classic ? new Thickness(0, 0, 0, 2) : new Thickness(1);
            HeaderStrip.CornerRadius = classic ? new CornerRadius(0) : new CornerRadius(14);
            HeaderStrip.Margin = classic ? new Thickness(-16, -16, -16, 14) : new Thickness(0, 0, 0, 14);
            HeaderStrip.Padding = classic ? new Thickness(16, 10, 16, 10) : new Thickness(14, 9, 14, 9);
            SidebarRail.BorderThickness = new Thickness(classic ? 2 : 1);
            SidebarRail.CornerRadius = new CornerRadius(classic ? 8 : 16);
            SidebarRail.Padding = new Thickness(classic ? 10 : 12);
            ChkAiAbstractBg.Foreground = fg;
            ChkAutoThemeSchedule.Foreground = fg;
            TxtAiBgPrompt.Background = ThemeEngine.SurfaceBrush;
            TxtAiBgPrompt.Foreground = fg;
            TxtAiBgPrompt.BorderBrush = ThemeEngine.BorderBrush;
            BtnGenerateAiBg.Background = ThemeEngine.SurfaceBrush;
            BtnGenerateAiBg.Foreground = fg;
            BtnGenerateAiBg.BorderBrush = ThemeEngine.BorderBrush;
            LblDesktopWallpaper.Foreground = fg;
            TxtDesktopWallpaperStatus.Foreground = ThemeEngine.TextSecondaryBrush;
            ChkWallpaperMute.Foreground = fg;
            ImgSettingsLogo.Source = ColorfulIconHelper.GetSettingsLogo();
            ImgAboutLogo.Source = ColorfulIconHelper.GetAppLogo();
            var authorPhoto = ColorfulIconHelper.GetAuthorPhoto();
            if (authorPhoto != null) AboutAvatarBrush.ImageSource = authorPhoto;
            AboutCard.Background = ThemeEngine.SurfaceBrush;
            AboutCard.BorderBrush = ThemeEngine.BorderBrush;
            TxtAboutTitle.Foreground = fg;
            TxtAboutSub.Foreground = ThemeEngine.AccentBrush;
            TxtAboutBio.Foreground = fg;

            SidebarRail.Background = ThemeEngine.SurfaceBrush;
            SidebarRail.BorderBrush = ThemeEngine.BorderBrush;
            PreviewCard.Background = ThemeEngine.SurfaceBrush;
            PreviewCard.BorderBrush = ThemeEngine.BorderBrush;
            LblPreviewTitle.Foreground = ThemeEngine.TextSecondaryBrush;
            PreviewBar.Background = ThemeEngine.BlendedBgBrush;
            PreviewBar.BorderBrush = ThemeEngine.BorderBrush;
            PreviewTxtBrand.Foreground = fg;
            PreviewIconMenu.Source = ColorfulIconHelper.GetAppLogo();
            PreviewIconSearch.Source = EmptyStateCard.GetIcon("fm-search.png");
            PreviewIconTerm.Source = EmptyStateCard.GetIcon("fm-terminal.png");
            PreviewIconSettings.Source = ColorfulIconHelper.GetSettingsLogo();
            IconNavThemes.Source = EmptyStateCard.GetIcon("fm-palette.png");
            IconNavWallpaper.Source = EmptyStateCard.GetIcon("fm-pictures.png");
            IconNavDesktop.Source = EmptyStateCard.GetIcon("fm-desktop.png");
            IconNavWindows.Source = EmptyStateCard.GetIcon("fm-windows.png");
            IconNavTray.Source = EmptyStateCard.GetIcon("fm-sliders.png");
            IconNavScripts.Source = EmptyStateCard.GetIcon("fm-code.png");
            IconNavAbout.Source = EmptyStateCard.GetIcon("fm-props.png");
            IconAboutDonate.Source = EmptyStateCard.GetIcon("fm-heart.png");
            IconAboutUpdates.Source = EmptyStateCard.GetIcon("fm-sync.png");
            IconExportTheme.Source = EmptyStateCard.GetIcon("fm-export.png");
            IconImportTheme.Source = EmptyStateCard.GetIcon("fm-import.png");
            IconAddSnapRule.Source = EmptyStateCard.GetIcon("fm-plus.png");
            IconRestoreShell.Source = EmptyStateCard.GetIcon("fm-restore.png");
            IconCopyHealth.Source = EmptyStateCard.GetIcon("fm-copy.png");
            IconTrayShowAll.Source = EmptyStateCard.GetIcon("fm-eye.png");
            IconTrayHideAll.Source = EmptyStateCard.GetIcon("fm-eye-off.png");
            IconTrayRefresh.Source = EmptyStateCard.GetIcon("fm-sync.png");
            IconExportProfile.Source = EmptyStateCard.GetIcon("fm-export.png");
            IconImportProfile.Source = EmptyStateCard.GetIcon("fm-import.png");
            IconResetProfile.Source = EmptyStateCard.GetIcon("fm-restore.png");
            IconRestartSmartDe.Source = EmptyStateCard.GetIcon("fm-sync.png");
            IconApplyHotkeys.Source = EmptyStateCard.GetIcon("fm-check.png");
            IconResetHotkeys.Source = EmptyStateCard.GetIcon("fm-restore.png");
            IconSettingsDone.Source = EmptyStateCard.GetIcon("fm-check.png");
            IconPresetMinimal.Source = EmptyStateCard.GetIcon("fm-windows.png");
            IconPresetProd.Source = EmptyStateCard.GetIcon("fm-rocket.png");
            IconClearPicture.Source = EmptyStateCard.GetIcon("fm-trash.png");
            IconNextWallpaper.Source = EmptyStateCard.GetIcon("fm-next.png");
            IconReloadWallpaper.Source = EmptyStateCard.GetIcon("fm-sync.png");
            IconClearWallpaper.Source = EmptyStateCard.GetIcon("fm-trash.png");
            IconRestoreWallpaper.Source = EmptyStateCard.GetIcon("fm-restore.png");
            IconAddWindowRule.Source = EmptyStateCard.GetIcon("fm-plus.png");
            IconAddScript.Source = EmptyStateCard.GetIcon("fm-plus.png");
            IconAddSched.Source = EmptyStateCard.GetIcon("fm-clock.png");
            IconAddSnip.Source = EmptyStateCard.GetIcon("fm-plus.png");
            PreviewAccentPill.Background = ThemeEngine.AccentOrThemeGradientBrush;
            PreviewTxtAccent.Foreground = ThemeEngine.ContrastOnAccentBrush;
            UpdateNavButtonsStyle();
            LblDesktopDrives.Foreground = fg;
            LblTraySettings.Foreground = fg;
            LblSnapRules.Foreground = fg;
            TxtSettingsSearch.Background = ThemeEngine.BgBrush;
            TxtSettingsSearch.Foreground = fg;
            TxtSettingsSearch.CaretBrush = fg;
            TxtSettingsSearch.BorderBrush = ThemeEngine.BorderBrush;
            TxtSettingsSearchPlaceholder.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtSnapProc.Background = ThemeEngine.SurfaceBrush;
            TxtSnapProc.Foreground = fg;
            TxtSnapProc.CaretBrush = fg;
            TxtSnapProc.BorderBrush = ThemeEngine.BorderBrush;
            BtnAddSnapRule.Background = ThemeEngine.SurfaceBrush;
            BtnAddSnapRule.Foreground = fg;
            BtnAddSnapRule.BorderBrush = ThemeEngine.BorderBrush;

            LblWindowRules.Foreground = fg;
            LblQuickScripts.Foreground = fg;
            LblHotkeysConfig.Foreground = fg;
            ChkRuleTop.Foreground = fg;
            foreach (var lbl in new[] { LblHkSearch, LblHkTerm, LblHkQuick, LblHkSwitch, LblHkClip, LblHkColor, LblHkTop, LblHkRun })
                lbl.Foreground = ThemeEngine.TextSecondaryBrush;
            foreach (var tb in new[] { TxtRuleProc, TxtRuleWs, TxtRuleOpacity, TxtScriptName, TxtScriptCmd,
                TxtSchedTime, TxtSchedCmd, TxtSnipAlias, TxtSnipBody,
                TxtHkSearch, TxtHkTerm, TxtHkQuick, TxtHkSwitch, TxtHkClip, TxtHkColor, TxtHkTop, TxtHkRun })
            {
                tb.Background = ThemeEngine.SurfaceBrush;
                tb.Foreground = fg;
                tb.CaretBrush = fg;
                tb.BorderBrush = ThemeEngine.BorderBrush;
            }
            foreach (var b in new[] { BtnAddWindowRule, BtnAddScript, BtnAddSched, BtnAddSnip, BtnApplyHotkeys, BtnResetHotkeys })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = fg;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
            TraySettingsBox.Background = ThemeEngine.SurfaceBrush;
            TraySettingsBox.BorderBrush = ThemeEngine.BorderBrush;
            ChkUseCustomColors.Foreground = fg;
            ChkReplaceExplorer.Foreground = fg;
            ChkWslSmartDeChrome.Foreground = fg;
            TxtWslConnectorStatus.Foreground = ThemeEngine.TextSecondaryBrush;
            ChkBlockWinKey.Foreground = fg;
            ChkSnapAssist.Foreground = fg;
            ChkWindowAnimations.Foreground = fg;
            ChkHotCorners.Foreground = fg;
            ChkStyleWindows.Foreground = fg;
            ChkAutoGameMode.Foreground = fg;
            LblWinLayoutStyle.Foreground = ThemeEngine.TextSecondaryBrush;
            LblWinBackdropStyle.Foreground = ThemeEngine.TextSecondaryBrush;
            LblGpuAccel.Foreground = fg;
            GpuStatusBanner.Background = ThemeEngine.BgBrush;
            GpuStatusBanner.BorderBrush = GpuAccelerationService.IsCurrentlyHardwareAccelerated ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
            TxtGpuStatus.Foreground = GpuAccelerationService.IsCurrentlyHardwareAccelerated ? ThemeEngine.AccentBrush : ThemeEngine.TextSecondaryBrush;
            ChkGpuAcceleration.Foreground = fg;
            ChkGpuSurfaceCaching.Foreground = fg;
            ChkHighRefreshRateUi.Foreground = fg;
            ChkWslGpuAcceleration.Foreground = fg;
            LblGpuPreference.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtGpuPrefHint.Foreground = ThemeEngine.TextSecondaryBrush;
            LblWinService.Foreground = fg;
            ChkStartWithWindows.Foreground = fg;
            TxtServiceStatus.Foreground = fg;
            TxtShellRecoveryStatus.Foreground = fg;
            TxtWatchdogDetail.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtServiceHint.Foreground = ThemeEngine.TextSecondaryBrush;
            ChkTopBarCpu.Foreground = fg;
            ChkTopBarRam.Foreground = fg;
            ChkTopBarNetSpeed.Foreground = fg;
            ChkAutoAudioDuck.Foreground = fg;
            ChkMinimizeOthersOnFocus.Foreground = fg;
            ChkCompactTopBar.Foreground = fg;
            ChkShowDesktopIcons.Foreground = fg;
            ChkShowStoreApps.Foreground = fg;
            ChkSmartDesktopStacks.Foreground = fg;
            ChkDesktopWidgets.Foreground = fg;
            ChkLockFences.Foreground = fg;
            BtnPickIconTint.Background = ThemeEngine.SurfaceBrush;
            BtnPickIconTint.Foreground = fg;
            BtnPickIconTint.BorderBrush = ThemeEngine.BorderBrush;
            ChkAutoHideDock.Foreground = fg;
            TxtHotkeysHint.Foreground = ThemeEngine.TextSecondaryBrush;
            ChkDesktopConnectedDrives.Foreground = fg;
            ChkDesktopNetworkDrives.Foreground = fg;
            ChkDesktopNetworkShares.Foreground = fg;
            ChkSlideshow.Foreground = fg;

            UpdateColorSwatchButton(BtnPickBg, "Bg", ConfigService.Current.CustomBgHex);
            UpdateColorSwatchButton(BtnPickSurface, "Surface", ConfigService.Current.CustomSurfaceHex);
            UpdateColorSwatchButton(BtnPickText, "Text", ConfigService.Current.CustomTextHex);
            UpdateColorSwatchButton(BtnPickBorder, "Border", ConfigService.Current.CustomBorderHex);
            UpdateColorSwatchButton(BtnPickAccent, "Accent", ConfigService.Current.AccentColor);

            foreach (var b in new[] { BtnClose, BtnAboutDonate, BtnAboutSite, BtnCheckUpdates,
                BtnDesktopPic, BtnDesktopVideo, BtnReloadDesktopWallpaper, BtnClearDesktopWallpaper,
                BtnBrowsePicture, BtnUseWallpaper, BtnAutoAccent, BtnClearPicture,
                BtnPickSlideshowFolder, BtnNextWallpaper,
                BtnExportTheme, BtnImportTheme,
                BtnTrayShowAll, BtnTrayHideAll, BtnTrayRefresh,
                BtnExportProfile, BtnImportProfile, BtnOpenConfigDir, BtnResetProfile, BtnViewLog, BtnResetDesktopLayout, BtnRestartSmartDe })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = fg;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
            BtnDone.Background = ThemeEngine.AccentBrush;
            BtnDone.Foreground = ThemeEngine.ContrastOnAccentBrush;
        }

        private readonly System.Windows.Threading.DispatcherTimer _sliderSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
        private bool _sliderSavePending;

        private void ScheduleSliderConfigSave()
        {
            if (!_sliderSavePending)
            {
                _sliderSavePending = true;
                _sliderSaveTimer.Tick -= OnSliderSaveTimerTick;
                _sliderSaveTimer.Tick += OnSliderSaveTimerTick;
            }
            _sliderSaveTimer.Stop();
            _sliderSaveTimer.Start();
        }

        private void OnSliderSaveTimerTick(object? sender, EventArgs e)
        {
            _sliderSaveTimer.Stop();
            if (!_sliderSavePending) return;
            _sliderSavePending = false;
            ConfigService.Save();
        }

        private T RunWithModalDialog<T>(Func<T> action)
        {
            bool prevTopmost = Topmost;
            Topmost = false;
            try { return action(); }
            finally
            {
                Topmost = prevTopmost;
                try { Activate(); } catch { }
            }
        }

        private string? PickColorHex(string initialHex)
        {
            string? picked = null;
            var dlg = new Window
            {
                Title = "Choose color",
                Width = 380,
                Height = 252,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Topmost = true
            };
            var card = new Border
            {
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 14),
                Padding = new Thickness(16),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 6, Opacity = 0.45 }
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Choose color", FontSize = 18.75, FontWeight = FontWeights.Bold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(0, 0, 0, 10) });

            var inputRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var swatch = new Border { Width = 34, Height = 32, CornerRadius = new CornerRadius(7), BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 0) };
            var tbHex = new TextBox
            {
                Text = initialHex,
                FontFamily = new FontFamily("IBM Plex Mono, Cascadia Mono, Consolas"),
                FontSize = 16.25,
                Padding = new Thickness(10, 6, 10, 6),
                Background = ThemeEngine.InputBrush,
                Foreground = ThemeEngine.TextBrush,
                CaretBrush = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush
            };
            void RefreshPreview() { try { swatch.Background = new SolidColorBrush(ThemeEngine.ParseColor(tbHex.Text.Trim())); } catch { } }
            tbHex.TextChanged += (_, _) => RefreshPreview();
            RefreshPreview();
            Grid.SetColumn(tbHex, 1);
            inputRow.Children.Add(swatch);
            inputRow.Children.Add(tbHex);
            stack.Children.Add(inputRow);

            var paletteWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
            foreach (var hex in new[] { "#FFAD75", "#88DDC1", "#9EC8E1", "#CAB7F4", "#E3C980", "#FF938F", "#FAF7EF", "#B6B8B8", "#50392D", "#25282B", "#373B3F", "#191B1E" })
            {
                string h = hex;
                var b = new Button { Width = 24, Height = 24, Margin = new Thickness(0, 0, 6, 6), Background = new SolidColorBrush(ThemeEngine.ParseColor(h)), BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ToolTip = h };
                b.Click += (_, _) => tbHex.Text = h;
                paletteWrap.Children.Add(b);
            }
            stack.Children.Add(paletteWrap);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = new Button { Content = EmptyStateCard.MakeIconText("Cancel", "fm-exit.png", 12, 5), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
            var applyBtn = new Button { Content = EmptyStateCard.MakeIconText("Apply", "fm-save.png", 12, 5), Padding = new Thickness(16, 6, 16, 6), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderThickness = new Thickness(0), FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand };
            cancelBtn.Click += (_, _) => dlg.Close();
            applyBtn.Click += (_, _) =>
            {
                string val = tbHex.Text.Trim();
                if (!val.StartsWith("#")) val = "#" + val;
                if (System.Text.RegularExpressions.Regex.IsMatch(val, "^#[0-9a-fA-F]{6}$")) { picked = val.ToUpperInvariant(); dlg.Close(); }
            };
            tbHex.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) applyBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); else if (ke.Key == Key.Escape) dlg.Close(); };
            dlg.KeyDown += (_, ke) => { if (ke.Key == Key.Escape) dlg.Close(); };
            btns.Children.Add(cancelBtn);
            btns.Children.Add(applyBtn);
            stack.Children.Add(btns);
            card.Child = stack;
            dlg.Content = card;
            dlg.Loaded += (_, _) => { tbHex.Focus(); tbHex.SelectAll(); };
            RunWithModalDialog(() => dlg.ShowDialog());
            return picked;
        }

        private void ChkUseCustomColors_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            bool useCustom = ChkUseCustomColors.IsChecked == true;
            ConfigService.Current.UseCustomColors = useCustom;
            ConfigService.Save();
            ThemeEngine.SetCustomColors(useCustom,
                ConfigService.Current.CustomBgHex,
                ConfigService.Current.CustomSurfaceHex,
                ConfigService.Current.CustomTextHex,
                ConfigService.Current.CustomBorderHex);
        }

        private void EnableAndApplyCustomColors()
        {
            _initializing = true;
            ChkUseCustomColors.IsChecked = true;
            _initializing = false;
            ConfigService.Current.UseCustomColors = true;
            ConfigService.Save();
            ThemeEngine.SetCustomColors(true,
                ConfigService.Current.CustomBgHex,
                ConfigService.Current.CustomSurfaceHex,
                ConfigService.Current.CustomTextHex,
                ConfigService.Current.CustomBorderHex);
        }

        private void BtnPickBg_Click(object sender, RoutedEventArgs e)
        {
            string? hex = PickColorHex(ConfigService.Current.CustomBgHex);
            if (hex == null) return;
            ConfigService.Current.CustomBgHex = hex;
            EnableAndApplyCustomColors();
        }

        private void BtnPickSurface_Click(object sender, RoutedEventArgs e)
        {
            string? hex = PickColorHex(ConfigService.Current.CustomSurfaceHex);
            if (hex == null) return;
            ConfigService.Current.CustomSurfaceHex = hex;
            EnableAndApplyCustomColors();
        }

        private void BtnPickText_Click(object sender, RoutedEventArgs e)
        {
            string? hex = PickColorHex(ConfigService.Current.CustomTextHex);
            if (hex == null) return;
            ConfigService.Current.CustomTextHex = hex;
            EnableAndApplyCustomColors();
        }

        private void BtnPickBorder_Click(object sender, RoutedEventArgs e)
        {
            string? hex = PickColorHex(ConfigService.Current.CustomBorderHex);
            if (hex == null) return;
            ConfigService.Current.CustomBorderHex = hex;
            EnableAndApplyCustomColors();
        }

        private void BtnPickAccent_Click(object sender, RoutedEventArgs e)
        {
            string? hex = PickColorHex(ConfigService.Current.AccentColor);
            if (hex == null) return;
            ConfigService.Current.AccentColor = hex;
            ConfigService.Save();
            ThemeEngine.SetTheme(ThemeEngine.CurrentTheme, hex);
        }

        private void BtnBrowsePicture_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Picture to Blend with UI",
                Filter = "Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|All files (*.*)|*.*"
            };
            if (RunWithModalDialog(() => dlg.ShowDialog(this)) == true)
            {
                ConfigService.Current.BackgroundImagePath = dlg.FileName;
                ConfigService.Save();
                ThemeEngine.SetBackgroundPicture(dlg.FileName, ConfigService.Current.BackgroundImageBlendPercent);
            }
        }

        private void UpdateWallpaperPreview()
        {
            string previewPath = ThemeEngine.BackgroundImagePath;
            if (string.IsNullOrWhiteSpace(previewPath) || !File.Exists(previewPath))
                previewPath = SmartDeDefaultWallpaperService.AssetPath;

            try
            {
                if (!File.Exists(previewPath))
                {
                    ImgWallpaperPreview.Source = null;
                    return;
                }

                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 720;
                image.UriSource = new Uri(previewPath, UriKind.Absolute);
                image.EndInit();
                image.Freeze();
                ImgWallpaperPreview.Source = image;
            }
            catch (Exception ex)
            {
                ImgWallpaperPreview.Source = null;
                AppLog.Write($"Wallpaper preview failed: {ex.Message}");
            }
        }

        private void BtnUseWallpaper_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
                string? wp = key?.GetValue("WallPaper")?.ToString();
                if (!string.IsNullOrWhiteSpace(wp) && File.Exists(wp))
                {
                    ConfigService.Current.BackgroundImagePath = wp;
                    ConfigService.Save();
                    if (ConfigService.LastSaveError != null)
                    {
                        NotificationService.AddToast("Wallpaper", "Could Not Save", ConfigService.LastSaveError);
                        return;
                    }
                    ThemeEngine.SetBackgroundPicture(wp, ConfigService.Current.BackgroundImageBlendPercent);
                }
                else
                    NotificationService.AddToast("Wallpaper", "No Windows Wallpaper", "Windows does not currently have an image wallpaper.");
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Wallpaper", "Could Not Use Wallpaper", ex.Message);
            }
        }

        private void BtnClearPicture_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.BackgroundImagePath = "";
            ConfigService.Save();
            ThemeEngine.SetBackgroundPicture("");
        }

        private void BtnAutoAccent_Click(object sender, RoutedEventArgs e)
        {
            string? hex = ThemeEngine.ExtractDominantAccentHex(ConfigService.Current.BackgroundImagePath);
            if (hex == null) return;
            ConfigService.Current.AccentColor = hex;
            ConfigService.Save();
            ThemeEngine.SetTheme(ThemeEngine.CurrentTheme, hex);
        }

        private void ChkSlideshow_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.EnableWallpaperSlideshow = ChkSlideshow.IsChecked == true;
            ConfigService.Save();
        }

        private void BtnPickSlideshowFolder_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select Wallpaper Slideshow Folder"
            };
            if (RunWithModalDialog(() => dlg.ShowDialog()) == System.Windows.Forms.DialogResult.OK)
            {
                ConfigService.Current.SlideshowFolder = dlg.SelectedPath;
                ConfigService.Current.EnableWallpaperSlideshow = true;
                ConfigService.Save();
                _initializing = true;
                ChkSlideshow.IsChecked = true;
                _initializing = false;
                NextWallpaperRequested?.Invoke();
            }
        }

        private void BtnNextWallpaper_Click(object sender, RoutedEventArgs e) => NextWallpaperRequested?.Invoke();

        private void SliderImageBlend_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_initializing) return;
            int val = (int)Math.Round(e.NewValue);
            ConfigService.Current.BackgroundImageBlendPercent = val;
            ScheduleSliderConfigSave();
            ThemeEngine.SetBackgroundPicture(null, val);
        }

        private void SliderTransparency_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_initializing) return;
            int val = (int)Math.Round(e.NewValue);
            ConfigService.Current.TransparencyPercent = val;
            ScheduleSliderConfigSave();
            ThemeEngine.SetTheme(ThemeEngine.CurrentTheme, transparencyPercent: val);
        }

        private int _desktopRequest;
        private bool _serviceBusy;
        private bool _checkingWatchdog;

        private async void ChkWindowsShellIntegration_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            int request = ++_desktopRequest;
            try
            {
                bool enabled = ChkWindowsShellIntegration.IsChecked == true;
                if (enabled)
                {
                    if (_serviceBusy || _checkingWatchdog)
                    {
                        RefreshDesktopReplacementState();
                        return;
                    }
                    _checkingWatchdog = true;
                    ChkStartWithWindows.IsEnabled = false;
                    bool ready;
                    try { ready = await EnsureDesktopWatchdogAsync(request); }
                    finally
                    {
                        _checkingWatchdog = false;
                        if (!App.IsShuttingDown) RefreshServiceStatusUi();
                    }
                    if (request != _desktopRequest || App.IsShuttingDown) return;
                    if (!ready || ChkWindowsShellIntegration.IsChecked != true)
                    {
                        RefreshDesktopReplacementState();
                        return;
                    }
                }

                ConfigService.Current.UseWindowsShellIntegration = enabled;
                ConfigService.Save();
                ApplyWindowsShellIntegrationControlState();

                if (enabled)
                {
                    ShellCompatService.EnsureWindowsShellAvailable();
                    Win32ShellService.SetWindowsTaskbarVisible(false);
                    WindowsShellSurfaceService.Start();
                    WinKeyBlockService.SetEnabled(true);
                }
                else
                {
                    WindowsShellSurfaceService.Stop();
                    Win32ShellService.SetWindowsTaskbarVisible(true);
                    WinKeyBlockService.ApplyFromConfig();
                }
                HotkeyService.RebindAll();
                RefreshServiceStatusUi();
            }
            catch (Exception ex)
            {
                if (request != _desktopRequest || App.IsShuttingDown) return;
                App.RestoreDesktopAfterFailure();
                RefreshDesktopReplacementState();
                AppLog.Write($"Settings: ChkWindowsShellIntegration_Changed failed: {ex}");
                NotificationService.AddToast("Desktop Mode", "Toggle Failed", ex.Message);
            }
        }

        private async System.Threading.Tasks.Task<bool> EnsureDesktopWatchdogAsync(int request)
        {
            SmartDeServiceState state = ServiceManager.GetState();
            if (state == SmartDeServiceState.Running) return true;
            if (state != SmartDeServiceState.NotInstalled && state != SmartDeServiceState.Stopped)
            {
                EmberMessageDialog.Show(this,
                    $"The Smart DE watchdog service is {state} and cannot be verified as running. Desktop mode was not enabled.",
                    "Crash recovery unavailable", MessageBoxButton.OK, MessageBoxImage.Warning, origin: "Settings");
                return false;
            }

            bool install = state == SmartDeServiceState.NotInstalled;
            string operation = install ? "install and start" : "start";
            var answer = EmberMessageDialog.Show(this,
                $"Smart DE needs its watchdog service to restore the Windows taskbar and restart the desktop after a crash. {operation} it now? Administrator approval may be required.",
                "Enable Smart DE desktop", MessageBoxButton.YesNo, MessageBoxImage.Question, origin: "Settings");
            if (answer != MessageBoxResult.Yes) return false;

            if (ServiceManager.IsAdministrator())
            {
                if (install)
                {
                    var installed = await System.Threading.Tasks.Task.Run(() => ServiceManager.Install());
                    if (request != _desktopRequest || App.IsShuttingDown) return false;
                    if (!installed.Ok)
                    {
                        EmberMessageDialog.Show(this, installed.Error, "Watchdog installation failed", MessageBoxButton.OK, MessageBoxImage.Warning, origin: "Settings");
                        return false;
                    }
                }
                var started = await System.Threading.Tasks.Task.Run(() => ServiceManager.Start());
                if (request != _desktopRequest || App.IsShuttingDown) return false;
                if (!started.Ok)
                {
                    EmberMessageDialog.Show(this, started.Error, "Watchdog start failed", MessageBoxButton.OK, MessageBoxImage.Warning, origin: "Settings");
                    return false;
                }
            }
            else if (!await System.Threading.Tasks.Task.Run(() => ServiceManager.RunElevatedMode(install ? "--install-service" : "--start-service")))
            {
                NotificationService.AddToast("Windows Service", "Action cancelled", "Administrator approval was cancelled, so desktop mode was not enabled.");
                return false;
            }

            for (int i = 0; i < 15; i++)
            {
                await System.Threading.Tasks.Task.Delay(1000);
                if (request != _desktopRequest || App.IsShuttingDown) return false;
                state = ServiceManager.GetState();
                if (state == SmartDeServiceState.Running) return true;
            }

            EmberMessageDialog.Show(this,
                "The Smart DE watchdog did not start. Desktop mode was left disabled so the Windows taskbar stays recoverable.",
                "Crash recovery unavailable", MessageBoxButton.OK, MessageBoxImage.Warning, origin: "Settings");
            return false;
        }

        private void ApplyWindowsShellIntegrationControlState()
        {
            bool integrated = ConfigService.Current.UseWindowsShellIntegration;
            ChkBlockWinKey.IsEnabled = !integrated;
            ChkBlockWinKey.ToolTip = integrated
                ? "Solo Windows-key presses open Smart DE Start; Win+key shortcuts still pass through."
                : null;
        }

        public void RefreshDesktopReplacementState()
        {
            bool wasInitializing = _initializing;
            try
            {
                _initializing = true;
                ChkWindowsShellIntegration.IsChecked = ConfigService.Current.UseWindowsShellIntegration;
            }
            finally { _initializing = wasInitializing; }
            ApplyWindowsShellIntegrationControlState();
            RefreshServiceStatusUi();
        }

        private void BtnRestoreWindowsShell_Click(object sender, RoutedEventArgs e)
        {
            if (!ConfigService.Current.UseWindowsShellIntegration) return;
            var answer = EmberMessageDialog.Show(this,
                "Turn off Smart DE desktop mode and restore the Windows desktop, taskbar, and Start menu now?",
                "Restore Windows shell", MessageBoxButton.YesNo, MessageBoxImage.Question, origin: "Settings");
            if (answer != MessageBoxResult.Yes) return;
            ChkWindowsShellIntegration.IsChecked = false;
        }

        private void BtnCopyHealthSummary_Click(object sender, RoutedEventArgs e)
        {
            string summary = BuildHealthSummary();
            if (ClipboardService.CopyToClipboard(summary))
                NotificationService.AddToast("Smart DE Health", "Summary Copied", "The current recovery and settings status is on the clipboard.");
            else
                NotificationService.AddToast("Smart DE Health", "Copy Failed", "The clipboard is in use by another app. Try again.");
        }

        private static string BuildHealthSummary(SmartDeServiceState? knownState = null)
        {
            string uptime = "unknown";
            try
            {
                using var process = Process.GetCurrentProcess();
                TimeSpan duration = DateTime.Now - process.StartTime;
                uptime = duration.TotalDays >= 1
                    ? $"{(int)duration.TotalDays}d {duration:hh\\:mm\\:ss}"
                    : duration.ToString(@"hh\:mm\:ss");
            }
            catch { }

            string configState = ConfigService.LastSaveError != null &&
                ConfigService.LastSaveError.Contains("failed to load", StringComparison.OrdinalIgnoreCase)
                ? ConfigService.LastSaveError
                : ConfigService.IsReadOnlyDueToNewerVersion
                ? "read-only; settings were created by a newer app version"
                : ConfigService.LastSaveError == null
                ? (File.Exists(ConfigService.LastKnownGoodBackupPath) ? "saved; backup available" : "saved; no backup yet")
                : $"save error: {ConfigService.LastSaveError}";
            return $"Smart DE {typeof(SettingsWindow).Assembly.GetName().Version} | Session uptime: {uptime} | Watchdog: {knownState ?? ServiceManager.GetState()} | Settings: {configState} | Last logged startup exception: {StartupCrashLog.GetLatestCrashSummary()}";
        }

        private void ChkReplaceExplorer_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            bool replace = ChkReplaceExplorer.IsChecked == true;
            ConfigService.Current.ReplaceWindowsExplorer = replace;
            ConfigService.Save();
            Win32ShellService.SetAsDefaultFileManager(replace);
            NotificationService.AddToast("Smart DE Files",
                replace ? "Windows Explorer Replaced" : "Windows Explorer Restored",
                replace
                    ? "Folders and drives now open in Smart DE Files."
                    : "Standard Windows Explorer has been restored.");
        }

        private void ChkWslSmartDeChrome_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            // The checkbox is disabled: restyling WSLg windows breaks hit-testing.
            ChkWslSmartDeChrome.IsChecked = false;
        }

        private void LoadConnectorDistros()
        {
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                var distros = WslService.GetDistros()
                    .Where(d => !d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                    .Select(d => d.Name)
                    .ToList();
                Dispatcher.InvokeAsync(() =>
                {
                    string? previous = CmbConnectorDistro.SelectedItem as string;
                    CmbConnectorDistro.Items.Clear();
                    foreach (var d in distros) CmbConnectorDistro.Items.Add(d);
                    if (CmbConnectorDistro.Items.Count > 0)
                    {
                        int keep = previous == null ? -1 : CmbConnectorDistro.Items.IndexOf(previous);
                        CmbConnectorDistro.SelectedIndex = keep >= 0 ? keep : 0;
                        if (_initializing) RefreshConnectorStatus();
                    }
                    else
                    {
                        TxtWslConnectorStatus.Text = "No WSL distros found";
                    }
                });
            });
        }

        private int _connectorCheck;

        private void RefreshConnectorStatus()
        {
            int check = ++_connectorCheck;
            string? distro = CmbConnectorDistro.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(distro))
            {
                TxtWslConnectorStatus.Text = "No distro";
                return;
            }
            TxtWslConnectorStatus.Text = "Checking...";
            TxtWslConnectorStatus.Foreground = ThemeEngine.TextSecondaryBrush;
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                bool ok = WslService.IsConnectorInstalled(distro);
                Dispatcher.InvokeAsync(() =>
                {
                    if (check != _connectorCheck || CmbConnectorDistro.SelectedItem as string != distro) return;
                    TxtWslConnectorStatus.Text = ok ? "Connected (Installed)" : "Not Installed";
                    TxtWslConnectorStatus.Foreground = ok ? ThemeEngine.SuccessBrush : ThemeEngine.WarningBrush;
                });
            });
        }

        private void CmbConnectorDistro_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!_initializing) RefreshConnectorStatus();
        }

        private async void RepairWslShortcuts_Click(object sender, RoutedEventArgs e)
        {
            if (CmbConnectorDistro.SelectedItem is not string distro || string.IsNullOrWhiteSpace(distro))
            {
                NotificationService.AddToast("WSL", "Select a distribution", "Choose the distribution whose shortcuts you want to repair.");
                return;
            }
            if (ServiceManager.IsAdministrator())
            {
                NotificationService.AddToast("WSL", "Standard account required", "Open Smart DE without administrator privileges to repair your shortcuts.");
                return;
            }
            var button = (System.Windows.Controls.Button)sender;
            button.IsEnabled = false;
            try
            {
                var result = await System.Threading.Tasks.Task.Run(() => IconHelper.RepairWslShortcuts(distro));
                NotificationService.AddToast("WSL", $"Shortcut repair for {distro}",
                    $"Updated {result.Updated} · Failed {result.Failed}. " +
                    (result.Updated > 0 ? "Originals saved as .bak files on your desktop." : "No shortcuts were changed."));
            }
            catch (Exception ex) { NotificationService.AddToast("WSL", "Shortcut repair failed", ex.Message); }
            finally { button.IsEnabled = true; }
        }

        private async void BtnInstallWslConnector_Click(object sender, RoutedEventArgs e)
        {
            string? distro = CmbConnectorDistro.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(distro)) return;
            BtnInstallWslConnector.IsEnabled = false;
            TxtWslConnectorStatus.Text = "Installing...";
            try
            {
                var (ok, msg) = await System.Threading.Tasks.Task.Run(() => WslService.InstallConnectorInDistro(distro));
                RefreshConnectorStatus();
                NotificationService.AddToast("WSL Connector", ok ? "Connector Installed" : "Install Failed", msg);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Connector", "Install Failed", ex.Message);
            }
            finally
            {
                BtnInstallWslConnector.IsEnabled = true;
            }
        }

        private async void BtnSyncWslTheme_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string? distro = CmbConnectorDistro.SelectedItem as string;
                await System.Threading.Tasks.Task.Run(() => WslService.SyncThemeToWsl(distro));
                NotificationService.AddToast("WSL Connector", "Theme Synced", $"Synced Smart DE theme to {distro ?? "WSL"}.");
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Connector", "Theme Sync Failed", ex.Message);
            }
        }

        private async void BtnForceWslDefault_Click(object sender, RoutedEventArgs e)
        {
            if (CmbConnectorDistro.SelectedItem is not string distro || string.IsNullOrWhiteSpace(distro))
            {
                NotificationService.AddToast("WSL Connector", "Select a distribution", "Choose a WSL distribution first.");
                return;
            }
            if (EmberMessageDialog.Show(this,
                $"Set Smart DE as the default for all users in {distro}? This changes system environment settings and overwrites .dmrc, .xsession and .xinitrc files.",
                "Change Linux desktop", MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "WSL", isDanger: true) != MessageBoxResult.Yes) return;
            BtnForceWslDefault.IsEnabled = false;
            try
            {
                await System.Threading.Tasks.Task.Run(() =>
                {
                    if (!WslService.IsConnectorInstalled(distro))
                    {
                        var install = WslService.InstallConnectorInDistro(distro);
                        if (!install.Success) throw new InvalidOperationException(install.Message);
                    }
                    if (!WslService.ForceWslDefaultDesktopEnvironment(distro))
                        throw new InvalidOperationException($"Could not change the desktop in {distro}.");
                    WslService.SyncThemeToWsl(distro);
                });
                RefreshConnectorStatus();
                NotificationService.AddToast("WSL Connector", "Default DE Forced", $"Forced Smart DE as the default desktop environment in {distro ?? "WSL"}.");
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Connector", "Force Default Failed", ex.Message);
            }
            finally { BtnForceWslDefault.IsEnabled = true; }
        }

        // ---------------------------------------------------------------
        // Windows-key Start-menu block (19.8.4)
        // ---------------------------------------------------------------

        private void ChkBlockWinKey_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.BlockWinKeyMenu = ChkBlockWinKey.IsChecked == true;
            ConfigService.Save();
            // Live toggle: the low-level hook is installed/removed right
            // away, no restart (WinKeyBlockService).
            WinKeyBlockService.SetEnabled(
                ConfigService.Current.BlockWinKeyMenu || ConfigService.Current.UseWindowsShellIntegration);
        }

        private void ChkStartWithWindows_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            bool enabled = ChkStartWithWindows.IsChecked == true;
            SmartDeServiceState state = ServiceManager.GetState();

            if (!enabled && App.IsDesktopReplacementActive())
            {
                _initializing = true;
                ChkStartWithWindows.IsChecked = true;
                _initializing = false;
                EmberMessageDialog.Show(this,
                    "Turn off Smart DE desktop mode before removing the watchdog that protects it from crashes.",
                    "Desktop mode is active", MessageBoxButton.OK, MessageBoxImage.Information, origin: "Settings");
                return;
            }

            if (!enabled)
            {
                if (state == SmartDeServiceState.NotInstalled &&
                    (ConfigService.Current.StartWithWindows || Win32ShellService.HasLegacyStartWithWindows()))
                {
                    Win32ShellService.ClearLegacyStartWithWindows();
                    ConfigService.Current.StartWithWindows = false;
                    ConfigService.Save();
                    RefreshServiceStatusUi();
                    return;
                }
                var answer = EmberMessageDialog.Show(this,
                    "Stop starting Smart DE with Windows and remove its crash recovery service?",
                    "Disable startup and crash recovery", MessageBoxButton.YesNo, MessageBoxImage.Question, origin: "Settings", isDanger: true);
                if (answer != MessageBoxResult.Yes)
                {
                    _initializing = true;
                    ChkStartWithWindows.IsChecked = true;
                    _initializing = false;
                    return;
                }
                RunServiceAction("--uninstall-service", () => ServiceManager.Uninstall(), "uninstall");
                return;
            }

            if (state == SmartDeServiceState.NotInstalled)
            {
                RunServiceAction("--install-service", () =>
                {
                    var installed = ServiceManager.Install();
                    return installed.Ok ? ServiceManager.Start() : installed;
                }, "install");
            }
            else if (state == SmartDeServiceState.Stopped)
            {
                RunServiceAction("--start-service", () => ServiceManager.Start(), "start");
            }
            else if (state != SmartDeServiceState.Running && state != SmartDeServiceState.StartPending)
            {
                _initializing = true;
                ChkStartWithWindows.IsChecked = false;
                _initializing = false;
                EmberMessageDialog.Show(this,
                    $"The watchdog service is {state}. Startup was not changed.",
                    "Startup unavailable", MessageBoxButton.OK, MessageBoxImage.Warning, origin: "Settings");
            }
        }

        private int _healthRefresh;
        private async Task RefreshHealthDetailsAsync(SmartDeServiceState state)
        {
            int request = ++_healthRefresh;
            try
            {
                var result = await Task.Run(() => (ServiceManager.GetRecentRestartHistory(3), BuildHealthSummary(state)));
                if (request != _healthRefresh || App.IsShuttingDown) return;
                TxtWatchdogDetail.Text = result.Item1;
                TxtHealthSummary.Text = result.Item2;
            }
            catch (Exception ex) { AppLog.Write($"Health details unavailable: {ex.Message}"); }
        }

        private void RefreshServiceStatusUi()
        {
            try
            {
                var state = ServiceManager.GetState();
                TxtServiceStatus.Text = "Service status: " + state switch
                {
                    SmartDeServiceState.NotInstalled => "Not installed",
                    SmartDeServiceState.Stopped => "Installed — Stopped",
                    SmartDeServiceState.StartPending => "Starting…",
                    SmartDeServiceState.StopPending => "Stopping…",
                    SmartDeServiceState.Running => "Installed — Running",
                    SmartDeServiceState.Paused => "Installed — Paused",
                    _ => "Unknown"
                };
                bool desktopMode = App.IsDesktopReplacementActive();
                TxtShellRecoveryStatus.Text = desktopMode
                    ? state == SmartDeServiceState.Running
                        ? "Smart DE desktop is active. The watchdog is running and can restore Windows surfaces after a crash."
                        : "Smart DE desktop mode is active, but watchdog recovery is unavailable. Restore Windows now."
                    : "Windows desktop, taskbar, and Start menu are active.";
                _ = RefreshHealthDetailsAsync(state);
                BtnRestoreWindowsShell.IsEnabled = desktopMode;
                bool legacyStartup = state == SmartDeServiceState.NotInstalled && Win32ShellService.HasLegacyStartWithWindows();
                if (legacyStartup)
                    TxtServiceStatus.Text = "Service status: Legacy startup only (no crash recovery)";
                TxtServiceStatus.Foreground = legacyStartup
                    ? ThemeEngine.WarningBrush
                    : state switch
                    {
                        SmartDeServiceState.Running => ThemeEngine.SuccessBrush,
                        SmartDeServiceState.StartPending or SmartDeServiceState.StopPending or SmartDeServiceState.Paused => ThemeEngine.WarningBrush,
                        SmartDeServiceState.Stopped => ThemeEngine.DangerBrush,
                        _ => ThemeEngine.TextSecondaryBrush
                    };
                bool wasInitializing = _initializing;
                try
                {
                    _initializing = true;
                    ChkStartWithWindows.IsChecked = legacyStartup || state == SmartDeServiceState.Running || state == SmartDeServiceState.StartPending;
                }
                finally { _initializing = wasInitializing; }
                ChkStartWithWindows.IsEnabled = !_serviceBusy && !_checkingWatchdog && !desktopMode &&
                    state is SmartDeServiceState.NotInstalled or SmartDeServiceState.Stopped or SmartDeServiceState.Running;
                ChkStartWithWindows.ToolTip = desktopMode
                    ? "Required for desktop mode crash recovery. Turn off desktop mode before uninstalling the watchdog."
                    : null;
            }
            catch { TxtServiceStatus.Text = "Service status: Unknown"; }
        }

        private async void RunServiceAction(string modeArg, Func<(bool Ok, string Error)> direct, string actionName)
        {
            if (_serviceBusy || _checkingWatchdog) return;
            _serviceBusy = true;
            ChkWindowsShellIntegration.IsEnabled = ChkStartWithWindows.IsEnabled = false;
            try
            {
                if (ServiceManager.IsAdministrator())
                {
                    var (ok, err) = await System.Threading.Tasks.Task.Run(direct);
                    if (App.IsShuttingDown) return;
                    if (!ok)
                    {
                        EmberMessageDialog.Show(this, err, $"Service {actionName} failed", MessageBoxButton.OK, MessageBoxImage.Warning, origin: "Settings");
                        return;
                    }
                }
                else
                {
                    // Not elevated: the action runs in an elevated copy of the exe
                    // (Program.Main handles the mode argument). Approve the UAC prompt.
                    if (!await System.Threading.Tasks.Task.Run(() => ServiceManager.RunElevatedMode(modeArg)))
                    {
                        NotificationService.AddToast("Windows Service", "Action cancelled",
                            "The administrator (UAC) prompt was cancelled, so nothing changed.");
                        RefreshServiceStatusUi();
                        return;
                    }
                    NotificationService.AddToast("Windows Service", "Approve the UAC prompt",
                        $"An elevated copy of Smart DE is performing: {actionName}.");
                }
                // The elevated process may take a moment — poll the status a few times.
                for (int i = 0; i < 8; i++)
                {
                    await System.Threading.Tasks.Task.Delay(1200);
                    if (App.IsShuttingDown) return;
                    RefreshServiceStatusUi();
                    if (ServiceManager.GetState() == (actionName == "uninstall"
                        ? SmartDeServiceState.NotInstalled : SmartDeServiceState.Running)) break;
                }
            }
            catch (Exception ex)
            {
                AppLog.Write($"Settings: RunServiceAction({actionName}) failed: {ex}");
                NotificationService.AddToast("Windows Service", $"{actionName} Failed", ex.Message);
            }
            finally
            {
                _serviceBusy = false;
                if (!App.IsShuttingDown)
                {
                    ChkWindowsShellIntegration.IsEnabled = true;
                    RefreshServiceStatusUi();
                }
            }
        }

        private void ChkShowDesktopIcons_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.ShowDesktopIcons = ChkShowDesktopIcons.IsChecked == true;
            ConfigService.Save();
            DesktopIconsToggled?.Invoke();
        }

        private void ChkShowStoreApps_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.ShowStoreApps = ChkShowStoreApps.IsChecked == true;
            ConfigService.Save();
            // AppDiscoveryService rebuilds its cache when this flag flips, so the
            // Start Menu picks the change up on next open; refresh the desktop now.
            DesktopIconsToggled?.Invoke();
        }

        // 19.9.0 (item E): global fence lock — Settings half of the three
        // lock surfaces (this checkbox, the desktop background menu and
        // every fence's header menu all write the same config flag).
        private void ChkLockFences_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.FencesLocked = ChkLockFences.IsChecked == true;
            ConfigService.Save();
            DesktopIconsToggled?.Invoke();
        }

        // ── 19.9.0 (item D): icon tint ────────────────────────────────
        private static readonly (string Name, string Hex)[] IconTintPresets =
        {
            ("Ember", "#FFAD75"), ("Mint", "#88DDC1"), ("Sky", "#9EC8E1"),
            ("Lavender", "#CAB7F4"), ("Sand", "#E3C980"), ("Coral", "#FF938F")
        };

        private void BuildIconTintSwatches()
        {
            IconTintSwatches.Children.Clear();
            string current = ConfigService.Current.IconTintColor;
            foreach (var (name, hex) in IconTintPresets)
            {
                bool selected = hex.Equals(current, StringComparison.OrdinalIgnoreCase);
                var sw = new Border
                {
                    Width = 30,
                    Height = 30,
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(0, 0, 7, 0),
                    Background = ThemeEngine.BrushFromHex(hex),
                    BorderBrush = selected ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(selected ? 3 : 1),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = name,
                    Tag = hex
                };
                sw.MouseLeftButtonUp += (_, _) =>
                {
                    ConfigService.Current.IconTintColor = hex;
                    ConfigService.Save();
                    IconTintHelper.Invalidate();
                    BuildIconTintSwatches();
                    IconTintChanged?.Invoke();
                };
                IconTintSwatches.Children.Add(sw);
            }
        }

        private void BtnPickIconTint_Click(object sender, RoutedEventArgs e)
        {
            string? hex = PickColorHex(ConfigService.Current.IconTintColor);
            if (hex != null)
            {
                ConfigService.Current.IconTintColor = hex;
                ConfigService.Save();
                IconTintHelper.Invalidate();
                BuildIconTintSwatches();
                IconTintChanged?.Invoke();
            }
        }

        private void SliderIconTintStrength_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_initializing) return;
            int v = (int)Math.Round(e.NewValue);
            LblIconTintStrength.Text = $"Strength: {v}%";
            if (ConfigService.Current.IconTintStrength == v) return;
            ConfigService.Current.IconTintStrength = v;
            ScheduleSliderConfigSave();
            IconTintHelper.Invalidate();
            IconTintChanged?.Invoke();
        }

        private void ChkSnapAssist_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.EnableSnapAssist = ChkSnapAssist.IsChecked == true;
            ConfigService.Save();
        }

        private void ChkTopBarStats_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.ShowTopBarCpu = ChkTopBarCpu.IsChecked == true;
            ConfigService.Current.ShowTopBarRam = ChkTopBarRam.IsChecked == true;
            ConfigService.Current.ShowTopBarNetSpeed = ChkTopBarNetSpeed.IsChecked == true;
            ConfigService.Current.EnableAutoAudioDucking = ChkAutoAudioDuck.IsChecked == true;
            ConfigService.Current.MinimizeOthersOnFocus = ChkMinimizeOthersOnFocus.IsChecked == true;
            ConfigService.Current.CompactTopBar = ChkCompactTopBar.IsChecked == true;
            ConfigService.Save();
            foreach (Window w in Application.Current.Windows)
                if (w is TopBarWindow tb) tb.ApplyCompactMode();
        }

        private void CmbWallpaperMonitor_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing || CmbWallpaperMonitor.SelectedIndex < 0) return;
            ConfigService.Current.WallpaperMonitorIndex = CmbWallpaperMonitor.SelectedIndex;
            ConfigService.Save();
            DesktopWallpaperChanged?.Invoke();
        }

        private void BtnAddSched_Click(object sender, RoutedEventArgs e)
        {
            string tm = TxtSchedTime.Text.Trim();
            string cmd = TxtSchedCmd.Text.Trim();
            if (string.IsNullOrEmpty(tm) || string.IsNullOrEmpty(cmd)) return;
            string normalized = ConfigService.NormalizeScheduledTime(tm);
            if (!TimeOnly.TryParseExact(tm, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _) &&
                !TimeOnly.TryParseExact(tm, "H:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            {
                NotificationService.AddToast("Scheduled Tasks", "Invalid Time", "Use 24-hour time like 09:00.");
                return;
            }
            tm = normalized;
            if (ConfigService.Current.ScheduledTasks.Count >= 32)
            {
                NotificationService.AddToast("Scheduled Tasks", "Task Limit Reached", "Remove a scheduled task before adding another.");
                return;
            }
            ConfigService.Current.ScheduledTasks.Add(new Models.ScheduledTaskItem { TimeHHmm = tm, Command = cmd });
            ConfigService.Save();
            TxtSchedCmd.Text = "";
            RenderScheduledTasks();
            RenderTextSnippets();
        }

        private void RenderScheduledTasks()
        {
            SchedListPanel.Children.Clear();
            var tasks = ConfigService.Current.ScheduledTasks.ToList();
            if (tasks.Count == 0)
            {
                SchedListPanel.Children.Add(EmptyStateCard.Create(
                    "No scheduled tasks",
                    "Add a time and command above to automate daily tasks.",
                    "⏱",
                    new Thickness(0, 4, 0, 4)));
                return;
            }
            foreach (var t in tasks)
            {
                var captured = t;
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = captured.RequiresApproval ? $"Paused import · {captured.TimeHHmm}  →  {captured.Command}" : $"{captured.TimeHHmm}  →  {captured.Command}", FontSize = 14.375, Foreground = captured.RequiresApproval ? ThemeEngine.WarningBrush : ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                if (captured.RequiresApproval)
                {
                    var approve = new Button { Content = EmptyStateCard.MakeIconText("Review", "fm-preview.png", 11, 4), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(3, 0, 3, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.AccentBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                    approve.Click += (_, _) =>
                    {
                        string commandPreview = captured.Command.Length > 1800 ? captured.Command[..1800] + "…" : captured.Command;
                        var answer = EmberMessageDialog.Show(this,
                            $"This imported PowerShell command will run as your Windows user every day at {captured.TimeHHmm}. Only allow commands you trust.\n\n{commandPreview}\n\nEnable this scheduled command?",
                            "Review Imported Scheduled Command", MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "Scripts & hotkeys");
                        if (answer != MessageBoxResult.Yes) return;
                        captured.RequiresApproval = false;
                        ConfigService.Save();
                        RenderScheduledTasks();
                    };
                    Grid.SetColumn(approve, 1);
                    row.Children.Add(approve);
                }
                var del = new Button { Content = EmptyStateCard.MakeIcon("fm-trash.png", 11), Padding = new Thickness(6, 3, 6, 3), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ToolTip = "Delete task" };
                del.Click += (_, _) => { ConfigService.Current.ScheduledTasks.Remove(captured); ConfigService.Save(); RenderScheduledTasks(); };
                Grid.SetColumn(del, 2);
                row.Children.Add(del);
                SchedListPanel.Children.Add(row);
            }
        }

        private void BtnAddSnip_Click(object sender, RoutedEventArgs e)
        {
            string alias = TxtSnipAlias.Text.Trim();
            string body = TxtSnipBody.Text.Trim();
            if (string.IsNullOrEmpty(alias) || string.IsNullOrEmpty(body)) return;
            if (!alias.StartsWith(";")) alias = ";" + alias;
            ConfigService.Current.TextSnippets[alias] = body;
            ConfigService.Save();
            TxtSnipBody.Text = "";
            RenderTextSnippets();
        }

        private void RenderTextSnippets()
        {
            SnipListPanel.Children.Clear();
            foreach (var kv in ConfigService.Current.TextSnippets.ToList())
            {
                string keyCopy = kv.Key;
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = $"{kv.Key}  →  {kv.Value}", FontSize = 14.375, Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                var del = new Button { Content = EmptyStateCard.MakeIcon("fm-trash.png", 11), Padding = new Thickness(6, 3, 6, 3), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ToolTip = "Delete snippet" };
                del.Click += (_, _) => { ConfigService.Current.TextSnippets.Remove(keyCopy); ConfigService.Save(); RenderTextSnippets(); };
                Grid.SetColumn(del, 1);
                row.Children.Add(del);
                SnipListPanel.Children.Add(row);
            }
        }

        private void ChkWindowAnimations_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.EnableWindowAnimations = ChkWindowAnimations.IsChecked == true;
            ConfigService.Save();
            MotionSettings.NotifyChanged();
        }

        private void InitGpuPreferenceUi()
        {
            if (CmbGpuPreference.Items.Count == 0)
            {
                CmbGpuPreference.Items.Add("Auto (Windows Default)");
                CmbGpuPreference.Items.Add("High Performance (Dedicated GPU)");
                CmbGpuPreference.Items.Add("Power Saving (Integrated GPU)");
            }
            CmbGpuPreference.SelectedIndex = ConfigService.Current.GpuAdapterPreference switch
            {
                "HighPerformance" => 1,
                "PowerSaving" => 2,
                _ => 0
            };
            UpdateGpuStatusUi();
        }

        private void UpdateGpuStatusUi()
        {
            bool hw = ConfigService.Current.EnableGpuAcceleration;
            ChkGpuSurfaceCaching.IsEnabled = hw;
            ChkHighRefreshRateUi.IsEnabled = hw;
            TxtGpuStatus.Text = GpuAccelerationService.GetStatusSummary();
            GpuStatusBanner.BorderBrush = GpuAccelerationService.IsCurrentlyHardwareAccelerated ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
            TxtGpuStatus.Foreground = GpuAccelerationService.IsCurrentlyHardwareAccelerated ? ThemeEngine.AccentBrush : ThemeEngine.TextSecondaryBrush;
        }

        private void ChkGpuSetting_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.EnableGpuAcceleration = ChkGpuAcceleration.IsChecked == true;
            ConfigService.Current.EnableGpuSurfaceCaching = ChkGpuSurfaceCaching.IsChecked == true;
            ConfigService.Current.EnableHighRefreshRateUi = ChkHighRefreshRateUi.IsChecked == true;
            ConfigService.Current.EnableWslGpuAcceleration = ChkWslGpuAcceleration.IsChecked == true;
            ConfigService.Save();
            GpuAccelerationService.ApplySettingsLive();
            UpdateGpuStatusUi();
            NotificationService.AddToast("Graphics & GPU", "GPU Settings Applied", GpuAccelerationService.GetStatusSummary());
        }

        private void CmbGpuPreference_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            string pref = CmbGpuPreference.SelectedIndex switch
            {
                1 => "HighPerformance",
                2 => "PowerSaving",
                _ => "Auto"
            };
            ConfigService.Current.GpuAdapterPreference = pref;
            ConfigService.Save();
            GpuAccelerationService.ApplySettingsLive();
            UpdateGpuStatusUi();
            NotificationService.AddToast("Graphics & GPU", "GPU Adapter Preference Saved",
                $"Set Windows DirectX GPU preference to {CmbGpuPreference.SelectedItem}. Restart Smart DE to switch active Direct3D adapter.");
        }

        private void ChkHotCorners_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.EnableHotCorners = ChkHotCorners.IsChecked == true;
            ConfigService.Save();
        }

        private void CmbHotCorner_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            if (CmbCornerTL.SelectedItem is string tl) ConfigService.Current.HotCornerTopLeft = tl;
            if (CmbCornerTR.SelectedItem is string tr) ConfigService.Current.HotCornerTopRight = tr;
            if (CmbCornerBL.SelectedItem is string bl) ConfigService.Current.HotCornerBottomLeft = bl;
            if (CmbCornerBR.SelectedItem is string br) ConfigService.Current.HotCornerBottomRight = br;
            ConfigService.Save();
        }

        private void BtnViewLog_Click(object sender, RoutedEventArgs e)
        {
            var viewer = new LogViewerWindow();
            UiAnimationHelper.AnimatePopIn(viewer, 130);
            viewer.Show();
            viewer.Activate();
        }

        private void BtnExportDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            var consent = EmberMessageDialog.Show(this,
                "The ZIP includes Smart DE app and watchdog logs plus basic version, Windows, shell, and display status. Logs can contain local file paths and app names. Settings and credentials are not included. Continue?",
                "Export Smart DE diagnostics", MessageBoxButton.YesNo, MessageBoxImage.Information, origin: "Settings");
            if (consent != MessageBoxResult.Yes) return;

            var dialog = new SaveFileDialog
            {
                Title = "Save Smart DE diagnostics",
                FileName = $"SmartDE-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                DefaultExt = ".zip",
                Filter = "ZIP archive (*.zip)|*.zip"
            };
            if (RunWithModalDialog(() => dialog.ShowDialog(this)) != true) return;

            try
            {
                if (File.Exists(dialog.FileName))
                    File.Delete(dialog.FileName);
                using var archive = ZipFile.Open(dialog.FileName, ZipArchiveMode.Create);
                string appLogPath = Path.Combine(UserDataPaths.RoamingAppData, "GrouvyaDesktop", "app.log");
                var logWarnings = new List<string>();
                try { AddDiagnosticFile(archive, appLogPath, "app.log"); }
                catch (Exception ex) { logWarnings.Add($"Could not include app.log: {ex.Message}"); }
                try { AddDiagnosticFile(archive, ServiceManager.ServiceLogPath, "service.log"); }
                catch (Exception ex) { logWarnings.Add($"Could not include service.log: {ex.Message}"); }
                var info = archive.CreateEntry("diagnostics.txt");
                using (var writer = new StreamWriter(info.Open()))
                {
                    writer.WriteLine($"Smart DE version: {typeof(SettingsWindow).Assembly.GetName().Version}");
                    writer.WriteLine($"Windows: {RuntimeInformation.OSDescription}");
                    writer.WriteLine($"Process architecture: {RuntimeInformation.ProcessArchitecture}");
                    writer.WriteLine($"Collected UTC: {DateTime.UtcNow:O}");
                    writer.WriteLine($"Desktop integration active: {App.IsDesktopReplacementActive()}");
                    writer.WriteLine($"Watchdog state: {ServiceManager.GetState()}");
                    writer.WriteLine($"Windows high contrast: {ThemeEngine.IsSystemHighContrast}");
                    writer.WriteLine($"Display count: {System.Windows.Forms.Screen.AllScreens.Length}");
                    writer.WriteLine($"Health summary: {BuildHealthSummary()}");
                    writer.WriteLine($"Settings schema version: {ConfigService.Current.ConfigSchemaVersion}");
                    writer.WriteLine($"Last-known-good settings backup: {File.Exists(ConfigService.LastKnownGoodBackupPath)}");
                    writer.WriteLine($"Recent watchdog recovery: {ServiceManager.GetRecentRestartHistory()}");
                    foreach (string warning in logWarnings) writer.WriteLine(warning);
                }
                EmberMessageDialog.Show(this, "Diagnostics were exported. Review the ZIP before sharing it.",
                    "Diagnostics exported", MessageBoxButton.OK, MessageBoxImage.Information, origin: "Settings");
            }
            catch (Exception ex)
            {
                EmberMessageDialog.Show(this, ex.Message, "Diagnostics export failed", MessageBoxButton.OK, MessageBoxImage.Warning, origin: "Settings");
                AppLog.Write($"Diagnostics export failed: {ex}");
            }
        }

        private static void AddDiagnosticFile(ZipArchive archive, string sourcePath, string entryName)
        {
            if (!File.Exists(sourcePath)) return;
            using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var destination = archive.CreateEntry(entryName, CompressionLevel.Optimal).Open();
            source.CopyTo(destination);
        }

        private void BtnResetDesktopLayout_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.DesktopIconPositions.Clear();
            ConfigService.Current.WorkspaceIconPositions.Clear();
            ConfigService.Save();
            DesktopIconsToggled?.Invoke();
            NotificationService.AddToast("Desktop", "Positions Reset", "Desktop icon positions have been reset.");
        }

        private void ChkAutoGameMode_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.AutoGameModeOnFullscreen = ChkAutoGameMode.IsChecked == true;
            ConfigService.Save();
        }

        private void ChkStyleWindows_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            WindowStylingService.SetEnabled(ChkStyleWindows.IsChecked == true);
        }

        private void InitWindowLayoutStyleUi()
        {
            _initializing = true;
            foreach (var s in new[] { "Floating (Themed)", "Master-Stack", "2-Column Split", "Grid Layout", "Centered Cascade" })
                CmbWindowLayoutStyle.Items.Add(s);
            CmbWindowLayoutStyle.SelectedItem = ConfigService.Current.WindowLayoutStyle;
            if (CmbWindowLayoutStyle.SelectedIndex < 0) CmbWindowLayoutStyle.SelectedIndex = 0;

            foreach (var b in new[] { "Auto (By Theme)", "Acrylic Glass", "Mica", "Tabbed Mica", "Solid Theme" })
                CmbWindowBackdrop.Items.Add(b);
            CmbWindowBackdrop.SelectedItem = ConfigService.Current.WindowBackdropStyle;
            if (CmbWindowBackdrop.SelectedIndex < 0) CmbWindowBackdrop.SelectedIndex = 0;
            _initializing = false;
        }

        private void CmbWindowLayoutStyle_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing || CmbWindowLayoutStyle.SelectedItem is not string style) return;
            AutoTilingService.ApplyLayoutStyle(style);
        }

        private void CmbWindowBackdrop_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing || CmbWindowBackdrop.SelectedItem is not string backdrop) return;
            ConfigService.Current.WindowBackdropStyle = backdrop;
            ConfigService.Save();
            WindowStylingService.ApplyToAllWindows(force: true);
        }

        private class ThemePackDto
        {
            public string ThemeName { get; set; } = "Dark";
            public string AccentColor { get; set; } = "#FFAD75";
            public int TransparencyPercent { get; set; } = 15;
            public bool UseCustomColors { get; set; }
            public string CustomBgHex { get; set; } = "#191B1E";
            public string CustomSurfaceHex { get; set; } = "#25282B";
            public string CustomTextHex { get; set; } = "#FAF7EF";
            public string CustomBorderHex { get; set; } = "#373B3F";
            public string BackgroundImagePath { get; set; } = "";
            public int BackgroundImageBlendPercent { get; set; } = 35;
        }

        private void BtnExportTheme_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Title = "Export GrouvyaDesktop Theme Pack",
                Filter = "Grouvya Theme (*.grouvyatheme)|*.grouvyatheme",
                FileName = $"{ConfigService.Current.ThemeName}.grouvyatheme"
            };
            if (RunWithModalDialog(() => dlg.ShowDialog(this)) == true)
            {
                try
                {
                    var dto = new ThemePackDto
                    {
                        ThemeName = ConfigService.Current.ThemeName,
                        AccentColor = ConfigService.Current.AccentColor,
                        TransparencyPercent = ConfigService.Current.TransparencyPercent,
                        UseCustomColors = ConfigService.Current.UseCustomColors,
                        CustomBgHex = ConfigService.Current.CustomBgHex,
                        CustomSurfaceHex = ConfigService.Current.CustomSurfaceHex,
                        CustomTextHex = ConfigService.Current.CustomTextHex,
                        CustomBorderHex = ConfigService.Current.CustomBorderHex,
                        BackgroundImagePath = ConfigService.Current.BackgroundImagePath,
                        BackgroundImageBlendPercent = ConfigService.Current.BackgroundImageBlendPercent
                    };
                    File.WriteAllText(dlg.FileName, System.Text.Json.JsonSerializer.Serialize(dto, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                    NotificationService.AddToast("Theme Pack", "Exported", Path.GetFileName(dlg.FileName));
                }
                catch (Exception ex)
                {
                    EmberMessageDialog.Show(this, ex.Message, "Theme Export Failed", MessageBoxButton.OK, MessageBoxImage.Warning, origin: "Themes & Colors");
                }
            }
        }

        private void BtnImportTheme_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Import GrouvyaDesktop Theme Pack",
                Filter = "Grouvya Theme (*.grouvyatheme;*.json)|*.grouvyatheme;*.json"
            };
            if (RunWithModalDialog(() => dlg.ShowDialog(this)) == true)
            {
                var cfg = ConfigService.Current;
                string prevTheme = cfg.ThemeName, prevAccent = cfg.AccentColor;
                int prevTransparency = cfg.TransparencyPercent;
                bool prevCustom = cfg.UseCustomColors;
                string prevBg = cfg.CustomBgHex, prevSurface = cfg.CustomSurfaceHex, prevText = cfg.CustomTextHex, prevBorder = cfg.CustomBorderHex;
                string prevImage = cfg.BackgroundImagePath;
                int prevBlend = cfg.BackgroundImageBlendPercent;
                void RestorePreviousTheme()
                {
                    cfg.ThemeName = prevTheme;
                    cfg.AccentColor = prevAccent;
                    cfg.TransparencyPercent = prevTransparency;
                    cfg.UseCustomColors = prevCustom;
                    cfg.CustomBgHex = prevBg;
                    cfg.CustomSurfaceHex = prevSurface;
                    cfg.CustomTextHex = prevText;
                    cfg.CustomBorderHex = prevBorder;
                    cfg.BackgroundImagePath = prevImage;
                    cfg.BackgroundImageBlendPercent = prevBlend;
                    try { ConfigService.Save(); } catch { }
                    try
                    {
                        ThemeEngine.SetTheme(prevTheme, prevAccent, prevTransparency);
                        ThemeEngine.SetCustomColors(prevCustom, prevBg, prevSurface, prevText, prevBorder);
                        ThemeEngine.SetBackgroundPicture(prevImage, prevBlend);
                    }
                    catch { }
                }
                try
                {
                    var dto = System.Text.Json.JsonSerializer.Deserialize<ThemePackDto>(File.ReadAllText(dlg.FileName));
                    if (dto == null || string.IsNullOrWhiteSpace(dto.ThemeName))
                    {
                        NotificationService.AddToast("Theme", "Theme import failed", "The file did not contain a theme.");
                        return;
                    }
                    cfg.ThemeName = dto.ThemeName;
                    cfg.AccentColor = dto.AccentColor;
                    cfg.TransparencyPercent = dto.TransparencyPercent;
                    cfg.UseCustomColors = dto.UseCustomColors;
                    cfg.CustomBgHex = dto.CustomBgHex;
                    cfg.CustomSurfaceHex = dto.CustomSurfaceHex;
                    cfg.CustomTextHex = dto.CustomTextHex;
                    cfg.CustomBorderHex = dto.CustomBorderHex;
                    cfg.BackgroundImagePath = dto.BackgroundImagePath;
                    cfg.BackgroundImageBlendPercent = dto.BackgroundImageBlendPercent;
                    ConfigService.Save();
                    if (ConfigService.LastSaveError != null)
                    {
                        RestorePreviousTheme();
                        NotificationService.AddToast("Theme", "Theme import failed", ConfigService.LastSaveError);
                        return;
                    }

                    ThemeEngine.SetTheme(dto.ThemeName, dto.AccentColor, dto.TransparencyPercent);
                    ThemeEngine.SetCustomColors(dto.UseCustomColors, dto.CustomBgHex, dto.CustomSurfaceHex, dto.CustomTextHex, dto.CustomBorderHex);
                    ThemeEngine.SetBackgroundPicture(dto.BackgroundImagePath, dto.BackgroundImageBlendPercent);
                    SyncControlsFromConfig();
                }
                catch (Exception ex)
                {
                    RestorePreviousTheme();
                    NotificationService.AddToast("Theme", "Theme import failed", ex.Message);
                }
            }
        }

        private void ChkDockPrefs_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.AutoHideDock = ChkAutoHideDock.IsChecked == true;
            ConfigService.Save();
            foreach (Window w in Application.Current.Windows)
            {
                if (w is DockWindow dw) dw.ApplyDockPreferences();
                else if (w is SecondaryDockWindow sd) sd.ApplyDockPreferences();
            }
        }

        private void CmbDockSize_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing || CmbDockSize.SelectedIndex < 0) return;
            ConfigService.Current.DockIconSize = CmbDockSize.SelectedIndex == 0 ? 40 : (CmbDockSize.SelectedIndex == 2 ? 60 : 50);
            ConfigService.Save();
            foreach (Window w in Application.Current.Windows)
            {
                if (w is DockWindow dw) dw.ApplyDockPreferences();
                else if (w is SecondaryDockWindow sd) sd.ApplyDockPreferences();
            }
        }

        private void ChkDesktopWidgets_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.ShowDesktopWidgets = ChkDesktopWidgets.IsChecked == true;
            ConfigService.Save();
            DesktopWidgetsToggled?.Invoke();
        }

        private void ChkSmartDesktopStacks_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.UseSmartDesktopCategories = ChkSmartDesktopStacks.IsChecked == true;
            ConfigService.Save();
            DesktopIconsToggled?.Invoke();
        }

        private void ChkDesktopDrives_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.ShowConnectedDrivesOnDesktop = ChkDesktopConnectedDrives.IsChecked == true;
            ConfigService.Current.ShowNetworkDrivesOnDesktop = ChkDesktopNetworkDrives.IsChecked == true;
            ConfigService.Current.ShowNetworkSharesOnDesktop = ChkDesktopNetworkShares.IsChecked == true;
            ConfigService.Save();
            DesktopIconsToggled?.Invoke();
        }

        private List<Models.TrayAppItem> _trayItems = new();
        private int _trayScan;

        private async void BuildTraySettingsList()
        {
            int scan = ++_trayScan;
            BtnTrayShowAll.IsEnabled = BtnTrayHideAll.IsEnabled = BtnTrayRefresh.IsEnabled = false;
            try
            {
                var items = await System.Threading.Tasks.Task.Run(TrayIconService.GetActiveTrayIcons);
                if (scan != _trayScan || !TabTray.IsVisible || App.IsShuttingDown) return;
                _trayItems = items;
                RenderTraySettingsList();
            }
            catch (Exception ex) { AppLog.Write($"Settings tray scan failed: {ex.Message}"); }
            finally
            {
                if (scan == _trayScan)
                {
                    BtnTrayRefresh.IsEnabled = BtnTrayShowAll.IsEnabled = true;
                    BtnTrayHideAll.IsEnabled = _trayItems.Count > 0;
                }
            }
        }

        private void RenderTraySettingsList()
        {
            TraySettingsPanel.Children.Clear();
            var items = _trayItems;
            if (items.Count == 0)
            {
                TraySettingsPanel.Children.Add(new TextBlock
                {
                    Text = "No active tray icons detected.",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    FontSize = 14.375,
                    Margin = new Thickness(4)
                });
                return;
            }

            var hidden = new HashSet<string>(ConfigService.Current.HiddenTrayIcons, StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
            {
                bool isShown = !hidden.Contains(item.ExecutablePath);
                var row = new Grid { Margin = new Thickness(2, 3, 2, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                if (item.Icon != null)
                {
                    var img = new Image { Source = item.Icon, Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    Grid.SetColumn(img, 0);
                    row.Children.Add(img);
                }

                var lbl = new TextBlock
                {
                    Text = item.Tooltip.Replace("\r", " ").Replace("\n", " — "),
                    Foreground = ThemeEngine.TextBrush,
                    FontSize = 15,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(lbl, 1);
                row.Children.Add(lbl);

                var chk = new CheckBox
                {
                    IsChecked = isShown,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                string exe = item.ExecutablePath;
                chk.Checked += (_, _) => SetTrayIconVisibility(exe, show: true);
                chk.Unchecked += (_, _) => SetTrayIconVisibility(exe, show: false);
                Grid.SetColumn(chk, 2);
                row.Children.Add(chk);

                TraySettingsPanel.Children.Add(row);
            }
        }

        private void SetTrayIconVisibility(string exe, bool show)
        {
            ConfigService.Current.HiddenTrayIcons.RemoveAll(p => p.Equals(exe, StringComparison.OrdinalIgnoreCase));
            if (show)
            {
                if (!ConfigService.Current.TrayIconOrder.Any(p => p.Equals(exe, StringComparison.OrdinalIgnoreCase)))
                    ConfigService.Current.TrayIconOrder.Add(exe);
            }
            else
            {
                ConfigService.Current.HiddenTrayIcons.Add(exe);
            }
            ConfigService.Save();
            TraySettingsChanged?.Invoke();
        }

        private void BtnTrayShowAll_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.HiddenTrayIcons.Clear();
            foreach (var item in _trayItems)
            {
                if (!ConfigService.Current.TrayIconOrder.Any(p => p.Equals(item.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                    ConfigService.Current.TrayIconOrder.Add(item.ExecutablePath);
            }
            ConfigService.Save();
            RenderTraySettingsList();
            TraySettingsChanged?.Invoke();
        }

        private void BtnTrayHideAll_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.HiddenTrayIcons = ConfigService.Current.HiddenTrayIcons
                .Concat(_trayItems.Select(i => i.ExecutablePath))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            ConfigService.Save();
            RenderTraySettingsList();
            TraySettingsChanged?.Invoke();
        }

        private void BtnTrayRefresh_Click(object sender, RoutedEventArgs e) => BuildTraySettingsList();

        private void InitSnapRulesUi()
        {
            foreach (var z in new[] { "Left", "Right", "Maximize", "TopLeft", "TopRight", "OneThirdLeft", "TwoThirdsRight" })
                CmbSnapZone.Items.Add(z);
            CmbSnapZone.SelectedIndex = 0;
            RenderSnapRules();
        }

        private void RenderSnapRules()
        {
            SnapRulesPanel.Children.Clear();
            foreach (var r in ConfigService.Current.AppSnapRules.ToList())
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var lbl = new TextBlock
                {
                    Text = $"{r.ProcessName}  →  {r.SnapZone}",
                    Foreground = ThemeEngine.TextBrush,
                    FontSize = 15,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(lbl, 0);

                var ruleRef = r;
                var delBtn = new Button
                {
                    Content = "Remove",
                    Padding = new Thickness(8, 3, 8, 3),
                    Background = ThemeEngine.SurfaceBrush,
                    Foreground = ThemeEngine.DangerBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                delBtn.Click += (_, _) =>
                {
                    ConfigService.Current.AppSnapRules.Remove(ruleRef);
                    ConfigService.Save();
                    RenderSnapRules();
                };
                Grid.SetColumn(delBtn, 1);
                row.Children.Add(lbl);
                row.Children.Add(delBtn);
                SnapRulesPanel.Children.Add(row);
            }
        }

        private void BtnAddSnapRule_Click(object sender, RoutedEventArgs e)
        {
            string proc = TxtSnapProc.Text.Trim();
            if (string.IsNullOrEmpty(proc) || CmbSnapZone.SelectedItem is not string zone) return;
            TxtSnapProc.Text = "";
            ConfigService.Current.AppSnapRules.Add(new Models.AppSnapRule { ProcessName = proc, SnapZone = zone });
            ConfigService.Save();
            RenderSnapRules();
        }

        private void InitWindowRulesAndScriptsUi()
        {
            CmbScriptShell.Items.Add("PowerShell");
            CmbScriptShell.Items.Add("CMD");
            CmbScriptShell.Items.Add("WSL");
            CmbScriptShell.SelectedIndex = 0;

            var hk = ConfigService.Current.Hotkeys;
            TxtHkSearch.Text = hk.StartSearch;
            TxtHkTerm.Text = hk.Terminal;
            TxtHkQuick.Text = hk.QuickSettings;
            TxtHkSwitch.Text = hk.WindowSwitcher;
            TxtHkClip.Text = hk.Clipboard;
            TxtHkColor.Text = hk.ColorPicker;
            TxtHkTop.Text = hk.AlwaysOnTop;
            TxtHkRun.Text = hk.RunDialog;

            RenderWindowRules();
            RenderQuickScripts();
        }

        private void RenderWindowRules()
        {
            WindowRulesPanel.Children.Clear();
            foreach (var r in ConfigService.Current.WindowRules.ToList())
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                string desc = $"{r.ProcessName}  •  WS:{(r.TargetWorkspace > 0 ? r.TargetWorkspace.ToString() : "Auto")}  •  {r.OpacityPercent}%{(r.AlwaysOnTop ? "  •  TopMost" : "")}";
                var lbl = new TextBlock
                {
                    Text = desc,
                    Foreground = ThemeEngine.TextBrush,
                    FontSize = 15,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(lbl, 0);

                var ruleRef = r;
                var delBtn = new Button
                {
                    Content = "Remove",
                    Padding = new Thickness(8, 3, 8, 3),
                    Background = ThemeEngine.SurfaceBrush,
                    Foreground = ThemeEngine.DangerBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                delBtn.Click += (_, _) =>
                {
                    ConfigService.Current.WindowRules.Remove(ruleRef);
                    ConfigService.Save();
                    RenderWindowRules();
                };
                Grid.SetColumn(delBtn, 1);
                row.Children.Add(lbl);
                row.Children.Add(delBtn);
                WindowRulesPanel.Children.Add(row);
            }
        }

        private void BtnAddWindowRule_Click(object sender, RoutedEventArgs e)
        {
            string proc = WindowRulesService.NormalizeProcess(TxtRuleProc.Text);
            if (string.IsNullOrEmpty(proc)) return;
            int.TryParse(TxtRuleWs.Text.Trim(), out int ws);
            if (!int.TryParse(TxtRuleOpacity.Text.Trim(), out int op)) op = 100;
            op = Math.Clamp(op, 25, 100);

            ConfigService.Current.WindowRules.Add(new Models.WindowRule
            {
                ProcessName = proc,
                TargetWorkspace = Math.Max(0, ws),
                OpacityPercent = op,
                AlwaysOnTop = ChkRuleTop.IsChecked == true
            });
            ConfigService.Save();
            TxtRuleProc.Text = "";
            RenderWindowRules();
        }

        private void RenderQuickScripts()
        {
            QuickScriptsPanel.Children.Clear();
            foreach (var s in ConfigService.Current.QuickScripts.ToList())
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var lbl = new TextBlock
                {
                    Text = $">{s.Name}  [{s.Shell}]  {s.Command}",
                    Foreground = ThemeEngine.TextBrush,
                    FontSize = 15,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(lbl, 0);

                var scriptRef = s;
                var runBtn = new Button
                {
                    Content = "Run",
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(6, 0, 4, 0),
                    Background = ThemeEngine.SurfaceBrush,
                    Foreground = ThemeEngine.AccentBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                runBtn.Click += (_, _) => SearchActionService.RunQuickScript(scriptRef.Shell, scriptRef.Command);
                Grid.SetColumn(runBtn, 1);

                var delBtn = new Button
                {
                    Content = "Remove",
                    Padding = new Thickness(8, 3, 8, 3),
                    Background = ThemeEngine.SurfaceBrush,
                    Foreground = ThemeEngine.DangerBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                delBtn.Click += (_, _) =>
                {
                    ConfigService.Current.QuickScripts.Remove(scriptRef);
                    ConfigService.Save();
                    RenderQuickScripts();
                };
                Grid.SetColumn(delBtn, 2);

                row.Children.Add(lbl);
                row.Children.Add(runBtn);
                row.Children.Add(delBtn);
                QuickScriptsPanel.Children.Add(row);
            }
        }

        private void BtnAddScript_Click(object sender, RoutedEventArgs e)
        {
            string name = TxtScriptName.Text.Trim();
            string cmd = TxtScriptCmd.Text.Trim();
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(cmd)) return;

            ConfigService.Current.QuickScripts.Add(new Models.QuickScriptItem
            {
                Name = name,
                Shell = CmbScriptShell.SelectedItem?.ToString() ?? "PowerShell",
                Command = cmd
            });
            ConfigService.Save();
            TxtScriptName.Text = "";
            TxtScriptCmd.Text = "";
            RenderQuickScripts();
        }

        private TextBox[] HotkeyBoxes => new[] { TxtHkSearch, TxtHkTerm, TxtHkQuick, TxtHkSwitch, TxtHkClip, TxtHkColor, TxtHkTop, TxtHkRun };

        private void HotkeyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey
                : e.Key == System.Windows.Input.Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
            var held = System.Windows.Input.Keyboard.Modifiers;
            // Plain Tab and Escape keep their usual navigation role.
            if ((key == System.Windows.Input.Key.Tab && (held & ~System.Windows.Input.ModifierKeys.Shift) == 0) ||
                (key == System.Windows.Input.Key.Escape && held == 0))
                return;
            e.Handled = true;
            if (sender is not TextBox tb) return;
            if (held == 0 && key is System.Windows.Input.Key.Back or System.Windows.Input.Key.Delete)
            {
                tb.Text = HotkeyService.DisabledBinding;
                return;
            }
            if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl
                or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt
                or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
                or System.Windows.Input.Key.LWin or System.Windows.Input.Key.RWin)
                return;

            var mods = System.Windows.Input.Keyboard.Modifiers;
            var parts = new List<string>();
            if (mods.HasFlag(System.Windows.Input.ModifierKeys.Control)) parts.Add("Ctrl");
            if (mods.HasFlag(System.Windows.Input.ModifierKeys.Alt)) parts.Add("Alt");
            if (mods.HasFlag(System.Windows.Input.ModifierKeys.Shift)) parts.Add("Shift");
            if (mods.HasFlag(System.Windows.Input.ModifierKeys.Windows)) parts.Add("Win");
            if (parts.Count == 0) return;

            string keyName = key == System.Windows.Input.Key.Oem3 ? "`"
                : key is >= System.Windows.Input.Key.D0 and <= System.Windows.Input.Key.D9 ? ((int)(key - System.Windows.Input.Key.D0)).ToString()
                : key.ToString();
            parts.Add(keyName);
            string combo = string.Join("+", parts);
            if (HotkeyService.Validate(combo) is string problem)
            {
                if (!e.IsRepeat) NotificationService.AddToast("Hotkeys", "Shortcut not accepted", problem);
                return;
            }
            tb.Text = combo;
        }

        private static void ReportHotkeyResult(string title, string success)
        {
            var failed = HotkeyService.FailedBindings;
            if (failed.Count == 0) NotificationService.AddToast("Hotkeys", title, success);
            else NotificationService.AddToast("Hotkeys", "Some shortcuts are unavailable",
                $"Windows or another app is already using {string.Join(", ", failed)}. Choose a different combination.");
        }

        private void BtnApplyHotkeys_Click(object sender, RoutedEventArgs e)
        {
            var hk = ConfigService.Current.Hotkeys;
            var seen = new HashSet<(uint, uint)>();
            HotkeyService.ParseHotkey(hk.AutoTile, out uint tileMods, out uint tileVk);
            if (tileVk != 0) seen.Add((tileMods, tileVk));
            foreach (var box in HotkeyBoxes)
            {
                string combo = box.Text.Trim();
                if (combo.Length == 0 || HotkeyService.IsDisabledBinding(combo)) continue; // Blank keeps the default binding.
                string? problem = !HotkeyService.ParseHotkey(combo, out uint mods, out uint vk) ? $"\"{combo}\" isn't a valid shortcut."
                    : !seen.Add((mods, vk)) ? $"\"{combo}\" is assigned to more than one action." : null;
                if (problem == null) continue;
                NotificationService.AddToast("Hotkeys", "Hotkeys not applied", problem);
                box.Focus();
                return;
            }
            hk.StartSearch = TxtHkSearch.Text.Trim();
            hk.Terminal = TxtHkTerm.Text.Trim();
            hk.QuickSettings = TxtHkQuick.Text.Trim();
            hk.WindowSwitcher = TxtHkSwitch.Text.Trim();
            hk.Clipboard = TxtHkClip.Text.Trim();
            hk.ColorPicker = TxtHkColor.Text.Trim();
            hk.AlwaysOnTop = TxtHkTop.Text.Trim();
            hk.RunDialog = TxtHkRun.Text.Trim();
            ConfigService.Save();
            HotkeyService.RebindAll();
            ReportHotkeyResult("Global Hotkeys Updated", "New shortcut bindings are now active.");
        }

        private void BtnResetHotkeys_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.Hotkeys = new Models.HotkeyBindingsConfig();
            ConfigService.Save();
            SyncControlsFromConfig();
            HotkeyService.RebindAll();
            ReportHotkeyResult("Defaults Restored", "Global hotkeys reset to defaults.");
        }


        private void TxtSettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = TxtSettingsSearch.Text?.Trim() ?? "";
            TxtSettingsSearchPlaceholder.Visibility = string.IsNullOrEmpty(TxtSettingsSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (q.Length < 2)
            {
                _settingsSearchDebounce.Stop();
                _settingsSearchHits.Clear();
                LstSettingsSearchResults.ItemsSource = null;
                SettingsSearchPopup.IsOpen = false;
                return;
            }
            _settingsSearchDebounce.Stop();
            _settingsSearchDebounce.Start();
        }

        private void SearchSettings(string query)
        {
            if (query.Length < 2) return;
            var searchTimer = System.Diagnostics.Stopwatch.StartNew();
            _settingsSearchIndex ??= BuildSettingsSearchIndex();
            _settingsSearchHits.Clear();
            _settingsSearchHits.AddRange(_settingsSearchIndex
                .Where(hit => hit.SearchText.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(hit => hit.Label.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .ThenBy(hit => hit.Label, StringComparer.OrdinalIgnoreCase)
                .Take(12));

            if (_settingsSearchHits.Count == 0)
            {
                LstSettingsSearchResults.ItemsSource = null;
                LstSettingsSearchResults.Visibility = Visibility.Collapsed;
                SettingsSearchEmptyCard.Visibility = Visibility.Visible;
            }
            else
            {
                SettingsSearchEmptyCard.Visibility = Visibility.Collapsed;
                LstSettingsSearchResults.Visibility = Visibility.Visible;
                LstSettingsSearchResults.ItemsSource = _settingsSearchHits.Select(hit => $"{hit.Label}  ·  {hit.Section}").ToList();
                LstSettingsSearchResults.SelectedIndex = 0;
            }
            SettingsSearchPopup.IsOpen = true;
            UiPerformanceMonitor.Record("Settings search", searchTimer, 120);
        }

        private List<SettingSearchHit> BuildSettingsSearchIndex()
        {
            var tabs = new (int Index, FrameworkElement Panel)[]
            {
                (0, TabThemes), (1, TabWallpaper), (2, TabDesktop),
                (3, TabWindows), (4, TabTray), (5, TabScripts), (6, AboutOverlayPanel)
            };
            string[] sectionNames = { "Themes & Colors", "Wallpaper & AI", "Desktop & Dock", "Windows & Tiling", "Tray & Shell", "Scripts & Hotkeys", "About Me" };
            var index = new List<SettingSearchHit>(256);
            foreach (var (idx, panel) in tabs)
                IndexSettingControls(panel, idx, sectionNames[idx], index);
            return index;
        }

        private static void IndexSettingControls(DependencyObject root, int tabIndex, string section, List<SettingSearchHit> results)
        {
            if (root is not (Visual or System.Windows.Media.Media3D.Visual3D)) return;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                string label = child switch
                {
                    CheckBox cb => cb.Content?.ToString() ?? "",
                    Button button => button.Content?.ToString() ?? "",
                    TextBlock text => text.Text,
                    TextBox textBox => textBox.ToolTip?.ToString() ?? "",
                    ComboBox comboBox => comboBox.ToolTip?.ToString() ?? "",
                    _ => ""
                };
                string hint = child is FrameworkElement fe ? fe.ToolTip?.ToString() ?? "" : "";
                if (child is FrameworkElement target && label.Length > 1 &&
                    !results.Any(hit => ReferenceEquals(hit.Target, target)))
                    results.Add(new SettingSearchHit(tabIndex, section, label.Trim(), $"{label} {hint} {section}", target));

                IndexSettingControls(child, tabIndex, section, results);
            }
        }

        private void ActivateSettingsSearchHit()
        {
            int index = LstSettingsSearchResults.SelectedIndex;
            if (index < 0 || index >= _settingsSearchHits.Count) return;
            SettingSearchHit hit = _settingsSearchHits[index];
            SettingsSearchPopup.IsOpen = false;
            ShowSettingsTab(hit.TabIndex);
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    hit.Target.BringIntoView();
                    if (hit.Target.Focusable) hit.Target.Focus();
                }
                catch { }
            });
        }

        private void TxtSettingsSearch_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                SettingsSearchPopup.IsOpen = false;
                TxtSettingsSearch.Clear();
            }
            else if (e.Key == Key.Down && _settingsSearchHits.Count > 0)
            {
                e.Handled = true;
                SettingsSearchPopup.IsOpen = true;
                LstSettingsSearchResults.Focus();
            }
            else if (e.Key == Key.Enter)
            {
                if (_settingsSearchDebounce.IsEnabled)
                {
                    _settingsSearchDebounce.Stop();
                    SearchSettings(TxtSettingsSearch.Text?.Trim() ?? "");
                }
                e.Handled = true;
                if (_settingsSearchHits.Count == 0) return;
                ActivateSettingsSearchHit();
            }
        }

        private void LstSettingsSearchResults_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                ActivateSettingsSearchHit();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                SettingsSearchPopup.IsOpen = false;
                TxtSettingsSearch.Focus();
            }
        }

        private void LstSettingsSearchResults_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            ActivateSettingsSearchHit();
        }

        private void BtnNav_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int idx))
                ShowSettingsTab(idx);
        }

        internal async System.Threading.Tasks.Task ExercisePagesAsync()
        {
            FrameworkElement[] pages = { TabThemes, TabWallpaper, TabDesktop, TabWindows, TabTray, TabScripts, AboutOverlayPanel };
            for (int i = 0; i < pages.Length * 2; i++)
            {
                int selected = i % pages.Length;
                ShowSettingsTab(selected);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                for (int j = 0; j < pages.Length; j++)
                    if (pages[j].IsVisible != (j == selected))
                        throw new InvalidOperationException($"Settings page {j} visibility failed on page {selected}.");
            }
            ShowSettingsTab(0);
        }

        private void ShowSettingsTab(int idx)
        {
            idx = Math.Clamp(idx, 0, 6);
            _activeTabIndex = idx;
            string[] titles = { "Themes & Colors", "Wallpaper & AI", "Desktop & Dock", "Windows & Tiling", "Tray & Shell", "Scripts & Hotkeys", "About Smart DE" };
            string[] descriptions =
            {
                "Personalize colors, contrast, and the app's visual style.",
                "Choose desktop backgrounds, slideshow behavior, and generated artwork.",
                "Manage desktop icons, widgets, dock behavior, and spacing.",
                "Configure animation, window behavior, performance, and tiling.",
                "Manage tray icons, shell integration, and startup recovery.",
                "Edit hotkeys, snippets, and scheduled actions.",
                "Version, project links, and update information."
            };
            TxtSettingsPageTitle.Text = titles[idx];
            TxtSettingsPageDescription.Text = descriptions[idx];
            AboutOverlayPanel.Visibility = idx == 6 ? Visibility.Visible : Visibility.Collapsed;
            SettingsMainScroll.Visibility = idx == 6 ? Visibility.Collapsed : Visibility.Visible;

            TabThemes.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            TabWallpaper.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            TabDesktop.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
            TabWindows.Visibility = idx == 3 ? Visibility.Visible : Visibility.Collapsed;
            TabTray.Visibility = idx == 4 ? Visibility.Visible : Visibility.Collapsed;
            TabScripts.Visibility = idx == 5 ? Visibility.Visible : Visibility.Collapsed;
            UpdateNavButtonsStyle();
        }

        private void ChkCompactSettingsLayout_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            bool compact = ChkCompactSettingsLayout.IsChecked == true;
            ConfigService.Current.CompactSettingsLayout = compact;
            ConfigService.Save();
            ApplySettingsCardDensity(compact);
        }

        private void ApplySettingsWidth()
        {
            if (NavCol == null) return;
            NavCol.Width = new GridLength(ActualWidth > 0 && ActualWidth < 920 ? 168 : 206);
        }

        private void ApplySettingsCardDensity(bool compact)
        {
            if (!IsInitialized) return;
            if (FindResource("SettingsSectionCard") is not Style regular ||
                FindResource("CompactSettingsSectionCard") is not Style dense) return;

            void Visit(DependencyObject parent)
            {
                if (parent is not (Visual or System.Windows.Media.Media3D.Visual3D)) return;
                int count = VisualTreeHelper.GetChildrenCount(parent);
                for (int i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(parent, i);
                    if (child is Border border && (ReferenceEquals(border.Style, regular) || ReferenceEquals(border.Style, dense)))
                        border.Style = compact ? dense : regular;
                    Visit(child);
                }
            }

            Visit(SettingsMainScroll);
        }

        private void UpdateNavButtonsStyle()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            var navBtns = new[] { BtnNavThemes, BtnNavWallpaper, BtnNavDesktop, BtnNavWindows, BtnNavTray, BtnNavScripts, BtnNavAbout };
            var ac = ThemeEngine.AccentBrush.Color;
            var acDark = Color.FromRgb((byte)(ac.R * 0.78), (byte)(ac.G * 0.78), (byte)(ac.B * 0.86));
            var activeGrad = new LinearGradientBrush(ac, acDark, new Point(0, 0), new Point(1, 1));
            for (int i = 0; i < navBtns.Length; i++)
            {
                bool active = i == _activeTabIndex;
                navBtns[i].Background = active ? (classic ? ThemeEngine.BrushFromHex("#F3B755") : activeGrad) : Brushes.Transparent;
                navBtns[i].Foreground = active ? (classic ? Brushes.Black : ThemeEngine.ContrastOnAccentBrush) : ThemeEngine.TextSecondaryBrush;
                navBtns[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                navBtns[i].BorderThickness = active && classic ? new Thickness(1.5) : new Thickness(0);
                navBtns[i].BorderBrush = active && classic ? ThemeEngine.BorderBrush : Brushes.Transparent;
            }
        }

        private void BtnPresetMinimal_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.ThemeName = "Ember";
            ConfigService.Current.AccentColor = "#FFAD75";
            ConfigService.Current.TransparencyPercent = 10;
            ConfigService.Current.ShowDesktopWidgets = false;
            ConfigService.Save();
            ThemeEngine.SetTheme("Ember", "#FFAD75", 10);
            DesktopWidgetsToggled?.Invoke();
            SyncControlsFromConfig();
            NotificationService.AddToast("Preset Applied", "Minimalist", "Clean Ember theme with subtle transparency.");
        }

        private void BtnPresetProd_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.ThemeName = "Ember";
            ConfigService.Current.AccentColor = "#FFAD75";
            ConfigService.Current.TransparencyPercent = 15;
            ConfigService.Current.ShowDesktopWidgets = true;
            ConfigService.Current.EnableSnapAssist = true;
            ConfigService.Save();
            ThemeEngine.SetTheme("Ember", "#FFAD75", 15);
            DesktopWidgetsToggled?.Invoke();
            SyncControlsFromConfig();
            NotificationService.AddToast("Preset Applied", "Productivity", "Ember theme with Widgets and Snap Assist enabled.");
        }

        private void BtnPresetGlass_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.ThemeName = "Ember";
            ConfigService.Current.AccentColor = "#88DDC1";
            ConfigService.Current.TransparencyPercent = 28;
            ConfigService.Save();
            ThemeEngine.SetTheme("Ember", "#88DDC1", 28);
            SyncControlsFromConfig();
            NotificationService.AddToast("Preset Applied", "Glass Studio", "Translucent Ember theme with Mint accent.");
        }

        // 19.9.1: BtnOpenAbout_Click (the header "About Me" button) was
        // removed with its button — it duplicated the sidebar About Me
        // nav item, which reaches the same view via ShowSettingsTab(6).

        private void BtnAboutDonate_Click(object sender, RoutedEventArgs e) => Win32ShellService.Launch("https://www.revolut.me/grouvya");
        private void BtnAboutSite_Click(object sender, RoutedEventArgs e) => Win32ShellService.Launch("https://grouvya.site");

        private bool _updateInProgress;

        private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (_updateInProgress) return;
            _updateInProgress = true;
            try
            {
                TxtUpdateStatus.Text = "Checking GitHub for updates...";
                var (avail, tag, url, err) = await UpdateCheckerService.CheckForUpdateAsync();
                if (!string.IsNullOrEmpty(err))
                {
                    TxtUpdateStatus.Text = "Update check failed (opening Releases)";
                    NotificationService.AddToast("Smart DE Update", "Update check failed", err);
                    Win32ShellService.Launch(url);
                    return;
                }
                if (avail)
                {
                    string? setupUrl = UpdateCheckerService.LatestSetupDownloadUrl;
                    string detail = "Opening GitHub Releases.";
                    if (!string.IsNullOrEmpty(setupUrl))
                    {
                        TxtUpdateStatus.Text = $"Downloading {tag} installer...";
                        bool downloading = true;
                        var progress = new Progress<int>(pct =>
                        {
                            if (downloading) TxtUpdateStatus.Text = pct < 100 ? $"Downloading {tag} installer... {pct}%" : $"Verifying {tag} installer...";
                        });
                        bool ok = await UpdateCheckerService.DownloadAndLaunchInstallerAsync(setupUrl, progress);
                        downloading = false;
                        if (ok)
                        {
                            TxtUpdateStatus.Text = $"Installer {tag} launched!";
                            NotificationService.AddToast("Smart DE Update", $"Installing {tag}", "Setup wizard started.");
                            return;
                        }
                        if (UpdateCheckerService.LastLaunchCancelled)
                        {
                            TxtUpdateStatus.Text = $"Update {tag} cancelled (click to retry)";
                            return;
                        }
                        if (UpdateCheckerService.LastError is { } why) detail = $"{why} Opening GitHub Releases.";
                    }
                    TxtUpdateStatus.Text = $"Update available: {tag} (opening Releases)";
                    NotificationService.AddToast("Smart DE Update", $"New Version {tag} Available", detail);
                    Win32ShellService.Launch(url);
                }
                else
                {
                    TxtUpdateStatus.Text = $"You're up to date ({tag})";
                    NotificationService.AddToast("Smart DE", "Up to Date", $"Latest release on GitHub: {tag}");
                }
            }
            catch (Exception ex)
            {
                TxtUpdateStatus.Text = $"Update check failed: {ex.Message}";
            }
            finally { _updateInProgress = false; }
        }

        private void UpdateDesktopWallpaperStatus()
        {
            string t = ConfigService.Current.DesktopWallpaperType;
            string s = ConfigService.Current.DesktopWallpaperSource;
            TxtDesktopWallpaperStatus.Text = string.IsNullOrWhiteSpace(s) || t == "None"
                ? "Wallpaper: Standard Windows Wallpaper"
                : $"Wallpaper ({t}): {s}";
        }

        private void BtnDesktopPic_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Desktop Picture Wallpaper",
                Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|All Files (*.*)|*.*"
            };
            if (RunWithModalDialog(() => dlg.ShowDialog(this)) == true)
            {
                ConfigService.Current.DesktopWallpaperType = "Picture";
                ConfigService.Current.DesktopWallpaperSource = dlg.FileName;
                ConfigService.Current.SyncWindowsBackgroundWithTheme = false;
                ConfigService.Save();
                _initializing = true;
                ChkSyncWindowsBgWithTheme.IsChecked = false;
                _initializing = false;
                UpdateDesktopWallpaperStatus();
                DesktopWallpaperChanged?.Invoke();
            }
        }

        private void BtnDesktopVideo_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Desktop Video Wallpaper",
                Filter = "Videos (*.mp4;*.webm;*.mkv;*.mov;*.wmv;*.avi)|*.mp4;*.webm;*.mkv;*.mov;*.wmv;*.avi|All Files (*.*)|*.*"
            };
            if (RunWithModalDialog(() => dlg.ShowDialog(this)) == true)
            {
                ConfigService.Current.DesktopWallpaperType = "Video";
                ConfigService.Current.DesktopWallpaperSource = dlg.FileName;
                ConfigService.Current.SyncWindowsBackgroundWithTheme = false;
                ConfigService.Save();
                _initializing = true;
                ChkSyncWindowsBgWithTheme.IsChecked = false;
                _initializing = false;
                UpdateDesktopWallpaperStatus();
                DesktopWallpaperChanged?.Invoke();
            }
        }

        private void ChkWallpaperMute_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.DesktopWallpaperMuted = ChkWallpaperMute.IsChecked == true;
            ConfigService.Save();
            DesktopWallpaperChanged?.Invoke();
        }

        private void ChkMonochromeIcons_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.UseMonochromeIcons = ChkMonochromeIcons.IsChecked == true;
            ConfigService.Save();
            ColorfulIconHelper.ClearCache();
            IconHelper.ClearCache();
            ColorfulIconHelper.RefreshAllOpenWindowsMonochrome();
            ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
        }

        private void ChkClassicRetroMode_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            bool on = ChkClassicRetroMode.IsChecked == true;
            ChkClassicRetroDark.IsEnabled = on;
            ThemeEngine.SetClassicRetroMode(on);
            DesktopIconsToggled?.Invoke();
            NotificationService.AddToast("Theme", ThemeEngine.IsClassicRetroMode ? "Classic Retro Mode ON" : "Classic Retro Mode OFF",
                ThemeEngine.IsClassicRetroMode ? "Crisp outlined retro style active." : "Returned to standard modern theme.");
        }

        private void ChkClassicRetroDark_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            bool dark = ChkClassicRetroDark.IsChecked == true;
            if (dark && !ConfigService.Current.ClassicRetroMode)
            {
                _initializing = true;
                ChkClassicRetroMode.IsChecked = true;
                ChkClassicRetroDark.IsEnabled = true;
                _initializing = false;
            }
            ThemeEngine.SetClassicRetroMode(ChkClassicRetroMode.IsChecked == true, dark);
            DesktopIconsToggled?.Invoke();
            NotificationService.AddToast("Theme", dark ? "Classic Retro Dark ON" : "Classic Retro Light ON", "Classic retro polarity updated.");
        }

        private void SyncLayoutStyleCombo()
        {
            _initializing = true;
            try { CmbWindowLayoutStyle.SelectedItem = ConfigService.Current.WindowLayoutStyle; }
            finally { _initializing = false; }
        }

        private void ChkSyncWindowsBgWithTheme_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            bool enabled = ChkSyncWindowsBgWithTheme.IsChecked == true;
            ConfigService.Current.SyncWindowsBackgroundWithTheme = enabled;
            if (enabled && !ConfigService.Current.DesktopWallpaperType.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                ConfigService.Current.DesktopWallpaperType = "None";
                ConfigService.Current.DesktopWallpaperSource = "";
                UpdateDesktopWallpaperStatus();
                DesktopWallpaperChanged?.Invoke();
            }
            ConfigService.Save();
            if (enabled)
            {
                ThemeWallpaperService.ApplyForCurrentThemeAsync(force: true);
                NotificationService.AddToast("Theme Background", "Windows Background Sync ON",
                    "Windows desktop background & Light/Dark mode now follow Smart DE themes.");
            }
            else
            {
                bool restored = ThemeWallpaperService.RestorePreviousWindowsWallpaper();
                NotificationService.AddToast("Theme Background", "Windows Background Sync OFF",
                    restored
                        ? "Restored your previous Windows desktop wallpaper."
                        : "Theme wallpaper sync is off. The previous Windows wallpaper was not restored.");
            }
        }

        private void LoadAiBgControls()
        {
            SldAiBgSpeed.Value = Math.Clamp(ConfigService.Current.AiAbstractBgSpeed <= 0 ? 1.0 : ConfigService.Current.AiAbstractBgSpeed, 0.25, 2.0);
            SldAiBgDensity.Value = Math.Clamp(ConfigService.Current.AiAbstractBgDensity <= 0 ? 1.0 : ConfigService.Current.AiAbstractBgDensity, 0.4, 1.8);
            SldAiBgIntensity.Value = Math.Clamp(ConfigService.Current.AiAbstractBgIntensity <= 0 ? 0.85 : ConfigService.Current.AiAbstractBgIntensity, 0.2, 1.0);
            SldAiBgSoftness.Value = Math.Clamp(ConfigService.Current.AiAbstractBgSoftness, 0.0, 1.0);
            SldAiBgOverlayMix.Value = Math.Clamp(ConfigService.Current.AiAbstractBgOverlayMix <= 0 ? 0.35 : ConfigService.Current.AiAbstractBgOverlayMix, 0.1, 0.9);
            ChkAiBgMatchTheme.IsChecked = ConfigService.Current.AiAbstractBgMatchTheme;
            ChkAiBgGrain.IsChecked = ConfigService.Current.AiAbstractBgGrain;
            ChkAiBgTimeOfDay.IsChecked = ConfigService.Current.AiAbstractBgTimeOfDay;
            ChkAiBgPauseFullscreen.IsChecked = ConfigService.Current.AiAbstractBgPauseFullscreen;
            ChkAiBgGlobalParallax.IsChecked = ConfigService.Current.AiAbstractBgGlobalParallax;
            ChkAiBgReactiveCpu.IsChecked = ConfigService.Current.AiAbstractBgReactiveCpu;

            CmbAiBgOverlayStyle.ItemsSource = AiBackgroundGeneratorService.OverlayPresets;
            CmbAiBgOverlayStyle.SelectedItem = string.IsNullOrWhiteSpace(ConfigService.Current.AiAbstractBgOverlayStyle)
                ? "None" : ConfigService.Current.AiAbstractBgOverlayStyle;

            CmbAiBgFpsCap.ItemsSource = new[] { "Auto", "60 FPS", "30 FPS", "15 FPS" };
            CmbAiBgFpsCap.SelectedIndex = ConfigService.Current.AiAbstractBgFpsCap switch
            {
                60 => 1, 30 => 2, 15 => 3, _ => 0
            };

            CmbAiBgAutoCycle.ItemsSource = new[] { "Off", "5m", "15m", "30m", "60m" };
            CmbAiBgAutoCycle.SelectedIndex = ConfigService.Current.AiAbstractBgAutoCycleMinutes switch
            {
                5 => 1, 15 => 2, 30 => 3, 60 => 4, _ => 0
            };

            UpdateAiBgLabels();
            BuildAiBgPresetChips();
            BuildAiBgCustomPaletteSwatches();
            BuildAiBgFavorites();
            BuildBuiltInWallpapersGallery();
            UpdateAiBgPreview(crossFade: false);
        }

        private void BuildBuiltInWallpapersGallery()
        {
            if (BuiltInWallpapersPanel == null) return;
            BuiltInWallpapersPanel.Children.Clear();
            string currentSrc = ConfigService.Current.DesktopWallpaperSource ?? "";

            foreach (var item in SmartDeDefaultWallpaperService.BuiltInWallpapers)
            {
                string fullPath = SmartDeDefaultWallpaperService.GetFullPath(item.RelativePath);
                if (!System.IO.File.Exists(fullPath)) continue;

                bool selected = false;
                try
                {
                    if (!string.IsNullOrWhiteSpace(currentSrc))
                        selected = System.IO.Path.GetFullPath(currentSrc)
                            .Equals(System.IO.Path.GetFullPath(fullPath), StringComparison.OrdinalIgnoreCase);
                }
                catch { }

                var card = new Border
                {
                    Width = 112,
                    Margin = new Thickness(0, 0, 8, 8),
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                    BorderBrush = selected ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(selected ? 2 : 1),
                    Background = ThemeEngine.SurfaceBrush,
                    Cursor = Cursors.Hand,
                    ClipToBounds = true,
                    ToolTip = $"{item.Label} ({item.SizeHint}) — Click to set as wallpaper"
                };

                var stack = new StackPanel();
                var thumbFrame = new Border
                {
                    Height = 60,
                    ClipToBounds = true,
                    Background = ThemeEngine.BgBrush
                };
                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(fullPath);
                    bmp.DecodePixelWidth = 224;
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.EndInit();
                    bmp.Freeze();
                    thumbFrame.Child = new Image
                    {
                        Source = bmp,
                        Stretch = Stretch.UniformToFill
                    };
                }
                catch { }

                bool bestFit = SmartDeDefaultWallpaperService.IsBestFitForPrimaryScreen(fullPath);
                var meta = new StackPanel { Margin = new Thickness(7, 4, 7, 5) };
                meta.Children.Add(new TextBlock
                {
                    Text = item.Label,
                    FontSize = 13.125,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeEngine.TextBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                meta.Children.Add(new TextBlock
                {
                    Text = bestFit ? $"{item.SizeHint} · Best fit" : item.SizeHint,
                    FontSize = 11.875,
                    Foreground = bestFit ? ThemeEngine.SuccessBrush : ThemeEngine.TextSecondaryBrush
                });

                stack.Children.Add(thumbFrame);
                stack.Children.Add(meta);
                card.Child = stack;

                var capturedItem = item;
                card.MouseLeftButtonUp += (_, _) =>
                {
                    if (SmartDeDefaultWallpaperService.TrySetBuiltInWallpaper(capturedItem.RelativePath))
                    {
                        ConfigService.Save();
                        UpdateDesktopWallpaperStatus();
                        BuildBuiltInWallpapersGallery();
                        DesktopWallpaperChanged?.Invoke();
                        NotificationService.AddToast("Wallpaper", capturedItem.Label,
                            $"Applied built-in {capturedItem.SizeHint} Smart DE wallpaper.");
                    }
                };
                BuiltInWallpapersPanel.Children.Add(card);
            }
        }

        private void BuildAiBgPresetChips()
        {
            AiBgPresetChips.Children.Clear();
            string active = ConfigService.Current.AiAbstractBgStyle ?? "Auto";
            foreach (var preset in AiBackgroundGeneratorService.StylePresets)
            {
                string captured = preset;
                bool selected = active.Equals(captured, StringComparison.OrdinalIgnoreCase);
                var chip = new Button
                {
                    Content = captured,
                    Padding = new Thickness(9, 4, 9, 4),
                    Margin = new Thickness(0, 0, 5, 5),
                    FontSize = 13.75,
                    BorderThickness = new Thickness(1),
                    Background = selected ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush,
                    Foreground = selected ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
                    BorderBrush = selected ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    Cursor = Cursors.Hand
                };
                chip.Click += (_, _) =>
                {
                    ConfigService.Current.AiAbstractBgStyle = captured;
                    ConfigService.Save();
                    BuildAiBgPresetChips();
                    UpdateAiBgPreview();
                    if (ConfigService.Current.EnableAiAbstractBg)
                    {
                        AiBackgroundGeneratorService.InvalidateCache();
                        ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
                    }
                };
                AiBgPresetChips.Children.Add(chip);
            }
        }

        private void BuildAiBgFavorites()
        {
            var favs = ConfigService.Current.AiAbstractBgFavorites;
            AiBgFavoritesPanel.Children.Clear();
            if (favs == null || favs.Count == 0)
            {
                AiBgFavoritesSection.Visibility = Visibility.Collapsed;
                return;
            }
            AiBgFavoritesSection.Visibility = Visibility.Visible;
            for (int i = 0; i < favs.Count; i++)
            {
                int idx = i;
                var fav = favs[i];
                var pill = new Border
                {
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 8),
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Background = ThemeEngine.SurfaceBrush,
                    Margin = new Thickness(0, 0, 6, 5),
                    Padding = new Thickness(3),
                    Cursor = Cursors.Hand,
                    ToolTip = $"{fav.Name} ({fav.Style} · #{fav.Seed}) — Click to load"
                };
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var swatch = new Border
                {
                    Width = 22,
                    Height = 16,
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 4),
                    Background = AiBackgroundGeneratorService.CreatePreviewBrush(
                        fav.Prompt, fav.Style, 1.0, 1.0, 0.9,
                        ConfigService.Current.AiAbstractBgSoftness, fav.Seed,
                        ConfigService.Current.AiAbstractBgMatchTheme, grain: false, timeOfDay: false),
                    Margin = new Thickness(0, 0, 5, 0)
                };
                var label = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(fav.Name) ? $"{fav.Style} #{fav.Seed}" : fav.Name,
                    FontSize = 13.125,
                    Foreground = ThemeEngine.TextBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                var delBtn = new Button
                {
                    Content = "×",
                    FontSize = 13.125,
                    Padding = new Thickness(3, 0, 3, 0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    Cursor = Cursors.Hand,
                    ToolTip = "Remove favorite"
                };
                delBtn.Click += (_, e) =>
                {
                    e.Handled = true;
                    ConfigService.Current.AiAbstractBgFavorites.RemoveAt(idx);
                    ConfigService.Save();
                    BuildAiBgFavorites();
                };
                row.Children.Add(swatch);
                row.Children.Add(label);
                row.Children.Add(delBtn);
                pill.Child = row;
                pill.MouseLeftButtonUp += (_, _) =>
                {
                    ConfigService.Current.AiAbstractBgStyle = fav.Style;
                    ConfigService.Current.AiAbstractBgPrompt = fav.Prompt;
                    ConfigService.Current.AiAbstractBgSeed = fav.Seed;
                    TxtAiBgPrompt.Text = fav.Prompt;
                    ConfigService.Save();
                    BuildAiBgPresetChips();
                    UpdateAiBgPreview();
                    if (ConfigService.Current.EnableAiAbstractBg)
                    {
                        AiBackgroundGeneratorService.InvalidateCache();
                        ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
                    }
                };
                AiBgFavoritesPanel.Children.Add(pill);
            }
        }

        private void UpdateAiBgLabels()
        {
            LblAiBgSpeed.Text = $"Speed: {SldAiBgSpeed.Value:F2}x";
            LblAiBgDensity.Text = $"Density: {SldAiBgDensity.Value:F1}x";
            LblAiBgIntensity.Text = $"Intensity: {SldAiBgIntensity.Value * 100:F0}%";
            LblAiBgSoftness.Text = $"Softness: {SldAiBgSoftness.Value * 100:F0}%";
            LblAiBgOverlayMix.Text = $"Mix: {SldAiBgOverlayMix.Value * 100:F0}%";
        }

        private void UpdateAiBgPreview(bool crossFade = true)
        {
            try
            {
                string style = ConfigService.Current.AiAbstractBgStyle ?? "Auto";
                string overlay = ConfigService.Current.AiAbstractBgOverlayStyle ?? "None";
                string prompt = TxtAiBgPrompt.Text ?? ConfigService.Current.AiAbstractBgPrompt;
                bool matchTheme = ChkAiBgMatchTheme.IsChecked == true;
                bool grain = ChkAiBgGrain.IsChecked == true;
                bool timeOfDay = ChkAiBgTimeOfDay.IsChecked == true;
                var brush = AiBackgroundGeneratorService.CreatePreviewBrush(
                    prompt, style, SldAiBgSpeed.Value, SldAiBgDensity.Value, SldAiBgIntensity.Value,
                    SldAiBgSoftness.Value, ConfigService.Current.AiAbstractBgSeed, matchTheme, grain, timeOfDay);
                if (crossFade)
                    AiBackgroundGeneratorService.ApplyWithCrossFade(AiBgPreviewBorder, brush, 300);
                else
                    AiBgPreviewBorder.Background = brush;
                string themeTag = matchTheme ? " · Theme" : (ConfigService.Current.AiAbstractBgCustomColors?.Count >= 2 ? " · Custom" : "");
                string overlayTag = overlay != "None" ? $" + {overlay}" : "";
                TxtAiBgPreviewLabel.Text = $"Live preview · {(style == "Auto" ? "Ember Mesh" : style)}{overlayTag} · #{ConfigService.Current.AiAbstractBgSeed}{themeTag}";
            }
            catch { }
        }

        private void BuildAiBgCustomPaletteSwatches()
        {
            AiBgCustomColorsPanel.Children.Clear();
            var custom = ConfigService.Current.AiAbstractBgCustomColors;
            string[] defaults = { "#FFAD75", "#88DDC1", "#CAB7F4" };
            for (int i = 0; i < 3; i++)
            {
                string hex = (custom != null && i < custom.Count && !string.IsNullOrWhiteSpace(custom[i]))
                    ? custom[i] : defaults[i];
                Color col;
                try { col = (Color)ColorConverter.ConvertFromString(hex); }
                catch { col = Color.FromRgb(255, 173, 117); }
                bool active = custom != null && custom.Count >= 2;
                int slot = i;
                var sw = new Border
                {
                    Width = 20,
                    Height = 20,
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 6),
                    Background = new SolidColorBrush(col),
                    BorderBrush = active ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(active ? 1.5 : 1),
                    Opacity = active ? 1.0 : 0.45,
                    Margin = new Thickness(0, 0, 5, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = active ? $"Color {slot + 1}: {hex} (click to cycle)" : "Click Shuffle harmony or swatch to enable custom palette"
                };
                sw.MouseLeftButtonUp += (_, _) =>
                {
                    var rng = Random.Shared;
                    double h = rng.NextDouble() * 360.0;
                    string[] palettePool = { "#FFAD75", "#88DDC1", "#9EC8E1", "#CAB7F4", "#FF938F", "#E3C980", "#6BA8FF", "#FF6BAC", "#4FD1B2", "#F2CE74" };
                    ConfigService.Current.AiAbstractBgCustomColors ??= new List<string>(defaults);
                    while (ConfigService.Current.AiAbstractBgCustomColors.Count < 3)
                        ConfigService.Current.AiAbstractBgCustomColors.Add(defaults[ConfigService.Current.AiAbstractBgCustomColors.Count]);
                    ConfigService.Current.AiAbstractBgCustomColors[slot] = palettePool[(int)(h / 36.0) % palettePool.Length];
                    ConfigService.Save();
                    BuildAiBgCustomPaletteSwatches();
                    UpdateAiBgPreview();
                    if (ConfigService.Current.EnableAiAbstractBg)
                    {
                        AiBackgroundGeneratorService.InvalidateCache();
                        ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
                    }
                };
                AiBgCustomColorsPanel.Children.Add(sw);
            }
        }

        private void BtnShuffleAiBgPalette_Click(object sender, RoutedEventArgs e)
        {
            string[][] harmonies =
            {
                new[] { "#FFAD75", "#88DDC1", "#CAB7F4" },
                new[] { "#FF938F", "#FFAD75", "#E3C980" },
                new[] { "#9EC8E1", "#88DDC1", "#89BBFC" },
                new[] { "#CAB7F4", "#FF6BAC", "#6BA8FF" },
                new[] { "#4FD1B2", "#78C98A", "#9EC8E1" },
                new[] { "#E3C980", "#C9A554", "#FFAD75" }
            };
            var pick = harmonies[Random.Shared.Next(harmonies.Length)];
            ConfigService.Current.AiAbstractBgCustomColors = new List<string>(pick);
            ConfigService.Save();
            BuildAiBgCustomPaletteSwatches();
            UpdateAiBgPreview();
            if (ConfigService.Current.EnableAiAbstractBg)
            {
                AiBackgroundGeneratorService.InvalidateCache();
                ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
            }
        }

        private void BtnResetAiBgPalette_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.AiAbstractBgCustomColors = new List<string>();
            ConfigService.Save();
            BuildAiBgCustomPaletteSwatches();
            UpdateAiBgPreview();
            if (ConfigService.Current.EnableAiAbstractBg)
            {
                AiBackgroundGeneratorService.InvalidateCache();
                ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
            }
        }

        private void AiBgCombo_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing || CmbAiBgOverlayStyle == null || CmbAiBgFpsCap == null || CmbAiBgAutoCycle == null) return;
            ConfigService.Current.AiAbstractBgOverlayStyle = CmbAiBgOverlayStyle.SelectedItem?.ToString() ?? "None";
            ConfigService.Current.AiAbstractBgFpsCap = CmbAiBgFpsCap.SelectedIndex switch
            {
                1 => 60, 2 => 30, 3 => 15, _ => 0
            };
            ConfigService.Current.AiAbstractBgAutoCycleMinutes = CmbAiBgAutoCycle.SelectedIndex switch
            {
                1 => 5, 2 => 15, 3 => 30, 4 => 60, _ => 0
            };
            ConfigService.Save();
            UpdateAiBgPreview();
            if (ConfigService.Current.EnableAiAbstractBg)
            {
                AiBackgroundGeneratorService.InvalidateCache();
                ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
            }
        }

        private void AiBgOption_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing || ChkAiBgMatchTheme == null || ChkAiBgGrain == null || ChkAiBgTimeOfDay == null || ChkAiBgPauseFullscreen == null || ChkAiBgGlobalParallax == null || ChkAiBgReactiveCpu == null) return;
            ConfigService.Current.AiAbstractBgMatchTheme = ChkAiBgMatchTheme.IsChecked == true;
            ConfigService.Current.AiAbstractBgGrain = ChkAiBgGrain.IsChecked == true;
            ConfigService.Current.AiAbstractBgTimeOfDay = ChkAiBgTimeOfDay.IsChecked == true;
            ConfigService.Current.AiAbstractBgPauseFullscreen = ChkAiBgPauseFullscreen.IsChecked == true;
            ConfigService.Current.AiAbstractBgGlobalParallax = ChkAiBgGlobalParallax.IsChecked == true;
            ConfigService.Current.AiAbstractBgReactiveCpu = ChkAiBgReactiveCpu.IsChecked == true;
            ConfigService.Save();
            UpdateAiBgPreview();
            if (ConfigService.Current.EnableAiAbstractBg)
            {
                AiBackgroundGeneratorService.InvalidateCache();
                ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
            }
        }

        private void AiBgSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_initializing || LblAiBgSpeed == null || LblAiBgDensity == null || LblAiBgIntensity == null || LblAiBgSoftness == null || LblAiBgOverlayMix == null) return;
            UpdateAiBgLabels();
            ConfigService.Current.AiAbstractBgSpeed = SldAiBgSpeed.Value;
            ConfigService.Current.AiAbstractBgDensity = SldAiBgDensity.Value;
            ConfigService.Current.AiAbstractBgIntensity = SldAiBgIntensity.Value;
            ConfigService.Current.AiAbstractBgSoftness = SldAiBgSoftness.Value;
            ConfigService.Current.AiAbstractBgOverlayMix = SldAiBgOverlayMix.Value;
            ConfigService.Save();
            UpdateAiBgPreview(crossFade: false);
            if (ConfigService.Current.EnableAiAbstractBg)
            {
                AiBackgroundGeneratorService.InvalidateCache();
                ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
            }
        }

        private void BtnSaveAiBgFavorite_Click(object sender, RoutedEventArgs e)
        {
            string style = ConfigService.Current.AiAbstractBgStyle ?? "Auto";
            string prompt = string.IsNullOrWhiteSpace(TxtAiBgPrompt.Text) ? "ember" : TxtAiBgPrompt.Text.Trim();
            int seed = ConfigService.Current.AiAbstractBgSeed;
            ConfigService.Current.AiAbstractBgFavorites ??= new();
            bool exists = ConfigService.Current.AiAbstractBgFavorites.Exists(f =>
                f.Style.Equals(style, StringComparison.OrdinalIgnoreCase) &&
                f.Prompt.Equals(prompt, StringComparison.OrdinalIgnoreCase) &&
                f.Seed == seed);
            if (!exists)
            {
                ConfigService.Current.AiAbstractBgFavorites.Add(new GrouvyaDesktop.Models.AiBgFavorite
                {
                    Name = $"{(style == "Auto" ? "Ember Mesh" : style)} #{seed}",
                    Prompt = prompt,
                    Style = style,
                    Seed = seed
                });
                if (ConfigService.Current.AiAbstractBgFavorites.Count > 10)
                    ConfigService.Current.AiAbstractBgFavorites.RemoveAt(0);
                ConfigService.Save();
                BuildAiBgFavorites();
            }
        }

        private void AiBgPreviewBorder_MouseMove(object sender, MouseEventArgs e)
        {
            if (AiBgPreviewBorder.ActualWidth <= 0 || AiBgPreviewBorder.ActualHeight <= 0) return;
            var pos = e.GetPosition(AiBgPreviewBorder);
            double nx = (pos.X / AiBgPreviewBorder.ActualWidth) * 2.0 - 1.0;
            double ny = (pos.Y / AiBgPreviewBorder.ActualHeight) * 2.0 - 1.0;
            AiBackgroundGeneratorService.SetParallaxOffset(nx, ny);
        }

        private void AiBgPreviewBorder_MouseLeave(object sender, MouseEventArgs e)
        {
            AiBackgroundGeneratorService.SetParallaxOffset(0, 0);
        }

        private void BtnRerollAiBg_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.AiAbstractBgSeed = Random.Shared.Next(1, 99999);
            ConfigService.Save();
            UpdateAiBgPreview();
            if (ConfigService.Current.EnableAiAbstractBg)
            {
                AiBackgroundGeneratorService.InvalidateCache();
                ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
            }
        }

        private void ChkAiAbstractBg_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.EnableAiAbstractBg = ChkAiAbstractBg.IsChecked == true;
            ConfigService.Save();
            UpdateAiBgPreview();
            AiBackgroundGeneratorService.InvalidateCache();
            ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
        }

        private void BtnGenerateAiBg_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.AiAbstractBgPrompt = string.IsNullOrWhiteSpace(TxtAiBgPrompt.Text)
                ? "ember"
                : TxtAiBgPrompt.Text.Trim();
            ConfigService.Current.AiAbstractBgSeed = Random.Shared.Next(1, 99999);
            ConfigService.Current.EnableAiAbstractBg = true;
            ConfigService.Save();

            _initializing = true;
            ChkAiAbstractBg.IsChecked = true;
            _initializing = false;

            UpdateAiBgPreview();
            AiBackgroundGeneratorService.InvalidateCache();
            ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
        }

        private void BtnReloadDesktopWallpaper_Click(object sender, RoutedEventArgs e)
        {
            DesktopWallpaperChanged?.Invoke();
            NotificationService.AddToast("Wallpaper", "Reloaded", "Desktop wallpaper refreshed.");
        }

        private void BtnClearDesktopWallpaper_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.DesktopWallpaperType = "None";
            ConfigService.Current.DesktopWallpaperSource = "";
            ConfigService.Current.DesktopWallpaperClearedByUser = true;
            ConfigService.Save();
            UpdateDesktopWallpaperStatus();
            DesktopWallpaperChanged?.Invoke();
        }

        private void BtnRestoreSmartDEWallpaper_Click(object sender, RoutedEventArgs e)
        {
            if (!SmartDeDefaultWallpaperService.TrySetAsDesktopWallpaper())
            {
                NotificationService.AddToast("Wallpaper", "Default wallpaper unavailable", "The built-in Smart DE wallpaper file is missing from this installation.");
                return;
            }

            ConfigService.Current.SyncWindowsBackgroundWithTheme = false;
            ConfigService.Save();
            _initializing = true;
            ChkSyncWindowsBgWithTheme.IsChecked = false;
            _initializing = false;
            UpdateDesktopWallpaperStatus();
            BuildBuiltInWallpapersGallery();
            DesktopWallpaperChanged?.Invoke();
            string chosenName = System.IO.Path.GetFileNameWithoutExtension(ConfigService.Current.DesktopWallpaperSource ?? "SmartDE-Concept");
            NotificationService.AddToast("Wallpaper", "Smart DE default restored", $"Auto-selected {chosenName} for your screen size.");
        }

        private void ChkAutoThemeSchedule_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.EnableAutoThemeSchedule = ChkAutoThemeSchedule.IsChecked == true;
            ConfigService.Save();
        }

        private void CmbScheduleTheme_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            if (CmbDayTheme.SelectedItem is string day) ConfigService.Current.DayThemeName = day;
            if (CmbNightTheme.SelectedItem is string night) ConfigService.Current.NightThemeName = night;
            ConfigService.Save();
        }

        private void BtnExportProfile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Title = "Export Smart DE Profile",
                Filter = "JSON Profile (*.json)|*.json",
                FileName = $"SmartDE-Profile-{DateTime.Now:yyyyMMdd}.json"
            };
            if (RunWithModalDialog(() => dlg.ShowDialog(this)) == true)
            {
                try
                {
                    ConfigService.ExportToFile(dlg.FileName);
                    NotificationService.AddToast("Smart DE", "Settings Exported",
                        "Run history, WSL startup commands and shared environment values were excluded.");
                }
                catch (Exception ex)
                {
                    NotificationService.AddToast("Smart DE", "Profile export failed", ex.Message);
                }
            }
        }

        private void BtnImportProfile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Import Smart DE Profile",
                Filter = "JSON Profile (*.json)|*.json"
            };
            if (RunWithModalDialog(() => dlg.ShowDialog(this)) != true) return;
            if (!ConfigService.ImportFromFile(dlg.FileName))
            {
                NotificationService.AddToast("Smart DE", "Profile import failed", $"{Path.GetFileName(dlg.FileName)} couldn't be imported. Your current settings were kept.");
                return;
            }
            {
                ApplyReplacedConfig();
                int pausedCommands = ConfigService.Current.CustomWidgets.Count(widget => widget.RequiresApproval) +
                                     ConfigService.Current.ScheduledTasks.Count(task => task.RequiresApproval);
                NotificationService.AddToast("Smart DE", "Settings Imported", (pausedCommands > 0
                    ? $"{Path.GetFileName(dlg.FileName)} · {pausedCommands} imported commands are paused for review."
                    : Path.GetFileName(dlg.FileName)) + " Local WSL integration, startup commands and environment settings were kept.");
            }
        }

        private void BtnOpenConfigDir_Click(object sender, RoutedEventArgs e)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop");
            Directory.CreateDirectory(dir);
            Win32ShellService.Launch("explorer.exe", $"\"{dir}\"");
        }

        private void BtnResetProfile_Click(object sender, RoutedEventArgs e)
        {
            if (EmberMessageDialog.Show(this, "Reset all Smart DE settings to factory defaults?", "Reset Settings",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "Settings", isDanger: true) != MessageBoxResult.Yes)
                return;

            ConfigService.ResetToDefaults();
            if (ConfigService.LastSaveError != null)
            {
                string saveError = ConfigService.LastSaveError;
                ConfigService.Load();
                NotificationService.AddToast("Smart DE", "Settings reset failed", saveError);
                return;
            }
            SmartDeDefaultWallpaperService.ApplyForFirstRun();
            ApplyReplacedConfig();
            NotificationService.AddToast("Smart DE", "Settings Reset", "All settings restored to defaults.");
        }

        private void ApplyReplacedConfig()
        {
            var cfg = ConfigService.Current;
            AiBackgroundGeneratorService.InvalidateCache();
            ThemeEngine.SetTheme(cfg.ThemeName, cfg.AccentColor, cfg.TransparencyPercent);
            ThemeEngine.SetCustomColors(cfg.UseCustomColors, cfg.CustomBgHex, cfg.CustomSurfaceHex, cfg.CustomTextHex, cfg.CustomBorderHex);
            ThemeEngine.SetBackgroundPicture(cfg.BackgroundImagePath, cfg.BackgroundImageBlendPercent);
            SyncControlsFromConfig();
            _initializing = true;
            try { LoadAiBgControls(); }
            finally { _initializing = false; }
            HotkeyService.RebindAll();
            try { WinKeyBlockService.ApplyFromConfig(); }
            catch (Exception ex) { AppLog.Write($"Settings: Win key reapply failed: {ex.Message}"); }
            try { Win32ShellService.SetAsDefaultFileManager(cfg.ReplaceWindowsExplorer); }
            catch (Exception ex) { AppLog.Write($"Settings: Explorer replacement reapply failed: {ex.Message}"); }
            try { GpuAccelerationService.ApplySettingsLive(); }
            catch (Exception ex) { AppLog.Write($"Settings: GPU settings reapply failed: {ex.Message}"); }
            try
            {
                if (cfg.UseWindowsShellIntegration)
                {
                    ShellCompatService.EnsureWindowsShellAvailable();
                    Win32ShellService.SetWindowsTaskbarVisible(false);
                    WindowsShellSurfaceService.Start();
                    WinKeyBlockService.SetEnabled(true);
                }
                else
                {
                    WindowsShellSurfaceService.Stop();
                    Win32ShellService.SetWindowsTaskbarVisible(true);
                    WinKeyBlockService.ApplyFromConfig();
                }
            }
            catch (Exception ex) { AppLog.Write($"Settings: desktop replacement reapply failed: {ex.Message}"); }
            AutoTilingService.IsEnabled = cfg.EnableAutoTiling;
            SyncLayoutStyleCombo();
            foreach (Window w in Application.Current.Windows.OfType<Window>().ToList())
            {
                if (w is TopBarWindow tb) tb.ApplyCompactMode();
                else if (w is DockWindow dw) dw.ApplyDockPreferences();
                else if (w is SecondaryDockWindow sd) sd.ApplyDockPreferences();
            }
            TraySettingsChanged?.Invoke();
            DesktopWidgetsToggled?.Invoke();
            DesktopIconsToggled?.Invoke();
            DesktopWallpaperChanged?.Invoke();
        }

        // 19.9.1: BtnEmojiFolderIcon_Click removed with its Tools-grid
        // button — duplicate of the sidebar BtnNavEmojiFolder_Click
        // above (both fired EmojiFolderIconRequested in this window).

        private void BtnRestartSmartDe_Click(object sender, RoutedEventArgs e)
        {
            if (System.Windows.Application.Current is App app) app.RestartDesktop();
        }

        private void SyncControlsFromConfig()
        {
            _initializing = true;
            try
            {
                SliderTransparency.Value = ConfigService.Current.TransparencyPercent;
                SliderImageBlend.Value = ConfigService.Current.BackgroundImageBlendPercent;
                ChkUseCustomColors.IsChecked = ConfigService.Current.UseCustomColors;
                ChkWindowsShellIntegration.IsChecked = ConfigService.Current.UseWindowsShellIntegration;
                ChkReplaceExplorer.IsChecked = ConfigService.Current.ReplaceWindowsExplorer;
                ChkWslSmartDeChrome.IsChecked = false;
                ChkWslSmartDeChrome.IsEnabled = false;
                ChkSnapAssist.IsChecked = ConfigService.Current.EnableSnapAssist;
                ChkWindowAnimations.IsChecked = ConfigService.Current.EnableWindowAnimations;
                ChkGpuAcceleration.IsChecked = ConfigService.Current.EnableGpuAcceleration;
                ChkGpuSurfaceCaching.IsChecked = ConfigService.Current.EnableGpuSurfaceCaching;
                ChkHighRefreshRateUi.IsChecked = ConfigService.Current.EnableHighRefreshRateUi;
                ChkWslGpuAcceleration.IsChecked = ConfigService.Current.EnableWslGpuAcceleration;
                InitGpuPreferenceUi();
                ChkAutoGameMode.IsChecked = ConfigService.Current.AutoGameModeOnFullscreen;
                ChkHotCorners.IsChecked = ConfigService.Current.EnableHotCorners;
                ChkStyleWindows.IsChecked = ConfigService.Current.StyleWindowsWithTheme;
                ChkBlockWinKey.IsChecked = ConfigService.Current.BlockWinKeyMenu;
                ApplyWindowsShellIntegrationControlState();
                RefreshServiceStatusUi();
                ChkTopBarCpu.IsChecked = ConfigService.Current.ShowTopBarCpu;
                ChkTopBarRam.IsChecked = ConfigService.Current.ShowTopBarRam;
                ChkTopBarNetSpeed.IsChecked = ConfigService.Current.ShowTopBarNetSpeed;
                ChkAutoAudioDuck.IsChecked = ConfigService.Current.EnableAutoAudioDucking;
                ChkMinimizeOthersOnFocus.IsChecked = ConfigService.Current.MinimizeOthersOnFocus;
                ChkCompactTopBar.IsChecked = ConfigService.Current.CompactTopBar;
                ChkCompactSettingsLayout.IsChecked = ConfigService.Current.CompactSettingsLayout;
                ApplySettingsCardDensity(ConfigService.Current.CompactSettingsLayout);
                ChkShowDesktopIcons.IsChecked = ConfigService.Current.ShowDesktopIcons;
                ChkShowStoreApps.IsChecked = ConfigService.Current.ShowStoreApps;
                ChkLockFences.IsChecked = ConfigService.Current.FencesLocked;
                SliderIconTintStrength.Value = Math.Clamp(ConfigService.Current.IconTintStrength, 0, 100);
                LblIconTintStrength.Text = $"Strength: {Math.Clamp(ConfigService.Current.IconTintStrength, 0, 100)}%";
                ChkMonochromeIcons.IsChecked = ConfigService.Current.UseMonochromeIcons;
            ChkClassicRetroMode.IsChecked = ConfigService.Current.ClassicRetroMode;
            ChkClassicRetroDark.IsChecked = ConfigService.Current.ClassicRetroDark;
            ChkClassicRetroDark.IsEnabled = ConfigService.Current.ClassicRetroMode;
            ChkSyncWindowsBgWithTheme.IsChecked = ConfigService.Current.SyncWindowsBackgroundWithTheme;
                ChkAiAbstractBg.IsChecked = ConfigService.Current.EnableAiAbstractBg;
                ChkAutoThemeSchedule.IsChecked = ConfigService.Current.EnableAutoThemeSchedule;
                ChkSmartDesktopStacks.IsChecked = ConfigService.Current.UseSmartDesktopCategories;
                ChkDesktopWidgets.IsChecked = ConfigService.Current.ShowDesktopWidgets;
            ChkAutoHideDock.IsChecked = ConfigService.Current.AutoHideDock;
            if (CmbDockSize.Items.Count == 0)
                foreach (var sz in new[] { "Compact (40px)", "Normal (50px)", "Large (60px)" }) CmbDockSize.Items.Add(sz);
            CmbDockSize.SelectedIndex = ConfigService.Current.DockIconSize <= 42 ? 0 : (ConfigService.Current.DockIconSize >= 58 ? 2 : 1);
                ChkSlideshow.IsChecked = ConfigService.Current.EnableWallpaperSlideshow;
                CmbWindowLayoutStyle.SelectedItem = ConfigService.Current.WindowLayoutStyle;
                CmbWindowBackdrop.SelectedItem = ConfigService.Current.WindowBackdropStyle;
                CmbDayTheme.SelectedItem = ConfigService.Current.DayThemeName;
                CmbNightTheme.SelectedItem = ConfigService.Current.NightThemeName;
                var hk = ConfigService.Current.Hotkeys;
                TxtHkSearch.Text = hk.StartSearch;
                TxtHkTerm.Text = hk.Terminal;
                TxtHkQuick.Text = hk.QuickSettings;
                TxtHkSwitch.Text = hk.WindowSwitcher;
                TxtHkClip.Text = hk.Clipboard;
                TxtHkColor.Text = hk.ColorPicker;
                TxtHkTop.Text = hk.AlwaysOnTop;
                TxtHkRun.Text = hk.RunDialog;
                var cfg = ConfigService.Current;
                CmbCornerTL.SelectedItem = cfg.HotCornerTopLeft;
                CmbCornerTR.SelectedItem = cfg.HotCornerTopRight;
                CmbCornerBL.SelectedItem = cfg.HotCornerBottomLeft;
                CmbCornerBR.SelectedItem = cfg.HotCornerBottomRight;
                ChkDesktopConnectedDrives.IsChecked = cfg.ShowConnectedDrivesOnDesktop;
                ChkDesktopNetworkDrives.IsChecked = cfg.ShowNetworkDrivesOnDesktop;
                ChkDesktopNetworkShares.IsChecked = cfg.ShowNetworkSharesOnDesktop;
                ChkWallpaperMute.IsChecked = cfg.DesktopWallpaperMuted;
                if (CmbWallpaperMonitor.Items.Count > 0)
                    CmbWallpaperMonitor.SelectedIndex = Math.Clamp(cfg.WallpaperMonitorIndex, 0, CmbWallpaperMonitor.Items.Count - 1);
                TxtAiBgPrompt.Text = cfg.AiAbstractBgPrompt;
                RenderSnapRules();
                RenderTextSnippets();
                RenderScheduledTasks();
                RenderWindowRules();
                RenderQuickScripts();
                BuildIconTintSwatches();
                UpdateDesktopWallpaperStatus();
            }
            finally
            {
                _initializing = false;
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            OnSliderSaveTimerTick(null, EventArgs.Empty);
            Hide();
        }
    }
}
