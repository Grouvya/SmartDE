using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

namespace HardwareInfoApp
{
    public class MainWindow : Window
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ACCENTPOLICY
        {
            public int AccentState;
            public int AccentFlags;
            public uint GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINCOMPATTRDATA
        {
            public int Attribute;
            public IntPtr Data;
            public UIntPtr SizeOfData;
        }

        [DllImport("dwmapi.dll", PreserveSig = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll", PreserveSig = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINCOMPATTRDATA data);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMSBT_NONE = 1;
        private const int DWMSBT_TRANSIENTWINDOW = 3;

        // Standalone fallback colors (Ember tokens; overridden dynamically when embedded in Smart DE)
        private static readonly Brush FallbackPurple = BrushFromHex("#FFC3AFF6");
        private static readonly Brush FallbackGreen = BrushFromHex("#FF88DDC1");
        private static readonly Brush FallbackAmber = BrushFromHex("#FFFFAD75");
        private static readonly Brush FallbackRed = BrushFromHex("#FFFF938F");
        private static readonly Brush FallbackCyan = BrushFromHex("#FF9EC8E1");
        private static readonly Brush FallbackIndigo = BrushFromHex("#FF89BBFC");

        private static readonly Brush FallbackTextPrimary = BrushFromHex("#FFFAF7EF");
        private static readonly Brush FallbackTextSecondary = BrushFromHex("#FFB6B8B8");
        private static readonly Brush FallbackTextMuted = BrushFromHex("#FFB6B8B8");
        private static readonly Brush FallbackBarTrack = BrushFromHex("#FF373B3F");
        private static readonly Brush FallbackRowDivider = BrushFromHex("#FF373B3F");
        private static readonly Brush FallbackDarkOnAccent = BrushFromHex("#FF101214");

        private static readonly FontFamily UiFont = new FontFamily("Inter, Segoe UI Variable Text, Segoe UI");
        private static readonly FontFamily DisplayFont = new FontFamily("Inter Display, Segoe UI Variable Display, Segoe UI");
        private static readonly FontFamily MonoFont = new FontFamily("IBM Plex Mono, Cascadia Code, Consolas, Courier New");
        private static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        private static readonly Dictionary<string, string> AccentPalette = new Dictionary<string, string>
        {
            { "Ember",    "#FFFFAD75" },
            { "Mint",     "#FF88DDC1" },
            { "SkyBlue",  "#FF9EC8E1" },
            { "Violet",   "#FFC3AFF6" },
            { "Coral",    "#FFFF938F" }
        };

        private readonly bool _embeddedInHost;
        private readonly AppSettings _settings;
        private readonly LiveTelemetrySampler _telemetry = new LiveTelemetrySampler();
        private readonly DispatcherTimer _liveTimer = new DispatcherTimer();
        private readonly List<double> _cpuHistory = new List<double>();
        private readonly List<double> _gpuHistory = new List<double>();
        private readonly List<double> _ramHistory = new List<double>();
        private readonly List<double> _netHistory = new List<double>();
        private LiveSample _latestSample = new LiveSample();
        private BenchmarkResult _lastBenchmark;
        private bool _benchmarkRunning;
        private List<PingResultInfo> _pingResults;
        private bool _pingRunning;
        private bool _scanInProgress;
        private Action _afterScan;
        private bool _isClosing;
        private System.Windows.Forms.NotifyIcon _trayIcon;
        private CompactHudWindow _activeHud;

        private HardwareHostThemeSnapshot _hostTheme;
        private HardwareSnapshot _snapshot;
        private string _activeSection = "Overview";
        private bool _privacyMode = true;
        private string _glassStyle = "Aero";
        private int _glassOpacity = 62;
        private string _accentKey = "SkyBlue";
        private Brush _accentBrush;
        private string _searchQuery = "";
        private ImageSource _appIconSource;

        // Embedded host integration events & flags
        public bool EmbeddedInHost { get { return _embeddedInHost; } }
        public bool AllowHostClose { get; set; }
        public event Action<string, string, string> HostNotificationRequested;

        // Chrome & responsive layout references
        private Border _chromeRootBorder;
        private Border _chromeTitleBar;
        private TextBlock _chromeTitleText;
        private Button _sidebarToggleBtn;
        private Path _sidebarToggleIcon;
        private Button _chromeMinBtn;
        private Button _chromeMaxBtn;
        private Path _chromeMaxIcon;
        private Button _chromeCloseBtn;

        private Grid _rootGrid;
        private ColumnDefinition _sidebarCol;
        private Border _sidebarBorder;
        private Border _topBar;
        private ScrollViewer _contentScroll;
        private WrapPanel _actionWrap;
        private Border _searchBorder;
        private Path _searchIconText;
        private Border _appearCard;
        private Border _footerCard;
        private Border _footerDivider;
        private TextBlock _brandTitleText;
        private TextBlock _donateLink;

        private bool? _sidebarUserOverride;
        private bool _isCompactContent;
        private UniformGrid _liveGrid;
        private UniformGrid _summaryGrid;
        private UniformGrid _scoreGrid;
        private readonly List<Canvas> _sparkCanvases = new List<Canvas>();

        private readonly Dictionary<string, Border> _navItems = new Dictionary<string, Border>();
        private readonly Dictionary<string, Border> _navIndicators = new Dictionary<string, Border>();
        private readonly Dictionary<string, TextBlock> _navLabels = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, Path> _navIcons = new Dictionary<string, Path>();
        private readonly Dictionary<string, Border> _accentDots = new Dictionary<string, Border>();

        private StackPanel _contentHost;
        private TextBlock _sectionTitle;
        private TextBlock _sectionSubtitle;
        private TextBlock _machineNameText;
        private TextBlock _statusText;
        private TextBlock _createdByText;
        private TextBlock _supportLabelText;
        private TextBlock _opacityLabelText;
        private TextBlock _opacityValText;
        private TextBlock _accentLabelText;
        private Slider _opacitySlider;
        private TextBox _searchBox;
        private TextBlock _searchPlaceholder;
        private Button _langBtn;
        private Button _glassBtn;
        private Button _hudBtn;
        private Button _privacyBtn;
        private Button _exportBtn;
        private Button _copyBtn;
        private Button _refreshBtn;

        private TextBlock _liveCpuVal;
        private TextBlock _liveGpuVal;
        private TextBlock _liveGpuSub;
        private TextBlock _liveRamVal;
        private TextBlock _liveRamSub;
        private TextBlock _liveNetVal;
        private TextBlock _liveNetSub;
        private Polyline _liveCpuLine;
        private Polyline _liveGpuLine;
        private Polyline _liveRamLine;
        private Polyline _liveNetLine;

        // Dynamic theme-aware brushes
        private Brush TextPrimaryBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.TextBrush != null) ? _hostTheme.TextBrush : FallbackTextPrimary; } }
        private Brush TextSecondaryBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.SecondaryTextBrush != null) ? _hostTheme.SecondaryTextBrush : FallbackTextSecondary; } }
        private Brush TextMutedBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.MutedTextBrush != null) ? _hostTheme.MutedTextBrush : FallbackTextMuted; } }
        private Brush BarTrackBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.BarTrackBrush != null) ? _hostTheme.BarTrackBrush : FallbackBarTrack; } }
        private Brush RowDividerBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.DividerBrush != null) ? _hostTheme.DividerBrush : FallbackRowDivider; } }
        private Brush AccentPrimaryBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.AccentBrush != null) ? _hostTheme.AccentBrush : _accentBrush; } }
        private Brush AccentForegroundBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.AccentTextBrush != null) ? _hostTheme.AccentTextBrush : FallbackDarkOnAccent; } }
        private Brush PurpleColorBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.PurpleBrush != null) ? _hostTheme.PurpleBrush : FallbackPurple; } }
        private Brush GreenColorBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.SuccessBrush != null) ? _hostTheme.SuccessBrush : FallbackGreen; } }
        private Brush AmberColorBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.WarningBrush != null) ? _hostTheme.WarningBrush : FallbackAmber; } }
        private Brush RedColorBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.DangerBrush != null) ? _hostTheme.DangerBrush : FallbackRed; } }
        private Brush CyanColorBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.InfoBrush != null) ? _hostTheme.InfoBrush : FallbackCyan; } }
        private Brush IndigoColorBrush { get { return (_embeddedInHost && _hostTheme != null && _hostTheme.IndigoBrush != null) ? _hostTheme.IndigoBrush : FallbackIndigo; } }
        private bool IsLightTheme { get { return _embeddedInHost && _hostTheme != null && _hostTheme.IsLightTheme; } }
        private bool IsClassicRetro { get { return _embeddedInHost && _hostTheme != null && _hostTheme.IsClassicRetroMode; } }

        public MainWindow() : this(false)
        {
        }

        public MainWindow(bool embeddedInHost)
        {
            _embeddedInHost = embeddedInHost;
            _hostTheme = embeddedInHost ? HardwareThemeHost.CurrentTheme : null;

            _settings = AppSettings.Load();
            _privacyMode = _settings.PrivacyMode;
            _glassStyle = _settings.GlassStyle;
            _glassOpacity = _settings.GlassOpacity;
            _accentKey = AccentPalette.ContainsKey(_settings.AccentKey) ? _settings.AccentKey : "SkyBlue";
            _accentBrush = BrushFromHex(AccentPalette[_accentKey]);

            if (_settings.UseGeorgian.HasValue)
            {
                Localization.SetGeorgian(_settings.UseGeorgian.Value);
            }

            Title = Localization.T("AppTitle");
            Width = 1160;
            Height = 680;
            MinWidth = 640;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = UiFont;

            if (_embeddedInHost)
            {
                WindowStyle = WindowStyle.None;
                AllowsTransparency = true;
                ResizeMode = ResizeMode.CanResizeWithGrip;
                Background = Brushes.Transparent;
                ShowInTaskbar = true;
                WindowChrome.SetWindowChrome(this, new WindowChrome
                {
                    CaptionHeight = 0,
                    ResizeBorderThickness = new Thickness(6),
                    GlassFrameThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(16)
                });
            }
            else
            {
                Background = (_glassStyle == "Solid") ? BrushFromHex("#FF0B0E14") : Brushes.Transparent;
            }
            Foreground = TextPrimaryBrush;

            SourceInitialized += OnSourceInitialized;
            Loaded += OnWindowLoaded;
            SizeChanged += OnWindowSizeChanged;
            StateChanged += OnWindowStateChanged;
            PreviewKeyDown += OnWindowPreviewKeyDown;
            Closing += OnWindowClosing;
            Closed += OnWindowClosed;

            ApplyWindowIcon();
            if (!_embeddedInHost)
            {
                InitSystemTray();
            }
            ApplyModernScrollBarStyle();
            BuildLayout();
            ApplyLocalizedChrome();
            ApplySurfaceTheme();

            _liveTimer.Interval = TimeSpan.FromMilliseconds(1200);
            _liveTimer.Tick += OnLiveTimerTick;
        }

        public void OpenForHost()
        {
            if (_isClosing) return;
            try
            {
                if (!IsVisible) Show();
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                Topmost = true;
                Topmost = false;
                Focus();

                if (!_scanInProgress && (_snapshot == null || (DateTime.Now - _snapshot.CollectedAt).TotalSeconds > 20))
                {
                    LoadHardwareAsync();
                }
                if (!_liveTimer.IsEnabled)
                {
                    _telemetry.Sample();
                    _liveTimer.Start();
                }
                UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width);
            }
            catch { }
        }

        public void OpenMiniHudFromHost()
        {
            if (_isClosing) return;
            try
            {
                if (_activeHud != null && _activeHud.IsVisible)
                {
                    _activeHud.Activate();
                    return;
                }
                OpenMiniHudInternal(hideMainWindow: IsVisible);
            }
            catch { }
        }

        public void CopyReportFromHost()
        {
            if (_isClosing) return;
            if (_snapshot != null && (DateTime.Now - _snapshot.CollectedAt).TotalSeconds <= 20)
            {
                OnCopyReportClick(null, null);
                return;
            }
            Task.Factory.StartNew(new Func<HardwareSnapshot>(HardwareCollector.CollectAll))
                .ContinueWith(delegate(Task<HardwareSnapshot> t)
                {
                    Exception ex = t.Exception;
                    if (_isClosing || Dispatcher.HasShutdownStarted) return;
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_isClosing) return;
                        if (ex == null && t.Result != null)
                        {
                            _snapshot = t.Result;
                            OnCopyReportClick(null, null);
                        }
                    }));
                });
        }

        public void ApplyHostTheme(HardwareHostThemeSnapshot theme)
        {
            if (!_embeddedInHost || theme == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(delegate { ApplyHostTheme(theme); }));
                return;
            }
            _hostTheme = theme;
            if (theme.AccentBrush != null) _accentBrush = theme.AccentBrush;
            Foreground = TextPrimaryBrush;

            ApplyModernScrollBarStyle();
            ApplySurfaceTheme();
            ApplyLocalizedChrome();
            RenderActiveSection();

            if (_activeHud != null)
            {
                try { _activeHud.ApplyTheme(theme); } catch { }
            }
        }

        public void StopBackgroundServicesForHost()
        {
            _isClosing = true;
            try { _liveTimer.Stop(); } catch { }
            try { _telemetry.Dispose(); } catch { }
            if (_activeHud != null)
            {
                try { _activeHud.CloseForHost(); } catch { }
                _activeHud = null;
            }
        }

        public void CloseForHost()
        {
            AllowHostClose = true;
            StopBackgroundServicesForHost();
            try { Close(); } catch { }
        }

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (_embeddedInHost && !AllowHostClose)
            {
                e.Cancel = true;
                _liveTimer.Stop();
                Hide();
                return;
            }
            _isClosing = true;
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            _isClosing = true;
            _liveTimer.Stop();
            try { _telemetry.Dispose(); } catch { }
            if (_activeHud != null)
            {
                try { _activeHud.CloseForHost(); } catch { }
                _activeHud = null;
            }
            if (_trayIcon != null)
            {
                try
                {
                    _trayIcon.Visible = false;
                    System.Drawing.Icon ic = _trayIcon.Icon;
                    System.Windows.Forms.ContextMenuStrip cms = _trayIcon.ContextMenuStrip;
                    _trayIcon.Icon = null;
                    _trayIcon.ContextMenuStrip = null;
                    _trayIcon.Dispose();
                    if (ic != null) ic.Dispose();
                    if (cms != null) cms.Dispose();
                }
                catch { }
                _trayIcon = null;
            }
        }

        private void OnWindowStateChanged(object sender, EventArgs e)
        {
            if (!_embeddedInHost || _chromeRootBorder == null) return;
            bool max = WindowState == WindowState.Maximized;
            HardwareThemeHost.ApplyChromeBorderStyle(_chromeRootBorder, _chromeTitleBar, _chromeTitleText, _hostTheme, max);
            if (_sidebarBorder != null)
            {
                _sidebarBorder.CornerRadius = new CornerRadius(0, 0, 0, max ? 0 : (IsClassicRetro ? 8 : 15));
            }
            if (_chromeMaxIcon != null)
            {
                _chromeMaxIcon.Data = Geometry.Parse(max
                    ? "M 2,4.5 H 8.5 V 11 H 2 Z M 4,4.5 V 2.5 H 10.5 V 9 H 8.5"
                    : "M 2,2 H 10 V 10 H 2 Z");
            }
            UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width);
        }

        private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateResponsiveLayout(e.NewSize.Width);
        }

        private void UpdateResponsiveLayout(double windowWidth)
        {
            if (_sidebarCol == null || _sidebarBorder == null || windowWidth <= 0) return;

            bool wantSidebar;
            double sideWidth;
            if (windowWidth < 760)
            {
                wantSidebar = _sidebarUserOverride.HasValue ? _sidebarUserOverride.Value : false;
                sideWidth = 202;
            }
            else if (windowWidth < 960)
            {
                wantSidebar = _sidebarUserOverride.HasValue ? _sidebarUserOverride.Value : true;
                sideWidth = 204;
            }
            else
            {
                wantSidebar = _sidebarUserOverride.HasValue ? _sidebarUserOverride.Value : true;
                sideWidth = 244;
            }

            _sidebarBorder.Visibility = wantSidebar ? Visibility.Visible : Visibility.Collapsed;
            _sidebarCol.Width = wantSidebar ? new GridLength(sideWidth) : new GridLength(0);

            double contentW = Math.Max(300, windowWidth - (wantSidebar ? sideWidth : 0) - (_embeddedInHost ? 32 : 16));

            if (_topBar != null)
            {
                _topBar.Padding = contentW < 620
                    ? new Thickness(14, 12, 14, 10)
                    : new Thickness(22, 14, 22, 12);
            }
            if (_contentScroll != null)
            {
                _contentScroll.Padding = contentW < 620
                    ? new Thickness(14, 14, 12, 18)
                    : new Thickness(22, 16, 18, 22);
            }

            if (_liveGrid != null)
            {
                int cols = contentW >= 760 ? 4 : (contentW >= 420 ? 2 : 1);
                if (_liveGrid.Columns != cols) _liveGrid.Columns = cols;
            }
            if (_summaryGrid != null)
            {
                int cols = contentW >= 620 ? 2 : 1;
                if (_summaryGrid.Columns != cols) _summaryGrid.Columns = cols;
            }
            if (_scoreGrid != null)
            {
                int cols = contentW >= 560 ? 3 : 1;
                if (_scoreGrid.Columns != cols) _scoreGrid.Columns = cols;
            }

            bool compact = contentW < 520;
            if (compact != _isCompactContent)
            {
                _isCompactContent = compact;
                if (_snapshot != null) RenderActiveSection();
            }
            else
            {
                UpdateLiveTelemetryWidgets();
            }
        }

        private void InitSystemTray()
        {
            try
            {
                _trayIcon = new System.Windows.Forms.NotifyIcon();
                string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(exePath))
                {
                    _trayIcon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                }
                _trayIcon.Text = "Hardware Info — Windows 11";
                _trayIcon.Visible = true;
                _trayIcon.DoubleClick += delegate
                {
                    Dispatcher.BeginInvoke(new Action(delegate { Show(); WindowState = WindowState.Normal; Activate(); }));
                };

                System.Windows.Forms.ContextMenuStrip menu = new System.Windows.Forms.ContextMenuStrip();
                menu.Items.Add("Open Hardware Info", null, delegate
                {
                    Dispatcher.BeginInvoke(new Action(delegate { Show(); WindowState = WindowState.Normal; Activate(); }));
                });
                menu.Items.Add("Mini HUD", null, delegate
                {
                    Dispatcher.BeginInvoke(new Action(delegate { OnOpenMiniHudClick(null, null); }));
                });
                menu.Items.Add("Copy Report", null, delegate
                {
                    Dispatcher.BeginInvoke(new Action(delegate { OnCopyReportClick(null, null); }));
                });
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                menu.Items.Add("Exit", null, delegate
                {
                    Dispatcher.BeginInvoke(new Action(delegate { Close(); }));
                });
                _trayIcon.ContextMenuStrip = menu;
            }
            catch { }
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F5)
            {
                OnRefreshClick(null, null);
                e.Handled = true;
                return;
            }
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (e.Key == Key.F) { _searchBox.Focus(); _searchBox.SelectAll(); e.Handled = true; }
                else if (e.Key == Key.E) { OnExportClick(null, null); e.Handled = true; }
                else if (e.Key == Key.M) { OnOpenMiniHudClick(null, null); e.Handled = true; }
                else if (e.Key == Key.P) { OnTogglePrivacyClick(null, null); e.Handled = true; }
                else if (e.Key == Key.L) { OnToggleLanguageClick(null, null); e.Handled = true; }
            }
        }

        private byte ComputeAlpha(int basePct, int offset)
        {
            if (_glassStyle == "Solid") return 255;
            int pct = Math.Max(30, Math.Min(96, basePct + offset));
            return (byte)Math.Round(pct * 2.55);
        }

        private Brush GetWindowBrush()
        {
            if (_embeddedInHost) return Brushes.Transparent;
            if (_glassStyle == "Solid") return CreateLinearGradient("#FF0B0E14", "#FF111622", 135);
            if (_glassStyle == "Aero")
            {
                byte aTop = ComputeAlpha(_glassOpacity, -18);
                byte aBot = ComputeAlpha(_glassOpacity, -4);
                LinearGradientBrush g = new LinearGradientBrush();
                g.StartPoint = new Point(0, 0);
                g.EndPoint = new Point(1, 1);
                g.GradientStops.Add(new GradientStop(Color.FromArgb(aTop, 18, 28, 44), 0.0));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(aBot, 10, 15, 24), 1.0));
                g.Freeze();
                return g;
            }
            byte a = ComputeAlpha(_glassOpacity, 18);
            return new SolidColorBrush(Color.FromArgb(a, 11, 14, 20));
        }

        private Brush GetSidebarBrush()
        {
            if (_embeddedInHost && _hostTheme != null && _hostTheme.SurfaceBrush != null)
            {
                return _hostTheme.SurfaceBrush;
            }
            if (_glassStyle == "Solid") return BrushFromHex("#FF10141D");
            if (_glassStyle == "Aero")
            {
                byte a = ComputeAlpha(_glassOpacity, -6);
                return new SolidColorBrush(Color.FromArgb(a, 14, 22, 34));
            }
            return new SolidColorBrush(Color.FromArgb(ComputeAlpha(_glassOpacity, 16), 16, 20, 29));
        }

        private Brush GetTopBarBrush()
        {
            if (_embeddedInHost && _hostTheme != null && _hostTheme.SurfaceBrush != null)
            {
                return _hostTheme.SurfaceBrush;
            }
            if (_glassStyle == "Solid") return BrushFromHex("#FF0E121B");
            if (_glassStyle == "Aero")
            {
                byte a1 = ComputeAlpha(_glassOpacity, -12);
                byte a2 = ComputeAlpha(_glassOpacity, -2);
                LinearGradientBrush g = new LinearGradientBrush();
                g.StartPoint = new Point(0, 0);
                g.EndPoint = new Point(0, 1);
                g.GradientStops.Add(new GradientStop(Color.FromArgb(a1, 34, 48, 70), 0.0));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(a2, 12, 18, 28), 1.0));
                g.Freeze();
                return g;
            }
            return new SolidColorBrush(Color.FromArgb(ComputeAlpha(_glassOpacity, 16), 14, 18, 27));
        }

        private Brush GetCardBrush(bool hover = false)
        {
            if (_embeddedInHost && _hostTheme != null)
            {
                return hover
                    ? (_hostTheme.SurfaceHoverBrush ?? _hostTheme.SurfaceBrush)
                    : _hostTheme.SurfaceBrush;
            }
            if (_glassStyle == "Solid") return BrushFromHex(hover ? "#FF1D2433" : "#FF161B26");
            if (_glassStyle == "Aero")
            {
                byte a1 = ComputeAlpha(_glassOpacity, hover ? 8 : -2);
                byte a2 = ComputeAlpha(_glassOpacity, hover ? 16 : 8);
                LinearGradientBrush g = new LinearGradientBrush();
                g.StartPoint = new Point(0, 0);
                g.EndPoint = new Point(0, 1);
                g.GradientStops.Add(new GradientStop(Color.FromArgb(a1, 36, 48, 68), 0.0));
                g.GradientStops.Add(new GradientStop(Color.FromArgb(a2, 16, 22, 34), 1.0));
                g.Freeze();
                return g;
            }
            byte aa = ComputeAlpha(_glassOpacity, hover ? 18 : 10);
            return new SolidColorBrush(Color.FromArgb(aa, 22, 27, 38));
        }

        private Brush GetMutedSurfaceBrush()
        {
            if (_embeddedInHost && _hostTheme != null && _hostTheme.MutedSurfaceBrush != null)
            {
                return _hostTheme.MutedSurfaceBrush;
            }
            return BrushFromHex("#25282B");
        }

        private Brush GetNavHoverBrush()
        {
            if (_embeddedInHost && _hostTheme != null && _hostTheme.SurfaceHoverBrush != null)
            {
                return _hostTheme.SurfaceHoverBrush;
            }
            return BrushFromHex("#373B3F");
        }

        private Brush GetNavActiveBrush()
        {
            if (_embeddedInHost && _hostTheme != null)
            {
                Color ac = _hostTheme.AccentColor;
                SolidColorBrush b = new SolidColorBrush(Color.FromArgb(IsLightTheme ? (byte)42 : (byte)54, ac.R, ac.G, ac.B));
                b.Freeze();
                return b;
            }
            return BrushFromHex("#50392D");
        }

        private Brush GetCardBorder(bool highlight = false)
        {
            if (_embeddedInHost && _hostTheme != null)
            {
                if (highlight && _hostTheme.AccentBrush != null) return _hostTheme.AccentBrush;
                if (_hostTheme.OutlineBrush != null) return _hostTheme.OutlineBrush;
            }
            if (_glassStyle == "Aero")
            {
                return highlight
                    ? BrushFromHex("#99FFAD75")
                    : BrushFromHex("#55373B3F");
            }
            return highlight ? BrushFromHex("#FFAD75") : BrushFromHex("#373B3F");
        }

        private void ApplyWindowIcon()
        {
            try
            {
                BitmapImage bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri("pack://application:,,,/HardwareInfo;component/app-icon.png", UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                _appIconSource = bmp;
                Icon = _appIconSource;
                return;
            }
            catch { }

            try
            {
                string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                if (!string.IsNullOrEmpty(exePath))
                {
                    using (System.Drawing.Icon ico = System.Drawing.Icon.ExtractAssociatedIcon(exePath))
                    {
                        if (ico != null)
                        {
                            _appIconSource = Imaging.CreateBitmapSourceFromHIcon(
                                ico.Handle,
                                Int32Rect.Empty,
                                BitmapSizeOptions.FromEmptyOptions());
                            Icon = _appIconSource;
                        }
                    }
                }
            }
            catch { }
        }

        private void ApplyModernScrollBarStyle()
        {
            string thumbNormal = IsLightTheme ? "#551C2529" : "#55B6B8B8";
            string thumbHover = IsLightTheme ? "#881C2529" : "#88B6B8B8";
            Color ac = (_embeddedInHost && _hostTheme != null) ? _hostTheme.AccentColor : Color.FromRgb(255, 173, 117);
            string thumbDrag = string.Format("#{0:X2}{1:X2}{2:X2}{3:X2}", (byte)255, ac.R, ac.G, ac.B);

            string xaml =
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ScrollBar'>" +
                "  <Setter Property='Width' Value='10'/>" +
                "  <Setter Property='Background' Value='Transparent'/>" +
                "  <Setter Property='Template'>" +
                "    <Setter.Value>" +
                "      <ControlTemplate TargetType='ScrollBar'>" +
                "        <Grid Background='Transparent' SnapsToDevicePixels='True'>" +
                "          <Track Name='PART_Track' IsDirectionReversed='True'>" +
                "            <Track.Thumb>" +
                "              <Thumb>" +
                "                <Thumb.Template>" +
                "                  <ControlTemplate TargetType='Thumb'>" +
                "                    <Border Name='bd' Background='" + thumbNormal + "' CornerRadius='3' Margin='2,2,2,2'/>" +
                "                    <ControlTemplate.Triggers>" +
                "                      <Trigger Property='IsMouseOver' Value='True'>" +
                "                        <Setter TargetName='bd' Property='Background' Value='" + thumbHover + "'/>" +
                "                      </Trigger>" +
                "                      <Trigger Property='IsDragging' Value='True'>" +
                "                        <Setter TargetName='bd' Property='Background' Value='" + thumbDrag + "'/>" +
                "                      </Trigger>" +
                "                    </ControlTemplate.Triggers>" +
                "                  </ControlTemplate>" +
                "                </Thumb.Template>" +
                "              </Thumb>" +
                "            </Track.Thumb>" +
                "          </Track>" +
                "        </Grid>" +
                "      </ControlTemplate>" +
                "    </Setter.Value>" +
                "  </Setter>" +
                "</Style>";

            try
            {
                Style sbStyle = (Style)System.Windows.Markup.XamlReader.Parse(xaml);
                Resources[typeof(ScrollBar)] = sbStyle;
            }
            catch { }

            try
            {
                string ttXaml =
                    "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ToolTip'>" +
                    "  <Setter Property='Padding' Value='9,6'/>" +
                    "  <Setter Property='FontSize' Value='11.5'/>" +
                    "  <Setter Property='Template'>" +
                    "    <Setter.Value>" +
                    "      <ControlTemplate TargetType='ToolTip'>" +
                    "        <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='8' Padding='{TemplateBinding Padding}'>" +
                    "          <ContentPresenter/>" +
                    "        </Border>" +
                    "      </ControlTemplate>" +
                    "    </Setter.Value>" +
                    "  </Setter>" +
                    "</Style>";
                Style ttStyle = (Style)System.Windows.Markup.XamlReader.Parse(ttXaml);
                ttStyle.Setters.Add(new Setter(System.Windows.Controls.ToolTip.BackgroundProperty, GetCardBrush(false)));
                ttStyle.Setters.Add(new Setter(System.Windows.Controls.ToolTip.ForegroundProperty, TextPrimaryBrush));
                ttStyle.Setters.Add(new Setter(System.Windows.Controls.ToolTip.BorderBrushProperty, RowDividerBrush));
                Resources[typeof(System.Windows.Controls.ToolTip)] = ttStyle;
            }
            catch { }
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            if (!_embeddedInHost)
            {
                ApplyDwmBackdrop();
            }
        }

        private void ApplyDwmBackdrop()
        {
            if (_embeddedInHost) return;
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                int dark = 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = 2;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

                HwndSource source = HwndSource.FromHwnd(hwnd);
                if (_glassStyle == "Aero")
                {
                    if (source != null && source.CompositionTarget != null)
                        source.CompositionTarget.BackgroundColor = Colors.Transparent;
                    Background = Brushes.Transparent;

                    MARGINS m = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
                    DwmExtendFrameIntoClientArea(hwnd, ref m);

                    int none = DWMSBT_NONE;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref none, sizeof(int));

                    byte blurAlpha = (byte)Math.Max(20, Math.Min(200, (int)((_glassOpacity - 30) * 2.2)));
                    uint abgr = ((uint)blurAlpha << 24) | 0x00241A10;
                    SetAccentPolicy(hwnd, 4, abgr);
                }
                else if (_glassStyle == "Acrylic")
                {
                    SetAccentPolicy(hwnd, 0, 0);
                    if (source != null && source.CompositionTarget != null)
                        source.CompositionTarget.BackgroundColor = Colors.Transparent;
                    Background = Brushes.Transparent;

                    MARGINS m = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
                    DwmExtendFrameIntoClientArea(hwnd, ref m);

                    int backdrop = DWMSBT_TRANSIENTWINDOW;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
                }
                else
                {
                    SetAccentPolicy(hwnd, 0, 0);
                    int backdrop = DWMSBT_NONE;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));

                    MARGINS m = new MARGINS { cxLeftWidth = 0, cxRightWidth = 0, cyTopHeight = 0, cyBottomHeight = 0 };
                    DwmExtendFrameIntoClientArea(hwnd, ref m);

                    int captionColor = 0x001D1410;
                    DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));

                    if (source != null && source.CompositionTarget != null)
                        source.CompositionTarget.BackgroundColor = Color.FromRgb(11, 14, 20);
                    Background = BrushFromHex("#FF0B0E14");
                }
            }
            catch { }
        }

        private static void SetAccentPolicy(IntPtr hwnd, int accentState, uint gradientColor)
        {
            try
            {
                ACCENTPOLICY policy = new ACCENTPOLICY
                {
                    AccentState = accentState,
                    AccentFlags = accentState > 0 ? 2 : 0,
                    GradientColor = gradientColor,
                    AnimationId = 0
                };
                int size = Marshal.SizeOf(policy);
                IntPtr ptr = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(policy, ptr, false);
                    WINCOMPATTRDATA data = new WINCOMPATTRDATA
                    {
                        Attribute = 19,
                        Data = ptr,
                        SizeOfData = (UIntPtr)size
                    };
                    SetWindowCompositionAttribute(hwnd, ref data);
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }
            catch { }
        }

        private void ApplySurfaceTheme()
        {
            if (_embeddedInHost && _chromeRootBorder != null)
            {
                HardwareThemeHost.ApplyChromeBorderStyle(
                    _chromeRootBorder,
                    _chromeTitleBar,
                    _chromeTitleText,
                    _hostTheme,
                    WindowState == WindowState.Maximized);

                Brush titleFg = IsClassicRetro ? Brushes.Black : TextPrimaryBrush;
                if (_sidebarToggleIcon != null) _sidebarToggleIcon.Stroke = titleFg;
                if (_sidebarToggleBtn != null)
                {
                    _sidebarToggleBtn.Background = Brushes.Transparent;
                    _sidebarToggleBtn.BorderBrush = Brushes.Transparent;
                }
                StyleChromeCaptionButton(_chromeMinBtn, titleFg);
                StyleChromeCaptionButton(_chromeMaxBtn, titleFg);
                StyleChromeCaptionButton(_chromeCloseBtn, titleFg);
            }

            if (_rootGrid != null) _rootGrid.Background = GetWindowBrush();
            if (_sidebarBorder != null)
            {
                _sidebarBorder.Background = GetSidebarBrush();
                _sidebarBorder.BorderBrush = GetCardBorder(false);
                _sidebarBorder.BorderThickness = new Thickness(0, 0, IsClassicRetro ? 2 : 1, 0);
                if (_embeddedInHost)
                {
                    bool max = WindowState == WindowState.Maximized;
                    _sidebarBorder.CornerRadius = new CornerRadius(0, 0, 0, max ? 0 : (IsClassicRetro ? 8 : 15));
                }
            }
            if (_topBar != null)
            {
                _topBar.Background = GetTopBarBrush();
                _topBar.BorderBrush = GetCardBorder(false);
                _topBar.BorderThickness = new Thickness(0, 0, 0, IsClassicRetro ? 2 : 1);
            }
            if (_brandTitleText != null) _brandTitleText.Foreground = TextPrimaryBrush;
            if (_sectionTitle != null) _sectionTitle.Foreground = TextPrimaryBrush;
            if (_sectionSubtitle != null) _sectionSubtitle.Foreground = TextMutedBrush;

            if (_searchBorder != null)
            {
                _searchBorder.Background = GetMutedSurfaceBrush();
                _searchBorder.BorderBrush = GetCardBorder(false);
            }
            if (_searchIconText != null) _searchIconText.Stroke = TextMutedBrush;
            if (_searchPlaceholder != null) _searchPlaceholder.Foreground = TextMutedBrush;
            if (_searchBox != null)
            {
                _searchBox.Foreground = TextPrimaryBrush;
                _searchBox.CaretBrush = AccentPrimaryBrush;
            }

            if (_appearCard != null)
            {
                _appearCard.Background = GetMutedSurfaceBrush();
                _appearCard.BorderBrush = GetCardBorder(false);
            }
            if (_opacityLabelText != null) _opacityLabelText.Foreground = TextSecondaryBrush;
            if (_opacityValText != null) _opacityValText.Foreground = TextPrimaryBrush;
            if (_accentLabelText != null) _accentLabelText.Foreground = TextSecondaryBrush;

            if (_footerCard != null)
            {
                _footerCard.Background = GetMutedSurfaceBrush();
                _footerCard.BorderBrush = GetCardBorder(false);
            }
            if (_footerDivider != null) _footerDivider.Background = RowDividerBrush;
            if (_statusText != null) _statusText.Foreground = TextMutedBrush;
            if (_createdByText != null) _createdByText.Foreground = TextSecondaryBrush;
            if (_supportLabelText != null) _supportLabelText.Foreground = TextMutedBrush;
            if (_donateLink != null) _donateLink.Foreground = CyanColorBrush;

            ApplyActionButtonTheme(_langBtn, false);
            ApplyActionButtonTheme(_glassBtn, false);
            ApplyActionButtonTheme(_hudBtn, false);
            ApplyActionButtonTheme(_privacyBtn, false);
            ApplyActionButtonTheme(_exportBtn, false);
            ApplyActionButtonTheme(_copyBtn, false);
            ApplyActionButtonTheme(_refreshBtn, true);

            UpdateNavHighlight();
            UpdateAccentDotHighlights();
        }

        private void ApplyActionButtonTheme(Button btn, bool primary)
        {
            if (btn == null) return;
            if (primary)
            {
                btn.Background = AccentPrimaryBrush;
                btn.BorderBrush = AccentPrimaryBrush;
                btn.Foreground = AccentForegroundBrush;
                SetIconButtonText(btn, null, AccentForegroundBrush);
            }
            else
            {
                btn.Background = GetMutedSurfaceBrush();
                btn.BorderBrush = GetCardBorder(false);
                btn.Foreground = TextPrimaryBrush;
            }
        }

        private static void StyleChromeCaptionButton(Button btn, Brush fg)
        {
            if (btn == null) return;
            btn.Foreground = fg;
            TextBlock tb = btn.Content as TextBlock;
            if (tb != null) tb.Foreground = fg;
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width);
            _telemetry.Sample();
            if (!_embeddedInHost || IsVisible)
            {
                if (_snapshot == null && !_scanInProgress) LoadHardwareAsync();
                if (!_liveTimer.IsEnabled) _liveTimer.Start();
            }
        }

        private void OnLiveTimerTick(object sender, EventArgs e)
        {
            if (_isClosing || (_embeddedInHost && !IsVisible))
            {
                _liveTimer.Stop();
                return;
            }

            _latestSample = _telemetry.Sample();
            PushHistory(_cpuHistory, _latestSample.CpuPercent);
            PushHistory(_gpuHistory, _latestSample.GpuPercent);
            PushHistory(_ramHistory, _latestSample.RamPercent);
            double netTotalKb = (_latestSample.NetDownBytesPerSec + _latestSample.NetUpBytesPerSec) / 1024.0;
            PushHistory(_netHistory, netTotalKb);
            UpdateLiveTelemetryWidgets();

            if (_trayIcon != null)
            {
                try
                {
                    string tip = string.Format("Hardware Info | CPU {0:0}% | GPU {1:0}% | RAM {2:0}%",
                        _latestSample.CpuPercent, _latestSample.GpuPercent, _latestSample.RamPercent);
                    _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                }
                catch { }
            }
        }

        private static void PushHistory(List<double> list, double value)
        {
            list.Add(value);
            if (list.Count > 30) list.RemoveAt(0);
        }

        private void UpdateLiveTelemetryWidgets()
        {
            if (_liveCpuVal != null)
            {
                _liveCpuVal.Text = string.Format("{0:0.0}%", _latestSample.CpuPercent);
                UpdateSparkline(_liveCpuLine, _cpuHistory, 100.0);
            }
            if (_liveGpuVal != null)
            {
                _liveGpuVal.Text = string.Format("{0:0.0}%", _latestSample.GpuPercent);
                if (_liveGpuSub != null)
                {
                    _liveGpuSub.Text = _latestSample.GpuVramUsedBytes > 0
                        ? ("VRAM: " + HardwareCollector.FormatBytes(_latestSample.GpuVramUsedBytes))
                        : "3D Engine";
                }
                UpdateSparkline(_liveGpuLine, _gpuHistory, 100.0);
            }
            if (_liveRamVal != null)
            {
                _liveRamVal.Text = string.Format("{0:0}%", _latestSample.RamPercent);
                if (_liveRamSub != null && _latestSample.RamTotalBytes > 0)
                {
                    _liveRamSub.Text = HardwareCollector.FormatBytes(_latestSample.RamUsedBytes) + " / " + HardwareCollector.FormatBytes(_latestSample.RamTotalBytes);
                }
                UpdateSparkline(_liveRamLine, _ramHistory, 100.0);
            }
            if (_liveNetVal != null)
            {
                _liveNetVal.Text = "↓ " + LiveTelemetrySampler.FormatRate(_latestSample.NetDownBytesPerSec);
                if (_liveNetSub != null)
                {
                    _liveNetSub.Text = "↑ " + LiveTelemetrySampler.FormatRate(_latestSample.NetUpBytesPerSec);
                }
                double maxNet = 50.0;
                foreach (double v in _netHistory) if (v > maxNet) maxNet = v;
                UpdateSparkline(_liveNetLine, _netHistory, maxNet);
            }
        }

        private static void UpdateSparkline(Polyline line, List<double> values, double maxVal)
        {
            if (line == null || values.Count == 0) return;
            Canvas parentCanvas = line.Parent as Canvas;
            double width = (parentCanvas != null && parentCanvas.ActualWidth > 24.0) ? parentCanvas.ActualWidth : 180.0;
            double height = 38.0;
            PointCollection pts = new PointCollection();
            int count = values.Count;
            double step = count > 1 ? (width / (count - 1)) : width;
            for (int i = 0; i < count; i++)
            {
                double norm = maxVal > 0 ? Math.Max(0.0, Math.Min(1.0, values[i] / maxVal)) : 0.0;
                double x = i * step;
                double y = height - (norm * (height - 4.0)) - 2.0;
                pts.Add(new Point(x, y));
            }
            line.Points = pts;
        }

        private void BuildLayout()
        {
            _rootGrid = new Grid { Background = GetWindowBrush() };
            _sidebarCol = new ColumnDefinition { Width = new GridLength(244) };
            _rootGrid.ColumnDefinitions.Add(_sidebarCol);
            _rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Left Sidebar
            _sidebarBorder = new Border
            {
                Background = GetSidebarBrush(),
                BorderBrush = GetCardBorder(false),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(12, 14, 12, 12)
            };
            Grid.SetColumn(_sidebarBorder, 0);

            DockPanel sidebarDock = new DockPanel { LastChildFill = true };

            // Brand header (compact in embedded mode since titlebar has the app title)
            StackPanel brandOuter = new StackPanel { Margin = new Thickness(6, 0, 6, 12) };
            StackPanel brandRow = new StackPanel { Orientation = Orientation.Horizontal };
            if (_appIconSource != null)
            {
                brandRow.Children.Add(new Image
                {
                    Source = _appIconSource,
                    Width = 26,
                    Height = 26,
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            StackPanel brandText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _brandTitleText = new TextBlock
            {
                Text = Localization.T("BrandTitle"),
                FontFamily = DisplayFont,
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush
            };
            brandText.Children.Add(_brandTitleText);
            _machineNameText = new TextBlock
            {
                Text = Localization.T("PrivacyActive"),
                FontSize = 13.75,
                Foreground = GreenColorBrush,
                Margin = new Thickness(0, 1, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            brandText.Children.Add(_machineNameText);
            brandRow.Children.Add(brandText);
            brandOuter.Children.Add(brandRow);
            DockPanel.SetDock(brandOuter, Dock.Top);
            sidebarDock.Children.Add(brandOuter);

            // Bottom stack: Theme/Appearance Card + Footer Credits
            StackPanel bottomStack = new StackPanel { Margin = new Thickness(2, 8, 2, 0) };

            if (!_embeddedInHost)
            {
                _appearCard = new Border
                {
                    Background = GetMutedSurfaceBrush(),
                    BorderBrush = GetCardBorder(false),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 8)
                };
                StackPanel appearPanel = new StackPanel();

                Grid opHead = new Grid();
                opHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                opHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                _opacityLabelText = new TextBlock { Text = Localization.T("OpacityLabel"), FontSize = 13.75, Foreground = TextSecondaryBrush };
                _opacityValText = new TextBlock { Text = _glassOpacity + "%", FontSize = 13.75, FontWeight = FontWeights.SemiBold, Foreground = TextPrimaryBrush };
                Grid.SetColumn(_opacityValText, 1);
                opHead.Children.Add(_opacityLabelText);
                opHead.Children.Add(_opacityValText);
                appearPanel.Children.Add(opHead);

                _opacitySlider = new Slider
                {
                    Minimum = 45,
                    Maximum = 100,
                    Value = _glassOpacity,
                    IsSnapToTickEnabled = true,
                    TickFrequency = 1,
                    Margin = new Thickness(0, 3, 0, 6)
                };
                _opacitySlider.ValueChanged += OnOpacitySliderChanged;
                appearPanel.Children.Add(_opacitySlider);

                _accentLabelText = new TextBlock { Text = Localization.T("AccentLabel"), FontSize = 13.75, Foreground = TextSecondaryBrush, Margin = new Thickness(0, 0, 0, 5) };
                appearPanel.Children.Add(_accentLabelText);

                StackPanel dotsRow = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (KeyValuePair<string, string> kv in AccentPalette)
                {
                    string key = kv.Key;
                    Brush col = BrushFromHex(kv.Value);
                    Border dot = new Border
                    {
                        Width = 18,
                        Height = 18,
                        CornerRadius = new CornerRadius(9),
                        Background = col,
                        BorderThickness = new Thickness(2),
                        BorderBrush = Brushes.Transparent,
                        Margin = new Thickness(0, 0, 7, 0),
                        Cursor = Cursors.Hand,
                        ToolTip = key
                    };
                    dot.MouseLeftButtonUp += delegate
                    {
                        _accentKey = key;
                        _accentBrush = col;
                        _settings.AccentKey = key;
                        _settings.Save();
                        ApplySurfaceTheme();
                        RenderActiveSection();
                    };
                    _accentDots[key] = dot;
                    dotsRow.Children.Add(dot);
                }
                appearPanel.Children.Add(dotsRow);
                _appearCard.Child = appearPanel;
                bottomStack.Children.Add(_appearCard);
            }

            // Footer credits card
            _footerCard = new Border
            {
                Background = GetMutedSurfaceBrush(),
                BorderBrush = GetCardBorder(false),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 8, 10, 8)
            };
            StackPanel footerPanel = new StackPanel();
            _statusText = new TextBlock { Text = Localization.T("Scanning"), FontSize = 13.125, Foreground = TextMutedBrush, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
            footerPanel.Children.Add(_statusText);
            _footerDivider = new Border { Height = 1, Background = RowDividerBrush, Margin = new Thickness(0, 0, 0, 6) };
            footerPanel.Children.Add(_footerDivider);
            _createdByText = new TextBlock { Text = Localization.T("CreatedBy"), FontSize = 13.75, Foreground = TextSecondaryBrush, TextWrapping = TextWrapping.Wrap };
            footerPanel.Children.Add(_createdByText);

            WrapPanel donateRow = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
            _supportLabelText = new TextBlock { Text = Localization.T("SupportLabel"), FontSize = 13.75, Foreground = TextMutedBrush };
            donateRow.Children.Add(_supportLabelText);
            _donateLink = new TextBlock
            {
                Text = "Revolut.Me",
                FontSize = 13.75,
                FontWeight = FontWeights.SemiBold,
                Foreground = CyanColorBrush,
                Cursor = Cursors.Hand,
                ToolTip = "https://www.revolut.me/grouvya"
            };
            _donateLink.MouseEnter += delegate { _donateLink.TextDecorations = TextDecorations.Underline; };
            _donateLink.MouseLeave += delegate { _donateLink.TextDecorations = null; };
            _donateLink.MouseLeftButtonUp += delegate { OpenTrustedHttpsUrl("https://www.revolut.me/grouvya"); };
            donateRow.Children.Add(_donateLink);
            footerPanel.Children.Add(donateRow);
            _footerCard.Child = footerPanel;
            bottomStack.Children.Add(_footerCard);

            DockPanel.SetDock(bottomStack, Dock.Bottom);
            sidebarDock.Children.Add(bottomStack);

            // Navigation items (scrollable if window is short)
            ScrollViewer navScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            StackPanel navPanel = new StackPanel();
            AddNavItem(navPanel, "Overview",    "NavOverview",    "\uE80F");
            AddNavItem(navPanel, "CPU",         "NavCpu",         "\uE950");
            AddNavItem(navPanel, "GPU",         "NavGpu",         "\uE7F4");
            AddNavItem(navPanel, "Memory",      "NavMemory",      "\uE964");
            AddNavItem(navPanel, "Storage",     "NavStorage",     "\uEDA2");
            AddNavItem(navPanel, "Motherboard", "NavMotherboard", "\uE7F8");
            AddNavItem(navPanel, "Network",     "NavNetwork",     "\uE839");
            AddNavItem(navPanel, "Peripherals", "NavPeripherals", "\uE767");
            AddNavItem(navPanel, "Processes",   "NavProcesses",   "\uE9D9");
            AddNavItem(navPanel, "Health",      "NavHealth",      "\uE95E");
            AddNavItem(navPanel, "Benchmark",   "NavBenchmark",   "\uEC4A");
            AddNavItem(navPanel, "OS",          "NavOs",          "\uE770");
            navScroll.Content = navPanel;
            sidebarDock.Children.Add(navScroll);

            _sidebarBorder.Child = sidebarDock;
            _rootGrid.Children.Add(_sidebarBorder);

            // Main Content Area
            DockPanel mainDock = new DockPanel { LastChildFill = true };
            Grid.SetColumn(mainDock, 1);

            // Top Header Bar (content-aware: title + WrapPanel of action buttons + search bar)
            _topBar = new Border
            {
                Background = GetTopBarBrush(),
                BorderBrush = GetCardBorder(false),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(22, 14, 22, 12)
            };
            DockPanel.SetDock(_topBar, Dock.Top);

            StackPanel topOuter = new StackPanel();

            StackPanel titleStack = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            _sectionTitle = new TextBlock
            {
                Text = Localization.T("TitleOverview"),
                FontFamily = DisplayFont,
                FontSize = 25,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextWrapping = TextWrapping.Wrap
            };
            _sectionSubtitle = new TextBlock
            {
                Text = Localization.T("SubOverview"),
                FontSize = 15,
                Foreground = TextMutedBrush,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            titleStack.Children.Add(_sectionTitle);
            titleStack.Children.Add(_sectionSubtitle);
            topOuter.Children.Add(titleStack);

            _actionWrap = new WrapPanel { Margin = new Thickness(0, 0, -6, 2) };

            _langBtn = CreateIconButton("\uE774", Localization.T("LangButton"), false, AccentPrimaryBrush);
            _langBtn.Margin = new Thickness(0, 0, 6, 6);
            _langBtn.Click += OnToggleLanguageClick;
            _actionWrap.Children.Add(_langBtn);

            if (!_embeddedInHost)
            {
                _glassBtn = CreateIconButton("\uE706", Localization.T("GlassAero"), false, CyanColorBrush);
                _glassBtn.Margin = new Thickness(0, 0, 6, 6);
                _glassBtn.Click += OnCycleGlassClick;
                _actionWrap.Children.Add(_glassBtn);
            }

            _hudBtn = CreateIconButton("\uE8A7", Localization.T("MiniHudBtn"), false, IndigoColorBrush);
            _hudBtn.Margin = new Thickness(0, 0, 6, 6);
            _hudBtn.Click += OnOpenMiniHudClick;
            _actionWrap.Children.Add(_hudBtn);

            _privacyBtn = CreateIconButton("\uE72E", Localization.T("PrivacyOn"), false, GreenColorBrush);
            _privacyBtn.Margin = new Thickness(0, 0, 6, 6);
            _privacyBtn.Click += OnTogglePrivacyClick;
            _actionWrap.Children.Add(_privacyBtn);

            _exportBtn = CreateIconButton("\uE74E", Localization.T("ExportBtn"), false, PurpleColorBrush);
            _exportBtn.Margin = new Thickness(0, 0, 6, 6);
            _exportBtn.Click += OnExportClick;
            _actionWrap.Children.Add(_exportBtn);

            _copyBtn = CreateIconButton("\uE8C8", Localization.T("CopyReport"), false, TextSecondaryBrush);
            _copyBtn.Margin = new Thickness(0, 0, 6, 6);
            _copyBtn.Click += OnCopyReportClick;
            _actionWrap.Children.Add(_copyBtn);

            _refreshBtn = CreateIconButton("\uE72C", Localization.T("Refresh"), true, AccentForegroundBrush);
            _refreshBtn.Margin = new Thickness(0, 0, 6, 6);
            _refreshBtn.Click += OnRefreshClick;
            _actionWrap.Children.Add(_refreshBtn);

            topOuter.Children.Add(_actionWrap);

            // Search Bar
            _searchBorder = new Border
            {
                Background = GetMutedSurfaceBrush(),
                BorderBrush = GetCardBorder(false),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 4, 0, 0)
            };
            Grid searchGrid = new Grid();
            searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _searchIconText = MakeEmberVector("\uE721", TextMutedBrush, 13);
            _searchIconText.Margin = new Thickness(0, 0, 8, 0);
            searchGrid.Children.Add(_searchIconText);

            Grid inputLayer = new Grid();
            _searchPlaceholder = new TextBlock
            {
                Text = Localization.T("SearchPlaceholder"),
                FontSize = 15.625,
                Foreground = TextMutedBrush,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            _searchBox = new TextBox
            {
                FontSize = 15.625,
                Foreground = TextPrimaryBrush,
                CaretBrush = AccentPrimaryBrush,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _searchBox.TextChanged += OnSearchTextChanged;
            inputLayer.Children.Add(_searchPlaceholder);
            inputLayer.Children.Add(_searchBox);
            Grid.SetColumn(inputLayer, 1);
            searchGrid.Children.Add(inputLayer);
            _searchBorder.Child = searchGrid;
            topOuter.Children.Add(_searchBorder);

            _topBar.Child = topOuter;
            mainDock.Children.Add(_topBar);

            _contentScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(22, 16, 18, 22)
            };
            _contentHost = new StackPanel();
            _contentScroll.Content = _contentHost;
            mainDock.Children.Add(_contentScroll);

            _rootGrid.Children.Add(mainDock);

            if (_embeddedInHost)
            {
                // Frameless Smart DE rounded glass shell chrome
                _chromeRootBorder = new Border
                {
                    CornerRadius = new CornerRadius(16),
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(8),
                    ClipToBounds = true
                };

                DockPanel shellDock = new DockPanel { LastChildFill = true };

                _chromeTitleBar = new Border
                {
                    Height = 40,
                    Padding = new Thickness(10, 0, 8, 0),
                    BorderThickness = new Thickness(0, 0, 0, 1)
                };
                _chromeTitleBar.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs ev)
                {
                    if (ev.ClickCount == 2)
                    {
                        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                        return;
                    }
                    if (ev.ButtonState == MouseButtonState.Pressed)
                    {
                        try { DragMove(); } catch { }
                    }
                };

                Grid titleGrid = new Grid();
                titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                // Left: Sidebar toggle + App icon + Title
                StackPanel leftChrome = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };

                _sidebarToggleIcon = new Path
                {
                    Width = 13,
                    Height = 13,
                    Stretch = Stretch.Uniform,
                    Data = Geometry.Parse("M 2,4 H 14 M 2,8 H 14 M 2,12 H 14"),
                    Stroke = TextPrimaryBrush,
                    StrokeThickness = 1.8,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _sidebarToggleBtn = CreateCaptionButton(_sidebarToggleIcon, "Toggle navigation sidebar");
                _sidebarToggleBtn.Margin = new Thickness(0, 0, 6, 0);
                _sidebarToggleBtn.Click += delegate
                {
                    bool currentlyOpen = _sidebarBorder.Visibility == Visibility.Visible;
                    _sidebarUserOverride = !currentlyOpen;
                    UpdateResponsiveLayout(ActualWidth > 0 ? ActualWidth : Width);
                };
                leftChrome.Children.Add(_sidebarToggleBtn);

                if (_appIconSource != null)
                {
                    leftChrome.Children.Add(new Image
                    {
                        Source = _appIconSource,
                        Width = 18,
                        Height = 18,
                        Margin = new Thickness(2, 0, 8, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }

                _chromeTitleText = new TextBlock
                {
                    Text = Localization.T("AppTitle"),
                    FontFamily = DisplayFont,
                    FontSize = 16.25,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                leftChrome.Children.Add(_chromeTitleText);
                Grid.SetColumn(leftChrome, 0);
                titleGrid.Children.Add(leftChrome);

                // Right: Theme picker pill + Min / Max / Close
                StackPanel rightChrome = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };


                var minPath = new Path
                {
                    Width = 10,
                    Height = 10,
                    Stretch = Stretch.Uniform,
                    Data = Geometry.Parse("M 1,5.5 H 9"),
                    Stroke = TextSecondaryBrush,
                    StrokeThickness = 1.6,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };
                _chromeMinBtn = CreateCaptionButton(minPath, "Minimize");
                _chromeMinBtn.Click += delegate { WindowState = WindowState.Minimized; };
                rightChrome.Children.Add(_chromeMinBtn);

                _chromeMaxIcon = new Path
                {
                    Width = 10,
                    Height = 10,
                    Stretch = Stretch.Uniform,
                    Data = Geometry.Parse("M 2,2 H 10 V 10 H 2 Z"),
                    Stroke = TextSecondaryBrush,
                    StrokeThickness = 1.4,
                    StrokeLineJoin = PenLineJoin.Round
                };
                _chromeMaxBtn = CreateCaptionButton(_chromeMaxIcon, "Maximize / Restore");
                _chromeMaxBtn.Click += delegate
                {
                    WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                };
                rightChrome.Children.Add(_chromeMaxBtn);

                var closePath = new Path
                {
                    Width = 10,
                    Height = 10,
                    Stretch = Stretch.Uniform,
                    Data = Geometry.Parse("M 1.5,1.5 L 8.5,8.5 M 8.5,1.5 L 1.5,8.5"),
                    Stroke = RedColorBrush,
                    StrokeThickness = 1.6,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };
                _chromeCloseBtn = CreateCaptionButton(closePath, "Close");
                _chromeCloseBtn.Click += delegate { Close(); };
                rightChrome.Children.Add(_chromeCloseBtn);

                Grid.SetColumn(rightChrome, 2);
                titleGrid.Children.Add(rightChrome);

                _chromeTitleBar.Child = titleGrid;
                DockPanel.SetDock(_chromeTitleBar, Dock.Top);
                shellDock.Children.Add(_chromeTitleBar);
                shellDock.Children.Add(_rootGrid);

                _chromeRootBorder.Child = shellDock;
                Content = _chromeRootBorder;
            }
            else
            {
                Content = _rootGrid;
            }

            UpdateNavHighlight();
            UpdateAccentDotHighlights();
        }

        private static ControlTemplate CreateRoundedButtonTemplate(double radius)
        {
            ControlTemplate template = new ControlTemplate(typeof(Button));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);

            template.VisualTree = border;
            return template;
        }

        private Button CreateCaptionButton(UIElement content, string tooltip)
        {
            Button btn = new Button
            {
                Content = content,
                Width = 30,
                Height = 26,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tooltip,
                Template = CreateRoundedButtonTemplate(6)
            };
            btn.MouseEnter += delegate
            {
                btn.Background = IsLightTheme || IsClassicRetro
                    ? new SolidColorBrush(Color.FromArgb(30, 0, 0, 0))
                    : new SolidColorBrush(Color.FromArgb(36, 255, 255, 255));
            };
            btn.MouseLeave += delegate { btn.Background = Brushes.Transparent; };
            return btn;
        }

        private void OnOpacitySliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_opacityValText == null) return;
            _glassOpacity = (int)Math.Round(e.NewValue);
            _opacityValText.Text = _glassOpacity + "%";
            _settings.GlassOpacity = _glassOpacity;
            _settings.Save();
            ApplyDwmBackdrop();
            ApplySurfaceTheme();
            RenderActiveSection();
        }

        private void UpdateAccentDotHighlights()
        {
            foreach (KeyValuePair<string, Border> kv in _accentDots)
            {
                kv.Value.BorderBrush = (kv.Key == _accentKey) ? Brushes.White : Brushes.Transparent;
            }
        }

        private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
        {
            _searchQuery = (_searchBox.Text ?? "").Trim();
            _searchPlaceholder.Visibility = _searchQuery.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            RenderActiveSection();
        }

        private static Path MakeEmberVector(string glyph, Brush stroke, double size)
        {
            string data;
            switch (glyph)
            {
                case "\uE80F": data = "M 3,11.5 L 12,4 L 21,11.5 M 5.5,10 V 20 H 18.5 V 10"; break; // Overview / Home
                case "\uE950": data = "M 7,7 H 17 V 17 H 7 Z M 10,3 V 7 M 14,3 V 7 M 10,17 V 21 M 14,17 V 21 M 3,10 H 7 M 3,14 H 7 M 17,10 H 21 M 17,14 H 21"; break; // CPU
                case "\uE7F4": data = "M 3,6.5 H 21 V 16.5 H 3 Z M 8,20 H 16 M 12,16.5 V 20"; break; // GPU / Display
                case "\uE964": data = "M 3,7.5 H 21 V 15.5 H 3 Z M 6.5,15.5 V 18.5 M 10,15.5 V 18.5 M 14,15.5 V 18.5 M 17.5,15.5 V 18.5 M 6.5,10.5 H 9 M 11,10.5 H 13.5 M 15.5,10.5 H 17.5"; break; // Memory
                case "\uEDA2": data = "M 4,6.5 H 20 V 17.5 H 4 Z M 4,12 H 20 M 16,14.8 H 17.5"; break; // Storage
                case "\uE7F8": data = "M 4,4.5 H 20 V 19.5 H 4 Z M 8,8.5 H 13 V 13.5 H 8 Z M 16,8.5 H 17.5 M 16,11.5 H 17.5 M 8,16.2 H 16"; break; // Motherboard
                case "\uE839": data = "M 12,3.5 A 8.5,8.5 0 1 1 11.99,3.5 Z M 3.8,12 H 20.2 M 12,3.5 C 9.2,7 9.2,17 12,20.5 M 12,3.5 C 14.8,7 14.8,17 12,20.5"; break; // Network
                case "\uE767": data = "M 5,9.5 H 9 L 13.5,5.5 V 18.5 L 9,14.5 H 5 Z M 16.5,9 C 17.8,10.5 17.8,13.5 16.5,15 M 19,6.8 C 21.2,9.5 21.2,14.5 19,17.2"; break; // Peripherals / Audio
                case "\uE9D9": data = "M 3.5,12 H 7.5 L 10,5.5 L 14,18.5 L 16.5,12 H 20.5"; break; // Processes
                case "\uE95E": data = "M 12,20 C 12,20 4,14.8 4,9.2 C 4,6.5 6.2,4.5 8.8,4.5 C 10.4,4.5 11.5,5.4 12,6.5 C 12.5,5.4 13.6,4.5 15.2,4.5 C 17.8,4.5 20,6.5 20,9.2 C 20,14.8 12,20 12,20 Z"; break; // Health
                case "\uEC4A": data = "M 4.5,15 A 7.5,7.5 0 1 1 19.5,15 M 12,15 L 16,9.5"; break; // Benchmark
                case "\uE770": data = "M 4,4.5 H 11 V 11 H 4 Z M 13,4.5 H 20 V 11 H 13 Z M 4,13 H 11 V 19.5 H 4 Z M 13,13 H 20 V 19.5 H 13 Z"; break; // OS
                case "\uE701": data = "M 3.5,9.5 C 8.2,4.8 15.8,4.8 20.5,9.5 M 6.8,13 C 9.7,10.1 14.3,10.1 17.2,13 M 10,16.5 C 11.1,15.4 12.9,15.4 14,16.5 M 12,19.4 H 12.02"; break; // Wi-Fi / Ping
                case "\uE706": data = "M 12,7.5 A 4.5,4.5 0 1 1 11.99,7.5 Z M 12,2.8 V 4.8 M 12,19.2 V 21.2 M 2.8,12 H 4.8 M 19.2,12 H 21.2 M 5.5,5.5 L 6.9,6.9 M 17.1,17.1 L 18.5,18.5 M 18.5,5.5 L 17.1,6.9 M 6.9,17.1 L 5.5,18.5"; break; // Brightness / Glass
                case "\uE711": data = "M 6,6 L 18,18 M 18,6 L 6,18"; break; // Clear / Close
                case "\uE72C": data = "M 19.5,12 A 7.5,7.5 0 1 1 17.1,6.5 M 19.5,4.5 V 9 H 15"; break; // Refresh
                case "\uE72E": data = "M 6.5,11 H 17.5 V 20 H 6.5 Z M 8.5,11 V 8 A 3.5,3.5 0 0 1 15.5,8 V 11 M 12,14.5 V 16.5"; break; // Lock / Security / Privacy / BIOS
                case "\uE74E": data = "M 5,4 H 16.5 L 19.5,7 V 20 H 4.5 V 4 Z M 8,4 V 9 H 15 V 4 M 8,14 H 16 V 20 H 8 Z"; break; // Export / Save
                case "\uE768": data = "M 7,5.2 L 18.8,12 L 7,18.8 Z"; break; // Play / Run benchmark
                case "\uE774": data = "M 12,3.5 A 8.5,8.5 0 1 1 11.99,3.5 Z M 3.8,12 H 20.2 M 12,3.5 C 8.8,7 8.8,17 12,20.5 M 12,3.5 C 15.2,7 15.2,17 12,20.5"; break; // Language / Globe
                case "\uE7E8": data = "M 12,3.5 V 11.5 M 7.2,6.2 A 7.5,7.5 0 1 0 16.8,6.2"; break; // Power / Startup apps
                case "\uE7FC": data = "M 5.5,8.5 H 18.5 C 20.5,8.5 21.8,10.2 21.5,12.2 L 20.8,16.5 C 20.5,18 19.2,19 17.8,18.8 L 15.5,16.2 H 8.5 L 6.2,18.8 C 4.8,19 3.5,18 3.2,16.5 L 2.5,12.2 C 2.2,10.2 3.5,8.5 5.5,8.5 Z M 7.5,12.5 H 10.5 M 9,11 V 14 M 15.5,12 H 15.52 M 17.2,13.5 H 17.22"; break; // Gaming / Gamepad
                case "\uE83F": data = "M 3.5,8 H 18.5 V 16 H 3.5 Z M 20.5,10.5 V 13.5 M 6.2,10.6 H 13.2 V 13.4 H 6.2 Z"; break; // Battery / Power
                case "\uE88E": data = "M 12,18.5 V 5.5 M 12,5.5 L 9.5,8.5 M 12,5.5 L 14.5,8.5 M 12,15 L 7.8,12 V 9.5 M 12,13.5 L 16.2,10.5 V 8 M 10.2,18.5 A 1.8,1.8 0 1 0 13.8,18.5 A 1.8,1.8 0 1 0 10.2,18.5"; break; // USB / Peripherals
                case "\uE8A7": data = "M 4.5,7.5 H 16.5 V 19.5 H 4.5 Z M 11.5,4.5 H 19.5 V 12.5 M 11,13 L 19.5,4.5"; break; // Pop-out / Mini HUD
                case "\uE8C8": data = "M 8.5,8.5 H 19 V 19.5 H 8.5 Z M 5.5,15.5 H 4.5 V 4.5 H 15.5 V 5.5"; break; // Copy
                case "\uE721": data = "M 10.5,4 A 6.5,6.5 0 1 1 10.49,4 Z M 15.5,15.5 L 20.5,20.5"; break; // Search
                default:       data = "M 12,4 A 8,8 0 1 1 11.99,4 Z M 12,8.5 V 12.5 M 12,15.5 H 12.02"; break; // Info fallback
            }
            return new Path
            {
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                Data = Geometry.Parse(data),
                Stroke = stroke,
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
        }

        private void AddNavItem(StackPanel parent, string key, string labelKey, string glyph)
        {
            Border item = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 2),
                Cursor = Cursors.Hand,
                Background = Brushes.Transparent
            };

            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border indicator = new Border
            {
                Width = 3,
                Height = 16,
                CornerRadius = new CornerRadius(2),
                Background = Brushes.Transparent,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(indicator, 0);
            grid.Children.Add(indicator);

            Path icon = MakeEmberVector(glyph, TextMutedBrush, 15);
            Grid.SetColumn(icon, 1);
            grid.Children.Add(icon);

            TextBlock txt = new TextBlock
            {
                Text = Localization.T(labelKey),
                Tag = labelKey,
                FontSize = 15.625,
                Foreground = TextSecondaryBrush,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(txt, 2);
            grid.Children.Add(txt);

            item.Child = grid;
            item.MouseEnter += delegate { if (_activeSection != key) item.Background = GetNavHoverBrush(); };
            item.MouseLeave += delegate { if (_activeSection != key) item.Background = Brushes.Transparent; };
            item.MouseLeftButtonUp += delegate
            {
                _activeSection = key;
                if (_searchBox.Text.Length > 0) _searchBox.Text = "";
                UpdateNavHighlight();
                RenderActiveSection();
            };

            _navItems[key] = item;
            _navIndicators[key] = indicator;
            _navIcons[key] = icon;
            _navLabels[key] = txt;
            parent.Children.Add(item);
        }

        private void ApplyLocalizedChrome()
        {
            Title = Localization.T("AppTitle");
            if (_chromeTitleText != null) _chromeTitleText.Text = Localization.T("AppTitle");
            if (_brandTitleText != null) _brandTitleText.Text = Localization.T("BrandTitle");

            foreach (KeyValuePair<string, TextBlock> kv in _navLabels)
            {
                string labelKey = kv.Value.Tag as string;
                if (!string.IsNullOrEmpty(labelKey)) kv.Value.Text = Localization.T(labelKey);
            }

            SetIconButtonText(_langBtn, Localization.T("LangButton"), AccentPrimaryBrush);
            _langBtn.ToolTip = Localization.T("LangTooltip");

            if (_glassBtn != null)
            {
                string glassLbl = _glassStyle == "Aero" ? Localization.T("GlassAero")
                    : (_glassStyle == "Acrylic" ? Localization.T("GlassAcrylic") : Localization.T("GlassSolid"));
                SetIconButtonText(_glassBtn, glassLbl, _glassStyle == "Solid" ? TextMutedBrush : CyanColorBrush);
                _glassBtn.ToolTip = Localization.T("GlassCycleTip");
            }

            SetIconButtonText(_hudBtn, Localization.T("MiniHudBtn"), IndigoColorBrush);
            _hudBtn.ToolTip = Localization.T("MiniHudTip");

            SetIconButtonText(_privacyBtn, _privacyMode ? Localization.T("PrivacyOn") : Localization.T("PrivacyOff"), _privacyMode ? GreenColorBrush : AmberColorBrush);
            _privacyBtn.ToolTip = Localization.T("PrivacyTooltip");
            _privacyBtn.BorderBrush = _privacyMode ? GetCardBorder(false) : AmberColorBrush;

            SetIconButtonText(_exportBtn, Localization.T("ExportBtn"), PurpleColorBrush);
            _exportBtn.ToolTip = Localization.T("ExportTooltip");

            SetIconButtonText(_copyBtn, Localization.T("CopyReport"), TextSecondaryBrush);
            if (_refreshBtn.IsEnabled) SetIconButtonText(_refreshBtn, Localization.T("Refresh"), AccentForegroundBrush);

            _searchPlaceholder.Text = Localization.T("SearchPlaceholder");
            if (_opacityLabelText != null) _opacityLabelText.Text = Localization.T("OpacityLabel");
            if (_accentLabelText != null) _accentLabelText.Text = Localization.T("AccentLabel");

            _machineNameText.Text = _privacyMode ? Localization.T("PrivacyActive") : Environment.MachineName;
            _machineNameText.Foreground = _privacyMode ? GreenColorBrush : AccentPrimaryBrush;

            _createdByText.Text = Localization.T("CreatedBy");
            _supportLabelText.Text = Localization.T("SupportLabel");

            _statusText.Text = _snapshot != null
                ? (Localization.T("UpdatedAt") + _snapshot.CollectedAt.ToString("HH:mm:ss"))
                : Localization.T("Scanning");
        }

        private void OnToggleLanguageClick(object sender, RoutedEventArgs e)
        {
            Localization.ToggleLanguage();
            _settings.UseGeorgian = Localization.IsGeorgian;
            _settings.Save();
            ApplyLocalizedChrome();
            RenderActiveSection();
        }

        private void OnCycleGlassClick(object sender, RoutedEventArgs e)
        {
            if (_embeddedInHost) return;
            if (_glassStyle == "Aero") _glassStyle = "Acrylic";
            else if (_glassStyle == "Acrylic") _glassStyle = "Solid";
            else _glassStyle = "Aero";

            _settings.GlassStyle = _glassStyle;
            _settings.Save();
            ApplyDwmBackdrop();
            ApplySurfaceTheme();
            ApplyLocalizedChrome();
            RenderActiveSection();
        }

        private void OnOpenMiniHudClick(object sender, RoutedEventArgs e)
        {
            OpenMiniHudInternal(hideMainWindow: true);
        }

        private void OpenMiniHudInternal(bool hideMainWindow)
        {
            if (_activeHud != null)
            {
                try { _activeHud.CloseForHost(); } catch { }
                _activeHud = null;
            }

            if (hideMainWindow)
            {
                _liveTimer.Stop();
                Hide();
            }

            CompactHudWindow hud = new CompactHudWindow(AccentPrimaryBrush, _glassOpacity, delegate
            {
                if (_isClosing) return;
                _activeHud = null;
                OpenForHost();
            }, _embeddedInHost);

            hud.Closed += delegate
            {
                if (_activeHud == hud) _activeHud = null;
                if (_isClosing || IsVisible) return;
                if (_embeddedInHost) OpenForHost();
                else
                {
                    Show();
                    Activate();
                }
            };
            _activeHud = hud;
            hud.Show();
        }

        private void OnTogglePrivacyClick(object sender, RoutedEventArgs e)
        {
            _privacyMode = !_privacyMode;
            _settings.PrivacyMode = _privacyMode;
            _settings.Save();
            ApplyLocalizedChrome();
            RenderActiveSection();
        }

        private void OnExportClick(object sender, RoutedEventArgs e)
        {
            if (_snapshot == null) return;
            if ((DateTime.Now - _snapshot.CollectedAt).TotalSeconds > 20 || _scanInProgress)
            {
                _afterScan = () => OnExportClick(sender, e);
                LoadHardwareAsync();
                _statusText.Text = Localization.T("QueryingSensors");
                return;
            }
            try
            {
                SaveFileDialog dlg = new SaveFileDialog
                {
                    Title = Localization.T("ExportTooltip"),
                    FileName = "HardwareInfo_Specs_" + DateTime.Now.ToString("yyyyMMdd_HHmm"),
                    DefaultExt = ".png",
                    Filter = Localization.T("ExportFilter")
                };
                if (dlg.ShowDialog(this) == true)
                {
                    if (dlg.FileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    {
                        SpecCardExporter.ExportPng(_snapshot, _lastBenchmark, _privacyMode, dlg.FileName);
                    }
                    else
                    {
                        ReportExporter.Export(_snapshot, _privacyMode, dlg.FileName);
                    }
                    SetIconButtonText(_exportBtn, Localization.T("Exported"), GreenColorBrush);
                    Action<string, string, string> notify = HostNotificationRequested;
                    if (notify != null) notify("Hardware Info", Localization.T("Exported"), dlg.FileName);

                    Task.Delay(1800).ContinueWith(delegate(Task t)
                    {
                        Exception _ = t.Exception;
                        if (_isClosing || Dispatcher.HasShutdownStarted) return;
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            if (!_isClosing) SetIconButtonText(_exportBtn, Localization.T("ExportBtn"), PurpleColorBrush);
                        }));
                    });
                }
            }
            catch (Exception ex)
            {
                ShowEmberErrorDialog(Localization.T("AppTitle"), Localization.T("ExportFailed") + Environment.NewLine + ex.Message);
            }
        }

        private void ShowEmberErrorDialog(string title, string message)
        {
            Window dlg = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.Height,
                Width = 480,
                ShowInTaskbar = false,
                Owner = IsLoaded && IsVisible ? this : null,
                WindowStartupLocation = IsLoaded && IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
            };
            StackPanel stack = new StackPanel();
            StackPanel body = new StackPanel { Margin = new Thickness(24, 20, 24, 18) };
            body.Children.Add(new TextBlock { Text = "HARDWARE INFO", FontFamily = new FontFamily("IBM Plex Mono, Cascadia Mono, Consolas"), FontSize = 13.75, Foreground = TextSecondaryBrush, Margin = new Thickness(0, 0, 0, 10) });
            body.Children.Add(new TextBlock { Text = title, FontSize = 22.5, FontWeight = FontWeights.SemiBold, Foreground = RedColorBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
            body.Children.Add(new TextBlock { Text = message, FontSize = 16.25, Foreground = TextSecondaryBrush, TextWrapping = TextWrapping.Wrap });
            stack.Children.Add(body);
            stack.Children.Add(new Border { Height = 1, Background = RowDividerBrush, Margin = new Thickness(24, 0, 24, 0) });
            var okContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            okContent.Children.Add(new Path
            {
                Width = 11,
                Height = 11,
                Stretch = Stretch.Uniform,
                Data = Geometry.Parse("M 1,5.5 L 4,8.5 L 9.5,2"),
                Stroke = Brushes.White,
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            okContent.Children.Add(new TextBlock { Text = "OK", VerticalAlignment = VerticalAlignment.Center });
            Button ok = new Button { Content = okContent, MinWidth = 100, Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(24, 14, 24, 18), HorizontalAlignment = HorizontalAlignment.Right, Background = RedColorBrush, Foreground = Brushes.White, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, IsDefault = true, IsCancel = true };
            ok.Click += delegate { dlg.Close(); };
            stack.Children.Add(ok);
            dlg.Content = new Border { Background = GetCardBrush(false), BorderBrush = RowDividerBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Margin = new Thickness(14), Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 8, Opacity = 0.42 }, Child = stack };
            dlg.ShowDialog();
        }

        private void UpdateNavHighlight()
        {
            Brush activeBg = GetNavActiveBrush();
            foreach (KeyValuePair<string, Border> kv in _navItems)
            {
                bool active = (kv.Key == _activeSection);
                kv.Value.Background = active ? activeBg : Brushes.Transparent;
                _navIndicators[kv.Key].Background = active ? AccentPrimaryBrush : Brushes.Transparent;
                _navIcons[kv.Key].Stroke = active ? AccentPrimaryBrush : TextMutedBrush;
                _navLabels[kv.Key].Foreground = active ? TextPrimaryBrush : TextSecondaryBrush;
                _navLabels[kv.Key].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }

        private Button CreateIconButton(string glyph, string text, bool primary, Brush iconBrush)
        {
            StackPanel sp = new StackPanel { Orientation = Orientation.Horizontal };
            Path ico = MakeEmberVector(glyph, iconBrush, 13);
            ico.Margin = new Thickness(0, 0, 6, 0);
            TextBlock lbl = new TextBlock
            {
                Text = text,
                FontSize = 15,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };
            sp.Children.Add(ico);
            sp.Children.Add(lbl);

            Button btn = new Button
            {
                Content = sp,
                Tag = new object[] { ico, lbl },
                Padding = new Thickness(9, 6, 9, 6),
                Cursor = Cursors.Hand,
                Foreground = primary ? AccentForegroundBrush : TextPrimaryBrush,
                Background = primary ? AccentPrimaryBrush : GetMutedSurfaceBrush(),
                BorderBrush = primary ? AccentPrimaryBrush : GetCardBorder(false),
                BorderThickness = new Thickness(1),
                Template = CreateRoundedButtonTemplate(8)
            };

            btn.MouseEnter += delegate { if (btn.IsEnabled) btn.Opacity = 0.86; };
            btn.MouseLeave += delegate { btn.Opacity = 1.0; };
            return btn;
        }

        private static void SetIconButtonText(Button btn, string text, Brush iconBrush = null)
        {
            if (btn == null) return;
            object[] parts = btn.Tag as object[];
            if (parts != null && parts.Length == 2)
            {
                Path ico = parts[0] as Path;
                TextBlock lbl = parts[1] as TextBlock;
                if (lbl != null && text != null) lbl.Text = text;
                if (ico != null && iconBrush != null) ico.Stroke = iconBrush;
            }
        }

        private static void OpenTrustedHttpsUrl(string url)
        {
            try
            {
                Uri parsed;
                if (!Uri.TryCreate(url, UriKind.Absolute, out parsed)) return;
                if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return;
                if (!string.Equals(parsed.Host, "www.revolut.me", StringComparison.OrdinalIgnoreCase)) return;
                Process.Start(new ProcessStartInfo(parsed.AbsoluteUri) { UseShellExecute = true });
            }
            catch { }
        }

        private void OnRefreshClick(object sender, RoutedEventArgs e)
        {
            LoadHardwareAsync();
        }

        private void OnCopyReportClick(object sender, RoutedEventArgs e)
        {
            if (_snapshot == null) return;
            if ((DateTime.Now - _snapshot.CollectedAt).TotalSeconds > 20 || _scanInProgress)
            {
                _afterScan = () => OnCopyReportClick(sender, e);
                LoadHardwareAsync();
                _statusText.Text = Localization.T("QueryingSensors");
                return;
            }
            try
            {
                string report = HardwareCollector.BuildTextSummary(_snapshot, _privacyMode);
                bool copied = false;
                for (int attempt = 0; attempt < 2 && !copied; attempt++)
                {
                    try { Clipboard.SetText(report); copied = true; }
                    catch { }
                }
                if (!copied)
                {
                    _statusText.Text = "Clipboard is in use by another app. Try again.";
                    Action<string, string, string> failed = HostNotificationRequested;
                    if (failed != null) failed("Hardware Info", "Copy Failed", "The clipboard is in use by another app. Try again.");
                    return;
                }
                SetIconButtonText(_copyBtn, Localization.T("Copied"), GreenColorBrush);
                Action<string, string, string> notify = HostNotificationRequested;
                if (notify != null) notify("Hardware Info", Localization.T("Copied"), "Hardware specs report copied to clipboard.");

                Task.Delay(1500).ContinueWith(delegate(Task t)
                {
                    Exception _ = t.Exception;
                    if (_isClosing || Dispatcher.HasShutdownStarted) return;
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (!_isClosing) SetIconButtonText(_copyBtn, Localization.T("CopyReport"), TextSecondaryBrush);
                    }));
                });
            }
            catch { }
        }

        private void LoadHardwareAsync()
        {
            if (_scanInProgress || _isClosing) return;
            _scanInProgress = true;
            _refreshBtn.IsEnabled = false;
            SetIconButtonText(_refreshBtn, Localization.T("ScanningBtn"), AccentForegroundBrush);
            _statusText.Text = Localization.T("QueryingSensors");

            if (_snapshot == null)
            {
                _contentHost.Children.Clear();
                StackPanel loadPanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 36, 0, 24) };
                loadPanel.Children.Add(new Border
            {
                Width = 54,
                Height = 54,
                CornerRadius = new CornerRadius(14),
                Background = GetNavActiveBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 12),
                Child = new Path
                {
                    Width = 26,
                    Height = 26,
                    Stretch = Stretch.Uniform,
                    Data = Geometry.Parse("M 4,14 A 8,8 0 1 1 20,14 M 12,14 L 16,9"),
                    Stroke = AccentPrimaryBrush,
                    StrokeThickness = 2.2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
                loadPanel.Children.Add(new TextBlock { Text = "Reading hardware inventory", FontSize = 22.5, FontWeight = FontWeights.SemiBold, Foreground = TextPrimaryBrush, HorizontalAlignment = HorizontalAlignment.Center });
                loadPanel.Children.Add(new TextBlock { Text = "Collecting device details…", FontSize = 16.25, Foreground = TextSecondaryBrush, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 16) });
                loadPanel.Children.Add(new ProgressBar { Width = 320, Height = 5, IsIndeterminate = true, Background = BarTrackBrush, Foreground = GreenColorBrush, BorderThickness = new Thickness(0) });
                _contentHost.Children.Add(new Border { Background = GetCardBrush(false), BorderBrush = RowDividerBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(24), Child = loadPanel });
            }

            Task.Factory.StartNew(new Func<HardwareSnapshot>(HardwareCollector.CollectAll))
                .ContinueWith(delegate(Task<HardwareSnapshot> t)
                {
                    Exception ex = t.Exception;
                    if (_isClosing || Dispatcher.HasShutdownStarted) return;
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _scanInProgress = false;
                        if (_isClosing) return;
                        _refreshBtn.IsEnabled = true;
                        SetIconButtonText(_refreshBtn, Localization.T("Refresh"), AccentForegroundBrush);
                        if (ex == null && t.Result != null)
                        {
                            _snapshot = t.Result;
                            _statusText.Text = Localization.T("UpdatedAt") + _snapshot.CollectedAt.ToString("HH:mm:ss");
                            RenderActiveSection();
                            Action next = _afterScan;
                            _afterScan = null;
                            next?.Invoke();
                        }
                        else
                        {
                            _afterScan = null;
                            _statusText.Text = Localization.T("ScanFailed");
                        }
                    }));
                });
        }

        private void RenderActiveSection()
        {
            if (_contentHost == null) return;
            // A theme refresh during the first scan must not wipe the loading panel.
            if (_snapshot == null && _scanInProgress) return;
            _contentHost.Children.Clear();
            _liveGrid = null;
            _summaryGrid = null;
            _scoreGrid = null;
            _sparkCanvases.Clear();
            _liveCpuVal = null; _liveGpuVal = null; _liveGpuSub = null;
            _liveRamVal = null; _liveRamSub = null;
            _liveNetVal = null; _liveNetSub = null;
            _liveCpuLine = null; _liveGpuLine = null; _liveRamLine = null; _liveNetLine = null;

            if (_snapshot == null) return;

            if (!string.IsNullOrEmpty(_searchQuery))
            {
                _sectionTitle.Text = Localization.T("SearchResultsTitle");
                _sectionSubtitle.Text = Localization.T("SearchResultsSub") + " — \"" + _searchQuery + "\"";
                RenderSearchResults(_searchQuery);
                return;
            }

            switch (_activeSection)
            {
                case "Overview":
                    _sectionTitle.Text = Localization.T("TitleOverview");
                    _sectionSubtitle.Text = Localization.T("SubOverview");
                    RenderOverview();
                    break;
                case "CPU":
                    _sectionTitle.Text = Localization.T("TitleCpu");
                    _sectionSubtitle.Text = Localization.T("SubCpu");
                    RenderCpu();
                    break;
                case "GPU":
                    _sectionTitle.Text = Localization.T("TitleGpu");
                    _sectionSubtitle.Text = Localization.T("SubGpu");
                    RenderGpu();
                    break;
                case "Memory":
                    _sectionTitle.Text = Localization.T("TitleMemory");
                    _sectionSubtitle.Text = Localization.T("SubMemory");
                    RenderMemory();
                    break;
                case "Storage":
                    _sectionTitle.Text = Localization.T("TitleStorage");
                    _sectionSubtitle.Text = Localization.T("SubStorage");
                    RenderStorage();
                    break;
                case "Motherboard":
                    _sectionTitle.Text = Localization.T("TitleMotherboard");
                    _sectionSubtitle.Text = Localization.T("SubMotherboard");
                    RenderMotherboard();
                    break;
                case "Network":
                    _sectionTitle.Text = Localization.T("TitleNetwork");
                    _sectionSubtitle.Text = Localization.T("SubNetwork");
                    RenderNetwork();
                    break;
                case "Peripherals":
                    _sectionTitle.Text = Localization.T("TitlePeripherals");
                    _sectionSubtitle.Text = Localization.T("SubPeripherals");
                    RenderPeripherals();
                    break;
                case "Processes":
                    _sectionTitle.Text = Localization.T("TitleProcesses");
                    _sectionSubtitle.Text = Localization.T("SubProcesses");
                    RenderProcesses();
                    break;
                case "Health":
                    _sectionTitle.Text = Localization.T("TitleHealth");
                    _sectionSubtitle.Text = Localization.T("SubHealth");
                    RenderHealth();
                    break;
                case "Benchmark":
                    _sectionTitle.Text = Localization.T("TitleBenchmark");
                    _sectionSubtitle.Text = Localization.T("SubBenchmark");
                    RenderBenchmark();
                    break;
                case "OS":
                    _sectionTitle.Text = Localization.T("TitleOs");
                    _sectionSubtitle.Text = Localization.T("SubOs");
                    RenderOs();
                    break;
            }

            // Re-sync grid column counts immediately for current width
            double w = ActualWidth > 0 ? ActualWidth : Width;
            if (w > 0)
            {
                bool sideVisible = _sidebarBorder != null && _sidebarBorder.Visibility == Visibility.Visible;
                double contentW = Math.Max(300, w - (sideVisible ? _sidebarCol.Width.Value : 0) - (_embeddedInHost ? 32 : 16));
                if (_liveGrid != null) _liveGrid.Columns = contentW >= 760 ? 4 : (contentW >= 420 ? 2 : 1);
                if (_summaryGrid != null) _summaryGrid.Columns = contentW >= 620 ? 2 : 1;
                if (_scoreGrid != null) _scoreGrid.Columns = contentW >= 560 ? 3 : 1;
            }
        }

        private void RenderSearchResults(string query)
        {
            string q = query.ToLowerInvariant();
            List<KeyValuePair<string, string>> matches = new List<KeyValuePair<string, string>>();

            Action<string, string, string> check = delegate(string cat, string lbl, string val)
            {
                string safeVal = string.IsNullOrEmpty(val) ? "N/A" : val;
                if (cat.ToLowerInvariant().Contains(q) || lbl.ToLowerInvariant().Contains(q) || safeVal.ToLowerInvariant().Contains(q))
                    matches.Add(new KeyValuePair<string, string>(cat + " • " + lbl, safeVal));
            };

            check("CPU", "Model", _snapshot.Cpu.Name);
            check("CPU", Localization.T("LblSocket"), _snapshot.Cpu.Socket);
            check("CPU", Localization.T("LblMaxClock"), HardwareCollector.FormatClockMhz(_snapshot.Cpu.MaxClockMhz));
            foreach (GpuInfo g in _snapshot.Gpus)
            {
                check("GPU", g.Name, "VRAM: " + HardwareCollector.FormatBytes(g.VramBytes) + " • Driver " + g.DriverVersion);
            }
            foreach (MemoryModuleInfo m in _snapshot.Memory.Modules)
            {
                check("RAM", m.Slot, HardwareCollector.FormatBytes(m.CapacityBytes) + " " + m.MemoryType + " @ " + m.SpeedMhz + " MHz (" + m.Manufacturer + ")");
            }
            foreach (PhysicalDiskInfo d in _snapshot.PhysicalDisks)
            {
                check("Storage", d.Model, d.DriveKind + " • " + d.HealthStatus + " • " + HardwareCollector.FormatBytes(d.SizeBytes));
            }
            foreach (LogicalVolumeInfo v in _snapshot.Volumes)
            {
                check("Volume", v.DriveLetter + " (" + v.VolumeLabel + ")", v.FileSystem + " • " + HardwareCollector.FormatBytes(v.FreeBytes) + " free / " + HardwareCollector.FormatBytes(v.TotalBytes));
            }
            check("Motherboard", Localization.T("LblBoardProduct"), _snapshot.Motherboard.BoardManufacturer + " " + _snapshot.Motherboard.BoardProduct);
            check("BIOS", Localization.T("LblBiosVersion"), _snapshot.Motherboard.BiosVersion + " • " + _snapshot.Motherboard.FirmwareType + " • Secure Boot: " + _snapshot.Motherboard.SecureBoot);
            foreach (NetworkAdapterInfo n in _snapshot.NetworkAdapters)
            {
                check("Network", n.Name + " (" + n.Status + ")", n.Description + " • " + n.AdapterType + " • " + n.Speed);
            }
            foreach (DisplayInfo d in _snapshot.Displays)
            {
                check("Display", d.Name, d.Resolution + " • " + d.DeviceName);
            }
            foreach (AudioDeviceInfo a in _snapshot.AudioDevices)
            {
                check("Audio", a.Name, a.Manufacturer + " • " + a.Status);
            }
            foreach (UsbDeviceInfo u in _snapshot.UsbDevices)
            {
                check("USB/BT", u.Category, u.Name + " (" + u.Manufacturer + ")");
            }
            foreach (ProcessSummaryInfo p in _snapshot.TopProcesses)
            {
                check("Process", p.Name + " (PID " + p.Pid + ")", string.Format("{0:0.0} MB", p.MemoryMb));
            }
            foreach (StartupAppInfo st in _snapshot.StartupApps)
            {
                check("Startup", st.Name, "[" + st.Scope + "] " + (_privacyMode ? Localization.T("RedactedText") : st.Command));
            }
            if (_snapshot.Health != null)
            {
                check("Health", Localization.T("LblTpm"), _snapshot.Health.TpmStatus);
                check("Health", Localization.T("LblHvci"), _snapshot.Health.HvciStatus);
                check("Health", Localization.T("LblHags"), _snapshot.Health.HagsStatus);
                check("Health", Localization.T("LblGameMode"), _snapshot.Health.GameModeStatus);
                check("Health", Localization.T("LblRamSpeedCheck"), _snapshot.Health.RamSpeedHint);
            }
            if (_snapshot.Battery != null)
            {
                check("Battery", _snapshot.Battery.Name, _snapshot.Battery.Status + (_snapshot.Battery.HasBattery ? (" • " + _snapshot.Battery.ChargePercent + "%") : ""));
            }
            check("OS", Localization.T("LblEdition"), _snapshot.Os.Caption + " " + _snapshot.Os.DisplayVersion + " Build " + _snapshot.Os.BuildNumber);

            if (matches.Count == 0)
            {
                StackPanel emptyPanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 24) };
                emptyPanel.Children.Add(new Border
            {
                Width = 54,
                Height = 54,
                CornerRadius = new CornerRadius(14),
                Background = GetNavActiveBrush(),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 10),
                Child = new Path
                {
                    Width = 24,
                    Height = 24,
                    Stretch = Stretch.Uniform,
                    Data = Geometry.Parse("M 10.5,4 A 6.5,6.5 0 1 1 10.49,4 Z M 15.5,15.5 L 20.5,20.5"),
                    Stroke = TextSecondaryBrush,
                    StrokeThickness = 2.2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
                emptyPanel.Children.Add(new TextBlock { Text = "No matching specifications found", FontSize = 21.25, FontWeight = FontWeights.SemiBold, Foreground = TextPrimaryBrush, HorizontalAlignment = HorizontalAlignment.Center });
                emptyPanel.Children.Add(new TextBlock { Text = "Try a component name such as CPU or Memory.", FontSize = 16.25, Foreground = TextSecondaryBrush, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 14) });
                Button clearSearchBtn = CreateIconButton("\uE711", "Clear search", true, AccentForegroundBrush);
                clearSearchBtn.HorizontalAlignment = HorizontalAlignment.Center;
                clearSearchBtn.Click += delegate { _searchBox.Text = ""; };
                emptyPanel.Children.Add(clearSearchBtn);
                _contentHost.Children.Add(new Border { Background = GetCardBrush(false), BorderBrush = RowDividerBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(20), Child = emptyPanel });
                return;
            }

            Border card = CreateCard(Localization.T("SearchResultsTitle") + " (" + matches.Count + ")", "\uE721", AccentPrimaryBrush);
            StackPanel body = (StackPanel)card.Tag;
            foreach (KeyValuePair<string, string> m in matches) AddRow(body, m.Key, m.Value);
            _contentHost.Children.Add(card);
        }

        private void RenderOverview()
        {
            Border hero = new Border
            {
                Background = GetCardBrush(true),
                BorderBrush = GetCardBorder(true),
                BorderThickness = new Thickness(IsClassicRetro ? 2 : 1),
                CornerRadius = new CornerRadius(IsClassicRetro ? 8 : 14),
                Padding = new Thickness(20, 15, 20, 15),
                Margin = new Thickness(0, 0, 0, 14),
                Effect = CreateCardShadow()
            };

            StackPanel heroStack = new StackPanel();
            heroStack.Children.Add(new TextBlock
            {
                Text = _snapshot.Os.Caption + " " + _snapshot.Os.DisplayVersion,
                FontFamily = DisplayFont,
                FontSize = 23.125,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimaryBrush,
                TextWrapping = TextWrapping.Wrap
            });
            heroStack.Children.Add(new TextBlock
            {
                Text = string.Format("Build {0}  •  {1}  •  {2}: {3}",
                    _snapshot.Os.BuildNumber, _snapshot.Os.Architecture, Localization.T("LblUptime"), _snapshot.Os.Uptime),
                FontSize = 15.625,
                Foreground = TextSecondaryBrush,
                Margin = new Thickness(0, 4, 0, 12),
                TextWrapping = TextWrapping.Wrap
            });

            WrapPanel pills = new WrapPanel();
            pills.Children.Add(CreatePill(_snapshot.Cpu.PhysicalCores + "C / " + _snapshot.Cpu.LogicalProcessors + "T", AccentPrimaryBrush));
            pills.Children.Add(CreatePill(HardwareCollector.FormatBytes(_snapshot.Memory.TotalBytes) + " RAM", GreenColorBrush));
            if (_snapshot.Gpus.Count > 0 && _snapshot.Gpus[0].VramBytes > 0)
                pills.Children.Add(CreatePill(HardwareCollector.FormatBytes(_snapshot.Gpus[0].VramBytes) + " VRAM", PurpleColorBrush));
            pills.Children.Add(CreatePill(_snapshot.Motherboard.FirmwareType, CyanColorBrush));
            bool sbOn = string.Equals(_snapshot.Motherboard.SecureBoot, "Enabled", StringComparison.OrdinalIgnoreCase);
            pills.Children.Add(CreatePill("Secure Boot: " + _snapshot.Motherboard.SecureBoot, sbOn ? GreenColorBrush : AmberColorBrush));
            heroStack.Children.Add(pills);
            hero.Child = heroStack;
            _contentHost.Children.Add(hero);

            // Live Sparklines Row (responsive 4 / 2 / 1 columns)
            _liveGrid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, -12, 6) };
            TextBlock cpuSubTmp;
            _liveGrid.Children.Add(CreateLiveSparklineCard(Localization.T("LiveCpu"), "\uE950", AccentPrimaryBrush, out _liveCpuVal, out cpuSubTmp, out _liveCpuLine, false));
            cpuSubTmp.Text = _snapshot.Cpu.PhysicalCores + "C / " + _snapshot.Cpu.LogicalProcessors + "T";
            _liveGrid.Children.Add(CreateLiveSparklineCard(Localization.T("LiveGpu"), "\uE7F4", PurpleColorBrush, out _liveGpuVal, out _liveGpuSub, out _liveGpuLine, false));
            _liveGrid.Children.Add(CreateLiveSparklineCard(Localization.T("LiveRam"), "\uE964", GreenColorBrush, out _liveRamVal, out _liveRamSub, out _liveRamLine, false));
            _liveGrid.Children.Add(CreateLiveSparklineCard(Localization.T("LiveNet"), "\uE839", CyanColorBrush, out _liveNetVal, out _liveNetSub, out _liveNetLine, true));
            _contentHost.Children.Add(_liveGrid);
            UpdateLiveTelemetryWidgets();

            // Summary Cards (responsive 2 / 1 columns)
            _summaryGrid = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, -12, 6) };
            _summaryGrid.Children.Add(CreateSummaryCard("\uE950", Localization.T("CatCpu"), _snapshot.Cpu.Name,
                string.Format("{0}C / {1}T  •  Max {2}", _snapshot.Cpu.PhysicalCores, _snapshot.Cpu.LogicalProcessors, HardwareCollector.FormatClockMhz(_snapshot.Cpu.MaxClockMhz)),
                "CPU", AccentPrimaryBrush));

            string gpuMain = _snapshot.Gpus.Count > 0 ? _snapshot.Gpus[0].Name : Localization.T("NoGpuDetected");
            string gpuSub = _snapshot.Gpus.Count > 0
                ? string.Format("VRAM: {0}  •  {1} {2}", HardwareCollector.FormatBytes(_snapshot.Gpus[0].VramBytes), Localization.T("LblDriverVersion"), _snapshot.Gpus[0].DriverVersion)
                : "N/A";
            _summaryGrid.Children.Add(CreateSummaryCard("\uE7F4", Localization.T("CatGpu"), gpuMain, gpuSub, "GPU", PurpleColorBrush));

            _summaryGrid.Children.Add(CreateSummaryCard("\uE964", Localization.T("CatMemory"),
                HardwareCollector.FormatBytes(_snapshot.Memory.TotalBytes) + " RAM",
                string.Format("{0}: {1} ({2}%)  •  {3} DIMM", Localization.T("LblUsedRam"), HardwareCollector.FormatBytes(_snapshot.Memory.UsedBytes), _snapshot.Memory.UsagePercent, _snapshot.Memory.Modules.Count),
                "Memory", GreenColorBrush));

            ulong totalDisk = 0;
            foreach (PhysicalDiskInfo d in _snapshot.PhysicalDisks) totalDisk += d.SizeBytes;
            _summaryGrid.Children.Add(CreateSummaryCard("\uEDA2", Localization.T("CatStorage"),
                string.Format("{0} Drive(s) — {1}", _snapshot.PhysicalDisks.Count, HardwareCollector.FormatBytes(totalDisk)),
                _snapshot.Volumes.Count + Localization.T("MountedVolumes"), "Storage", AmberColorBrush));

            _summaryGrid.Children.Add(CreateSummaryCard("\uE7F8", Localization.T("CatMotherboard"),
                (_snapshot.Motherboard.BoardManufacturer + " " + _snapshot.Motherboard.BoardProduct).Trim(),
                string.Format("BIOS {0}  •  {1}", _snapshot.Motherboard.BiosVersion, _snapshot.Motherboard.FirmwareType), "Motherboard", CyanColorBrush));

            int upNets = 0;
            foreach (NetworkAdapterInfo n in _snapshot.NetworkAdapters) if (string.Equals(n.Status, "Up", StringComparison.OrdinalIgnoreCase)) upNets++;
            _summaryGrid.Children.Add(CreateSummaryCard("\uE839", Localization.T("CatNetwork"),
                upNets + Localization.T("ActiveNetAdapters"),
                _snapshot.NetworkAdapters.Count + Localization.T("TotalInterfaces"), "Network", IndigoColorBrush));

            _contentHost.Children.Add(_summaryGrid);

            Border utilCard = CreateCard(Localization.T("UtilCardTitle"), "\uE9D9", AccentPrimaryBrush);
            StackPanel utilBody = (StackPanel)utilCard.Tag;
            utilBody.Children.Add(CreateUsageBar(
                Localization.T("SystemRam"),
                string.Format("{0} / {1} ({2}%)", HardwareCollector.FormatBytes(_snapshot.Memory.UsedBytes), HardwareCollector.FormatBytes(_snapshot.Memory.TotalBytes), _snapshot.Memory.UsagePercent),
                _snapshot.Memory.UsagePercent));
            foreach (LogicalVolumeInfo vol in _snapshot.Volumes)
            {
                utilBody.Children.Add(CreateUsageBar(
                    string.Format("{0}{1} ({2})", Localization.T("DrivePrefix"), vol.DriveLetter, vol.VolumeLabel),
                    string.Format("{0} / {1} ({2}%)", HardwareCollector.FormatBytes(vol.UsedBytes), HardwareCollector.FormatBytes(vol.TotalBytes), vol.UsagePercent),
                    vol.UsagePercent));
            }
            _contentHost.Children.Add(utilCard);
        }

        private void RenderProcesses()
        {
            Border procCard = CreateCard(Localization.T("TopProcessesCard"), "\uE9D9", AccentPrimaryBrush);
            StackPanel procBody = (StackPanel)procCard.Tag;
            foreach (ProcessSummaryInfo p in _snapshot.TopProcesses)
            {
                AddRow(procBody, p.Name + "  (PID " + p.Pid + ")", string.Format("{0:0.0} MB", p.MemoryMb), true);
            }
            _contentHost.Children.Add(procCard);

            Border startCard = CreateCard(Localization.T("StartupAppsCard"), "\uE7E8", AmberColorBrush);
            StackPanel startBody = (StackPanel)startCard.Tag;
            if (_snapshot.StartupApps.Count == 0)
            {
                startBody.Children.Add(CreateEmptyMessage(Localization.T("NoStartupApps")));
            }
            else
            {
                foreach (StartupAppInfo st in _snapshot.StartupApps)
                {
                    string cmd = _privacyMode ? ("[" + st.Scope + "] " + Localization.T("RedactedText")) : ("[" + st.Scope + "] " + st.Command);
                    AddRow(startBody, st.Name, cmd, true);
                }
            }
            _contentHost.Children.Add(startCard);
        }

        private void RenderBenchmark()
        {
            Border topCard = CreateCard(Localization.T("TitleBenchmark"), "\uEC4A", AccentPrimaryBrush);
            StackPanel body = (StackPanel)topCard.Tag;

            body.Children.Add(new TextBlock
            {
                Text = Localization.T("BenchHint"),
                FontSize = 16.25,
                Foreground = TextSecondaryBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            });

            Button runBtn = CreateIconButton("\uE768", _benchmarkRunning ? "Running…" : (_lastBenchmark != null ? "Run again" : Localization.T("RunBenchBtn")), true, AccentForegroundBrush);
            runBtn.IsEnabled = !_benchmarkRunning;
            runBtn.HorizontalAlignment = HorizontalAlignment.Left;
            runBtn.Click += delegate
            {
                _benchmarkRunning = true;
                RenderActiveSection();
                Task.Factory.StartNew(new Func<BenchmarkResult>(QuickBenchmark.Run))
                    .ContinueWith(delegate(Task<BenchmarkResult> t)
                    {
                        Exception ex = t.Exception;
                        if (_isClosing || Dispatcher.HasShutdownStarted) return;
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            _benchmarkRunning = false;
                            if (_isClosing) return;
                            if (ex == null && t.Result != null) _lastBenchmark = t.Result;
                            RenderActiveSection();
                        }));
                    });
            };
            body.Children.Add(runBtn);
            if (_lastBenchmark != null && !_benchmarkRunning)
            {
                body.Children.Add(new TextBlock
                {
                    Text = "Last run  ·  " + _lastBenchmark.CompletedAt.ToString("g"),
                    FontSize = 15,
                    Foreground = TextSecondaryBrush,
                    Margin = new Thickness(0, 10, 0, 0)
                });
            }
            _contentHost.Children.Add(topCard);

            bool hasScores = _lastBenchmark != null && !_benchmarkRunning;
            _scoreGrid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -12, 14) };
            _scoreGrid.Children.Add(CreateScoreCard(Localization.T("BenchSingle"), hasScores ? _lastBenchmark.SingleCoreScore.ToString("N0") : "—", hasScores ? "One thread" : "Waiting for result", GreenColorBrush));
            _scoreGrid.Children.Add(CreateScoreCard(Localization.T("BenchMulti"), hasScores ? _lastBenchmark.MultiCoreScore.ToString("N0") : "—", hasScores ? _lastBenchmark.LogicalCores + " threads" : "Waiting for result", AccentPrimaryBrush));
            _scoreGrid.Children.Add(CreateScoreCard(Localization.T("BenchMem"), hasScores ? string.Format("{0:0.0} GB/s", _lastBenchmark.MemoryBandwidthGbSec) : "—", hasScores ? "Memory throughput" : "Waiting for result", CyanColorBrush));
            _contentHost.Children.Add(_scoreGrid);

            // Ember #318/#319: horizontal normalized Results bar card
            Border resultsCard = CreateCard("Results", "\uEC4A", AccentPrimaryBrush);
            StackPanel resBody = (StackPanel)resultsCard.Tag;
            var resRows = new[]
            {
                ("Single core", hasScores ? Math.Clamp(_lastBenchmark.SingleCoreScore / 3000.0, 0.08, 1.0) : 0.03, hasScores ? _lastBenchmark.SingleCoreScore.ToString("N0") : "…", GreenColorBrush),
                ("Multi-core", hasScores ? Math.Clamp(_lastBenchmark.MultiCoreScore / 20000.0, 0.08, 1.0) : 0.03, hasScores ? _lastBenchmark.MultiCoreScore.ToString("N0") : "…", AccentPrimaryBrush),
                ("Memory", hasScores ? Math.Clamp(_lastBenchmark.MemoryBandwidthGbSec / 65.0, 0.08, 1.0) : 0.03, hasScores ? string.Format("{0:0.0} GB/s", _lastBenchmark.MemoryBandwidthGbSec) : "…", CyanColorBrush)
            };
            foreach (var (rLbl, frac, valTxt, barBrush) in resRows)
            {
                Grid rr = new Grid { Margin = new Thickness(0, 8, 0, 8) };
                rr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
                rr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(105) });
                rr.Children.Add(new TextBlock { Text = rLbl, FontSize = 16.25, Foreground = TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
                Border barTrack = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = BarTrackBrush, Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
                barTrack.Child = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = hasScores ? barBrush : RowDividerBrush, HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(10, 420 * frac) };
                Grid.SetColumn(barTrack, 1);
                rr.Children.Add(barTrack);
                TextBlock rt = new TextBlock { Text = valTxt, FontFamily = MonoFont, FontSize = 16.875, FontWeight = FontWeights.SemiBold, Foreground = TextPrimaryBrush, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(rt, 2);
                rr.Children.Add(rt);
                resBody.Children.Add(rr);
            }
            _contentHost.Children.Add(resultsCard);
        }

        private Border CreateScoreCard(string label, string bigVal, string sub, Brush accent)
        {
            Border card = new Border
            {
                Background = GetCardBrush(false),
                BorderBrush = GetCardBorder(true),
                BorderThickness = new Thickness(IsClassicRetro ? 2 : 1),
                CornerRadius = new CornerRadius(IsClassicRetro ? 8 : 12),
                Padding = new Thickness(16, 14, 16, 14),
                Margin = new Thickness(0, 0, 12, 12),
                Effect = CreateCardShadow()
            };
            StackPanel sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, FontSize = 13.75, FontWeight = FontWeights.SemiBold, Foreground = accent, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = bigVal, FontFamily = DisplayFont, FontSize = 30, FontWeight = FontWeights.Bold, Foreground = TextPrimaryBrush, Margin = new Thickness(0, 6, 0, 4), TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = sub, FontSize = 15, Foreground = TextSecondaryBrush, TextWrapping = TextWrapping.Wrap });
            card.Child = sp;
            return card;
        }

        private Border CreateLiveSparklineCard(string title, string glyph, Brush accent, out TextBlock valueText, out TextBlock subText, out Polyline sparkLine, bool compactValue)
        {
            Border card = new Border
            {
                Background = GetCardBrush(false),
                BorderBrush = GetCardBorder(false),
                BorderThickness = new Thickness(IsClassicRetro ? 2 : 1),
                CornerRadius = new CornerRadius(IsClassicRetro ? 0 : 12),
                Padding = new Thickness(14, 12, 14, 11),
                Margin = new Thickness(0, 0, 12, 12),
                Effect = CreateCardShadow()
            };

            StackPanel sp = new StackPanel();
            StackPanel head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            Path statIco = MakeEmberVector(glyph, accent, 12);
            statIco.Margin = new Thickness(0, 0, 6, 0);
            head.Children.Add(statIco);
            head.Children.Add(new TextBlock { Text = title, FontSize = 13.125, FontWeight = FontWeights.SemiBold, Foreground = accent, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(head);

            valueText = new TextBlock { Text = "0%", FontFamily = DisplayFont, FontSize = compactValue ? 21.25 : 26.25, FontWeight = FontWeights.SemiBold, Foreground = TextPrimaryBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            sp.Children.Add(valueText);

            subText = new TextBlock { Text = "", FontSize = 14.375, Foreground = TextSecondaryBrush, Margin = new Thickness(0, 2, 0, 8), TextTrimming = TextTrimming.CharacterEllipsis };
            sp.Children.Add(subText);

            Canvas graphCanvas = new Canvas { Height = 38, ClipToBounds = true };
            sparkLine = new Polyline { Stroke = accent, StrokeThickness = 2.2, StrokeLineJoin = PenLineJoin.Round };
            graphCanvas.Children.Add(sparkLine);
            graphCanvas.SizeChanged += delegate { UpdateLiveTelemetryWidgets(); };
            _sparkCanvases.Add(graphCanvas);
            sp.Children.Add(graphCanvas);

            card.Child = sp;
            return card;
        }

        private void RenderPeripherals()
        {
            Border dispCard = CreateCard(Localization.T("ConnectedDisplays"), "\uE7F4", AccentPrimaryBrush);
            StackPanel dispBody = (StackPanel)dispCard.Tag;
            if (_snapshot.Displays.Count == 0) dispBody.Children.Add(CreateEmptyMessage(Localization.T("NoDisplays")));
            else
            {
                for (int i = 0; i < _snapshot.Displays.Count; i++)
                {
                    DisplayInfo d = _snapshot.Displays[i];
                    string title = d.Name + (d.IsPrimary ? (" (" + Localization.T("LblPrimary") + ")") : "");
                    AddRow(dispBody, "Monitor #" + (i + 1), title);
                    AddRow(dispBody, Localization.T("LblResolution"), d.Resolution + " (" + d.BitsPerPixel + "-bit)");
                    AddRow(dispBody, Localization.T("LblWorkingArea"), d.WorkingArea);
                    AddRow(dispBody, Localization.T("LblDeviceName"), d.DeviceName, true);
                }
            }
            _contentHost.Children.Add(dispCard);

            Border audCard = CreateCard(Localization.T("AudioDevices"), "\uE767", PurpleColorBrush);
            StackPanel audBody = (StackPanel)audCard.Tag;
            if (_snapshot.AudioDevices.Count == 0) audBody.Children.Add(CreateEmptyMessage(Localization.T("NoAudio")));
            else foreach (AudioDeviceInfo a in _snapshot.AudioDevices) AddRow(audBody, a.Name, a.Manufacturer + "  •  " + a.Status);
            _contentHost.Children.Add(audCard);

            Border usbCard = CreateCard(Localization.T("UsbBtDevices"), "\uE88E", CyanColorBrush);
            StackPanel usbBody = (StackPanel)usbCard.Tag;
            if (_snapshot.UsbDevices.Count == 0) usbBody.Children.Add(CreateEmptyMessage(Localization.T("NoUsbDevices")));
            else foreach (UsbDeviceInfo u in _snapshot.UsbDevices) AddRow(usbBody, u.Name, u.Category + "  •  " + u.Manufacturer);
            _contentHost.Children.Add(usbCard);
        }

        private void RenderCpu()
        {
            CpuInfo c = _snapshot.Cpu;
            Border card = CreateCard(c.Name, "\uE950", AccentPrimaryBrush);
            StackPanel body = (StackPanel)card.Tag;
            AddRow(body, Localization.T("LblManufacturer"), c.Manufacturer);
            AddRow(body, Localization.T("LblDescription"), c.Description);
            AddRow(body, Localization.T("LblArchitecture"), c.Architecture);
            AddRow(body, Localization.T("LblSocket"), c.Socket);
            AddRow(body, Localization.T("LblPhysicalCores"), c.PhysicalCores.ToString());
            AddRow(body, Localization.T("LblLogicalProcs"), c.LogicalProcessors.ToString());
            AddRow(body, Localization.T("LblMaxClock"), HardwareCollector.FormatClockMhz(c.MaxClockMhz));
            AddRow(body, Localization.T("LblCurrentClock"), HardwareCollector.FormatClockMhz(c.CurrentClockMhz));
            AddRow(body, Localization.T("LblL2Cache"), c.L2CacheKb > 0 ? (c.L2CacheKb + " KB") : "N/A");
            AddRow(body, Localization.T("LblL3Cache"), c.L3CacheKb > 0 ? (c.L3CacheKb + " KB") : "N/A");
            AddRow(body, Localization.T("LblVirtualization"), c.Virtualization);
            AddRow(body, Localization.T("LblCurrentLoad"), c.LoadPercentage + "%");
            AddRow(body, Localization.T("LblProcessorId"), HardwareCollector.Redact(c.ProcessorId, _privacyMode), true);
            _contentHost.Children.Add(card);
        }

        private void RenderGpu()
        {
            if (_snapshot.Gpus.Count == 0) { _contentHost.Children.Add(CreateEmptyMessage(Localization.T("NoGpuMsg"))); return; }
            for (int i = 0; i < _snapshot.Gpus.Count; i++)
            {
                GpuInfo g = _snapshot.Gpus[i];
                Border card = CreateCard("GPU #" + (i + 1) + " — " + g.Name, "\uE7F4", PurpleColorBrush);
                StackPanel body = (StackPanel)card.Tag;
                AddRow(body, Localization.T("LblManufacturer"), g.Manufacturer);
                AddRow(body, Localization.T("LblVideoProcessor"), g.VideoProcessor);
                AddRow(body, Localization.T("LblDedicatedVram"), g.VramBytes > 0 ? HardwareCollector.FormatBytes(g.VramBytes) : "Shared / N/A");
                AddRow(body, Localization.T("LblDriverVersion"), g.DriverVersion, true);
                AddRow(body, Localization.T("LblDriverDate"), g.DriverDate);
                AddRow(body, Localization.T("LblResolution"), g.Resolution);
                AddRow(body, Localization.T("LblRefreshRate"), g.RefreshRate);
                AddRow(body, Localization.T("LblStatus"), g.Status);
                _contentHost.Children.Add(card);
            }
        }

        private void RenderMemory()
        {
            MemoryInfo m = _snapshot.Memory;
            Border summaryCard = CreateCard(Localization.T("MemoryOverview"), "\uE964", GreenColorBrush);
            StackPanel sumBody = (StackPanel)summaryCard.Tag;
            sumBody.Children.Add(CreateUsageBar(
                Localization.T("PhysicalRamUsage"),
                string.Format("{0} / {1} ({2}%)", HardwareCollector.FormatBytes(m.UsedBytes), HardwareCollector.FormatBytes(m.TotalBytes), m.UsagePercent),
                m.UsagePercent));
            AddRow(sumBody, Localization.T("LblTotalRam"), HardwareCollector.FormatBytes(m.TotalBytes));
            AddRow(sumBody, Localization.T("LblAvailRam"), HardwareCollector.FormatBytes(m.AvailableBytes));
            AddRow(sumBody, Localization.T("LblUsedRam"), HardwareCollector.FormatBytes(m.UsedBytes));
            AddRow(sumBody, Localization.T("LblPopulatedSlots"), m.Modules.Count.ToString());
            _contentHost.Children.Add(summaryCard);

            for (int i = 0; i < m.Modules.Count; i++)
            {
                MemoryModuleInfo mod = m.Modules[i];
                Border modCard = CreateCard(Localization.T("SlotPrefix") + mod.Slot, "\uE964", AccentPrimaryBrush);
                StackPanel modBody = (StackPanel)modCard.Tag;
                AddRow(modBody, Localization.T("LblCapacity"), HardwareCollector.FormatBytes(mod.CapacityBytes));
                AddRow(modBody, Localization.T("LblType"), mod.MemoryType);
                AddRow(modBody, Localization.T("LblSpeed"), mod.SpeedMhz > 0 ? (mod.SpeedMhz + " MHz") : "N/A");
                AddRow(modBody, Localization.T("LblFormFactor"), mod.FormFactor);
                AddRow(modBody, Localization.T("LblManufacturer"), mod.Manufacturer);
                AddRow(modBody, Localization.T("LblPartNumber"), mod.PartNumber, true);
                _contentHost.Children.Add(modCard);
            }
        }

        private void RenderStorage()
        {
            Border volCard = CreateCard(Localization.T("LogicalVolumes"), "\uEDA2", AmberColorBrush);
            StackPanel volBody = (StackPanel)volCard.Tag;
            if (_snapshot.Volumes.Count == 0) volBody.Children.Add(CreateEmptyMessage(Localization.T("NoVolumes")));
            else
            {
                foreach (LogicalVolumeInfo v in _snapshot.Volumes)
                {
                    volBody.Children.Add(CreateUsageBar(
                        string.Format("{0}  {1}  [{2}]", v.DriveLetter, v.VolumeLabel, v.FileSystem),
                        string.Format("{0} / {1} ({2}%)", HardwareCollector.FormatBytes(v.UsedBytes), HardwareCollector.FormatBytes(v.TotalBytes), v.UsagePercent),
                        v.UsagePercent));
                }
            }
            _contentHost.Children.Add(volCard);

            for (int i = 0; i < _snapshot.PhysicalDisks.Count; i++)
            {
                PhysicalDiskInfo d = _snapshot.PhysicalDisks[i];
                bool healthy = string.Equals(d.HealthStatus, "Healthy", StringComparison.OrdinalIgnoreCase);
                Border diskCard = CreateCard(Localization.T("PhysicalDiskPrefix") + i + " — " + d.Model, "\uEDA2", healthy ? GreenColorBrush : AmberColorBrush);
                StackPanel diskBody = (StackPanel)diskCard.Tag;
                AddRow(diskBody, Localization.T("LblDriveType"), d.DriveKind);
                AddRow(diskBody, Localization.T("LblBusType"), d.BusType);
                AddRow(diskBody, Localization.T("LblHealthStatus"), d.HealthStatus);
                AddRow(diskBody, Localization.T("LblCapacity"), HardwareCollector.FormatBytes(d.SizeBytes));
                AddRow(diskBody, Localization.T("LblPartitions"), d.Partitions.ToString());
                AddRow(diskBody, Localization.T("LblSerialNumber"), HardwareCollector.Redact(d.SerialNumber, _privacyMode), true);
                _contentHost.Children.Add(diskCard);
            }
        }

        private void RenderMotherboard()
        {
            MotherboardInfo mb = _snapshot.Motherboard;
            Border boardCard = CreateCard(Localization.T("MotherboardSystem"), "\uE7F8", CyanColorBrush);
            StackPanel boardBody = (StackPanel)boardCard.Tag;
            AddRow(boardBody, Localization.T("LblBoardMfg"), mb.BoardManufacturer);
            AddRow(boardBody, Localization.T("LblBoardProduct"), mb.BoardProduct);
            AddRow(boardBody, Localization.T("LblBoardVersion"), mb.BoardVersion);
            AddRow(boardBody, Localization.T("LblBoardSerial"), HardwareCollector.Redact(mb.BoardSerial, _privacyMode), true);
            AddRow(boardBody, Localization.T("LblSysMfg"), mb.SystemManufacturer);
            AddRow(boardBody, Localization.T("LblSysModel"), mb.SystemModel);
            _contentHost.Children.Add(boardCard);

            Border biosCard = CreateCard(Localization.T("BiosUefi"), "\uE72E", GreenColorBrush);
            StackPanel biosBody = (StackPanel)biosCard.Tag;
            AddRow(biosBody, Localization.T("LblBiosVendor"), mb.BiosManufacturer);
            AddRow(biosBody, Localization.T("LblBiosVersion"), mb.BiosVersion, true);
            AddRow(biosBody, Localization.T("LblReleaseDate"), mb.BiosReleaseDate);
            AddRow(biosBody, Localization.T("LblSmbios"), mb.SmbiosVersion);
            AddRow(biosBody, Localization.T("LblFirmwareMode"), mb.FirmwareType);
            AddRow(biosBody, Localization.T("LblSecureBoot"), mb.SecureBoot);
            _contentHost.Children.Add(biosCard);
        }

        private void RenderHealth()
        {
            HealthReadinessInfo h = _snapshot.Health;
            if (h == null) return;

            Border secCard = CreateCard(Localization.T("HealthSecurityCard"), "\uE72E", GreenColorBrush);
            StackPanel secBody = (StackPanel)secCard.Tag;
            AddRow(secBody, Localization.T("LblTpm"), h.TpmStatus);
            AddRow(secBody, Localization.T("LblSecureBoot"), h.SecureBootStatus);
            AddRow(secBody, Localization.T("LblHvci"), h.HvciStatus);
            AddRow(secBody, Localization.T("LblFirmwareMode"), _snapshot.Motherboard.FirmwareType);
            _contentHost.Children.Add(secCard);

            Border gameCard = CreateCard(Localization.T("HealthGamingCard"), "\uE7FC", AccentPrimaryBrush);
            StackPanel gameBody = (StackPanel)gameCard.Tag;
            AddRow(gameBody, Localization.T("LblHags"), h.HagsStatus);
            AddRow(gameBody, Localization.T("LblGameMode"), h.GameModeStatus);
            AddRow(gameBody, Localization.T("LblRamSpeedCheck"), h.RamSpeedHint);
            AddRow(gameBody, Localization.T("LblPowerPlan"), _snapshot.Os.PowerPlan);
            _contentHost.Children.Add(gameCard);
        }

        private void RenderNetwork()
        {
            // Ember #314/#316: per-section Privacy mode toggle row
            Grid netHeaderRow = new Grid { Margin = new Thickness(2, 0, 2, 10) };
            netHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            netHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            netHeaderRow.Children.Add(new TextBlock { Text = "Network adapters & latency", FontSize = 17.5, FontWeight = FontWeights.SemiBold, Foreground = TextPrimaryBrush, VerticalAlignment = VerticalAlignment.Center });
            CheckBox netPrivacyToggle = new CheckBox
            {
                Content = "Privacy mode",
                IsChecked = _privacyMode,
                Foreground = _privacyMode ? GreenColorBrush : TextSecondaryBrush,
                FontSize = 15.625,
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            netPrivacyToggle.Click += delegate { OnTogglePrivacyClick(null, null); };
            Grid.SetColumn(netPrivacyToggle, 1);
            netHeaderRow.Children.Add(netPrivacyToggle);
            _contentHost.Children.Add(netHeaderRow);

            Border pingCard = CreateCard(Localization.T("PingCardTitle"), "\uE701", AccentPrimaryBrush);
            StackPanel pingBody = (StackPanel)pingCard.Tag;
            pingBody.Children.Add(new TextBlock
            {
                Text = Localization.T("PingHint"),
                FontSize = 15.625,
                Foreground = TextSecondaryBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            Button pingBtn = CreateIconButton("\uE768", _pingRunning ? Localization.T("RunningPingBtn") : Localization.T("RunPingBtn"), true, AccentForegroundBrush);
            pingBtn.IsEnabled = !_pingRunning;
            pingBtn.HorizontalAlignment = HorizontalAlignment.Left;
            pingBtn.Margin = new Thickness(0, 0, 0, 10);
            pingBtn.Click += delegate
            {
                _pingRunning = true;
                RenderActiveSection();
                Task.Factory.StartNew(new Func<List<PingResultInfo>>(HardwareCollector.RunPingTests))
                    .ContinueWith(delegate(Task<List<PingResultInfo>> t)
                    {
                        Exception ex = t.Exception;
                        if (_isClosing || Dispatcher.HasShutdownStarted) return;
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            _pingRunning = false;
                            if (_isClosing) return;
                            if (ex == null && t.Result != null) _pingResults = t.Result;
                            RenderActiveSection();
                        }));
                    });
            };
            pingBody.Children.Add(pingBtn);

            if (_pingRunning)
            {
                foreach (var (lbl, host) in new[] { ("Cloudflare DNS", "1.1.1.1"), ("Google DNS", "8.8.8.8"), ("Quad9 DNS", "9.9.9.9") })
                {
                    Grid pRow = new Grid { Margin = new Thickness(0, 6, 0, 6) };
                    pRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                    pRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    pRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
                    pRow.Children.Add(new TextBlock { Text = lbl + " (" + host + ")", Foreground = TextPrimaryBrush, FontSize = 15.625, VerticalAlignment = VerticalAlignment.Center });
                    ProgressBar waitBar = new ProgressBar { Height = 5, IsIndeterminate = true, Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Background = BarTrackBrush, Foreground = AccentPrimaryBrush, BorderThickness = new Thickness(0) };
                    Grid.SetColumn(waitBar, 1);
                    pRow.Children.Add(waitBar);
                    TextBlock waitTxt = new TextBlock { Text = "Waiting", Foreground = TextSecondaryBrush, FontSize = 15.625, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(waitTxt, 2);
                    pRow.Children.Add(waitTxt);
                    pingBody.Children.Add(pRow);
                }
            }
            else if (_pingResults != null)
            {
                foreach (PingResultInfo r in _pingResults)
                {
                    Grid pRow = new Grid { Margin = new Thickness(0, 6, 0, 6) };
                    pRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                    pRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    pRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
                    pRow.Children.Add(new TextBlock { Text = r.Label + " (" + r.Host + ")", Foreground = TextPrimaryBrush, FontSize = 15.625, VerticalAlignment = VerticalAlignment.Center });
                    double frac = r.Success ? Math.Clamp(r.RoundtripMs / 100.0, 0.08, 1.0) : 1.0;
                    Border bar = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = r.Success ? GreenColorBrush : RedColorBrush, HorizontalAlignment = HorizontalAlignment.Left, Width = 180 * frac };
                    Border track = new Border { Height = 5, CornerRadius = new CornerRadius(2.5), Background = BarTrackBrush, Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center, Child = bar };
                    Grid.SetColumn(track, 1);
                    pRow.Children.Add(track);
                    TextBlock valTxt = new TextBlock { Text = r.Success ? (r.RoundtripMs + " ms") : "Unreachable", Foreground = r.Success ? GreenColorBrush : RedColorBrush, FontSize = 15.625, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(valTxt, 2);
                    pRow.Children.Add(valTxt);
                    pingBody.Children.Add(pRow);
                }
            }
            _contentHost.Children.Add(pingCard);

            if (_snapshot.NetworkAdapters.Count == 0)
            {
                StackPanel emptyNet = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 24) };
                emptyNet.Children.Add(new Border
                {
                    Width = 54,
                    Height = 54,
                    CornerRadius = new CornerRadius(14),
                    Background = GetNavActiveBrush(),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 10),
                    Child = new Path
                    {
                        Width = 24,
                        Height = 24,
                        Stretch = Stretch.Uniform,
                        Data = Geometry.Parse("M 12,3 A 9,9 0 1 1 11.99,3 Z M 3.5,12 H 20.5 M 12,3 C 9,7 9,17 12,21 M 12,3 C 15,7 15,17 12,21"),
                        Stroke = TextSecondaryBrush,
                        StrokeThickness = 1.9,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                });
                emptyNet.Children.Add(new TextBlock { Text = "No network adapters found", FontSize = 22.5, FontWeight = FontWeights.SemiBold, Foreground = TextPrimaryBrush, HorizontalAlignment = HorizontalAlignment.Center });
                emptyNet.Children.Add(new TextBlock { Text = "Check your device connection and refresh Hardware Info.", FontSize = 16.25, Foreground = TextSecondaryBrush, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 14) });
                Button refreshNet = CreateIconButton("\uE72C", "Refresh", true, AccentForegroundBrush);
                refreshNet.HorizontalAlignment = HorizontalAlignment.Center;
                refreshNet.Click += OnRefreshClick;
                emptyNet.Children.Add(refreshNet);
                _contentHost.Children.Add(new Border { Background = GetCardBrush(false), BorderBrush = RowDividerBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(20), Child = emptyNet });
                return;
            }
            foreach (NetworkAdapterInfo net in _snapshot.NetworkAdapters)
            {
                bool isUp = string.Equals(net.Status, "Up", StringComparison.OrdinalIgnoreCase);
                Border card = CreateCard(net.Name + "  •  " + net.Status, "\uE839", isUp ? GreenColorBrush : TextMutedBrush);
                StackPanel body = (StackPanel)card.Tag;
                AddRow(body, Localization.T("LblDescription"), net.Description);
                AddRow(body, Localization.T("LblInterfaceType"), net.AdapterType);
                AddRow(body, Localization.T("LblLinkSpeed"), net.Speed);
                AddRow(body, Localization.T("LblMacAddress"), HardwareCollector.Redact(net.MacAddress, _privacyMode), true);
                AddRow(body, Localization.T("LblIPv4"), HardwareCollector.Redact(net.IPv4Addresses, _privacyMode), true);
                AddRow(body, Localization.T("LblIPv6"), HardwareCollector.Redact(net.IPv6Addresses, _privacyMode), true);
                AddRow(body, Localization.T("LblGateway"), HardwareCollector.Redact(net.Gateways, _privacyMode), true);
                AddRow(body, Localization.T("LblDns"), HardwareCollector.Redact(net.DnsServers, _privacyMode), true);
                _contentHost.Children.Add(card);
            }
        }

        private void RenderOs()
        {
            OsInfo os = _snapshot.Os;
            Border osCard = CreateCard(Localization.T("WindowsOs"), "\uE770", AccentPrimaryBrush);
            StackPanel osBody = (StackPanel)osCard.Tag;
            AddRow(osBody, Localization.T("LblEdition"), os.Caption);
            AddRow(osBody, Localization.T("LblVersion"), os.DisplayVersion);
            AddRow(osBody, Localization.T("LblOsBuild"), os.BuildNumber, true);
            AddRow(osBody, Localization.T("LblArchitecture"), os.Architecture);
            AddRow(osBody, Localization.T("LblComputerName"), HardwareCollector.Redact(os.ComputerName, _privacyMode));
            AddRow(osBody, Localization.T("LblCurrentUser"), HardwareCollector.Redact(os.UserName, _privacyMode));
            AddRow(osBody, Localization.T("LblInstallDate"), os.InstallDate);
            AddRow(osBody, Localization.T("LblUptime"), os.Uptime);
            AddRow(osBody, Localization.T("LblPowerPlan"), os.PowerPlan);
            _contentHost.Children.Add(osCard);

            BatteryInfo bat = _snapshot.Battery;
            Border batCard = CreateCard(Localization.T("PowerBattery"), "\uE83F", GreenColorBrush);
            StackPanel batBody = (StackPanel)batCard.Tag;
            AddRow(batBody, Localization.T("LblBattery"), bat.Name);
            AddRow(batBody, Localization.T("LblStatus"), bat.Status);
            if (bat.HasBattery)
            {
                batBody.Children.Add(CreateUsageBar(Localization.T("BatteryCharge"), bat.ChargePercent + "%", bat.ChargePercent, true));
                AddRow(batBody, Localization.T("LblEstRuntime"), bat.EstimatedRuntime);
            }
            _contentHost.Children.Add(batCard);
        }

        private Border CreatePill(string text, Brush accent)
        {
            SolidColorBrush solid = accent as SolidColorBrush;
            Brush bg = solid != null
                ? new SolidColorBrush(Color.FromArgb(IsLightTheme ? (byte)32 : (byte)46, solid.Color.R, solid.Color.G, solid.Color.B))
                : GetMutedSurfaceBrush();

            return new Border
            {
                Background = bg,
                BorderBrush = solid != null
                    ? new SolidColorBrush(Color.FromArgb(IsLightTheme ? (byte)130 : (byte)110, solid.Color.R, solid.Color.G, solid.Color.B))
                    : GetCardBorder(true),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 8, 6),
                Child = new TextBlock { Text = text, FontSize = 14.375, FontWeight = FontWeights.SemiBold, Foreground = accent }
            };
        }

        private Border CreateSummaryCard(string glyph, string category, string primary, string secondary, string targetSection, Brush accent)
        {
            Border card = new Border
            {
                Background = GetCardBrush(false),
                BorderBrush = GetCardBorder(false),
                BorderThickness = new Thickness(IsClassicRetro ? 2 : 1),
                CornerRadius = new CornerRadius(IsClassicRetro ? 8 : 12),
                Padding = new Thickness(15, 14, 15, 14),
                Margin = new Thickness(0, 0, 12, 12),
                Cursor = Cursors.Hand,
                Effect = CreateCardShadow()
            };

            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            SolidColorBrush solid = accent as SolidColorBrush;
            Border iconBadge = new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(IsClassicRetro ? 0 : 10),
                Background = solid != null
                    ? new SolidColorBrush(Color.FromArgb(IsLightTheme ? (byte)32 : (byte)42, solid.Color.R, solid.Color.G, solid.Color.B))
                    : GetMutedSurfaceBrush(),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = MakeEmberVector(glyph, accent, 17)
            };
            Grid.SetColumn(iconBadge, 0);
            grid.Children.Add(iconBadge);

            StackPanel sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = category, FontSize = 13.125, FontWeight = FontWeights.SemiBold, Foreground = accent, Margin = new Thickness(0, 0, 0, 3) });
            sp.Children.Add(new TextBlock { Text = primary, FontSize = 17.5, FontWeight = FontWeights.SemiBold, Foreground = TextPrimaryBrush, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = secondary, FontSize = 15, Foreground = TextSecondaryBrush, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(sp, 1);
            grid.Children.Add(sp);

            card.Child = grid;
            card.MouseEnter += delegate { card.Background = GetCardBrush(true); card.BorderBrush = GetCardBorder(true); };
            card.MouseLeave += delegate { card.Background = GetCardBrush(false); card.BorderBrush = GetCardBorder(false); };
            card.MouseLeftButtonUp += delegate { _activeSection = targetSection; UpdateNavHighlight(); RenderActiveSection(); };
            return card;
        }

        private Border CreateCard(string title, string glyph, Brush accent)
        {
            Border card = new Border
            {
                Background = GetCardBrush(false),
                BorderBrush = GetCardBorder(false),
                BorderThickness = new Thickness(IsClassicRetro ? 2 : 1),
                CornerRadius = new CornerRadius(IsClassicRetro ? 0 : 12),
                Padding = new Thickness(18, 16, 18, 16),
                Margin = new Thickness(0, 0, 0, 14),
                Effect = CreateCardShadow()
            };

            StackPanel outer = new StackPanel();
            Grid headerRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Path iconBlock = MakeEmberVector(glyph, accent, 16);
            iconBlock.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(iconBlock, 0);
            headerRow.Children.Add(iconBlock);

            TextBlock titleBlock = new TextBlock { Text = title, FontFamily = DisplayFont, FontSize = 18.75, FontWeight = FontWeights.SemiBold, Foreground = TextPrimaryBrush, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(titleBlock, 1);
            headerRow.Children.Add(titleBlock);
            outer.Children.Add(headerRow);

            StackPanel body = new StackPanel();
            outer.Children.Add(body);
            card.Child = outer;
            card.Tag = body;
            return card;
        }

        private void AddRow(StackPanel body, string label, string value, bool monospace = false)
        {
            Border rowBorder = new Border
            {
                BorderBrush = RowDividerBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 8, 0, 8)
            };

            TextBlock lbl = new TextBlock
            {
                Text = label,
                FontSize = 15.625,
                Foreground = TextSecondaryBrush,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, _isCompactContent ? 0 : 10, _isCompactContent ? 3 : 0)
            };

            TextBox val = new TextBox
            {
                Text = string.IsNullOrEmpty(value) ? "N/A" : value,
                FontSize = 16.25,
                FontFamily = monospace ? MonoFont : UiFont,
                Foreground = TextPrimaryBrush,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0)
            };

            if (_isCompactContent)
            {
                StackPanel stack = new StackPanel();
                stack.Children.Add(lbl);
                stack.Children.Add(val);
                rowBorder.Child = stack;
            }
            else
            {
                Grid grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(185) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(lbl, 0);
                Grid.SetColumn(val, 1);
                grid.Children.Add(lbl);
                grid.Children.Add(val);
                rowBorder.Child = grid;
            }

            body.Children.Add(rowBorder);
        }

        private FrameworkElement CreateUsageBar(string title, string detail, int percent, bool invertColor = false)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            Brush barColor = AccentPrimaryBrush;
            if (invertColor) barColor = clamped <= 20 ? RedColorBrush : (clamped <= 40 ? AmberColorBrush : GreenColorBrush);
            else barColor = clamped >= 85 ? RedColorBrush : (clamped >= 70 ? AmberColorBrush : AccentPrimaryBrush);

            StackPanel container = new StackPanel { Margin = new Thickness(0, 4, 0, 14) };
            Grid header = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock { Text = title, FontSize = 16.25, FontWeight = FontWeights.Medium, Foreground = TextPrimaryBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) });
            TextBlock detailText = new TextBlock { Text = detail, FontSize = 15, Foreground = TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(detailText, 1);
            header.Children.Add(detailText);
            container.Children.Add(header);

            Border track = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = BarTrackBrush, ClipToBounds = true };
            Grid barGrid = new Grid();
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, clamped), GridUnitType.Star) });
            barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 100 - clamped), GridUnitType.Star) });
            Border fill = new Border { Background = barColor, CornerRadius = new CornerRadius(4) };
            Grid.SetColumn(fill, 0);
            barGrid.Children.Add(fill);
            track.Child = barGrid;
            container.Children.Add(track);
            return container;
        }

        private TextBlock CreateEmptyMessage(string msg)
        {
            return new TextBlock { Text = msg, FontSize = 16.875, Foreground = TextSecondaryBrush, Margin = new Thickness(0, 8, 0, 8), TextWrapping = TextWrapping.Wrap };
        }

        private DropShadowEffect CreateCardShadow()
        {
            if (IsClassicRetro)
            {
                DropShadowEffect retro = new DropShadowEffect
                {
                    Color = (_hostTheme != null && _hostTheme.IsClassicRetroDark)
                        ? Color.FromRgb(116, 185, 218)
                        : Colors.Black,
                    BlurRadius = 0,
                    ShadowDepth = 3,
                    Opacity = 1.0,
                    Direction = 315
                };
                retro.Freeze();
                return retro;
            }
            DropShadowEffect shadow = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 14,
                ShadowDepth = 3,
                Opacity = IsLightTheme ? 0.12 : 0.25,
                Direction = 270
            };
            shadow.Freeze();
            return shadow;
        }

        private static Brush BrushFromHex(string hex)
        {
            SolidColorBrush b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();
            return b;
        }

        private static Brush CreateLinearGradient(string hexStart, string hexEnd, double angle)
        {
            Color c1 = (Color)ColorConverter.ConvertFromString(hexStart);
            Color c2 = (Color)ColorConverter.ConvertFromString(hexEnd);
            LinearGradientBrush g = new LinearGradientBrush(c1, c2, angle);
            g.Freeze();
            return g;
        }
    }
}
