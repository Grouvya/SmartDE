using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;
using Microsoft.Win32;

namespace GrouvyaDesktop.Views
{
    public partial class SettingsWindow : Window
    {
        public event Action? DesktopIconsToggled;
        public event Action? IconTintChanged;
        public event Action? DesktopWidgetsToggled;
        public event Action? TraySettingsChanged;
        public event Action? NextWallpaperRequested;
        public event Action? DesktopWallpaperChanged;
        public event Action? EmojiFolderIconRequested;
        private bool _initializing = true;
        private int _activeTabIndex = 0;

        public SettingsWindow()
        {
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this, preferredWidth: 880, preferredHeight: 680);
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };

            SliderTransparency.Value = ConfigService.Current.TransparencyPercent;
            SliderImageBlend.Value = ConfigService.Current.BackgroundImageBlendPercent;
            ChkUseCustomColors.IsChecked = ConfigService.Current.UseCustomColors;
            ChkReplaceTaskbar.IsChecked = ConfigService.Current.ReplaceWindowsTaskbar;
            ChkReplaceExplorer.IsChecked = ConfigService.Current.ReplaceWindowsExplorer;
            ChkWslSmartDeChrome.IsChecked = ConfigService.Current.EnableWslSmartDeWindowChrome;
            LoadConnectorDistros();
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
            ChkStartWithWindows.IsChecked = ConfigService.Current.StartWithWindows;
            ChkBlockWinKey.IsChecked = ConfigService.Current.BlockWinKeyMenu;
            ChkTopBarCpu.IsChecked = ConfigService.Current.ShowTopBarCpu;
            ChkTopBarRam.IsChecked = ConfigService.Current.ShowTopBarRam;
            ChkTopBarNetSpeed.IsChecked = ConfigService.Current.ShowTopBarNetSpeed;
            ChkAutoAudioDuck.IsChecked = ConfigService.Current.EnableAutoAudioDucking;
            ChkMinimizeOthersOnFocus.IsChecked = ConfigService.Current.MinimizeOthersOnFocus;
            ChkCompactTopBar.IsChecked = ConfigService.Current.CompactTopBar;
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
            ChkAiAbstractBg.IsChecked = ConfigService.Current.EnableAiAbstractBg;
            TxtAiBgPrompt.Text = ConfigService.Current.AiAbstractBgPrompt;
            ChkWallpaperMute.IsChecked = ConfigService.Current.DesktopWallpaperMuted;
            ChkAutoThemeSchedule.IsChecked = ConfigService.Current.EnableAutoThemeSchedule;
            foreach (var k in ThemeEngine.Palettes.Keys)
            {
                CmbDayTheme.Items.Add(k);
                CmbNightTheme.Items.Add(k);
            }
            CmbDayTheme.SelectedItem = ConfigService.Current.DayThemeName;
            CmbNightTheme.SelectedItem = ConfigService.Current.NightThemeName;
            if (ConfigService.Current.DesktopWallpaperType.Equals("Webpage", StringComparison.OrdinalIgnoreCase))
                TxtWebWallpaperUrl.Text = ConfigService.Current.DesktopWallpaperSource;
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
            _initializing = false;

            BuildThemeButtons();
            BuildAccentButtons();
            BuildTraySettingsList();
            InitSnapRulesUi();
            InitWindowRulesAndScriptsUi();
            InitWindowLayoutStyleUi();
            RefreshServiceStatusUi();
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
                    BuildTraySettingsList();
                    UiAnimationHelper.AnimateFadeIn(this, 140);
                }
            };
            ThemeEngine.ThemeChanged += () => Dispatcher.BeginInvoke(() =>
            {
                ApplyTheme();
                BuildThemeButtons();
                BuildAccentButtons();
            });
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
                sp.Children.Add(new TextBlock { Text = p.Name, FontSize = 12, Foreground = surfFg, VerticalAlignment = VerticalAlignment.Center });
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
                sp.Children.Add(new TextBlock { Text = kv.Key, FontSize = 11.5 });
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
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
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
                ? "No picture selected"
                : Path.GetFileName(ThemeEngine.BackgroundImagePath);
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
            TxtTitle.Foreground = ThemeEngine.IsClassicRetroMode ? Brushes.Black : fg;
            RootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            RootBorder.CornerRadius = new CornerRadius(classic ? 10 : 16);
            RootBorder.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.48 };
            HeaderStrip.Background = classic ? ThemeEngine.BrushFromHex("#74B9DA") : ThemeEngine.SurfaceBrush;
            HeaderStrip.BorderBrush = ThemeEngine.BorderBrush;
            HeaderStrip.BorderThickness = classic ? new Thickness(0, 0, 0, 2) : new Thickness(1);
            HeaderStrip.CornerRadius = classic ? new CornerRadius(8, 8, 0, 0) : new CornerRadius(14);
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
            TxtWebWallpaperUrl.Background = ThemeEngine.SurfaceBrush;
            TxtWebWallpaperUrl.Foreground = fg;
            TxtWebWallpaperUrl.BorderBrush = ThemeEngine.BorderBrush;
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
            PreviewIconSearch.Source = ColorfulIconHelper.GetIcon("search");
            PreviewIconTerm.Source = ColorfulIconHelper.GetIcon("terminal");
            PreviewIconSettings.Source = ColorfulIconHelper.GetSettingsLogo();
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
            ChkReplaceTaskbar.Foreground = fg;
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
            ChkStartWithWindows.Foreground = fg;
            LblWinService.Foreground = fg;
            TxtServiceStatus.Foreground = fg;
            TxtServiceHint.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtRestoreExitNote.Foreground = ThemeEngine.TextSecondaryBrush;
            foreach (var b in new[] { BtnServiceInstall, BtnServiceUninstall })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = fg;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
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
                BtnDesktopPic, BtnDesktopVideo, BtnApplyWebWallpaper, BtnReloadDesktopWallpaper, BtnClearDesktopWallpaper,
                BtnBrowsePicture, BtnUseWallpaper, BtnAutoAccent, BtnClearPicture,
                BtnPickSlideshowFolder, BtnNextWallpaper,
                BtnExportTheme, BtnImportTheme,
                BtnTrayShowAll, BtnTrayHideAll, BtnTrayRefresh,
                BtnWinSettings, BtnControlPanel, BtnGodMode, BtnUserFolder, BtnExportProfile, BtnImportProfile, BtnOpenConfigDir, BtnResetProfile, BtnViewLog, BtnResetDesktopLayout, BtnRestartSmartDe, BtnRestoreExit })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = fg;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
            BtnDone.Background = ThemeEngine.AccentBrush;
            BtnDone.Foreground = ThemeEngine.ContrastOnAccentBrush;
        }

        private static string? PickColorHex(string initialHex)
        {
            var c = ThemeEngine.ParseColor(initialHex);
            using var dlg = new System.Windows.Forms.ColorDialog
            {
                FullOpen = true,
                Color = System.Drawing.Color.FromArgb(c.R, c.G, c.B)
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                return $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}";
            }
            return null;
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
            if (dlg.ShowDialog() == true)
            {
                ConfigService.Current.BackgroundImagePath = dlg.FileName;
                ConfigService.Save();
                ThemeEngine.SetBackgroundPicture(dlg.FileName, ConfigService.Current.BackgroundImageBlendPercent);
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
                    ThemeEngine.SetBackgroundPicture(wp, ConfigService.Current.BackgroundImageBlendPercent);
                }
            }
            catch { }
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
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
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
            ConfigService.Save();
            ThemeEngine.SetBackgroundPicture(null, val);
        }

        private void SliderTransparency_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_initializing) return;
            int val = (int)Math.Round(e.NewValue);
            ConfigService.Current.TransparencyPercent = val;
            ConfigService.Save();
            ThemeEngine.SetTheme(ThemeEngine.CurrentTheme, transparencyPercent: val);
        }

        private void ChkReplaceTaskbar_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            bool replace = ChkReplaceTaskbar.IsChecked == true;
            ConfigService.Current.ReplaceWindowsTaskbar = replace;
            ConfigService.Save();
            Win32ShellService.SetWindowsTaskbarVisible(!replace);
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

        private void BtnOpenFileManager_Click(object sender, RoutedEventArgs e)
        {
            (System.Windows.Application.Current as App)?.OpenFileManager();
        }

        private void ChkWslSmartDeChrome_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            WslAppHostService.SetEnabled(ChkWslSmartDeChrome.IsChecked == true);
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
                    CmbConnectorDistro.Items.Clear();
                    foreach (var d in distros) CmbConnectorDistro.Items.Add(d);
                    if (CmbConnectorDistro.Items.Count > 0)
                    {
                        CmbConnectorDistro.SelectedIndex = 0;
                        RefreshConnectorStatus();
                    }
                    else
                    {
                        TxtWslConnectorStatus.Text = "No WSL distros found";
                    }
                });
            });
        }

        private void RefreshConnectorStatus()
        {
            string? distro = CmbConnectorDistro.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(distro))
            {
                TxtWslConnectorStatus.Text = "No distro";
                return;
            }
            TxtWslConnectorStatus.Text = "Checking...";
            _ = System.Threading.Tasks.Task.Run(() =>
            {
                bool ok = WslService.IsConnectorInstalled(distro);
                Dispatcher.InvokeAsync(() =>
                {
                    TxtWslConnectorStatus.Text = ok ? "Connected (Installed)" : "Not Installed";
                    TxtWslConnectorStatus.Foreground = ok ? ThemeEngine.SuccessBrush : ThemeEngine.WarningBrush;
                });
            });
        }

        private void CmbConnectorDistro_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!_initializing) RefreshConnectorStatus();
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
            try
            {
                string? distro = CmbConnectorDistro.SelectedItem as string;
                await System.Threading.Tasks.Task.Run(() =>
                {
                    if (!string.IsNullOrWhiteSpace(distro) && !WslService.IsConnectorInstalled(distro))
                        WslService.InstallConnectorInDistro(distro);
                    WslService.ForceWslDefaultDesktopEnvironment(distro);
                    WslService.SyncThemeToWsl(distro);
                });
                RefreshConnectorStatus();
                NotificationService.AddToast("WSL Connector", "Default DE Forced", $"Forced Smart DE as the default desktop environment in {distro ?? "WSL"}.");
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("WSL Connector", "Force Default Failed", ex.Message);
            }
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
            WinKeyBlockService.SetEnabled(ConfigService.Current.BlockWinKeyMenu);
        }

        // 19.8.4 — the shell-service UI that used to live here
        // (SyncShellServiceUiState, ChkRunAsShellService_Changed,
        // BtnRollbackShell_Click, PerformRollback,
        // ChkServiceKeepRunning_Changed) was DELETED with shell mode
        // itself: there is no shell toggle and no rollback anymore.
        // 19.8.6 — one taskbar rule is back, at Nia's request:
        // "Restore Windows Taskbar & Exit" (BtnRestoreExit) is
        // disabled while the service is INSTALLED. RefreshServiceStatusUi
        // below manages its state (it runs on Settings open and after
        // every install/uninstall action, so the flip is live), and
        // the click handler routes through
        // App.RequestRestoreTaskbarShutdown(), which refuses at the
        // action level even if the button were somehow enabled.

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
                bool installed = state != SmartDeServiceState.NotInstalled;
                BtnServiceInstall.IsEnabled = !installed;
                BtnServiceUninstall.IsEnabled = installed;
                // 19.8.6 (Nia's rule): "Restore Windows Taskbar &
                // Exit" is disabled while the service is installed.
                // Same installed definition as ServiceManager.IsInstalled().
                BtnRestoreExit.IsEnabled = !installed;
                BtnRestoreExit.Opacity = installed ? 0.5 : 1.0;
                BtnRestoreExit.ToolTip = installed
                    ? "Disabled while the Smart DE service is installed. Uninstall the service to use this."
                    : null;
                TxtRestoreExitNote.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { TxtServiceStatus.Text = "Service status: Unknown"; }
        }

        private async void RunServiceAction(string modeArg, Func<(bool Ok, string Error)> direct, string actionName)
        {
            if (ServiceManager.IsAdministrator())
            {
                var (ok, err) = direct();
                if (!ok)
                    MessageBox.Show(err, $"Service {actionName} failed", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                // Not elevated: the action runs in an elevated copy of the exe
                // (Program.Main handles the mode argument). Approve the UAC prompt.
                if (!ServiceManager.RunElevatedMode(modeArg))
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
                RefreshServiceStatusUi();
            }
        }

        private void BtnServiceInstall_Click(object sender, RoutedEventArgs e)
        {
            // Write the shared config from THIS process first (it holds the
            // user's real settings); the elevated copy only creates it if missing.
            ServiceManager.WriteSharedConfig();
            RunServiceAction("--install-service", () =>
            {
                var r = ServiceManager.Install();
                if (r.Ok) ServiceManager.Start();
                return r;
            }, "install");
        }

        private void BtnServiceUninstall_Click(object sender, RoutedEventArgs e)
        {
            var res = MessageBox.Show(
                "Remove the Smart DE service? Smart DE will no longer start automatically when you sign in.",
                "Uninstall Windows Service", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (res != MessageBoxResult.Yes) return;
            RunServiceAction("--uninstall-service", () => ServiceManager.Uninstall(), "uninstall");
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
            ("Violet", "#7C3AED"), ("Sky", "#38BDF8"), ("Emerald", "#34D399"),
            ("Amber", "#F59E0B"), ("Rose", "#F43F5E"), ("Cyan", "#22D3EE")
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
            ConfigService.Save();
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
            ConfigService.Current.ScheduledTasks.Add(new Models.ScheduledTaskItem { TimeHHmm = tm, Command = cmd });
            ConfigService.Save();
            TxtSchedCmd.Text = "";
            RenderScheduledTasks();
            RenderTextSnippets();
        }

        private void RenderScheduledTasks()
        {
            SchedListPanel.Children.Clear();
            foreach (var t in ConfigService.Current.ScheduledTasks.ToList())
            {
                var captured = t;
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = $"{captured.TimeHHmm}  →  {captured.Command}", FontSize = 11.5, Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                var del = new Button { Content = "✕", Padding = new Thickness(6, 2, 6, 2), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                del.Click += (_, _) => { ConfigService.Current.ScheduledTasks.Remove(captured); ConfigService.Save(); RenderScheduledTasks(); };
                Grid.SetColumn(del, 1);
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
                row.Children.Add(new TextBlock { Text = $"{kv.Key}  →  {kv.Value}", FontSize = 11.5, Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                var del = new Button { Content = "✕", Padding = new Thickness(6, 2, 6, 2), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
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
            public string AccentColor { get; set; } = "#6200ea";
            public int TransparencyPercent { get; set; } = 15;
            public bool UseCustomColors { get; set; }
            public string CustomBgHex { get; set; } = "#1e1e2d";
            public string CustomSurfaceHex { get; set; } = "#2d2d3d";
            public string CustomTextHex { get; set; } = "#ffffff";
            public string CustomBorderHex { get; set; } = "#3d3d3d";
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
            if (dlg.ShowDialog() == true)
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
            }
        }

        private void BtnImportTheme_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Import GrouvyaDesktop Theme Pack",
                Filter = "Grouvya Theme (*.grouvyatheme;*.json)|*.grouvyatheme;*.json"
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    var dto = System.Text.Json.JsonSerializer.Deserialize<ThemePackDto>(File.ReadAllText(dlg.FileName));
                    if (dto == null) return;
                    ConfigService.Current.ThemeName = dto.ThemeName;
                    ConfigService.Current.AccentColor = dto.AccentColor;
                    ConfigService.Current.TransparencyPercent = dto.TransparencyPercent;
                    ConfigService.Current.UseCustomColors = dto.UseCustomColors;
                    ConfigService.Current.CustomBgHex = dto.CustomBgHex;
                    ConfigService.Current.CustomSurfaceHex = dto.CustomSurfaceHex;
                    ConfigService.Current.CustomTextHex = dto.CustomTextHex;
                    ConfigService.Current.CustomBorderHex = dto.CustomBorderHex;
                    ConfigService.Current.BackgroundImagePath = dto.BackgroundImagePath;
                    ConfigService.Current.BackgroundImageBlendPercent = dto.BackgroundImageBlendPercent;
                    ConfigService.Save();

                    ThemeEngine.SetTheme(dto.ThemeName, dto.AccentColor, dto.TransparencyPercent);
                    ThemeEngine.SetCustomColors(dto.UseCustomColors, dto.CustomBgHex, dto.CustomSurfaceHex, dto.CustomTextHex, dto.CustomBorderHex);
                    ThemeEngine.SetBackgroundPicture(dto.BackgroundImagePath, dto.BackgroundImageBlendPercent);
                }
                catch { }
            }
        }

        private void ChkStartWithWindows_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            bool enabled = ChkStartWithWindows.IsChecked == true;
            ConfigService.Current.StartWithWindows = enabled;
            ConfigService.Save();
            Win32ShellService.SetStartWithWindows(enabled);
        }

        private void ChkDockPrefs_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.AutoHideDock = ChkAutoHideDock.IsChecked == true;
            ConfigService.Save();
            foreach (Window w in Application.Current.Windows)
                if (w is DockWindow dw) dw.ApplyDockPreferences();
        }

        private void CmbDockSize_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing || CmbDockSize.SelectedIndex < 0) return;
            ConfigService.Current.DockIconSize = CmbDockSize.SelectedIndex == 0 ? 40 : (CmbDockSize.SelectedIndex == 2 ? 60 : 50);
            ConfigService.Save();
            foreach (Window w in Application.Current.Windows)
                if (w is DockWindow dw) dw.ApplyDockPreferences();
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

        private void BuildTraySettingsList()
        {
            TraySettingsPanel.Children.Clear();
            var items = TrayIconService.GetActiveTrayIcons();
            if (items.Count == 0)
            {
                TraySettingsPanel.Children.Add(new TextBlock
                {
                    Text = "No active tray icons detected.",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    FontSize = 11.5,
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
                    FontSize = 12,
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
            foreach (var item in TrayIconService.GetActiveTrayIcons())
            {
                if (!ConfigService.Current.TrayIconOrder.Any(p => p.Equals(item.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                    ConfigService.Current.TrayIconOrder.Add(item.ExecutablePath);
            }
            ConfigService.Save();
            BuildTraySettingsList();
            TraySettingsChanged?.Invoke();
        }

        private void BtnTrayHideAll_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.HiddenTrayIcons = TrayIconService.GetActiveTrayIcons()
                .Select(i => i.ExecutablePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            ConfigService.Save();
            BuildTraySettingsList();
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
                    FontSize = 12,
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
                    FontSize = 12,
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
            string proc = TxtRuleProc.Text.Trim();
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
                    FontSize = 12,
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

        private void HotkeyBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            e.Handled = true;
            if (sender is not TextBox tb) return;
            var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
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

            string keyName = key == System.Windows.Input.Key.Oem3 ? "`" : key.ToString();
            parts.Add(keyName);
            tb.Text = string.Join("+", parts);
        }

        private void BtnApplyHotkeys_Click(object sender, RoutedEventArgs e)
        {
            var hk = ConfigService.Current.Hotkeys;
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
            NotificationService.AddToast("Hotkeys", "Global Hotkeys Updated", "New shortcut bindings are now active.");
        }

        private void BtnResetHotkeys_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.Hotkeys = new Models.HotkeyBindingsConfig();
            ConfigService.Save();
            SyncControlsFromConfig();
            HotkeyService.RebindAll();
            NotificationService.AddToast("Hotkeys", "Defaults Restored", "Global hotkeys reset to defaults.");
        }

        private void BtnWinSettings_Click(object sender, RoutedEventArgs e) => Win32ShellService.OpenWindowsSettings();

        private void TxtSettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = TxtSettingsSearch.Text?.Trim() ?? "";
            TxtSettingsSearchPlaceholder.Visibility = string.IsNullOrEmpty(TxtSettingsSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (q.Length < 2) return;
            var tabs = new (int Index, FrameworkElement Panel)[]
            {
                (0, TabThemes), (1, TabWallpaper), (2, TabDesktop),
                (3, TabWindows), (4, TabTray), (5, TabScripts), (6, AboutOverlayPanel)
            };
            foreach (var (idx, panel) in tabs)
            {
                var match = FindMatchingControl(panel, q);
                if (match != null)
                {
                    ShowSettingsTab(idx);
                    Dispatcher.BeginInvoke(() => { try { match.BringIntoView(); } catch { } });
                    return;
                }
            }
        }

        private static FrameworkElement? FindMatchingControl(DependencyObject root, string query)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is CheckBox cb && cb.Content?.ToString()?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                    return cb;
                if (child is Button b && b.Content?.ToString()?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
                    return b;
                if (child is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text) && tb.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                    return tb;
                var nested = FindMatchingControl(child, query);
                if (nested != null) return nested;
            }
            return null;
        }

        private void BtnNav_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int idx))
                ShowSettingsTab(idx);
        }

        private void ShowSettingsTab(int idx)
        {
            _activeTabIndex = idx;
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
            BtnNavEmojiFolder.Background = ThemeEngine.SurfaceBrush;
            BtnNavEmojiFolder.Foreground = ThemeEngine.TextBrush;
            BtnNavEmojiFolder.BorderBrush = ThemeEngine.BorderBrush;
        }

        private void BtnPresetMinimal_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.ThemeName = "Dark";
            ConfigService.Current.AccentColor = "#38BDF8";
            ConfigService.Current.TransparencyPercent = 10;
            ConfigService.Current.ShowDesktopWidgets = false;
            ConfigService.Save();
            ThemeEngine.SetTheme("Dark", "#38BDF8", 10);
            DesktopWidgetsToggled?.Invoke();
            SyncControlsFromConfig();
            NotificationService.AddToast("Preset Applied", "Minimalist", "Clean dark theme with subtle transparency.");
        }

        private void BtnPresetProd_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.ThemeName = "Dark";
            ConfigService.Current.AccentColor = "#8B5CF6";
            ConfigService.Current.TransparencyPercent = 18;
            ConfigService.Current.ShowDesktopWidgets = true;
            ConfigService.Current.EnableSnapAssist = true;
            ConfigService.Save();
            ThemeEngine.SetTheme("Dark", "#8B5CF6", 18);
            DesktopWidgetsToggled?.Invoke();
            SyncControlsFromConfig();
            NotificationService.AddToast("Preset Applied", "Productivity", "Widgets, Snap Assist, and Violet accent enabled.");
        }

        private void BtnPresetGlass_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.ThemeName = "Shattered Glass";
            ConfigService.Current.AccentColor = "#60CDFF";
            ConfigService.Current.TransparencyPercent = 28;
            ConfigService.Save();
            ThemeEngine.SetTheme("Shattered Glass", "#60CDFF", 28);
            SyncControlsFromConfig();
            NotificationService.AddToast("Preset Applied", "Glass Studio", "Shattered Glass theme with 28% translucency.");
        }

        private void BtnNavEmojiFolder_Click(object sender, RoutedEventArgs e) => EmojiFolderIconRequested?.Invoke();

        // 19.9.1: BtnOpenAbout_Click (the header "About Me" button) was
        // removed with its button — it duplicated the sidebar About Me
        // nav item, which reaches the same view via ShowSettingsTab(6).

        private void BtnAboutDonate_Click(object sender, RoutedEventArgs e) => Win32ShellService.Launch("https://www.revolut.me/grouvya");
        private void BtnAboutSite_Click(object sender, RoutedEventArgs e) => Win32ShellService.Launch("https://grouvya.site");

        private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TxtUpdateStatus.Text = "Checking GitHub for updates...";
                var (avail, tag, url, err) = await UpdateCheckerService.CheckForUpdateAsync();
                if (!string.IsNullOrEmpty(err))
                {
                    TxtUpdateStatus.Text = "Update check failed (click to open Releases)";
                    Win32ShellService.Launch(url);
                    return;
                }
                if (avail)
                {
                    string? setupUrl = UpdateCheckerService.LatestSetupDownloadUrl;
                    if (!string.IsNullOrEmpty(setupUrl))
                    {
                        TxtUpdateStatus.Text = $"Downloading {tag} installer...";
                        bool ok = await UpdateCheckerService.DownloadAndLaunchInstallerAsync(setupUrl);
                        if (ok)
                        {
                            TxtUpdateStatus.Text = $"Installer {tag} launched!";
                            NotificationService.AddToast("Smart DE Update", $"Installing {tag}", "Setup wizard started.");
                            return;
                        }
                    }
                    TxtUpdateStatus.Text = $"Update available: {tag} (opening Releases)";
                    NotificationService.AddToast("Smart DE Update", $"New Version {tag} Available", "Opening GitHub Releases.");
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
            if (dlg.ShowDialog() == true)
            {
                ConfigService.Current.DesktopWallpaperType = "Picture";
                ConfigService.Current.DesktopWallpaperSource = dlg.FileName;
                ConfigService.Save();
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
            if (dlg.ShowDialog() == true)
            {
                ConfigService.Current.DesktopWallpaperType = "Video";
                ConfigService.Current.DesktopWallpaperSource = dlg.FileName;
                ConfigService.Save();
                UpdateDesktopWallpaperStatus();
                DesktopWallpaperChanged?.Invoke();
            }
        }

        private void BtnApplyWebWallpaper_Click(object sender, RoutedEventArgs e)
        {
            string url = TxtWebWallpaperUrl.Text.Trim();
            if (string.IsNullOrEmpty(url)) return;
            ConfigService.Current.DesktopWallpaperType = "Webpage";
            ConfigService.Current.DesktopWallpaperSource = url;
            ConfigService.Save();
            UpdateDesktopWallpaperStatus();
            DesktopWallpaperChanged?.Invoke();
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

        private void ChkAiAbstractBg_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.EnableAiAbstractBg = ChkAiAbstractBg.IsChecked == true;
            ConfigService.Save();
            AiBackgroundGeneratorService.InvalidateCache();
            ThemeEngine.SetTheme(ThemeEngine.CurrentTheme);
        }

        private void BtnGenerateAiBg_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.AiAbstractBgPrompt = string.IsNullOrWhiteSpace(TxtAiBgPrompt.Text)
                ? $"abstract-{Random.Shared.Next(100, 999)}"
                : TxtAiBgPrompt.Text.Trim();
            ConfigService.Current.EnableAiAbstractBg = true;
            ConfigService.Save();

            _initializing = true;
            ChkAiAbstractBg.IsChecked = true;
            _initializing = false;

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
            ConfigService.Save();
            TxtWebWallpaperUrl.Text = "";
            UpdateDesktopWallpaperStatus();
            DesktopWallpaperChanged?.Invoke();
        }
        private void BtnControlPanel_Click(object sender, RoutedEventArgs e) => Win32ShellService.OpenControlPanel();
        private void BtnGodMode_Click(object sender, RoutedEventArgs e) => Win32ShellService.OpenGodMode();
        private void BtnUserFolder_Click(object sender, RoutedEventArgs e) => Win32ShellService.OpenUserFolder();
        private void BtnRestoreExit_Click(object sender, RoutedEventArgs e) => App.RequestRestoreTaskbarShutdown();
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
            if (dlg.ShowDialog() == true)
            {
                ConfigService.ExportToFile(dlg.FileName);
                NotificationService.AddToast("Smart DE", "Settings Exported", Path.GetFileName(dlg.FileName));
            }
        }

        private void BtnImportProfile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Import Smart DE Profile",
                Filter = "JSON Profile (*.json)|*.json"
            };
            if (dlg.ShowDialog() == true && ConfigService.ImportFromFile(dlg.FileName))
            {
                SyncControlsFromConfig();
                ThemeEngine.SetTheme(ConfigService.Current.ThemeName, ConfigService.Current.AccentColor, ConfigService.Current.TransparencyPercent);
                TraySettingsChanged?.Invoke();
                DesktopIconsToggled?.Invoke();
                DesktopWallpaperChanged?.Invoke();
                NotificationService.AddToast("Smart DE", "Settings Imported", Path.GetFileName(dlg.FileName));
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
            if (MessageBox.Show(this, "Reset all Smart DE settings to factory defaults?", "Reset Settings",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            ConfigService.ResetToDefaults();
            SyncControlsFromConfig();
            ThemeEngine.SetCustomColors(false);
            ThemeEngine.SetTheme(ConfigService.Current.ThemeName, ConfigService.Current.AccentColor, ConfigService.Current.TransparencyPercent);
            TraySettingsChanged?.Invoke();
            DesktopIconsToggled?.Invoke();
            DesktopWallpaperChanged?.Invoke();
            NotificationService.AddToast("Smart DE", "Settings Reset", "All settings restored to defaults.");
        }

        // 19.9.1: BtnEmojiFolderIcon_Click removed with its Tools-grid
        // button — duplicate of the sidebar BtnNavEmojiFolder_Click
        // above (both fired EmojiFolderIconRequested in this window).

        private void BtnRestartSmartDe_Click(object sender, RoutedEventArgs e)
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                Win32ShellService.Launch(exe, "--replace");
                App.RequestShutdown();
            }
        }

        private void SyncControlsFromConfig()
        {
            _initializing = true;
            try
            {
                SliderTransparency.Value = ConfigService.Current.TransparencyPercent;
                SliderImageBlend.Value = ConfigService.Current.BackgroundImageBlendPercent;
                ChkUseCustomColors.IsChecked = ConfigService.Current.UseCustomColors;
                ChkReplaceTaskbar.IsChecked = ConfigService.Current.ReplaceWindowsTaskbar;
                ChkReplaceExplorer.IsChecked = ConfigService.Current.ReplaceWindowsExplorer;
                ChkWslSmartDeChrome.IsChecked = ConfigService.Current.EnableWslSmartDeWindowChrome;
            LoadConnectorDistros();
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
                ChkStartWithWindows.IsChecked = ConfigService.Current.StartWithWindows;
                ChkBlockWinKey.IsChecked = ConfigService.Current.BlockWinKeyMenu;
                RefreshServiceStatusUi();
                ChkTopBarCpu.IsChecked = ConfigService.Current.ShowTopBarCpu;
                ChkTopBarRam.IsChecked = ConfigService.Current.ShowTopBarRam;
                ChkTopBarNetSpeed.IsChecked = ConfigService.Current.ShowTopBarNetSpeed;
                ChkAutoAudioDuck.IsChecked = ConfigService.Current.EnableAutoAudioDucking;
                ChkMinimizeOthersOnFocus.IsChecked = ConfigService.Current.MinimizeOthersOnFocus;
                ChkCompactTopBar.IsChecked = ConfigService.Current.CompactTopBar;
                ChkShowDesktopIcons.IsChecked = ConfigService.Current.ShowDesktopIcons;
                ChkShowStoreApps.IsChecked = ConfigService.Current.ShowStoreApps;
                ChkLockFences.IsChecked = ConfigService.Current.FencesLocked;
                SliderIconTintStrength.Value = Math.Clamp(ConfigService.Current.IconTintStrength, 0, 100);
                LblIconTintStrength.Text = $"Strength: {Math.Clamp(ConfigService.Current.IconTintStrength, 0, 100)}%";
                ChkMonochromeIcons.IsChecked = ConfigService.Current.UseMonochromeIcons;
            ChkClassicRetroMode.IsChecked = ConfigService.Current.ClassicRetroMode;
            ChkClassicRetroDark.IsChecked = ConfigService.Current.ClassicRetroDark;
            ChkClassicRetroDark.IsEnabled = ConfigService.Current.ClassicRetroMode;
                ChkAiAbstractBg.IsChecked = ConfigService.Current.EnableAiAbstractBg;
                ChkAutoThemeSchedule.IsChecked = ConfigService.Current.EnableAutoThemeSchedule;
                ChkSmartDesktopStacks.IsChecked = ConfigService.Current.UseSmartDesktopCategories;
                ChkDesktopWidgets.IsChecked = ConfigService.Current.ShowDesktopWidgets;
            ChkAutoHideDock.IsChecked = ConfigService.Current.AutoHideDock;
            if (CmbDockSize.Items.Count == 0)
                foreach (var sz in new[] { "Compact (40px)", "Normal (50px)", "Large (60px)" }) CmbDockSize.Items.Add(sz);
            CmbDockSize.SelectedIndex = ConfigService.Current.DockIconSize <= 42 ? 0 : (ConfigService.Current.DockIconSize >= 58 ? 2 : 1);
                UpdateDesktopWallpaperStatus();
            }
            finally
            {
                _initializing = false;
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Hide();
    }
}
