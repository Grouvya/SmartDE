using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Navigation;
using System.IO;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EmojiFolderIcon.Core;


namespace EmojiFolderIcon.UI
{
    public partial class MainWindow : Window
    {
        private readonly List<string> _selectedFolders = new();
        private string _selectedEmoji = "🚀";
        private string _selectedImage = "";
        private readonly EmojiConverter _converter = new();
        private readonly ShellManager _shellManager = new();
        private readonly OnlineIconService _onlineIconService = new();
        private readonly SettingsService _settingsService;
        private UserSettings _settings = new();
        private bool _initializing = true;
        private bool _settingsAvailable = true;
        private EmojiItemWithImage[] _allEmojiItems = Array.Empty<EmojiItemWithImage>();
        private string _selectedCategory = "";
        private bool _updatingEmojiList;
        private bool _updatingBackground;
        private CustomImageBackground _lastPreviewBackground = CustomImageBackground.Keep;
        private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
        private int _selectedImageWidth;
        private int _selectedImageHeight;
        private int _imageRotationDegrees;
        private bool _isPanningPreview;
        private System.Windows.Point _panStartPoint;
        private double _panStartCropX;
        private double _panStartCropY;
        private bool _isBusy;
        private CancellationTokenSource? _emojiRenderCts;
        private string? _customBadgeHex;
        private MonogramOptions? _selectedMonogram;
        private const int OnlinePageSize = 48;
        private readonly ObservableCollection<EmojiItemWithImage> _onlineCollection = new();
        private IReadOnlyList<OnlineIconResult> _onlineAllResults = Array.Empty<OnlineIconResult>();
        private int _onlineCurrentPage;
        private int _onlineLoadedThroughPage;
        private bool _isLoadingOnlinePage;
        private int _onlinePageGeneration;
        private string _onlineColorHex = "#5066D8";
        private CancellationTokenSource? _onlineSearchCts;
        private readonly DispatcherTimer _onlineSearchTimer = new() { Interval = TimeSpan.FromMilliseconds(380) };
        private bool _syncingOnlineQuery;

        public static readonly RoutedUICommand ApplyCommand = new("Apply", "Apply", typeof(MainWindow));
        public static readonly RoutedUICommand ExportCommand = new("Export", "Export", typeof(MainWindow));

        /// <summary>When hosted inside Smart DE, Quit/Close hides the window instead of shutting down Smart DE.</summary>
        public bool EmbeddedInHost { get; set; }
        public bool AllowHostClose { get; set; }
        public event Action? FolderIconChanged;
        public event Action<string>? HostThemeSelected;

        private HostThemeSnapshot? _hostTheme;
        private readonly List<(Window Dialog, Border RootBorder, Border HeaderBorder, TextBlock TitleText)> _openDialogs = new();

        public void OpenForHost(string? folderPath = null)
        {
            if (!string.IsNullOrWhiteSpace(folderPath) && Directory.Exists(folderPath))
                SelectStartupFolder(folderPath);
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width);
            Activate();
        }

        public void ApplyHostTheme(HostThemeSnapshot theme)
        {
            if (theme == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(() => ApplyHostTheme(theme));
                return;
            }

            _hostTheme = theme;
            Resources["WindowBackgroundBrush"] = theme.WindowBackground;
            Resources["AppBackground"] = theme.PanelBackground;
            Resources["InputBackgroundBrush"] = theme.InputBackgroundBrush;
            Resources["SurfaceBrush"] = theme.SurfaceBrush;
            Resources["SurfaceHoverBrush"] = theme.SurfaceHoverBrush;
            Resources["TextBrush"] = theme.TextBrush;
            Resources["SecondaryTextBrush"] = theme.SecondaryTextBrush;
            Resources["OutlineBrush"] = theme.OutlineBrush;
            Resources["AccentBrush"] = theme.AccentBrush;
            Resources["AccentGradientBrush"] = theme.AccentGradientBrush;
            Resources["AccentTextBrush"] = theme.AccentTextBrush;

            ApplyChromeStyleFromHost(theme);

            // Live-refresh any currently open child dialogs (Tools, System Icons, Presets, etc.)
            foreach (var entry in _openDialogs.ToArray())
            {
                try { ApplyThemeResourcesToDialog(entry.Dialog, entry.RootBorder, entry.HeaderBorder, entry.TitleText); }
                catch { }
            }
        }

        private void ApplyChromeStyleFromHost(HostThemeSnapshot theme)
        {
            if (RootBorder == null) return;
            bool classic = theme.IsClassicRetroMode;
            bool maximized = WindowState == WindowState.Maximized;
            RootBorder.CornerRadius = new CornerRadius(maximized ? 0 : (classic ? 10 : 16));
            RootBorder.BorderThickness = new Thickness(maximized ? 0 : (classic ? 2 : 1));
            RootBorder.Margin = new Thickness(maximized ? 0 : 8);
            RootBorder.Effect = maximized
                ? null
                : classic
                    ? new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = theme.IsClassicRetroDark ? System.Windows.Media.Color.FromRgb(116, 185, 218) : System.Windows.Media.Colors.Black,
                        BlurRadius = 0,
                        ShadowDepth = 4,
                        Direction = 315,
                        Opacity = 1.0
                    }
                    : new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = System.Windows.Media.Colors.Black,
                        BlurRadius = 24,
                        ShadowDepth = 6,
                        Opacity = 0.48
                    };
            if (TopHairline != null)
                TopHairline.Visibility = (classic || maximized) ? Visibility.Collapsed : Visibility.Visible;
            if (HeaderStrip != null)
            {
                double innerRadius = maximized ? 0 : (classic ? 8 : 15);
                HeaderStrip.CornerRadius = new CornerRadius(innerRadius, innerRadius, 0, 0);
                HeaderStrip.Background = classic
                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(116, 185, 218))
                    : theme.SurfaceBrush;
                HeaderStrip.BorderThickness = new Thickness(0, 0, 0, classic ? 2 : 1);
            }
            if (TxtWindowTitle != null)
                TxtWindowTitle.Foreground = classic ? System.Windows.Media.Brushes.Black : theme.TextBrush;
            if (TxtWindowSubtitle != null)
                TxtWindowSubtitle.Foreground = classic ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 30, 36)) : theme.SecondaryTextBrush;
        }

        public MainWindow() : this(new SettingsService()) { }

        public MainWindow(SettingsService settingsService)
        {
            CommandBindings.Add(new CommandBinding(ApplyCommand, (_, _) => BtnApply_Click(this, new RoutedEventArgs())));
            CommandBindings.Add(new CommandBinding(ExportCommand, (_, _) =>
            {
                try { ExportIconFile(); }
                catch (Exception ex) { ThemedMessageDialog.Show(ex.Message, "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Error); }
            }));
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            try { _settings = _settingsService.Load(); }
            catch (Exception ex)
            {
                _settingsAvailable = false;
                ThemedMessageDialog.Show($"Could not load preferences. They will not be overwritten: {ex.Message}",
                    "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            if (!string.IsNullOrEmpty(_settings.SelectedEmoji) && EmojiLibrary.All.Contains(_settings.SelectedEmoji))
                _selectedEmoji = _settings.SelectedEmoji;
            InitializeComponent();
            _previewTimer.Tick += (_, _) => { _previewTimer.Stop(); RefreshEditedPreview(); };
            _onlineSearchTimer.Tick += (_, _) =>
            {
                _onlineSearchTimer.Stop();
                if (_selectedCategory == "Online Icons")
                    _ = SearchOnlineIconsAsync();
            };
            LoadEmojis();
            LoadCategories();
            PortableIcons.IsChecked = _settings.PortableMode;
            ChkFolderBadge.IsChecked = _settings.FolderBadgeEnabled;
            SelectBadgeColor(_settings.FolderBadgeColor);
            if (_settings.SkinTone > 0 && _settings.SkinTone < SkinToneSelector.Items.Count)
            {
                SkinToneSelector.SelectedIndex = _settings.SkinTone;
                ApplySkinToneToGallery(_settings.SkinTone, rerender: true);
            }
            PreviewBackgroundSelector.SelectedIndex = _settings.BackgroundPreview switch { "White" => 1, "Black" => 2, _ => 0 };
            PreviewBackgroundChanged(PreviewBackgroundSelector, null!);
            RefreshCurrentPreview();
            UpdateFavoriteButton();
            UpdateFolderSummary();
            SizeChanged += (_, e) => UpdateResponsiveLayout(e.NewSize.Width);
            Loaded += (_, _) => UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width);
            StateChanged += (_, _) => UpdateWindowStateChrome();
            _initializing = false;
        }

        private void UpdateWindowStateChrome()
        {
            bool maximized = WindowState == WindowState.Maximized;
            if (BtnMaximize != null)
                BtnMaximize.Content = new Viewbox
                {
                    Width = 11,
                    Height = 11,
                    Child = new System.Windows.Shapes.Path
                    {
                        Data = Geometry.Parse(maximized
                            ? "M 2,4.5 H 8.5 V 11 H 2 Z M 4,4.5 V 2.5 H 10.5 V 9 H 8.5"
                            : "M 2,2 H 10 V 10 H 2 Z"),
                        Stroke = (System.Windows.Media.Brush)FindResource("TextBrush"),
                        StrokeThickness = 1.4,
                        StrokeLineJoin = PenLineJoin.Round
                    }
                };
            if (_hostTheme != null)
            {
                ApplyChromeStyleFromHost(_hostTheme);
            }
            else if (RootBorder != null)
            {
                RootBorder.Margin = new Thickness(maximized ? 0 : 8);
                RootBorder.CornerRadius = new CornerRadius(maximized ? 0 : 16);
                RootBorder.BorderThickness = new Thickness(maximized ? 0 : 1);
            }
        }

        private void UpdateResponsiveLayout(double width)
        {
            if (width <= 0 || double.IsNaN(width)) return;
            try
            {
                bool narrowHeader = width < 820;
                if (Step1SearchCol != null && Step1SearchPanel != null)
                {
                    if (narrowHeader)
                    {
                        Step1SearchCol.Width = new GridLength(0);
                        Grid.SetRow(Step1SearchPanel, 1);
                        Grid.SetColumn(Step1SearchPanel, 0);
                        Grid.SetColumnSpan(Step1SearchPanel, 2);
                        Step1SearchPanel.Margin = new Thickness(0, 8, 0, 0);
                    }
                    else
                    {
                        Step1SearchCol.Width = new GridLength(Math.Clamp(width * 0.28, 220, 320));
                        Grid.SetRow(Step1SearchPanel, 0);
                        Grid.SetColumn(Step1SearchPanel, 1);
                        Grid.SetColumnSpan(Step1SearchPanel, 1);
                        Step1SearchPanel.Margin = new Thickness(0);
                    }
                }

                bool stackMiddle = width < 840;
                if (PreviewCol != null && GalleryCard != null && PreviewCard != null)
                {
                    if (stackMiddle)
                    {
                        PreviewCol.Width = new GridLength(0);
                        Grid.SetColumnSpan(GalleryCard, 2);
                        GalleryCard.Margin = new Thickness(0);
                        Grid.SetRow(PreviewCard, 1);
                        Grid.SetColumn(PreviewCard, 0);
                        Grid.SetColumnSpan(PreviewCard, 2);
                        PreviewCard.Margin = new Thickness(0, 10, 0, 0);
                    }
                    else
                    {
                        PreviewCol.Width = new GridLength(Math.Clamp(width * 0.26, 256, 300));
                        Grid.SetColumnSpan(GalleryCard, 1);
                        GalleryCard.Margin = new Thickness(0, 0, 10, 0);
                        Grid.SetRow(PreviewCard, 0);
                        Grid.SetColumn(PreviewCard, 1);
                        Grid.SetColumnSpan(PreviewCard, 1);
                        PreviewCard.Margin = new Thickness(0);
                    }
                }

                bool stackStep2 = width < 860;
                if (Step2RightCol != null && Step2FoldersPanel != null && Step2ImagePanel != null)
                {
                    if (stackStep2)
                    {
                        Step2RightCol.Width = new GridLength(0);
                        Grid.SetColumnSpan(Step2FoldersPanel, 2);
                        Step2FoldersPanel.Margin = new Thickness(0);
                        Grid.SetRow(Step2ImagePanel, 1);
                        Grid.SetColumn(Step2ImagePanel, 0);
                        Grid.SetColumnSpan(Step2ImagePanel, 2);
                        Step2ImagePanel.Margin = new Thickness(0, 10, 0, 0);
                    }
                    else
                    {
                        Step2RightCol.Width = new GridLength(1, GridUnitType.Star);
                        Grid.SetColumnSpan(Step2FoldersPanel, 1);
                        Step2FoldersPanel.Margin = new Thickness(0, 0, 10, 0);
                        Grid.SetRow(Step2ImagePanel, 0);
                        Grid.SetColumn(Step2ImagePanel, 1);
                        Grid.SetColumnSpan(Step2ImagePanel, 1);
                        Step2ImagePanel.Margin = new Thickness(10, 0, 0, 0);
                    }
                }

                bool stackStep3 = width < 820;
                if (Step3InfoPanel != null && Step3ButtonsPanel != null)
                {
                    if (stackStep3)
                    {
                        Grid.SetColumnSpan(Step3InfoPanel, 2);
                        Grid.SetRow(Step3ButtonsPanel, 1);
                        Grid.SetColumn(Step3ButtonsPanel, 0);
                        Grid.SetColumnSpan(Step3ButtonsPanel, 2);
                        Step3ButtonsPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                        Step3ButtonsPanel.Margin = new Thickness(0, 8, 0, 0);
                    }
                    else
                    {
                        Grid.SetColumnSpan(Step3InfoPanel, 1);
                        Grid.SetRow(Step3ButtonsPanel, 0);
                        Grid.SetColumn(Step3ButtonsPanel, 1);
                        Grid.SetColumnSpan(Step3ButtonsPanel, 1);
                        Step3ButtonsPanel.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
                        Step3ButtonsPanel.Margin = new Thickness(0);
                    }
                }
            }
            catch { }
        }

        private void HeaderStrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                e.Handled = true;
                return;
            }
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void BtnMaximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

        private void ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (EmbeddedInHost && !AllowHostClose)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            _previewTimer.Stop();
            _onlineSearchTimer.Stop();
            var emojiCts = Interlocked.Exchange(ref _emojiRenderCts, null);
            if (emojiCts != null)
            {
                try { emojiCts.Cancel(); } catch (ObjectDisposedException) { }
                try { emojiCts.Dispose(); } catch (ObjectDisposedException) { }
            }
            var onlineCts = Interlocked.Exchange(ref _onlineSearchCts, null);
            if (onlineCts != null)
            {
                try { onlineCts.Cancel(); } catch (ObjectDisposedException) { }
                try { onlineCts.Dispose(); } catch (ObjectDisposedException) { }
            }
            base.OnClosed(e);
        }

        private CancellationToken GetSafeOnlineToken()
        {
            var cts = _onlineSearchCts;
            if (cts == null) return CancellationToken.None;
            try { return cts.Token; }
            catch (ObjectDisposedException) { return CancellationToken.None; }
        }

        private void LoadCategories()
        {
            var categories = EmojiLibrary.Categories.Select(c => c.Item1).Distinct().ToList();
            categories.InsertRange(0, new[] { "All", "Favorites", "Recent", "Online Icons", "Ember Folders", "Ember Badges", "Ember Work", "Ember Neon", "Ember Glass", "Ember Gradient", "Ember Pride", "Ember Seasonal", "Ember Metals", "Ember Cute", "Ember Retro", "Ember Minimal", "Ember Dark", "Ember Tech", "Ember Media", "Ember Games", "Ember Cyber", "Ember Crystal", "Ember Space", "Ember Nature" });
            CategoryTabs.ItemsSource = categories;
            CategoryTabs.SelectedItem = "All";
        }

        private static readonly (string FileName, string DisplayName)[] EmberNatureDefinitions =
        {
            ("nature-forest.png",   "Nature Forest Folder"),
            ("nature-moss.png",     "Nature Moss Folder"),
            ("nature-sage.png",     "Nature Sage Folder"),
            ("nature-fern.png",     "Nature Fern Folder"),
            ("nature-autumn.png",   "Nature Autumn Folder"),
            ("nature-cherry.png",   "Nature Cherry Blossom Folder"),
            ("nature-ocean.png",    "Nature Ocean Folder"),
            ("nature-sand.png",     "Nature Sand Dune Folder"),
            ("nature-meadow.png",   "Nature Meadow Folder"),
            ("nature-bamboo.png",   "Nature Bamboo Folder"),
            ("nature-lavender.png", "Nature Lavender Folder"),
            ("nature-pine.png",     "Nature Pine Folder"),
        };

        private EmojiItemWithImage[]? _emberNatureItems;

        private static readonly (string FileName, string DisplayName)[] EmberSpaceDefinitions =
        {
            ("space-nebula.png",    "Space Nebula Folder"),
            ("space-saturn.png",    "Space Saturn Ring Folder"),
            ("space-eclipse.png",   "Space Solar Eclipse Folder"),
            ("space-comet.png",     "Space Comet Ice Folder"),
            ("space-supernova.png", "Space Supernova Folder"),
            ("space-milkyway.png",  "Space Milky Way Folder"),
            ("space-mars.png",      "Space Mars Dust Folder"),
            ("space-uranus.png",    "Space Uranus Ice Folder"),
            ("space-pulsar.png",    "Space Pulsar Cyan Folder"),
            ("space-void.png",      "Space Void Galaxy Folder"),
            ("space-cluster.png",   "Space Star Cluster Folder"),
            ("space-aurora.png",    "Space Aurora Orbit Folder"),
        };

        private EmojiItemWithImage[]? _emberSpaceItems;

        private static readonly (string FileName, string DisplayName)[] EmberCrystalDefinitions =
        {
            ("crystal-amber.png",      "Crystal Amber Prism Folder"),
            ("crystal-rose.png",       "Crystal Rose Quartz Folder"),
            ("crystal-amethyst.png",   "Crystal Amethyst Folder"),
            ("crystal-sapphire.png",   "Crystal Sapphire Folder"),
            ("crystal-emerald.png",    "Crystal Emerald Cut Folder"),
            ("crystal-aquamarine.png", "Crystal Aquamarine Folder"),
            ("crystal-topaz.png",      "Crystal Topaz Folder"),
            ("crystal-ruby.png",       "Crystal Ruby Facet Folder"),
            ("crystal-obsidian.png",   "Crystal Obsidian Folder"),
            ("crystal-opal.png",       "Crystal Opal Mist Folder"),
            ("crystal-citrine.png",    "Crystal Citrine Folder"),
            ("crystal-diamond.png",    "Crystal Ice Diamond Folder"),
        };

        private EmojiItemWithImage[]? _emberCrystalItems;

        private static readonly (string FileName, string DisplayName)[] EmberCyberDefinitions =
        {
            ("cyber-coral.png",   "Cyber Circuit Coral Folder"),
            ("cyber-cyan.png",    "Cyber Circuit Cyan Folder"),
            ("cyber-mint.png",    "Cyber Circuit Mint Folder"),
            ("cyber-violet.png",  "Cyber Circuit Violet Folder"),
            ("cyber-magenta.png", "Cyber Circuit Magenta Folder"),
            ("cyber-gold.png",    "Cyber Circuit Gold Folder"),
            ("cyber-ice.png",     "Cyber Circuit Ice Folder"),
            ("cyber-lime.png",    "Cyber Circuit Lime Folder"),
            ("cyber-crimson.png", "Cyber Circuit Crimson Folder"),
            ("cyber-indigo.png",  "Cyber Circuit Indigo Folder"),
            ("cyber-amber.png",   "Cyber Circuit Amber Folder"),
            ("cyber-white.png",   "Cyber Circuit White Folder"),
        };

        private EmojiItemWithImage[]? _emberCyberItems;

        private static readonly (string FileName, string DisplayName)[] EmberGamesDefinitions =
        {
            ("game-pad.png",      "Games Controller Folder"),
            ("game-sword.png",    "Games RPG Sword Folder"),
            ("game-shield.png",   "Games Defense Shield Folder"),
            ("game-trophy.png",   "Games Trophy Achievements Folder"),
            ("game-dice.png",     "Games Tabletop Dice Folder"),
            ("game-joystick.png", "Games Arcade Joystick Folder"),
            ("game-target.png",   "Games FPS Target Folder"),
            ("game-heart.png",    "Games HP Heart Folder"),
            ("game-crown.png",    "Games Royale Crown Folder"),
            ("game-wheel.png",    "Games Racing Wheel Folder"),
            ("game-portal.png",   "Games Sci-Fi Portal Folder"),
            ("game-star.png",     "Games Bonus Star Folder"),
        };

        private EmojiItemWithImage[]? _emberGamesItems;

        private static readonly (string FileName, string DisplayName)[] EmberMediaDefinitions =
        {
            ("media-mic.png",        "Media Podcast Mic Folder"),
            ("media-headphones.png", "Media Headphones Folder"),
            ("media-film.png",       "Media Film Reel Folder"),
            ("media-camera.png",     "Media Camera Photo Folder"),
            ("media-vinyl.png",      "Media Vinyl Record Folder"),
            ("media-speaker.png",    "Media Speaker Audio Folder"),
            ("media-eq.png",         "Media Equalizer Sound Folder"),
            ("media-live.png",       "Media Live Stream Folder"),
            ("media-palette.png",    "Media Color Palette Folder"),
            ("media-timeline.png",   "Media Video Timeline Folder"),
            ("media-clapper.png",    "Media Clapperboard Folder"),
            ("media-stream.png",     "Media Broadcast Play Folder"),
        };

        private EmojiItemWithImage[]? _emberMediaItems;

        private static readonly (string FileName, string DisplayName)[] EmberTechDefinitions =
        {
            ("tech-git.png",    "Tech Git Branch Folder"),
            ("tech-docker.png", "Tech Docker Container Folder"),
            ("tech-db.png",     "Tech Database Folder"),
            ("tech-api.png",    "Tech API Network Folder"),
            ("tech-shield.png", "Tech Security Shield Folder"),
            ("tech-cpu.png",    "Tech CPU Chip Folder"),
            ("tech-ram.png",    "Tech RAM Memory Folder"),
            ("tech-gpu.png",    "Tech GPU Graphics Folder"),
            ("tech-wifi.png",   "Tech Wi-Fi Signal Folder"),
            ("tech-server.png", "Tech Server Rack Folder"),
            ("tech-bug.png",    "Tech Debug Bug Folder"),
            ("tech-rocket.png", "Tech Rocket Deploy Folder"),
        };

        private EmojiItemWithImage[]? _emberTechItems;

        private static readonly (string FileName, string DisplayName)[] EmberDarkDefinitions =
        {
            ("dark-coral.png",   "Dark Stealth Coral Folder"),
            ("dark-mint.png",    "Dark Stealth Mint Folder"),
            ("dark-sky.png",     "Dark Stealth Sky Folder"),
            ("dark-amber.png",   "Dark Stealth Amber Folder"),
            ("dark-violet.png",  "Dark Stealth Violet Folder"),
            ("dark-rose.png",    "Dark Stealth Rose Folder"),
            ("dark-crimson.png", "Dark Stealth Crimson Folder"),
            ("dark-emerald.png", "Dark Stealth Emerald Folder"),
            ("dark-ice.png",     "Dark Stealth Ice Folder"),
            ("dark-gold.png",    "Dark Stealth Gold Folder"),
            ("dark-lime.png",    "Dark Stealth Lime Folder"),
            ("dark-chrome.png",  "Dark Stealth Chrome Folder"),
        };

        private EmojiItemWithImage[]? _emberDarkItems;

        private static readonly (string FileName, string DisplayName)[] EmberMinimalDefinitions =
        {
            ("min-chalk.png",    "Minimal Chalk Outline Folder"),
            ("min-coral.png",    "Minimal Ember Coral Line Folder"),
            ("min-mint.png",     "Minimal Mint Wireframe Folder"),
            ("min-sky.png",      "Minimal Sky Blueprint Folder"),
            ("min-gold.png",     "Minimal Gold Hairline Folder"),
            ("min-lavender.png", "Minimal Lavender Outline Folder"),
            ("min-rose.png",     "Minimal Rose Hairline Folder"),
            ("min-sage.png",     "Minimal Sage Line Folder"),
            ("min-amber.png",    "Minimal Amber Wire Folder"),
            ("min-slate.png",    "Minimal Slate Outline Folder"),
            ("min-aqua.png",     "Minimal Aqua Outline Folder"),
            ("min-pearl.png",    "Minimal Pearl Outline Folder"),
        };

        private EmojiItemWithImage[]? _emberMinimalItems;

        private static readonly (string FileName, string DisplayName)[] EmberRetroDefinitions =
        {
            ("retro-amber.png",  "Retro Amber CRT Folder"),
            ("retro-mint.png",   "Retro Mint Terminal Folder"),
            ("retro-synth.png",  "Retro Synth Sunset Folder"),
            ("retro-arcade.png", "Retro Arcade Violet Folder"),
            ("retro-cream.png",  "Retro Cream Classic Folder"),
            ("retro-sage.png",   "Retro Sage Floppy Folder"),
            ("retro-coral.png",  "Retro Coral Tape Folder"),
            ("retro-cobalt.png", "Retro Cobalt BIOS Folder"),
            ("retro-rose95.png", "Retro Rose Quartz 95 Folder"),
            ("retro-dos.png",    "Retro Charcoal DOS Folder"),
            ("retro-gold.png",   "Retro Gold Cartridge Folder"),
            ("retro-matrix.png", "Retro Green Matrix Folder"),
        };

        private EmojiItemWithImage[]? _emberRetroItems;

        private static readonly (string FileName, string DisplayName)[] EmberCuteDefinitions =
        {
            ("cute-smile.png",   "Cute Smile Folder"),
            ("cute-paw.png",     "Cute Paw Print Folder"),
            ("cute-crown.png",   "Cute Crown Folder"),
            ("cute-bow.png",     "Cute Ribbon Bow Folder"),
            ("cute-clover.png",  "Cute Lucky Clover Folder"),
            ("cute-coffee.png",  "Cute Cozy Coffee Folder"),
            ("cute-sparkle.png", "Cute Sparkle Star Folder"),
            ("cute-rainbow.png", "Cute Rainbow Arc Folder"),
            ("cute-heart.png",   "Cute Sweet Heart Folder"),
            ("cute-diamond.png", "Cute Diamond Gem Folder"),
            ("cute-bolt.png",    "Cute Lightning Bolt Folder"),
            ("cute-note.png",    "Cute Music Note Folder"),
        };

        private EmojiItemWithImage[]? _emberCuteItems;

        private static readonly (string FileName, string DisplayName)[] EmberMetalsDefinitions =
        {
            ("metal-silver.png",    "Metal Brushed Silver Folder"),
            ("metal-rosegold.png",  "Metal Rose Gold Folder"),
            ("metal-titanium.png",  "Metal Titanium Folder"),
            ("metal-copper.png",    "Metal Copper Folder"),
            ("metal-champagne.png", "Metal Champagne Gold Folder"),
            ("metal-gunmetal.png",  "Metal Gunmetal Folder"),
            ("metal-platinum.png",  "Metal Platinum Folder"),
            ("metal-bronze.png",    "Metal Bronze Folder"),
            ("metal-cobalt.png",    "Metal Cobalt Steel Folder"),
            ("metal-mint.png",      "Metal Anodized Mint Folder"),
            ("metal-obsidian.png",  "Metal Obsidian Gold Folder"),
            ("metal-pearl.png",     "Metal Pearl Chrome Folder"),
        };

        private EmojiItemWithImage[]? _emberMetalsItems;

        private static readonly (string FileName, string DisplayName)[] EmberSeasonalDefinitions =
        {
            ("season-blossom.png",  "Seasonal Spring Blossom Folder"),
            ("season-summer.png",   "Seasonal Summer Sun Folder"),
            ("season-autumn.png",   "Seasonal Autumn Leaf Folder"),
            ("season-winter.png",   "Seasonal Winter Snow Folder"),
            ("season-moon.png",     "Seasonal Midnight Moon Folder"),
            ("season-sunrise.png",  "Seasonal Sunrise Glow Folder"),
            ("season-rain.png",     "Seasonal Rainy Day Folder"),
            ("season-breeze.png",   "Seasonal Ocean Breeze Folder"),
            ("season-pine.png",     "Seasonal Pine Forest Folder"),
            ("season-dune.png",     "Seasonal Desert Dune Folder"),
            ("season-lavender.png", "Seasonal Lavender Field Folder"),
            ("season-starry.png",   "Seasonal Starry Night Folder"),
        };

        private EmojiItemWithImage[]? _emberSeasonalItems;

        private static readonly (string FileName, string DisplayName)[] EmberPrideDefinitions =
        {
            ("pride-rainbow.png",     "Pride Rainbow Folder"),
            ("pride-trans.png",       "Pride Trans Folder"),
            ("pride-bi.png",          "Pride Bisexual Folder"),
            ("pride-pan.png",         "Pride Pansexual Folder"),
            ("pride-enby.png",        "Pride Non-Binary Folder"),
            ("pride-lesbian.png",     "Pride Lesbian Folder"),
            ("pride-ace.png",         "Pride Asexual Folder"),
            ("pride-aro.png",         "Pride Aromantic Folder"),
            ("pride-genderfluid.png", "Pride Genderfluid Folder"),
            ("pride-agender.png",     "Pride Agender Folder"),
            ("pride-omni.png",        "Pride Omnisexual Folder"),
            ("pride-pastel.png",      "Pride Pastel Rainbow Folder"),
        };

        private EmojiItemWithImage[]? _emberPrideItems;

        private static readonly (string FileName, string DisplayName)[] EmberGradientDefinitions =
        {
            ("grad-sunset.png",   "Gradient Sunset Folder"),
            ("grad-aurora.png",   "Gradient Aurora Folder"),
            ("grad-ocean.png",    "Gradient Ocean Folder"),
            ("grad-flamingo.png", "Gradient Flamingo Folder"),
            ("grad-forest.png",   "Gradient Forest Folder"),
            ("grad-berry.png",    "Gradient Berry Folder"),
            ("grad-solar.png",    "Gradient Solar Folder"),
            ("grad-twilight.png", "Gradient Twilight Folder"),
            ("grad-mango.png",    "Gradient Mango Folder"),
            ("grad-lagoon.png",   "Gradient Lagoon Folder"),
            ("grad-nebula.png",   "Gradient Nebula Folder"),
            ("grad-ember.png",    "Gradient Classic Ember Folder"),
        };

        private EmojiItemWithImage[]? _emberGradientItems;

        private static readonly (string FileName, string DisplayName)[] EmberGlassDefinitions =
        {
            ("glass-peach.png",      "Glass Peach Folder"),
            ("glass-mint.png",       "Glass Mint Folder"),
            ("glass-lavender.png",   "Glass Lavender Folder"),
            ("glass-sky.png",        "Glass Sky Folder"),
            ("glass-rose.png",       "Glass Rose Folder"),
            ("glass-butter.png",     "Glass Butter Folder"),
            ("glass-sage.png",       "Glass Sage Folder"),
            ("glass-periwinkle.png", "Glass Periwinkle Folder"),
            ("glass-apricot.png",    "Glass Apricot Folder"),
            ("glass-aqua.png",       "Glass Aqua Folder"),
            ("glass-lilac.png",      "Glass Lilac Folder"),
            ("glass-pearl.png",      "Glass Pearl Folder"),
        };

        private EmojiItemWithImage[]? _emberGlassItems;

        private static readonly (string FileName, string DisplayName)[] EmberNeonDefinitions =
        {
            ("neon-cyan.png",    "Neon Cyber Cyan Folder"),
            ("neon-violet.png",  "Neon Electric Violet Folder"),
            ("neon-magenta.png", "Neon Sunset Magenta Folder"),
            ("neon-lime.png",    "Neon Lime Pulse Folder"),
            ("neon-coral.png",   "Neon Coral Flare Folder"),
            ("neon-ice.png",     "Neon Ice Blue Folder"),
            ("neon-gold.png",    "Neon Solar Gold Folder"),
            ("neon-emerald.png", "Neon Emerald Glow Folder"),
            ("neon-crimson.png", "Neon Crimson Edge Folder"),
            ("neon-orchid.png",  "Neon Orchid Mist Folder"),
            ("neon-chrome.png",  "Neon Steel Chrome Folder"),
            ("neon-indigo.png",  "Neon Midnight Indigo Folder"),
        };

        private EmojiItemWithImage[]? _emberNeonItems;

        private static readonly (string FileName, string DisplayName)[] EmberWorkDefinitions =
        {
            ("work-projects.png",  "Ember Projects Briefcase Folder"),
            ("work-finance.png",   "Ember Finance Budget Folder"),
            ("work-school.png",    "Ember School Study Folder"),
            ("work-travel.png",    "Ember Travel Flight Folder"),
            ("work-archive.png",   "Ember Archive Box Folder"),
            ("work-analytics.png", "Ember Analytics Chart Folder"),
            ("work-web.png",       "Ember Web Globe Folder"),
            ("work-chat.png",      "Ember Chat Social Folder"),
            ("work-calendar.png",  "Ember Calendar Schedule Folder"),
            ("work-home.png",      "Ember Home Personal Folder"),
            ("work-tools.png",     "Ember Tools Utilities Folder"),
            ("work-lab.png",       "Ember Lab Experiments Folder"),
        };

        private EmojiItemWithImage[]? _emberWorkItems;

        private static readonly (string FileName, string DisplayName)[] EmberBadgeDefinitions =
        {
            ("badge-music.png",    "Ember Music Folder"),
            ("badge-pictures.png", "Ember Pictures Folder"),
            ("badge-video.png",    "Ember Video Folder"),
            ("badge-download.png", "Ember Downloads Folder"),
            ("badge-docs.png",     "Ember Documents Folder"),
            ("badge-zip.png",      "Ember Archive ZIP Folder"),
            ("badge-cloud.png",    "Ember Cloud Sync Folder"),
            ("badge-terminal.png", "Ember Terminal Shell Folder"),
            ("badge-ai.png",       "Ember AI Spark Folder"),
            ("badge-design.png",   "Ember Design Studio Folder"),
            ("badge-heart.png",    "Ember Favorites Heart Folder"),
            ("badge-star.png",     "Ember Starred Folder"),
        };

        private EmojiItemWithImage[]? _emberBadgeItems;

        private EmojiItemWithImage[] LoadFolderPackItems(
            ref EmojiItemWithImage[]? cache,
            (string FileName, string DisplayName)[] defs,
            string categoryName)
        {
            if (cache != null) return cache;
            var asm = typeof(MainWindow).Assembly;
            string outDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EmojiFolderIcon", "EmberFolders");
            try { Directory.CreateDirectory(outDir); } catch { }

            var list = new List<EmojiItemWithImage>();
            foreach (var (fileName, displayName) in defs)
            {
                string resName = $"EmojiFolderIcon.UI.FolderPack.{fileName}";
                string diskPath = Path.Combine(outDir, fileName);
                try
                {
                    if (!File.Exists(diskPath) || new FileInfo(diskPath).Length == 0)
                    {
                        using var res = asm.GetManifestResourceStream(resName);
                        if (res == null) continue;
                        using var fs = File.Create(diskPath);
                        res.CopyTo(fs);
                    }
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(diskPath, UriKind.Absolute);
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 128;
                    bmp.EndInit();
                    bmp.Freeze();

                    list.Add(new EmojiItemWithImage
                    {
                        Emoji = displayName,
                        Keyword = displayName,
                        Category = categoryName,
                        OnlineSvgPath = diskPath,
                        ColorfulImage = bmp
                    });
                }
                catch { }
            }
            cache = list.ToArray();
            return cache;
        }

        private static readonly (string FileName, string DisplayName)[] EmberFolderDefinitions =
        {
            ("ember-coral.png",    "Ember Coral Folder"),
            ("ember-mint.png",     "Ember Mint Folder"),
            ("ember-hearth.png",   "Ember Hearth Folder"),
            ("ember-dusk.png",     "Ember Dusk Folder"),
            ("ember-frost.png",    "Ember Frost Folder"),
            ("ember-obsidian.png", "Ember Obsidian Folder"),
            ("ember-rose.png",     "Ember Rose Folder"),
            ("ember-gold.png",     "Ember Gold Folder"),
            ("ember-dev.png",      "Ember Dev Code Folder"),
            ("ember-media.png",    "Ember Media Play Folder"),
            ("ember-games.png",    "Ember Gaming Folder"),
            ("ember-secure.png",   "Ember Vault Lock Folder"),
        };

        private EmojiItemWithImage[]? _emberFolderItems;

        private EmojiItemWithImage[] GetEmberFolderItems()
        {
            if (_emberFolderItems != null) return _emberFolderItems;
            var asm = typeof(MainWindow).Assembly;
            string outDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EmojiFolderIcon", "EmberFolders");
            try { Directory.CreateDirectory(outDir); } catch { }

            var list = new List<EmojiItemWithImage>();
            foreach (var (fileName, displayName) in EmberFolderDefinitions)
            {
                string resName = $"EmojiFolderIcon.UI.FolderPack.{fileName}";
                string diskPath = Path.Combine(outDir, fileName);
                try
                {
                    if (!File.Exists(diskPath) || new FileInfo(diskPath).Length == 0)
                    {
                        using var res = asm.GetManifestResourceStream(resName);
                        if (res == null) continue;
                        using var fs = File.Create(diskPath);
                        res.CopyTo(fs);
                    }
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(diskPath, UriKind.Absolute);
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 128;
                    bmp.EndInit();
                    bmp.Freeze();

                    list.Add(new EmojiItemWithImage
                    {
                        Emoji = displayName,
                        Keyword = displayName,
                        Category = "Ember Folders",
                        OnlineSvgPath = diskPath,
                        ColorfulImage = bmp
                    });
                }
                catch { }
            }
            _emberFolderItems = list.ToArray();
            return _emberFolderItems;
        }

        private void BtnQuit_Click(object? sender, RoutedEventArgs e)
        {
            if (EmbeddedInHost)
            {
                Hide();
                return;
            }
            System.Windows.Application.Current.Shutdown();
        }

        private void CreatorLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            OpenLink(e.Uri.AbsoluteUri);
            e.Handled = true;
        }

        private void BtnDonate_Click(object sender, RoutedEventArgs e)
        {
            OpenLink("https://revolut.me/grouvya");
        }

        private static void OpenLink(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                ThemedMessageDialog.Show($"Could not open the link: {ex.Message}", "Emoji Folder Icon",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void LoadEmojis(string? filter = "", string? category = "")
        {
            // Build complete emoji list immediately; render thumbnails asynchronously on a background thread.
            if (_allEmojiItems.Length == 0)
            {
                var items = new List<EmojiItemWithImage>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (cat, emojis, _) in EmojiLibrary.Categories)
                {
                    for (int i = 0; i < emojis.Length; i++)
                    {
                        if (!seen.Add(emojis[i])) continue;
                        items.Add(new EmojiItemWithImage
                        {
                            Emoji = emojis[i],
                            Keyword = EmojiSearch.GetName(emojis[i]),
                            Category = cat
                        });
                    }
                }
                _allEmojiItems = items.ToArray();
                for (int i = 0; i < Math.Min(36, _allEmojiItems.Length); i++)
                    _allEmojiItems[i].ColorfulImage = EmojiRenderer.RenderEmojiSource(_allEmojiItems[i].Emoji, 224);
                StartBackgroundEmojiRendering(_allEmojiItems);
            }

            // Filter by category
            if (category == "Online Icons")
            {
                _updatingEmojiList = true;
                try
                {
                    if (!ReferenceEquals(EmojiGrid.ItemsSource, _onlineCollection))
                        EmojiGrid.ItemsSource = _onlineCollection;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{_onlineCollection.Count} {(_onlineCollection.Count == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Folders")
            {
                var emberItems = GetEmberFolderItems();
                if (!string.IsNullOrEmpty(filter))
                    emberItems = emberItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = emberItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{emberItems.Length} {(emberItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Badges")
            {
                var badgeItems = LoadFolderPackItems(ref _emberBadgeItems, EmberBadgeDefinitions, "Ember Badges");
                if (!string.IsNullOrEmpty(filter))
                    badgeItems = badgeItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = badgeItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{badgeItems.Length} {(badgeItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Work")
            {
                var workItems = LoadFolderPackItems(ref _emberWorkItems, EmberWorkDefinitions, "Ember Work");
                if (!string.IsNullOrEmpty(filter))
                    workItems = workItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = workItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{workItems.Length} {(workItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Neon")
            {
                var neonItems = LoadFolderPackItems(ref _emberNeonItems, EmberNeonDefinitions, "Ember Neon");
                if (!string.IsNullOrEmpty(filter))
                    neonItems = neonItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = neonItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{neonItems.Length} {(neonItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Glass")
            {
                var glassItems = LoadFolderPackItems(ref _emberGlassItems, EmberGlassDefinitions, "Ember Glass");
                if (!string.IsNullOrEmpty(filter))
                    glassItems = glassItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = glassItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{glassItems.Length} {(glassItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Gradient")
            {
                var gradItems = LoadFolderPackItems(ref _emberGradientItems, EmberGradientDefinitions, "Ember Gradient");
                if (!string.IsNullOrEmpty(filter))
                    gradItems = gradItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = gradItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{gradItems.Length} {(gradItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Pride")
            {
                var prideItems = LoadFolderPackItems(ref _emberPrideItems, EmberPrideDefinitions, "Ember Pride");
                if (!string.IsNullOrEmpty(filter))
                    prideItems = prideItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = prideItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{prideItems.Length} {(prideItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Seasonal")
            {
                var seasonItems = LoadFolderPackItems(ref _emberSeasonalItems, EmberSeasonalDefinitions, "Ember Seasonal");
                if (!string.IsNullOrEmpty(filter))
                    seasonItems = seasonItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = seasonItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{seasonItems.Length} {(seasonItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Metals")
            {
                var metalItems = LoadFolderPackItems(ref _emberMetalsItems, EmberMetalsDefinitions, "Ember Metals");
                if (!string.IsNullOrEmpty(filter))
                    metalItems = metalItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = metalItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{metalItems.Length} {(metalItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Cute")
            {
                var cuteItems = LoadFolderPackItems(ref _emberCuteItems, EmberCuteDefinitions, "Ember Cute");
                if (!string.IsNullOrEmpty(filter))
                    cuteItems = cuteItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = cuteItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{cuteItems.Length} {(cuteItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Retro")
            {
                var retroItems = LoadFolderPackItems(ref _emberRetroItems, EmberRetroDefinitions, "Ember Retro");
                if (!string.IsNullOrEmpty(filter))
                    retroItems = retroItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = retroItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{retroItems.Length} {(retroItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Minimal")
            {
                var minItems = LoadFolderPackItems(ref _emberMinimalItems, EmberMinimalDefinitions, "Ember Minimal");
                if (!string.IsNullOrEmpty(filter))
                    minItems = minItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = minItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{minItems.Length} {(minItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Dark")
            {
                var darkItems = LoadFolderPackItems(ref _emberDarkItems, EmberDarkDefinitions, "Ember Dark");
                if (!string.IsNullOrEmpty(filter))
                    darkItems = darkItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = darkItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{darkItems.Length} {(darkItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Tech")
            {
                var techItems = LoadFolderPackItems(ref _emberTechItems, EmberTechDefinitions, "Ember Tech");
                if (!string.IsNullOrEmpty(filter))
                    techItems = techItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = techItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{techItems.Length} {(techItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Media")
            {
                var mediaItems = LoadFolderPackItems(ref _emberMediaItems, EmberMediaDefinitions, "Ember Media");
                if (!string.IsNullOrEmpty(filter))
                    mediaItems = mediaItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = mediaItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{mediaItems.Length} {(mediaItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Games")
            {
                var gameItems = LoadFolderPackItems(ref _emberGamesItems, EmberGamesDefinitions, "Ember Games");
                if (!string.IsNullOrEmpty(filter))
                    gameItems = gameItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = gameItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{gameItems.Length} {(gameItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Cyber")
            {
                var cyberItems = LoadFolderPackItems(ref _emberCyberItems, EmberCyberDefinitions, "Ember Cyber");
                if (!string.IsNullOrEmpty(filter))
                    cyberItems = cyberItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = cyberItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{cyberItems.Length} {(cyberItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Crystal")
            {
                var crystalItems = LoadFolderPackItems(ref _emberCrystalItems, EmberCrystalDefinitions, "Ember Crystal");
                if (!string.IsNullOrEmpty(filter))
                    crystalItems = crystalItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = crystalItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{crystalItems.Length} {(crystalItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Nature")
            {
                var natureItems = LoadFolderPackItems(ref _emberNatureItems, EmberNatureDefinitions, "Ember Nature");
                if (!string.IsNullOrEmpty(filter))
                    natureItems = natureItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = natureItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{natureItems.Length} {(natureItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            if (category == "Ember Space")
            {
                var spaceItems = LoadFolderPackItems(ref _emberSpaceItems, EmberSpaceDefinitions, "Ember Space");
                if (!string.IsNullOrEmpty(filter))
                    spaceItems = spaceItems.Where(e => e.Keyword.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
                _updatingEmojiList = true;
                try
                {
                    EmojiGrid.ItemsSource = spaceItems;
                    EmojiGrid.SelectedItem = null;
                }
                finally { _updatingEmojiList = false; }
                EmojiCount.Text = $"{spaceItems.Length} {(spaceItems.Length == 1 ? "icon" : "icons")}";
                return;
            }

            EmojiItemWithImage[] filtered;
            if (category is "Favorites" or "Recent")
            {
                var ordering = category == "Favorites" ? _settings.Favorites : _settings.RecentEmojis;
                var lookup = _allEmojiItems.GroupBy(item => item.Emoji).ToDictionary(group => group.Key, group => group.First());
                filtered = ordering.Where(lookup.ContainsKey).Select(emoji => lookup[emoji]).ToArray();
            }
            else if (!string.IsNullOrEmpty(category) && category != "All")
            {
                filtered = _allEmojiItems.Where(e => e.Category == category).ToArray();
            }
            else
            {
                filtered = _allEmojiItems;
            }

            // Filter emojis by search term and rank by relevance (skip for Online Icons, which uses TxtOnlineQuery)
            if (category != "Online Icons" && !string.IsNullOrEmpty(filter))
            {
                filtered = filtered
                    .Select(e => (Item: e, Score: EmojiSearch.GetMatchScore(e.Emoji, e.Category, filter)))
                    .Where(x => x.Score > 0)
                    .OrderByDescending(x => x.Score)
                    .Select(x => x.Item)
                    .ToArray();
            }

            // Ensure first visible items in filtered view are rendered immediately
            for (int i = 0; i < Math.Min(36, filtered.Length); i++)
            {
                if (filtered[i].ColorfulImage == null)
                    filtered[i].ColorfulImage = EmojiRenderer.RenderEmojiSource(filtered[i].Emoji, 224);
            }

            // Bind to grid and update counter
            _updatingEmojiList = true;
            try
            {
                EmojiGrid.ItemsSource = filtered;
                EmojiGrid.SelectedItem = string.IsNullOrEmpty(_selectedImage)
                    ? filtered.FirstOrDefault(item => item.Emoji == _selectedEmoji)
                    : null;
            }
            finally { _updatingEmojiList = false; }
            EmojiCount.Text = category == "Online Icons"
                ? $"{filtered.Length} {(filtered.Length == 1 ? "icon" : "icons")}"
                : $"{filtered.Length} {(filtered.Length == 1 ? "emoji" : "emojis")}";
        }

        private void TxtOnlineQuery_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _onlineSearchTimer.Stop();
                _ = SearchOnlineIconsAsync(TxtOnlineQuery.Text);
            }
        }

        private void BtnSearchOnline_Click(object sender, RoutedEventArgs e)
        {
            _onlineSearchTimer.Stop();
            _ = SearchOnlineIconsAsync(string.IsNullOrWhiteSpace(TxtOnlineQuery.Text) ? TxtSearch.Text : TxtOnlineQuery.Text);
        }

        private void OnlineSourceSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing || _selectedCategory != "Online Icons")
                return;
            string q = string.IsNullOrWhiteSpace(TxtOnlineQuery.Text) ? TxtSearch.Text : TxtOnlineQuery.Text;
            if (!string.IsNullOrWhiteSpace(q))
                _ = SearchOnlineIconsAsync(q);
        }

        private void BtnOnlineColor_Click(object sender, RoutedEventArgs e)
        {
            string? picked = PromptHexColor("Online icon tint color", _onlineColorHex);
            if (picked == null) return;
            _onlineColorHex = picked;
            TxtOnlineColorLabel.Text = $"Color: {_onlineColorHex}";
            string q = string.IsNullOrWhiteSpace(TxtOnlineQuery.Text) ? TxtSearch.Text : TxtOnlineQuery.Text;
            if (!string.IsNullOrWhiteSpace(q))
                _ = SearchOnlineIconsAsync(q);
        }

        private int TotalOnlinePages
            => _onlineAllResults.Count == 0 ? 0 : (_onlineAllResults.Count + OnlinePageSize - 1) / OnlinePageSize;

        private void UpdateOnlinePageBar()
        {
            if (OnlinePageBar == null) return;
            int totalPages = TotalOnlinePages;
            if (_selectedCategory != "Online Icons" || totalPages == 0)
            {
                OnlinePageBar.Visibility = Visibility.Collapsed;
                return;
            }
            OnlinePageBar.Visibility = Visibility.Visible;
            BtnOnlinePrevPage.IsEnabled = !_isLoadingOnlinePage && _onlineCurrentPage > 1;
            BtnOnlineNextPage.IsEnabled = !_isLoadingOnlinePage && _onlineLoadedThroughPage < totalPages;
            TxtOnlinePageInfo.Text = _onlineLoadedThroughPage > _onlineCurrentPage
                ? $"Pages {_onlineCurrentPage}–{_onlineLoadedThroughPage} / {totalPages}  ({_onlineCollection.Count} of {_onlineAllResults.Count} icons)"
                : $"Page {_onlineCurrentPage} / {totalPages}  ({_onlineAllResults.Count} icons — scroll down for more)";
        }

        private void BtnOnlinePrevPage_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingOnlinePage || _onlineCurrentPage <= 1) return;
            _ = LoadOnlinePageAsync(_onlineCurrentPage - 1, append: false, GetSafeOnlineToken());
        }

        private void BtnOnlineNextPage_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingOnlinePage || _onlineLoadedThroughPage >= TotalOnlinePages) return;
            _ = LoadOnlinePageAsync(_onlineLoadedThroughPage + 1, append: false, GetSafeOnlineToken());
        }

        private void EmojiGrid_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_selectedCategory != "Online Icons" || _isLoadingOnlinePage) return;
            if (e.VerticalChange <= 0 || e.ExtentHeight <= e.ViewportHeight) return;
            if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 48 && _onlineLoadedThroughPage < TotalOnlinePages)
            {
                _ = LoadOnlinePageAsync(_onlineLoadedThroughPage + 1, append: true, GetSafeOnlineToken());
            }
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T match) return match;
                var nested = FindVisualChild<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        private async Task SearchOnlineIconsAsync(string? overrideQuery = null)
        {
            string query = (overrideQuery ?? TxtOnlineQuery.Text ?? TxtSearch.Text)?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(query))
            {
                TxtOnlineStatus.Text = "Enter a keyword to search";
                return;
            }

            if (!_syncingOnlineQuery)
            {
                _syncingOnlineQuery = true;
                try
                {
                    if (!string.Equals(TxtOnlineQuery.Text, query, StringComparison.Ordinal))
                        TxtOnlineQuery.Text = query;
                }
                finally { _syncingOnlineQuery = false; }
            }

            _onlineSearchCts?.Cancel();
            _onlineSearchCts?.Dispose();
            var cts = _onlineSearchCts = new CancellationTokenSource();
            var token = cts.Token;

            BtnSearchOnline.IsEnabled = false;
            OnlineSearchProgress.Visibility = Visibility.Visible;
            TxtOnlineStatus.Text = "Searching…";
            try
            {
                var source = (OnlineIconSource)(OnlineSourceSelector?.SelectedIndex ?? 0);
                var results = await _onlineIconService.SearchAsync(query, source, 240, token);
                if (token.IsCancellationRequested) return;

                _onlineAllResults = results;
                _onlineCurrentPage = 0;
                _onlineLoadedThroughPage = 0;

                if (results.Count == 0)
                {
                    _onlineCollection.Clear();
                    LoadEmojis("", "Online Icons");
                    UpdateOnlinePageBar();
                    TxtOnlineStatus.Text = "No icons found — try another database or a broader search.";
                    return;
                }

                await LoadOnlinePageAsync(1, append: false, token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Online library unavailable: {ex.Message}");
                TxtOnlineStatus.Text = "Online library unavailable — check your network or choose a local image.";
            }
            finally
            {
                OnlineSearchProgress.Visibility = Visibility.Collapsed;
                if (!token.IsCancellationRequested)
                    BtnSearchOnline.IsEnabled = true;
            }
        }

        private async Task LoadOnlinePageAsync(int page, bool append, CancellationToken token)
        {
            int totalPages = TotalOnlinePages;
            if (page < 1 || page > totalPages) return;

            int generation = ++_onlinePageGeneration;
            _isLoadingOnlinePage = true;
            UpdateOnlinePageBar();
            TxtOnlineStatus.Text = $"Loading page {page}/{totalPages}...";
            try
            {
                var pageSlice = _onlineAllResults
                    .Skip((page - 1) * OnlinePageSize)
                    .Take(OnlinePageSize)
                    .ToList();

                string colorHex = _onlineColorHex;
                var svgMap = await _onlineIconService.DownloadSvgsBatchAsync(pageSlice, colorHex, token);
                if (token.IsCancellationRequested || generation != _onlinePageGeneration) return;

                var rendered = await Task.Run(() =>
                {
                    var list = new List<EmojiItemWithImage>(pageSlice.Count);
                    foreach (var res in pageSlice)
                    {
                        if (token.IsCancellationRequested) break;
                        if (!svgMap.TryGetValue(res.Id, out string? svgPath)) continue;
                        try
                        {
                            var bmp = _converter.RenderCustomImagePreview(svgPath, new CustomImageEditOptions(), 128);
                            list.Add(new EmojiItemWithImage
                            {
                                Emoji = "",
                                Keyword = $"[{res.SourceName}] {res.Id}",
                                Category = "Online Icons",
                                OnlineSvgPath = svgPath,
                                OnlineIconId = res.Id,
                                ColorfulImage = bmp
                            });
                        }
                        catch { /* Skip individual icons that fail to decode. */ }
                    }
                    return list.ToArray();
                }, token);
                if (token.IsCancellationRequested || generation != _onlinePageGeneration) return;

                if (append)
                {
                    foreach (var item in rendered)
                        _onlineCollection.Add(item);
                    _onlineLoadedThroughPage = page;
                    LoadEmojis("", "Online Icons");
                }
                else
                {
                    _onlineCollection.Clear();
                    foreach (var item in rendered)
                        _onlineCollection.Add(item);
                    _onlineCurrentPage = page;
                    _onlineLoadedThroughPage = page;
                    LoadEmojis("", "Online Icons");
                    FindVisualChild<ScrollViewer>(EmojiGrid)?.ScrollToTop();
                }

                TxtOnlineStatus.Text = _onlineCollection.Count > 0
                    ? $"{_onlineCollection.Count} of {_onlineAllResults.Count} loaded"
                    : "No compatible SVG icons found";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (generation == _onlinePageGeneration)
                {
                    TxtOnlineStatus.Text = "Page load failed";
                    ThemedMessageDialog.Show(this, $"Could not load icon page: {ex.Message}",
                        "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            finally
            {
                if (generation == _onlinePageGeneration)
                {
                    _isLoadingOnlinePage = false;
                    UpdateOnlinePageBar();
                }
            }
        }

        private void StartBackgroundEmojiRendering(EmojiItemWithImage[] items)
        {
            _emojiRenderCts?.Cancel();
            _emojiRenderCts?.Dispose();
            var cts = _emojiRenderCts = new CancellationTokenSource();
            var token = cts.Token;

            Task.Run(async () =>
            {
                const int batchSize = 32;
                var rendered = new List<(EmojiItemWithImage Item, System.Windows.Media.Imaging.BitmapSource Source)>(batchSize);
                for (int i = 0; i < items.Length; i++)
                {
                    if (token.IsCancellationRequested)
                        return;
                    var item = items[i];
                    if (item.ColorfulImage != null)
                        continue;
                    var source = EmojiRenderer.RenderEmojiSource(item.Emoji, 224);
                    rendered.Add((item, source));
                    if (rendered.Count >= batchSize || i == items.Length - 1)
                    {
                        var batch = rendered.ToArray();
                        rendered.Clear();
                        await Dispatcher.InvokeAsync(() =>
                        {
                            if (token.IsCancellationRequested)
                                return;
                            foreach (var (target, bmp) in batch)
                                target.ColorfulImage = bmp;
                        }, DispatcherPriority.Background);
                    }
                }
            }, token);
        }

        private void TxtSearch_TextChanged(object? sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            string query = TxtSearch.Text?.Trim() ?? "";
            if (_selectedCategory == "Online Icons")
            {
                if (!_syncingOnlineQuery)
                {
                    _syncingOnlineQuery = true;
                    try { TxtOnlineQuery.Text = query; }
                    finally { _syncingOnlineQuery = false; }
                }
                _onlineSearchTimer.Stop();
                if (!string.IsNullOrWhiteSpace(query))
                    _onlineSearchTimer.Start();
                return;
            }
            LoadEmojis(query, _selectedCategory);
        }

        private void UndoShortcut_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            if (Keyboard.FocusedElement is System.Windows.Controls.TextBox textBox)
            {
                textBox.Undo();
                e.Handled = true;
                return;
            }
            if (BtnUndo.IsEnabled)
                BtnUndo_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }

        private void FocusSearch_Executed(object sender, System.Windows.Input.ExecutedRoutedEventArgs e)
        {
            TxtSearch.Focus();
            TxtSearch.SelectAll();
            e.Handled = true;
        }

        private void PasteImage_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            if (Keyboard.FocusedElement is System.Windows.Controls.TextBox textBox)
            {
                textBox.Paste();
                e.Handled = true;
                return;
            }
            try
            {
                if (System.Windows.Clipboard.ContainsFileDropList())
                {
                    var files = System.Windows.Clipboard.GetFileDropList().Cast<string>().ToArray();
                    if (files.Length > 0)
                        HandleDroppedPaths(files);
                    e.Handled = true;
                    return;
                }
                if (System.Windows.Clipboard.ContainsImage())
                {
                    var image = System.Windows.Clipboard.GetImage();
                    if (image != null)
                    {
                        string dir = Path.Combine(Path.GetDirectoryName(_settingsService.FilePath)!, "clipboard");
                        Directory.CreateDirectory(dir);
                        string tempPath = Path.Combine(dir, $"paste_{Guid.NewGuid():N}.png");
                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                        using (var fs = File.Create(tempPath))
                            encoder.Save(fs);
                        SelectImage(tempPath);
                        e.Handled = true;
                    }
                }
            }
            catch (Exception ex)
            {
                ThemedMessageDialog.Show(this, $"Could not paste from clipboard: {ex.Message}",
                    "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
                e.Handled = true;
            }
        }

        private void SkinToneSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing || _allEmojiItems.Length == 0)
                return;
            int tone = SkinToneSelector.SelectedIndex;
            _settings.SkinTone = tone;
            SaveSettings();
            ApplySkinToneToGallery(tone, rerender: true);
        }

        private void ApplySkinToneToGallery(int tone, bool rerender)
        {
            // Stop any running background thumbnail worker BEFORE mutating Emoji / ColorfulImage on items.
            var prevCts = Interlocked.Exchange(ref _emojiRenderCts, null);
            if (prevCts != null)
            {
                try { prevCts.Cancel(); } catch (ObjectDisposedException) { }
                try { prevCts.Dispose(); } catch (ObjectDisposedException) { }
            }

            foreach (var item in _allEmojiItems)
            {
                string baseEmoji = item.BaseEmoji ??= item.Emoji;
                string toned = EmojiLibrary.ApplySkinTone(baseEmoji, tone);
                if (!string.Equals(item.Emoji, toned, StringComparison.Ordinal))
                {
                    item.Emoji = toned;
                    item.ColorfulImage = null!;
                }
            }
            if (rerender)
            {
                LoadEmojis(TxtSearch.Text?.Trim(), _selectedCategory);
                StartBackgroundEmojiRendering(_allEmojiItems);
            }
        }

        private void EmojiNav_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string section) return;
            foreach (var nb in new[] { NavEmojiGalleryBtn, NavOnlineIconsBtn, NavCustomImageBtn, NavFoldersBtn })
            {
                if (nb == btn)
                {
                    nb.SetResourceReference(BorderBrushProperty, "AccentBrush");
                    nb.SetResourceReference(ForegroundProperty, "AccentBrush");
                }
                else
                {
                    nb.SetResourceReference(BorderBrushProperty, "OutlineBrush");
                    nb.SetResourceReference(ForegroundProperty, "TextBrush");
                }
            }
            if (section == "gallery")
            {
                CategoryTabs.SelectedItem = "All";
                MainScroll.ScrollToHome();
            }
            else if (section == "online")
            {
                CategoryTabs.SelectedItem = "Online Icons";
                MainScroll.ScrollToHome();
            }
            else if (section == "image")
            {
                Step2ImagePanel.BringIntoView();
            }
            else if (section == "folders")
            {
                Step2FoldersPanel.BringIntoView();
            }
        }

        private void BtnOpenCropModal_Click(object sender, RoutedEventArgs e)
        {
            // Ember #274: dedicated 1070×604 Edit image crop workspace synced to the live editor controls.
            var dlg = CreateDialog("Edit image", 1070, 604);
            var root = new Grid { Margin = new Thickness(20) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var hdr = new TextBlock { Text = "Edit image", FontSize = 25, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 14) };
            hdr.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            root.Children.Add(hdr);

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(412) });
            Grid.SetRow(body, 1);

            var cropArea = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 18, 0), Padding = new Thickness(24) };
            cropArea.SetResourceReference(Border.BackgroundProperty, "InputBackgroundBrush");
            cropArea.SetResourceReference(Border.BorderBrushProperty, "OutlineBrush");
            var previewGrid = new Grid();
            var bigImg = new System.Windows.Controls.Image { Source = IconPreview.Source, Stretch = Stretch.Uniform, Margin = new Thickness(28) };
            var boundsBox = new Border { Margin = new Thickness(18), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), IsHitTestVisible = false };
            boundsBox.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            previewGrid.Children.Add(bigImg);
            previewGrid.Children.Add(boundsBox);
            cropArea.Child = previewGrid;
            body.Children.Add(cropArea);

            var controls = new StackPanel();
            int origCrop = CropSelector.SelectedIndex, origMask = MaskSelector.SelectedIndex;
            double origZoom = ZoomSlider.Value, origX = CropXSlider.Value, origY = CropYSlider.Value, origTol = ToleranceSlider.Value, origPad = PaddingSlider.Value;
            void RefreshBigPreview() { bigImg.Source = IconPreview.Source; }
            void AddLabeledSlider(string label, double min, double max, double val, Action<double> onChange)
            {
                var p = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
                var lbl = new TextBlock { Text = label, FontSize = 15, Margin = new Thickness(0, 0, 0, 3) };
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
                var sl = new Slider { Minimum = min, Maximum = max, Value = val };
                sl.ValueChanged += (_, args) => { onChange(args.NewValue); RefreshBigPreview(); };
                p.Children.Add(lbl);
                p.Children.Add(sl);
                controls.Children.Add(p);
            }
            var cropRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var fitBtn = new System.Windows.Controls.Button { Content = "Fit image", Style = (Style)FindResource("ActionButtonStyle"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
            var sqBtn = new System.Windows.Controls.Button { Content = "Square crop", Style = (Style)FindResource("ActionButtonStyle"), Padding = new Thickness(12, 6, 12, 6) };
            fitBtn.Click += (_, _) => { CropSelector.SelectedIndex = 0; RefreshBigPreview(); };
            sqBtn.Click += (_, _) => { CropSelector.SelectedIndex = 1; RefreshBigPreview(); };
            cropRow.Children.Add(fitBtn);
            cropRow.Children.Add(sqBtn);
            controls.Children.Add(cropRow);

            AddLabeledSlider("Zoom", 1, 4, ZoomSlider.Value, v => ZoomSlider.Value = v);
            AddLabeledSlider("Horizontal position", 0, 1, CropXSlider.Value, v => CropXSlider.Value = v);
            AddLabeledSlider("Vertical position", 0, 1, CropYSlider.Value, v => CropYSlider.Value = v);
            AddLabeledSlider("Remove background tolerance", 0, 100, ToleranceSlider.Value, v => ToleranceSlider.Value = v);
            AddLabeledSlider("Padding", 0, 30, PaddingSlider.Value, v => PaddingSlider.Value = v);

            var actionRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 14) };
            var rotBtn = new System.Windows.Controls.Button { Content = "Rotate 90°", Style = (Style)FindResource("ActionButtonStyle"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(12, 6, 12, 6) };
            rotBtn.Click += (_, _) => { BtnRotateImage_Click(sender, e); RefreshBigPreview(); };
            var rstBtn = new System.Windows.Controls.Button { Content = "Reset", Style = (Style)FindResource("ActionButtonStyle"), Padding = new Thickness(12, 6, 12, 6) };
            rstBtn.Click += (_, _) => { BtnResetImageEdits_Click(sender, e); RefreshBigPreview(); };
            actionRow.Children.Add(rotBtn);
            actionRow.Children.Add(rstBtn);
            controls.Children.Add(actionRow);

            var footer = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var cancel = new System.Windows.Controls.Button { Content = "Cancel", Style = (Style)FindResource("ActionButtonStyle"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(16, 7, 16, 7) };
            var apply = new System.Windows.Controls.Button { Content = "Apply", Style = (Style)FindResource("AccentButtonStyle"), Padding = new Thickness(18, 7, 18, 7) };
            cancel.Click += (_, _) =>
            {
                CropSelector.SelectedIndex = origCrop; MaskSelector.SelectedIndex = origMask;
                ZoomSlider.Value = origZoom; CropXSlider.Value = origX; CropYSlider.Value = origY;
                ToleranceSlider.Value = origTol; PaddingSlider.Value = origPad;
                dlg.Close();
            };
            apply.Click += (_, _) => dlg.Close();
            footer.Children.Add(cancel);
            footer.Children.Add(apply);
            controls.Children.Add(footer);

            Grid.SetColumn(controls, 1);
            body.Children.Add(controls);
            root.Children.Add(body);
            dlg.Content = root;
            dlg.ShowDialog();
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            TxtSearch.Clear();
            TxtSearch.Focus();
        }

        private void BtnResetGallery_Click(object sender, RoutedEventArgs e)
        {
            CategoryTabs.SelectedItem = "All";
            TxtSearch.Clear();
            TxtSearch.Focus();
        }

        private void CategoryTabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (CategoryTabs.SelectedItem is string category && TxtSearch != null)
            {
                _selectedCategory = category;
                if (OnlineIconBar != null)
                {
                    OnlineIconBar.Visibility = category == "Online Icons" ? Visibility.Visible : Visibility.Collapsed;
                }
                UpdateOnlinePageBar();
                LoadEmojis(TxtSearch.Text.Trim(), category);
                if (category == "Online Icons")
                {
                    string q = !string.IsNullOrWhiteSpace(TxtSearch.Text)
                        ? TxtSearch.Text.Trim()
                        : !string.IsNullOrWhiteSpace(TxtOnlineQuery.Text)
                            ? TxtOnlineQuery.Text.Trim()
                            : (_onlineCollection.Count == 0 ? "folder" : "");
                    if (!string.IsNullOrEmpty(q))
                        _ = SearchOnlineIconsAsync(q);
                }
            }
        }

        private void EmojiGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (!_updatingEmojiList && EmojiGrid.SelectedItem is EmojiItemWithImage item)
            {
                if (!string.IsNullOrEmpty(item.OnlineSvgPath))
                {
                    _updatingBackground = true;
                    try { BackgroundSelector.SelectedIndex = (int)CustomImageBackground.Keep; }
                    finally { _updatingBackground = false; }
                    try
                    {
                        SelectImage(item.OnlineSvgPath, autoDetect: false);
                        TxtIconName.Text = item.Keyword;
                    }
                    catch (Exception ex)
                    {
                        ThemedMessageDialog.Show($"Could not load online icon: {ex.Message}",
                            "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    return;
                }

                _selectedEmoji = item.Emoji;
                _selectedImage = "";
                _selectedMonogram = null;
                _previewTimer.Stop();
                BackgroundSelector.IsEnabled = false;
                ImageEditor.IsEnabled = false;
                ImageEditor.IsExpanded = false;
                TxtSelectedImage.Text = "Drop an image here";
                PreviewBackground.Cursor = System.Windows.Input.Cursors.Arrow;
                IconPreview.Source = _converter.RenderBitmapSource(item.Emoji, 512, GetFolderBadgeOptions());
                TxtPreview.Text = "Selected emoji";
                TxtIconName.Text = item.Keyword;
                _settings.SelectedEmoji = item.Emoji;
                _settings.AddRecentEmoji(item.Emoji);
                UpdateFavoriteButton();
                SaveSettings();
            }
        }

        private string? GetNonEmojiFavoriteName()
        {
            if (_selectedMonogram != null)
                return $"★ {_selectedMonogram.Text}";
            if (!string.IsNullOrEmpty(_selectedImage))
                return $"★ {Path.GetFileName(_selectedImage)}";
            return null;
        }

        private void BtnFavorite_Click(object? sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_selectedEmoji))
            {
                if (!_settings.RemoveFavorite(_selectedEmoji))
                    _settings.AddFavorite(_selectedEmoji);
                UpdateFavoriteButton();
                SaveSettings();
                if (_selectedCategory == "Favorites")
                    LoadEmojis(TxtSearch.Text.Trim(), _selectedCategory);
                return;
            }

            string? favName = GetNonEmojiFavoriteName();
            if (favName == null || !_settingsAvailable)
                return;

            try
            {
                var existing = _settings.Presets.FirstOrDefault(p => string.Equals(p.Name, favName, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    _settings.Presets.Remove(existing);
                }
                else
                {
                    byte[]? img = null;
                    if (!string.IsNullOrEmpty(_selectedImage))
                    {
                        if (!File.Exists(_selectedImage))
                            throw new FileNotFoundException("The selected image file is no longer available.", _selectedImage);
                        if (new FileInfo(_selectedImage).Length > 10 * 1024 * 1024)
                        {
                            ThemedMessageDialog.Show(this, "Favorite images must be 10 MB or smaller.", "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
                            return;
                        }
                        img = File.ReadAllBytes(_selectedImage);
                    }
                    _settings.Presets.Add(BuildCurrentPreset(favName, img));
                }
                UpdateFavoriteButton();
                SaveSettings();
            }
            catch (Exception ex)
            {
                ThemedMessageDialog.Show(this, $"Could not update favorite: {ex.Message}", "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void UpdateFavoriteButton()
        {
            if (!string.IsNullOrEmpty(_selectedEmoji))
            {
                BtnFavorite.IsEnabled = true;
                TxtFavoriteLabel.Text = _settings.Favorites.Contains(_selectedEmoji) ? "Remove favorite" : "Add favorite";
                return;
            }
            string? favName = GetNonEmojiFavoriteName();
            BtnFavorite.IsEnabled = favName != null;
            bool isSaved = favName != null && _settings.Presets.Any(p => string.Equals(p.Name, favName, StringComparison.OrdinalIgnoreCase));
            TxtFavoriteLabel.Text = isSaved ? "Remove favorite" : "Add favorite";
        }

        private void PortableIconsChanged(object sender, RoutedEventArgs e)
        {
            if (_initializing || PortableIcons == null)
                return;
            _settings.PortableMode = PortableIcons.IsChecked == true;
            SaveSettings();
        }

        private void SaveSettings()
        {
            if (_initializing || !_settingsAvailable)
                return;
            try { _settingsService.Save(_settings); }
            catch (Exception ex)
            {
                ThemedMessageDialog.Show($"Could not save preferences: {ex.Message}",
                    "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnSelectFolder_Click(object? sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Choose folder(s)",
                Multiselect = true
            };
            if (dialog.ShowDialog(this) == true && dialog.FolderNames.Length > 0)
            {
                _selectedFolders.Clear();
                foreach (string folder in dialog.FolderNames)
                    AddFolder(folder);
            }
        }

        private void BtnAddFolder_Click(object? sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Add folder(s)",
                Multiselect = true
            };
            if (dialog.ShowDialog(this) == true)
            {
                foreach (string folder in dialog.FolderNames)
                    AddFolder(folder);
            }
        }

        private void BtnRecentFolders_Click(object sender, RoutedEventArgs e)
        {
            var menu = new System.Windows.Controls.ContextMenu();
            var existing = _settings.RecentFolders.Where(Directory.Exists).ToList();
            if (existing.Count == 0)
            {
                menu.Items.Add(new System.Windows.Controls.MenuItem { Header = "(No recent folders)", IsEnabled = false });
            }
            else
            {
                foreach (string folder in existing)
                {
                    var item = new System.Windows.Controls.MenuItem { Header = folder };
                    item.Click += (_, _) => AddFolder(folder);
                    menu.Items.Add(item);
                }
                menu.Items.Add(new System.Windows.Controls.Separator());
                var clearItem = new System.Windows.Controls.MenuItem { Header = "Clear recent folders" };
                clearItem.Click += (_, _) =>
                {
                    _settings.RecentFolders.Clear();
                    SaveSettings();
                };
                menu.Items.Add(clearItem);
            }
            menu.PlacementTarget = BtnRecentFolders;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private sealed class FolderManageItem
        {
            public required string Path { get; init; }
            public required string Status { get; init; }
            public System.Windows.Media.Imaging.BitmapSource? Thumbnail { get; init; }
            public bool CanRestore { get; init; }
        }

        private void BtnManageFolders_Click(object? sender, RoutedEventArgs e)
        {
            var dialog = CreateDialog("Selected folders", 660, 420);
            var layout = new DockPanel { Margin = new Thickness(14) };
            var actions = new WrapPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var restoreOne = new System.Windows.Controls.Button { Content = "Restore selected", Style = (Style)FindResource("ActionButtonStyle"), Margin = new Thickness(0, 0, 8, 4), Padding = new Thickness(12, 6, 12, 6) };
            var remove = new System.Windows.Controls.Button { Content = "Remove selected", Style = (Style)FindResource("ActionButtonStyle"), Margin = new Thickness(0, 0, 8, 4), Padding = new Thickness(12, 6, 12, 6) };
            var clear = new System.Windows.Controls.Button { Content = "Clear all", Style = (Style)FindResource("ActionButtonStyle"), Margin = new Thickness(0, 0, 8, 4), Padding = new Thickness(12, 6, 12, 6) };
            var close = new System.Windows.Controls.Button { Content = "Done", Style = (Style)FindResource("AccentButtonStyle"), Margin = new Thickness(0, 0, 0, 4), Padding = new Thickness(14, 6, 14, 6) };

            List<FolderManageItem> BuildItems() => _selectedFolders.Select(p =>
            {
                var st = _shellManager.GetFolderIconStatus(p);
                var thumb = !string.IsNullOrEmpty(st.CurrentIconPath) ? LoadIcoThumbnail(st.CurrentIconPath) : null;
                string status = st.CanUndo ? "Custom (undo)" : st.HasRestoreRecord ? "Custom" : st.HasDesktopIni ? "desktop.ini" : "Default";
                return new FolderManageItem { Path = p, Status = status, Thumbnail = thumb, CanRestore = st.HasRestoreRecord };
            }).ToList();

            var folders = new System.Windows.Controls.ListBox { ItemsSource = BuildItems(), Margin = new Thickness(0, 0, 0, 10) };
            var rowFactory = new FrameworkElementFactory(typeof(DockPanel));
            var imgFactory = new FrameworkElementFactory(typeof(System.Windows.Controls.Image));
            imgFactory.SetBinding(System.Windows.Controls.Image.SourceProperty, new System.Windows.Data.Binding(nameof(FolderManageItem.Thumbnail)));
            imgFactory.SetValue(FrameworkElement.WidthProperty, 22.0);
            imgFactory.SetValue(FrameworkElement.HeightProperty, 22.0);
            imgFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 8, 2));
            imgFactory.SetValue(DockPanel.DockProperty, Dock.Left);
            var stFactory = new FrameworkElementFactory(typeof(TextBlock));
            stFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(FolderManageItem.Status)));
            stFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 0, 4, 0));
            stFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            stFactory.SetValue(TextBlock.ForegroundProperty, FindResource("SecondaryTextBrush"));
            stFactory.SetValue(DockPanel.DockProperty, Dock.Right);
            var pathFactory = new FrameworkElementFactory(typeof(TextBlock));
            pathFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(FolderManageItem.Path)));
            pathFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            pathFactory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            rowFactory.AppendChild(imgFactory);
            rowFactory.AppendChild(stFactory);
            rowFactory.AppendChild(pathFactory);
            folders.ItemTemplate = new DataTemplate { VisualTree = rowFactory };

            restoreOne.Click += (_, _) =>
            {
                if (folders.SelectedItem is FolderManageItem item && item.CanRestore)
                {
                    try
                    {
                        _shellManager.RemoveFolderIcon(item.Path);
                        _settings.RemoveCustomizedFolder(item.Path);
                        SaveSettings();
                        folders.ItemsSource = BuildItems();
                        UpdateFolderSummary();
                        FolderIconChanged?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        ThemedMessageDialog.Show(dialog, $"Could not restore folder icon: {ex.Message}",
                            "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
            };
            remove.Click += (_, _) =>
            {
                if (folders.SelectedItem is FolderManageItem item)
                {
                    _selectedFolders.Remove(item.Path);
                    folders.ItemsSource = BuildItems();
                    UpdateFolderSummary();
                }
            };
            clear.Click += (_, _) => { _selectedFolders.Clear(); folders.ItemsSource = BuildItems(); UpdateFolderSummary(); };
            close.Click += (_, _) => dialog.Close();
            actions.Children.Add(restoreOne);
            actions.Children.Add(remove);
            actions.Children.Add(clear);
            actions.Children.Add(close);
            DockPanel.SetDock(actions, Dock.Bottom);
            layout.Children.Add(actions);
            layout.Children.Add(folders);
            SetDialogBody(dialog, layout);
            dialog.ShowDialog();
        }

        private void UpdateFolderSummary()
        {
            TxtSelectedFolder.Text = _selectedFolders.Count switch
            {
                0 => "No folder selected",
                1 => FolderName(_selectedFolders[0]),
                _ => $"{_selectedFolders.Count} folders selected"
            };
            TxtSelectedFolder.ToolTip = string.Join(Environment.NewLine, _selectedFolders);

            if (_selectedFolders.Count == 0)
            {
                TxtFolderStatus.Text = "";
                TxtActionHint.Text = "Choose a folder to continue";
                if (CurrentFolderIconPreview != null)
                {
                    CurrentFolderIconPreview.Source = null;
                    CurrentFolderIconPreview.Visibility = Visibility.Collapsed;
                }
                if (ChkCompareCurrent != null)
                {
                    ChkCompareCurrent.IsChecked = false;
                    ChkCompareCurrent.Visibility = Visibility.Collapsed;
                }
                if (BtnUndo != null) BtnUndo.IsEnabled = false;
                if (BtnRemove != null) BtnRemove.IsEnabled = false;
                return;
            }

            var statuses = _selectedFolders.Select(f => _shellManager.GetFolderIconStatus(f)).ToList();
            bool anyRestore = statuses.Any(s => s.HasRestoreRecord);
            bool anyUndo = statuses.Any(s => s.CanUndo);
            bool anyIni = statuses.Any(s => s.HasDesktopIni);

            if (CurrentFolderIconPreview != null)
            {
                var thumb = _selectedFolders.Count == 1 && !string.IsNullOrEmpty(statuses[0].CurrentIconPath)
                    ? LoadIcoThumbnail(statuses[0].CurrentIconPath!)
                    : null;
                CurrentFolderIconPreview.Source = thumb;
                CurrentFolderIconPreview.Visibility = thumb != null ? Visibility.Visible : Visibility.Collapsed;
                if (ChkCompareCurrent != null)
                {
                    if (thumb == null) ChkCompareCurrent.IsChecked = false;
                    ChkCompareCurrent.Visibility = thumb != null ? Visibility.Visible : Visibility.Collapsed;
                }
            }

            if (BtnUndo != null) BtnUndo.IsEnabled = !_isBusy && (anyUndo || ChkIncludeSubfolders?.IsChecked == true);
            if (BtnRemove != null) BtnRemove.IsEnabled = !_isBusy && (anyRestore || ChkIncludeSubfolders?.IsChecked == true);

            TxtFolderStatus.Text = anyUndo ? "Custom icon applied (undo available)"
                : anyRestore ? "Restore record saved"
                : anyIni ? "Has desktop.ini (no app record)"
                : "Default folder icon";

            string subNote = ChkIncludeSubfolders?.IsChecked == true ? " (+ subfolders)" : "";
            TxtActionHint.Text = _selectedFolders.Count == 1
                ? $"Ready to apply to 1 folder{subNote}"
                : $"Ready to apply to {_selectedFolders.Count} folders{subNote}";

            static string FolderName(string path)
            {
                string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                return string.IsNullOrEmpty(name) ? path : name;
            }
        }

        private void IncludeSubfoldersChanged(object sender, RoutedEventArgs e)
        {
            if (!_initializing)
                UpdateFolderSummary();
        }

        private FolderBadgeOptions? GetFolderBadgeOptions()
        {
            if (ChkFolderBadge == null || ChkFolderBadge.IsChecked != true)
                return null;
            string hex = _customBadgeHex ?? (BadgeColorSelector?.SelectedItem as ComboBoxItem)?.Tag as string ?? "#F5C242";
            return new FolderBadgeOptions(true, hex);
        }

        private void SelectBadgeColor(string? hex)
        {
            if (BadgeColorSelector == null) return;
            _customBadgeHex = null;
            foreach (ComboBoxItem item in BadgeColorSelector.Items)
            {
                if (string.Equals(item.Tag as string, hex, StringComparison.OrdinalIgnoreCase))
                {
                    BadgeColorSelector.SelectedItem = item;
                    return;
                }
            }
            if (!string.IsNullOrWhiteSpace(hex) && SkiaSharp.SKColor.TryParse(hex, out _))
                _customBadgeHex = hex;
            BadgeColorSelector.SelectedIndex = 0;
        }

        private void BtnCustomBadgeColor_Click(object sender, RoutedEventArgs e)
        {
            string? input = PromptHexColor("Custom badge color", _customBadgeHex ?? "#F5C242");
            if (input == null) return;
            _customBadgeHex = input;
            ChkFolderBadge.IsChecked = true;
            _settings.FolderBadgeEnabled = true;
            _settings.FolderBadgeColor = input;
            SaveSettings();
            RefreshCurrentPreview();
        }

        private string? PickHexColor(string initialHex)
        {
            string? picked = null;
            var dlg = CreateDialog("Pick a color", 380, 232);
            var stack = new StackPanel { Margin = new Thickness(16) };
            stack.Children.Add(new TextBlock { Text = "Select a swatch or type a hex color:", Margin = new Thickness(0, 0, 0, 10) });

            var inputRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 12) };
            var preview = new Border { Width = 34, Height = 32, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 0) };
            preview.SetResourceReference(Border.BorderBrushProperty, "OutlineBrush");
            var box = new System.Windows.Controls.TextBox { Text = initialHex, MaxLength = 9, Height = 32, Style = (Style)FindResource("SearchBoxStyle") };
            void Sync()
            {
                if (SkiaSharp.SKColor.TryParse(box.Text.Trim(), out var sk))
                    preview.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(sk.Alpha, sk.Red, sk.Green, sk.Blue));
            }
            box.TextChanged += (_, _) => Sync();
            Sync();
            DockPanel.SetDock(preview, Dock.Left);
            inputRow.Children.Add(preview);
            inputRow.Children.Add(box);
            stack.Children.Add(inputRow);

            var swatches = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
            foreach (string hex in new[] { "#FFAD75", "#88DDC1", "#9EC8E1", "#CAB7F4", "#E3C980", "#FF938F", "#FAF7EF", "#B6B8B8", "#50392D", "#25282B", "#373B3F", "#191B1E" })
            {
                string h = hex;
                var col = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(h);
                var sw = new System.Windows.Controls.Button { Width = 24, Height = 24, Margin = new Thickness(0, 0, 6, 6), Background = new SolidColorBrush(col), BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand, ToolTip = h };
                sw.SetResourceReference(BorderBrushProperty, "OutlineBrush");
                sw.Click += (_, _) => box.Text = h;
                swatches.Children.Add(sw);
            }
            stack.Children.Add(swatches);

            var btns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
            var cancel = new System.Windows.Controls.Button { Content = "Cancel", Style = (Style)FindResource("ActionButtonStyle"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 6, 14, 6) };
            var ok = new System.Windows.Controls.Button { Content = "Apply", Style = (Style)FindResource("AccentButtonStyle"), Padding = new Thickness(16, 6, 16, 6) };
            cancel.Click += (_, _) => dlg.Close();
            ok.Click += (_, _) =>
            {
                string v = box.Text.Trim();
                if (!v.StartsWith("#")) v = "#" + v;
                if (SkiaSharp.SKColor.TryParse(v, out var sk)) { picked = $"#{sk.Red:X2}{sk.Green:X2}{sk.Blue:X2}"; dlg.Close(); }
            };
            btns.Children.Add(cancel);
            btns.Children.Add(ok);
            stack.Children.Add(btns);
            dlg.Content = stack;
            dlg.ShowDialog();
            return picked;
        }

        private string? PromptHexColor(string title, string initial)
        {
            var dialog = CreateDialog(title, 380, 185);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = "Enter a hex color (e.g. #4A90E2) or pick one:", Margin = new Thickness(0, 0, 0, 8) });
            var row = new DockPanel { LastChildFill = true };
            var pickBtn = new System.Windows.Controls.Button { Content = "Pick...", Style = (Style)FindResource("ActionButtonStyle"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(pickBtn, Dock.Right);
            var box = new System.Windows.Controls.TextBox { Text = initial, MaxLength = 9, Height = 32, Style = (Style)FindResource("SearchBoxStyle") };
            pickBtn.Click += (_, _) =>
            {
                string? picked = PickHexColor(box.Text.Trim());
                if (picked != null) box.Text = picked;
            };
            row.Children.Add(pickBtn);
            row.Children.Add(box);
            panel.Children.Add(row);
            var ok = new System.Windows.Controls.Button { Content = "Apply", Style = (Style)FindResource("AccentButtonStyle"), IsDefault = true, Margin = new Thickness(0, 12, 0, 0), Padding = new Thickness(14, 6, 14, 6), HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
            ok.Click += (_, _) =>
            {
                if (!SkiaSharp.SKColor.TryParse(box.Text.Trim(), out _))
                {
                    ThemedMessageDialog.Show("Invalid hex color. Use #RRGGBB.", "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                dialog.DialogResult = true;
            };
            panel.Children.Add(ok);
            SetDialogBody(dialog, new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            return dialog.ShowDialog() == true ? box.Text.Trim() : null;
        }

        private void FolderBadgeChanged(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            if (sender == BadgeColorSelector)
                _customBadgeHex = null;
            _settings.FolderBadgeEnabled = ChkFolderBadge.IsChecked == true;
            _settings.FolderBadgeColor = _customBadgeHex ?? (BadgeColorSelector.SelectedItem as ComboBoxItem)?.Tag as string ?? "#F5C242";
            SaveSettings();
            RefreshCurrentPreview();
        }

        private void ChkCompareCurrent_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            if (ChkCompareCurrent.IsChecked == true && CurrentFolderIconPreview.Source != null)
            {
                IconPreview.Source = CurrentFolderIconPreview.Source;
                TxtPreview.Text = "Current folder icon";
            }
            else
            {
                RefreshCurrentPreview();
            }
        }

        private void RefreshCurrentPreview()
        {
            if (_selectedMonogram != null)
            {
                IconPreview.Source = _converter.RenderMonogramPreview(_selectedMonogram, 512, GetFolderBadgeOptions());
                TxtPreview.Text = "Monogram icon";
                TxtIconName.Text = _selectedMonogram.Text;
            }
            else if (!string.IsNullOrEmpty(_selectedImage))
            {
                RefreshEditedPreview();
            }
            else if (!string.IsNullOrEmpty(_selectedEmoji))
            {
                IconPreview.Source = _converter.RenderBitmapSource(_selectedEmoji, 512, GetFolderBadgeOptions());
                TxtPreview.Text = "Selected emoji";
                TxtIconName.Text = EmojiSearch.GetName(_selectedEmoji);
            }
        }

        private void ImageEditorLayoutChanged(object sender, RoutedEventArgs e)
        {
            // WorkArea uses MinHeight bound to MainScroll.ViewportHeight so it expands
            // and scrolls cleanly when ImageEditor expands without rigid MinHeight clipping.
            if (ImageEditor?.IsExpanded == true && MainScroll != null)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    try { MainScroll.ScrollToEnd(); } catch { }
                }, DispatcherPriority.Loaded);
            }
        }

        private void PreviewBackgroundChanged(object sender, SelectionChangedEventArgs e)
        {
            if (PreviewBackground == null || PreviewBackgroundSelector == null)
                return;
            PreviewBackground.Background = PreviewBackgroundSelector.SelectedIndex switch
            {
                1 => System.Windows.Media.Brushes.White,
                2 => System.Windows.Media.Brushes.Black,
                _ => (System.Windows.Media.Brush)FindResource("TransparencyBrush")
            };
            if (!_initializing)
            {
                _settings.BackgroundPreview = PreviewBackgroundSelector.SelectedIndex switch { 1 => "White", 2 => "Black", _ => "Keep" };
                SaveSettings();
            }
        }

        private void BtnSelectImage_Click(object? sender, RoutedEventArgs e)
        {
            var openFileDialog = new System.Windows.Forms.OpenFileDialog
            {
                Title = "Select an image for folder icon",
                Filter = "Image Files (*.png;*.jpg;*.jpeg;*.bmp;*.ico;*.webp;*.gif;*.svg)|*.png;*.jpg;*.jpeg;*.bmp;*.ico;*.webp;*.gif;*.svg|All Files (*.*)|*.*",
                CheckFileExists = true
            };

            if (openFileDialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                try
                {
                    SelectImage(openFileDialog.FileName);
                }

                catch (Exception ex)
                {
                    ThemedMessageDialog.Show($"Could not load the image: {ex.Message}");
                }
            }
        }

        private void SelectImage(string path, bool autoDetect = true)
        {
            int previousBackground = BackgroundSelector.SelectedIndex;
            int prevW = _selectedImageWidth, prevH = _selectedImageHeight, prevRot = _imageRotationDegrees;
            if (autoDetect)
            {
                _updatingBackground = true;
                try { BackgroundSelector.SelectedIndex = (int)CustomImageBackground.Auto; }
                finally { _updatingBackground = false; }
                _imageRotationDegrees = 0;
                ChkFlipHorizontal.IsChecked = false;
                PaddingSlider.Value = 0;
                MaskSelector.SelectedIndex = 0;
            }
            (_selectedImageWidth, _selectedImageHeight) = EmojiConverter.GetImageDimensions(path);
            System.Windows.Media.Imaging.BitmapSource preview;
            try { preview = RenderEditedPreview(path); }
            catch
            {
                _selectedImageWidth = prevW;
                _selectedImageHeight = prevH;
                _imageRotationDegrees = prevRot;
                _updatingBackground = true;
                try { BackgroundSelector.SelectedIndex = previousBackground; }
                finally { _updatingBackground = false; }
                throw;
            }
            _selectedImage = path;
            _selectedEmoji = "";
            _selectedMonogram = null;
            EmojiGrid.SelectedItem = null;
            BackgroundSelector.IsEnabled = true;
            ImageEditor.IsEnabled = true;
            PreviewBackground.Cursor = System.Windows.Input.Cursors.SizeAll;
            _lastPreviewBackground = (CustomImageBackground)BackgroundSelector.SelectedIndex;
            TxtSelectedImage.Text = Path.GetFileName(path);
            IconPreview.Source = preview;
            TxtPreview.Text = "Custom image";
            TxtIconName.Text = autoDetect ? Path.GetFileName(path) : "Saved image preset";
            UpdateFavoriteButton();
        }

        private void BackgroundSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingBackground || string.IsNullOrEmpty(_selectedImage))
                return;

            var background = (CustomImageBackground)BackgroundSelector.SelectedIndex;
            try
            {
                IconPreview.Source = RenderEditedPreview(_selectedImage);
                _lastPreviewBackground = background;
            }
            catch (Exception ex)
            {
                _updatingBackground = true;
                try { BackgroundSelector.SelectedIndex = (int)_lastPreviewBackground; }
                finally { _updatingBackground = false; }
                IconPreview.Source = null;
                TxtPreview.Text = "Preview unavailable";
                ThemedMessageDialog.Show($"Could not update the image preview: {ex.Message}");
            }
        }

        private CustomImageEditOptions GetImageOptions(string path)
        {
            bool swapAxes = _imageRotationDegrees is 90 or 270;
            double width = swapAxes ? _selectedImageHeight : _selectedImageWidth;
            double height = swapAxes ? _selectedImageWidth : _selectedImageHeight;
            if (width <= 0 || height <= 0)
            {
                (int imgW, int imgH) = EmojiConverter.GetImageDimensions(path);
                width = swapAxes ? imgH : imgW;
                height = swapAxes ? imgW : imgH;
            }
            double zoom = ZoomSlider.Value;
            double cropWidth, cropHeight;
            if (CropSelector.SelectedIndex == 1)
            {
                double side = Math.Min(width, height) / zoom;
                cropWidth = side / width;
                cropHeight = side / height;
            }
            else
            {
                double side = Math.Max(width, height) / zoom;
                cropWidth = Math.Min(1, side / width);
                cropHeight = Math.Min(1, side / height);
            }

            static float Position(float size, double position)
            {
                float start = (float)((1d - size) * position);
                return (double)start + size > 1 ? MathF.BitDecrement(start) : start;
            }
            float w = (float)cropWidth, h = (float)cropHeight;
            return new CustomImageEditOptions((CustomImageBackground)BackgroundSelector.SelectedIndex,
                (int)ToleranceSlider.Value, Position(w, CropXSlider.Value), Position(h, CropYSlider.Value), w, h,
                compositeKeepOnWhite: false,
                rotationDegrees: _imageRotationDegrees,
                flipHorizontal: ChkFlipHorizontal?.IsChecked == true,
                paddingPercent: (int)(PaddingSlider?.Value ?? 0),
                mask: (IconMaskShape)(MaskSelector?.SelectedIndex ?? 0));
        }

        private System.Windows.Media.Imaging.BitmapSource RenderEditedPreview(string path)
            => _converter.RenderCustomImagePreview(path, GetImageOptions(path), 512, GetFolderBadgeOptions());

        private void BtnRotateImage_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_selectedImage))
                return;
            _imageRotationDegrees = (_imageRotationDegrees + 90) % 360;
            RefreshEditedPreview();
        }

        private void BtnResetImageEdits_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_selectedImage))
                return;
            _previewTimer.Stop();
            _initializing = true;
            try
            {
                _imageRotationDegrees = 0;
                CropSelector.SelectedIndex = 0;
                ZoomSlider.Value = 1;
                CropXSlider.Value = 0.5;
                CropYSlider.Value = 0.5;
                ToleranceSlider.Value = 16;
                PaddingSlider.Value = 0;
                MaskSelector.SelectedIndex = 0;
                ChkFlipHorizontal.IsChecked = false;
            }
            finally { _initializing = false; }
            RefreshEditedPreview();
        }

        private void PreviewBackground_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && !string.IsNullOrEmpty(_selectedImage))
            {
                _previewTimer.Stop();
                _initializing = true;
                try
                {
                    ZoomSlider.Value = 1;
                    CropXSlider.Value = 0.5;
                    CropYSlider.Value = 0.5;
                }
                finally { _initializing = false; }
                RefreshEditedPreview();
                e.Handled = true;
                return;
            }
            _panStartPoint = e.GetPosition(PreviewBackground);
            if (!string.IsNullOrEmpty(_selectedImage) && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                _isPanningPreview = true;
                _panStartCropX = CropXSlider.Value;
                _panStartCropY = CropYSlider.Value;
                PreviewBackground.CaptureMouse();
            }
        }

        private void PreviewBackground_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (_isPanningPreview && !string.IsNullOrEmpty(_selectedImage))
            {
                var current = e.GetPosition(PreviewBackground);
                double dx = (current.X - _panStartPoint.X) / Math.Max(1, PreviewBackground.ActualWidth);
                double dy = (current.Y - _panStartPoint.Y) / Math.Max(1, PreviewBackground.ActualHeight);
                CropXSlider.Value = Math.Clamp(_panStartCropX - dx, 0, 1);
                CropYSlider.Value = Math.Clamp(_panStartCropY - dy, 0, 1);
                return;
            }

            if (e.LeftButton == MouseButtonState.Pressed &&
                (string.IsNullOrEmpty(_selectedImage) || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)))
            {
                var current = e.GetPosition(PreviewBackground);
                if (Math.Abs(current.X - _panStartPoint.X) >= SystemParameters.MinimumHorizontalDragDistance ||
                    Math.Abs(current.Y - _panStartPoint.Y) >= SystemParameters.MinimumVerticalDragDistance)
                {
                    StartPreviewDragOut();
                }
            }
        }

        private void StartPreviewDragOut()
        {
            if (_selectedMonogram == null && string.IsNullOrEmpty(_selectedImage) && string.IsNullOrEmpty(_selectedEmoji))
                return;
            string tempDir = Path.Combine(Path.GetTempPath(), "EmojiFolderIcon-drag");
            Directory.CreateDirectory(tempDir);
            string tempIco = Path.Combine(tempDir, $"folder-icon-{Guid.NewGuid():N}.ico");
            try
            {
                GenerateIconFile(tempIco, _selectedEmoji, _selectedImage,
                    !string.IsNullOrEmpty(_selectedImage) ? GetImageOptions(_selectedImage) : null,
                    GetFolderBadgeOptions(), _selectedMonogram);
                File.SetAttributes(tempIco, File.GetAttributes(tempIco) & ~FileAttributes.Hidden);
                var data = new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, new[] { tempIco });
                DragDrop.DoDragDrop(PreviewBackground, data, System.Windows.DragDropEffects.Copy);
            }
            catch { }
        }

        private void PreviewBackground_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isPanningPreview)
                return;
            _isPanningPreview = false;
            PreviewBackground.ReleaseMouseCapture();
        }

        private void PreviewBackground_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (string.IsNullOrEmpty(_selectedImage))
                return;
            double delta = e.Delta > 0 ? 0.15 : -0.15;
            ZoomSlider.Value = Math.Clamp(ZoomSlider.Value + delta, ZoomSlider.Minimum, ZoomSlider.Maximum);
            e.Handled = true;
        }

        private void ImageOptionsChanged(object sender, RoutedEventArgs e)
        {
            if (_initializing || string.IsNullOrEmpty(_selectedImage))
                return;
            _previewTimer.Stop();
            _previewTimer.Start();
        }

        private void RefreshEditedPreview()
        {
            if (string.IsNullOrEmpty(_selectedImage))
            {
                UpdateMaskGuide();
                return;
            }
            try
            {
                IconPreview.Source = RenderEditedPreview(_selectedImage);
                TxtPreview.Text = "Custom image";
                UpdateMaskGuide();
            }
            catch (Exception ex)
            {
                IconPreview.Source = null;
                TxtPreview.Text = "Preview unavailable";
                UpdateMaskGuide();
                ThemedMessageDialog.Show($"Could not update the image preview: {ex.Message}",
                    "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void UpdateMaskGuide()
        {
            if (MaskGuideRect == null) return;
            if (string.IsNullOrEmpty(_selectedImage) || ChkFolderBadge?.IsChecked == true || MaskSelector.SelectedIndex == 0)
            {
                MaskGuideRect.Visibility = Visibility.Collapsed;
                return;
            }
            double inset = 124.0 * (PaddingSlider.Value / 100.0);
            double side = Math.Max(4, 124.0 - inset * 2.0);
            MaskGuideRect.Width = side;
            MaskGuideRect.Height = side;
            double radius = MaskSelector.SelectedIndex == 2 ? side / 2.0 : side * 0.20;
            MaskGuideRect.RadiusX = radius;
            MaskGuideRect.RadiusY = radius;
            MaskGuideRect.Visibility = Visibility.Visible;
        }

        private List<string> ExpandTargetFolders()
        {
            bool includeSubfolders = ChkIncludeSubfolders?.IsChecked == true;
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var enumOpts = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (string root in _selectedFolders)
            {
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
                if (seen.Add(full)) result.Add(full);
                if (includeSubfolders && Directory.Exists(full))
                {
                    try
                    {
                        foreach (string sub in Directory.EnumerateDirectories(full, "*", enumOpts))
                            if (seen.Add(sub)) result.Add(sub);
                    }
                    catch { /* Skip unreadable subtrees safely */ }
                }
            }
            return result;
        }

        private void SetBusyState(bool busy, string? hint = null)
        {
            _isBusy = busy;
            BtnApply.IsEnabled = !busy;
            BtnRefresh.IsEnabled = !busy;
            if (busy)
            {
                BtnUndo.IsEnabled = false;
                BtnRemove.IsEnabled = false;
                if (hint != null) TxtActionHint.Text = hint;
            }
            else
            {
                UpdateFolderSummary();
            }
        }

        private async void BtnApply_Click(object? sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            if (_selectedFolders.Count == 0)
            {
                ThemedMessageDialog.Show("Please select a folder first.");
                return;
            }

            if (string.IsNullOrEmpty(_selectedEmoji) && string.IsNullOrEmpty(_selectedImage) && _selectedMonogram == null)
            {
                ThemedMessageDialog.Show("Please select an emoji, image, or monogram.");
                return;
            }

            bool portable = PortableIcons.IsChecked == true;
            var badge = GetFolderBadgeOptions();
            string selectedImage = _selectedImage;
            string selectedEmoji = _selectedEmoji;
            var monogram = _selectedMonogram;
            var imageOptions = !string.IsNullOrEmpty(selectedImage) ? GetImageOptions(selectedImage) : null;
            var targets = ExpandTargetFolders();

            SetBusyState(true, $"Updating 0 of {targets.Count} folders");
            BatchApplyProgress.Minimum = 0;
            BatchApplyProgress.Maximum = Math.Max(1, targets.Count);
            BatchApplyProgress.Value = 0;
            BatchApplyProgress.Visibility = Visibility.Visible;
            var progress = new Progress<int>(done =>
            {
                BatchApplyProgress.Value = done;
                TxtActionHint.Text = $"Updating {done} of {targets.Count} folders";
            });
            try
            {
                var (applied, failures) = await Task.Run(() => ApplyFoldersCore(targets, selectedEmoji, selectedImage, imageOptions, badge, portable, monogram, progress));
                if (applied > 0 && _settingsAvailable)
                {
                    foreach (string f in targets)
                        if (Directory.Exists(f) && !failures.Any(err => err.StartsWith(f + ":", StringComparison.OrdinalIgnoreCase)))
                            _settings.AddCustomizedFolder(f);
                    SaveSettings();
                }
                if (applied > 0) FolderIconChanged?.Invoke();
                ShowBatchResult("Applied icons", applied, failures);
            }
            finally
            {
                BatchApplyProgress.Visibility = Visibility.Collapsed;
                SetBusyState(false);
            }
        }

        private (int applied, List<string> failures) ApplySelectedFolders()
            => ApplyFoldersCore(
                ExpandTargetFolders(),
                _selectedEmoji,
                _selectedImage,
                !string.IsNullOrEmpty(_selectedImage) ? GetImageOptions(_selectedImage) : null,
                GetFolderBadgeOptions(),
                PortableIcons.IsChecked == true,
                _selectedMonogram);

        private (int applied, List<string> failures) ApplyFoldersCore(
            List<string> targets, string emoji, string imagePath, CustomImageEditOptions? imageOptions,
            FolderBadgeOptions? badge, bool portable, MonogramOptions? monogram = null, IProgress<int>? progress = null)
        {
            var failures = new List<string>();
            int applied = 0;
            int done = 0;
            string? sharedIconPath = null;
            string? masterPortableIcon = null;

            foreach (string folder in targets)
            {
                string? createdIcon = null;
                try
                {
                    if (!portable)
                    {
                        if (sharedIconPath == null)
                        {
                            string cacheKey = BuildIconCacheKey(emoji, imagePath, imageOptions, badge, monogram);
                            string cachedPath = IconStorage.CreateCachedIconPath(cacheKey);
                            if (!IconStorage.IsUsableIcon(cachedPath))
                                GenerateIconFile(cachedPath, emoji, imagePath, imageOptions, badge, monogram);
                            sharedIconPath = cachedPath;
                        }
                        _shellManager.SetFolderIcon(folder, sharedIconPath, false);
                    }
                    else
                    {
                        string iconPath = createdIcon = Path.Combine(folder, $"EmojiFolderIcon_{Guid.NewGuid():N}.ico");
                        if (masterPortableIcon == null)
                        {
                            GenerateIconFile(iconPath, emoji, imagePath, imageOptions, badge, monogram);
                        }
                        else
                        {
                            File.Copy(masterPortableIcon, iconPath, false);
                            File.SetAttributes(iconPath, File.GetAttributes(iconPath) | FileAttributes.Hidden);
                        }
                        _shellManager.SetFolderIcon(folder, iconPath, true);
                        masterPortableIcon ??= iconPath;
                    }
                    applied++;
                }
                catch (Exception ex)
                {
                    failures.Add($"{folder}: {ex.Message}");
                    if (createdIcon != null) ShellManager.DiscardUnusedIcon(folder, createdIcon);
                }
                done++;
                progress?.Report(done);
            }
            return (applied, failures);
        }

        private void GenerateIconFile(string iconPath, string emoji, string imagePath, CustomImageEditOptions? imageOptions, FolderBadgeOptions? badge, MonogramOptions? monogram = null)
        {
            if (monogram != null)
                _converter.ConvertMonogramToIcon(monogram, iconPath, badge);
            else if (!string.IsNullOrEmpty(imagePath))
                _converter.ConvertImageToIcon(imagePath, iconPath, imageOptions!, badge);
            else
                _converter.ConvertToIcon(emoji, iconPath, badge);
        }

        private static string BuildIconCacheKey(string emoji, string imagePath, CustomImageEditOptions? opt, FolderBadgeOptions? badge, MonogramOptions? monogram = null)
        {
            string badgePart = badge?.Enabled == true ? $":badge={badge.ColorHex}" : "";
            if (monogram != null)
                return $"mono:{monogram.Text}:{monogram.BackgroundHex}:{monogram.ForegroundHex}:{monogram.Mask}:{monogram.FontFamily}{badgePart}";
            if (!string.IsNullOrEmpty(imagePath) && opt != null)
            {
                var info = new FileInfo(imagePath);
                return $"img:{Path.GetFullPath(imagePath)}:{info.Length}:{info.LastWriteTimeUtc.Ticks}:" +
                       $"{opt.Background}:{opt.Tolerance}:{opt.CropLeft:F4}:{opt.CropTop:F4}:{opt.CropWidth:F4}:{opt.CropHeight:F4}:" +
                       $"{opt.Zoom:F3}:{opt.RotationDegrees}:{opt.FlipHorizontal}:{opt.PaddingPercent}:{opt.Mask}{badgePart}";
            }
            return $"emoji:{emoji}{badgePart}";
        }

        private void BtnRemove_Click(object? sender, RoutedEventArgs e)
            => _ = RunFolderRestoreAsync(false);

        private void BtnUndo_Click(object? sender, RoutedEventArgs e)
            => _ = RunFolderRestoreAsync(true);

        private async Task RunFolderRestoreAsync(bool undo)
        {
            if (_isBusy) return;
            if (_selectedFolders.Count == 0)
            {
                ThemedMessageDialog.Show("Please select a folder first.");
                return;
            }

            var targets = ExpandTargetFolders();
            SetBusyState(true, undo ? $"Undoing {targets.Count} folder(s)..." : $"Restoring {targets.Count} folder(s)...");
            try
            {
                var (restored, failures, skipped) = await Task.Run(() =>
                {
                    var fail = new List<string>();
                    int ok = 0;
                    var skip = new List<string>();
                    foreach (string folder in targets)
                    {
                        try
                        {
                            if (undo ? _shellManager.UndoFolderIcon(folder) : _shellManager.RemoveFolderIcon(folder))
                                ok++;
                            else
                                skip.Add(folder);
                        }
                        catch (Exception ex) { fail.Add($"{folder}: {ex.Message}"); }
                    }
                    return (ok, fail, skip);
                });
                if (!undo && restored > 0 && _settingsAvailable)
                {
                    foreach (string f in targets)
                        if (!failures.Any(err => err.StartsWith(f + ":", StringComparison.OrdinalIgnoreCase)))
                            _settings.RemoveCustomizedFolder(f);
                    SaveSettings();
                }
                if (restored > 0) FolderIconChanged?.Invoke();
                ShowBatchResult(undo ? "Undid last change" : "Restored original icons", restored, failures, skipped);
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private async void BtnRefresh_Click(object? sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            if (_selectedFolders.Count == 0)
            {
                ThemedMessageDialog.Show("Please select a folder first.");
                return;
            }

            var targets = ExpandTargetFolders();
            SetBusyState(true, $"Refreshing {targets.Count} folder(s)...");
            try
            {
                var (refreshed, failures) = await Task.Run(() =>
                {
                    var fail = new List<string>();
                    int ok = 0;
                    foreach (string folder in targets)
                    {
                        try
                        {
                            _shellManager.RefreshCache(folder);
                            ok++;
                        }
                        catch (Exception ex) { fail.Add($"{folder}: {ex.Message}"); }
                    }
                    return (ok, fail);
                });
                ShowBatchResult("Refreshed folders", refreshed, failures);
            }
            finally
            {
                SetBusyState(false);
            }
        }

        private static void ShowBatchResult(string action, int succeeded, List<string> failures, List<string>? skipped = null)
        {
            string message = $"{action}: {succeeded}.";
            if (skipped?.Count > 0)
                message += $"{Environment.NewLine}{Environment.NewLine}No saved state:{Environment.NewLine}{string.Join(Environment.NewLine, skipped)}";
            if (failures.Count > 0)
                message += $"{Environment.NewLine}{Environment.NewLine}Failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}";
            ThemedMessageDialog.Show(message, "Emoji Folder Icon",
                System.Windows.MessageBoxButton.OK,
                failures.Count == 0 ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Warning);
        }
    }

    public class EmojiItem
    {
        public string Emoji { get; set; } = "";
        public string Keyword { get; set; } = "";
        public string Category { get; set; } = "";
    }
}
