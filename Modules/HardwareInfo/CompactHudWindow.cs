using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace HardwareInfoApp
{
    public class CompactHudWindow : Window
    {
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

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINCOMPATTRDATA data);

        [DllImport("dwmapi.dll", PreserveSig = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private readonly LiveTelemetrySampler _sampler = new LiveTelemetrySampler();
        private readonly DispatcherTimer _timer = new DispatcherTimer();
        private readonly Action _onExpand;
        private readonly bool _embeddedInHost;
        private readonly int _opacityPercent;
        private Brush _fallbackAccent;
        private HardwareHostThemeSnapshot _hostTheme;
        private bool _expanding;
        private bool _hostAttached;

        public bool AllowHostClose { get; set; }

        private Border _outerBorder;
        private TextBlock _cpuText;
        private TextBlock _gpuText;
        private TextBlock _ramText;
        private TextBlock _netText;
        private System.Windows.Shapes.Path _cpuIcon;
        private System.Windows.Shapes.Path _gpuIcon;
        private System.Windows.Shapes.Path _ramIcon;
        private System.Windows.Shapes.Path _netIcon;
        private Button _expandBtn;
        private System.Windows.Shapes.Path _expandIcon;
        private Button _closeBtn;
        private System.Windows.Shapes.Path _closeIcon;

        public CompactHudWindow(Brush accent, int opacityPercent, Action onExpand, bool embeddedInHost = false)
        {
            _fallbackAccent = accent ?? new SolidColorBrush(Color.FromRgb(96, 205, 255));
            _opacityPercent = Math.Max(45, Math.Min(95, opacityPercent));
            _onExpand = onExpand;
            _embeddedInHost = embeddedInHost;
            _hostTheme = HardwareThemeHost.CurrentTheme;

            Title = "Hardware Info HUD";
            SizeToContent = SizeToContent.WidthAndHeight;
            MinWidth = 340;
            MaxWidth = 580;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            ShowInTaskbar = !embeddedInHost;
            AllowsTransparency = true;
            Background = Brushes.Transparent;

            double topOffset = embeddedInHost
                ? Math.Max(SystemParameters.WorkArea.Top + 12, (_hostTheme != null ? _hostTheme.EffectiveTopBarHeightDip : 36) + 12)
                : 18;
            Left = Math.Max(SystemParameters.WorkArea.Left + 12, SystemParameters.WorkArea.Right - 460);
            Top = topOffset;

            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            SizeChanged += delegate { ClampToWorkArea(); };
            Closed += OnClosed;

            BuildHud();
            ApplyTheme(_hostTheme);

            if (_embeddedInHost)
            {
                if (_hostTheme != null && _hostTheme.AttachHostWindow != null)
                {
                    _hostAttached = true;
                    try { _hostTheme.AttachHostWindow(this); } catch { }
                }
                HardwareThemeHost.ThemeUpdated += OnHostThemeUpdated;
            }

            _timer.Interval = TimeSpan.FromMilliseconds(1200);
            _timer.Tick += OnTick;
        }

        public void CloseForHost()
        {
            AllowHostClose = true;
            _expanding = true;
            _timer.Stop();
            try { _sampler.Dispose(); } catch { }
            try { Close(); } catch { }
        }

        private void OnHostThemeUpdated(HardwareHostThemeSnapshot theme)
        {
            if (theme == null) return;
            Dispatcher.BeginInvoke(new Action(delegate
            {
                _hostTheme = theme;
                ApplyTheme(theme);
            }));
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _timer.Stop();
            HardwareThemeHost.ThemeUpdated -= OnHostThemeUpdated;
            try { _sampler.Dispose(); } catch { }
        }

        private void TriggerExpand()
        {
            if (_expanding) return;
            _expanding = true;
            _timer.Stop();
            Close();
            if (_onExpand != null) _onExpand();
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            if (_embeddedInHost)
            {
                if (!_hostAttached && _hostTheme != null && _hostTheme.AttachHostWindow != null)
                {
                    _hostAttached = true;
                    try { _hostTheme.AttachHostWindow(this); } catch { }
                }
                return;
            }

            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
                int round = 2;
                DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));

                HwndSource src = HwndSource.FromHwnd(hwnd);
                if (src != null && src.CompositionTarget != null)
                {
                    src.CompositionTarget.BackgroundColor = Colors.Transparent;
                }

                byte alpha = (byte)Math.Round(_opacityPercent * 2.55);
                uint abgr = ((uint)alpha << 24) | 0x001B140E;
                ACCENTPOLICY policy = new ACCENTPOLICY
                {
                    AccentState = 4,
                    AccentFlags = 2,
                    GradientColor = abgr,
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

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            ClampToWorkArea();
            _sampler.Sample();
            _timer.Start();
            OnTick(null, EventArgs.Empty);
        }

        private void ClampToWorkArea()
        {
            try
            {
                Rect wa = SystemParameters.WorkArea;
                double w = ActualWidth > 0 ? ActualWidth : 440;
                double h = ActualHeight > 0 ? ActualHeight : 54;
                double minTop = _embeddedInHost
                    ? Math.Max(wa.Top + 8, (_hostTheme != null ? _hostTheme.EffectiveTopBarHeightDip : 36) + 8)
                    : wa.Top + 8;
                if (Left + w > wa.Right - 8) Left = Math.Max(wa.Left + 8, wa.Right - w - 12);
                if (Left < wa.Left + 8) Left = wa.Left + 8;
                if (Top < minTop) Top = minTop;
                if (Top + h > wa.Bottom - 8) Top = Math.Max(minTop, wa.Bottom - h - 8);
            }
            catch { }
        }

        private void OnTick(object sender, EventArgs e)
        {
            LiveSample s = _sampler.Sample();
            _cpuText.Text = string.Format("CPU {0:0.0}%", s.CpuPercent);
            _gpuText.Text = string.Format("GPU {0:0}%", s.GpuPercent);
            _ramText.Text = string.Format("RAM {0:0}%", s.RamPercent);
            _netText.Text = "↓ " + LiveTelemetrySampler.FormatRate(s.NetDownBytesPerSec);
        }

        public void ApplyTheme(HardwareHostThemeSnapshot theme)
        {
            if (_outerBorder == null) return;
            bool classic = theme != null && theme.IsClassicRetroMode;

            if (_embeddedInHost && theme != null)
            {
                _outerBorder.Background = theme.WindowBackground ?? theme.SurfaceBrush;
                _outerBorder.BorderBrush = theme.OutlineBrush;
                _outerBorder.BorderThickness = new Thickness(classic ? 2 : 1);
                _outerBorder.CornerRadius = new CornerRadius(classic ? 8 : 14);
                _outerBorder.Effect = classic
                    ? new DropShadowEffect
                    {
                        Color = theme.IsClassicRetroDark ? Color.FromRgb(116, 185, 218) : Colors.Black,
                        BlurRadius = 0,
                        ShadowDepth = 4,
                        Direction = 315,
                        Opacity = 1.0
                    }
                    : new DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 18,
                        ShadowDepth = 4,
                        Opacity = 0.42
                    };

                _cpuText.Foreground = theme.AccentBrush ?? _fallbackAccent;
                _gpuText.Foreground = theme.PurpleBrush ?? theme.AccentBrush;
                _ramText.Foreground = theme.SuccessBrush ?? new SolidColorBrush(Color.FromRgb(0x88, 0xDD, 0xC1));
                _netText.Foreground = theme.TextBrush ?? Brushes.White;

                if (_cpuIcon != null) _cpuIcon.Stroke = _cpuText.Foreground;
                if (_gpuIcon != null) _gpuIcon.Stroke = _gpuText.Foreground;
                if (_ramIcon != null) _ramIcon.Stroke = _ramText.Foreground;
                if (_netIcon != null) _netIcon.Stroke = _netText.Foreground;

                _expandBtn.Background = theme.MutedSurfaceBrush ?? theme.SurfaceBrush;
                _expandBtn.BorderBrush = theme.OutlineBrush;
                _expandIcon.Stroke = theme.TextBrush ?? Brushes.White;

                if (_closeBtn != null && _closeIcon != null)
                {
                    _closeBtn.Background = theme.MutedSurfaceBrush ?? theme.SurfaceBrush;
                    _closeBtn.BorderBrush = theme.OutlineBrush;
                    _closeIcon.Stroke = theme.SecondaryTextBrush ?? theme.TextBrush;
                }
            }
            else
            {
                _outerBorder.Background = new LinearGradientBrush(
                    Color.FromArgb(225, 22, 30, 46),
                    Color.FromArgb(235, 12, 16, 26),
                    90);
                _outerBorder.BorderBrush = new SolidColorBrush(Color.FromArgb(95, 255, 255, 255));
                _outerBorder.BorderThickness = new Thickness(1);
                _outerBorder.CornerRadius = new CornerRadius(12);
                _cpuText.Foreground = _fallbackAccent;
                _gpuText.Foreground = new SolidColorBrush(Color.FromRgb(167, 139, 250));
                _ramText.Foreground = new SolidColorBrush(Color.FromRgb(52, 211, 153));
                _netText.Foreground = new SolidColorBrush(Color.FromRgb(248, 250, 252));
                if (_cpuIcon != null) _cpuIcon.Stroke = _cpuText.Foreground;
                if (_gpuIcon != null) _gpuIcon.Stroke = _gpuText.Foreground;
                if (_ramIcon != null) _ramIcon.Stroke = _ramText.Foreground;
                if (_netIcon != null) _netIcon.Stroke = _netText.Foreground;
                _expandBtn.Background = new SolidColorBrush(Color.FromArgb(65, 255, 255, 255));
                _expandBtn.BorderBrush = new SolidColorBrush(Color.FromArgb(115, 255, 255, 255));
                _expandIcon.Stroke = Brushes.White;
            }
        }

        private void BuildHud()
        {
            _outerBorder = new Border
            {
                Margin = new Thickness(8),
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 8, 10, 8)
            };

            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Border dragArea = new Border
            {
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeAll,
                Margin = new Thickness(0, 0, 12, 0)
            };
            dragArea.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs ev)
            {
                if (ev.ClickCount == 2)
                {
                    TriggerExpand();
                    return;
                }
                if (ev.ButtonState == MouseButtonState.Pressed)
                {
                    try { DragMove(); } catch { }
                }
            };

            StackPanel metrics = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            static System.Windows.Shapes.Path MakeHudIcon(string data, double size = 12) => new System.Windows.Shapes.Path
            {
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                Data = Geometry.Parse(data),
                Stroke = Brushes.White,
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            };

            _cpuIcon = MakeHudIcon("M 7,7 H 17 V 17 H 7 Z M 10,3 V 7 M 14,3 V 7 M 10,17 V 21 M 14,17 V 21 M 3,10 H 7 M 3,14 H 7 M 17,10 H 21 M 17,14 H 21", 12);
            _cpuText = new TextBlock
            {
                Text = "CPU 0.0%",
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 15.625,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _gpuIcon = MakeHudIcon("M 3,6.5 H 21 V 16.5 H 3 Z M 8,20 H 16 M 12,16.5 V 20", 12);
            _gpuText = new TextBlock
            {
                Text = "GPU 0%",
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 15.625,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _ramIcon = MakeHudIcon("M 3,7.5 H 21 V 15.5 H 3 Z M 6.5,15.5 V 18.5 M 10,15.5 V 18.5 M 14,15.5 V 18.5 M 17.5,15.5 V 18.5", 12);
            _ramText = new TextBlock
            {
                Text = "RAM 0%",
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 15.625,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            _netIcon = MakeHudIcon("M 12,3.5 A 8.5,8.5 0 1 1 11.99,3.5 Z M 3.8,12 H 20.2 M 12,3.5 C 9.2,7 9.2,17 12,20.5", 12);
            _netText = new TextBlock
            {
                Text = "↓ 0 B/s",
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                FontSize = 15,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            };
            metrics.Children.Add(_cpuIcon);
            metrics.Children.Add(_cpuText);
            metrics.Children.Add(_gpuIcon);
            metrics.Children.Add(_gpuText);
            metrics.Children.Add(_ramIcon);
            metrics.Children.Add(_ramText);
            metrics.Children.Add(_netIcon);
            metrics.Children.Add(_netText);
            dragArea.Child = metrics;
            Grid.SetColumn(dragArea, 0);
            grid.Children.Add(dragArea);

            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            _expandIcon = MakeHudIcon("M 4,9 V 4 H 9 M 20,9 V 4 H 15 M 4,15 V 20 H 9 M 20,15 V 20 H 15", 12);
            _expandIcon.Margin = new Thickness(0);
            _expandBtn = CreateHudButton(_expandIcon, "Expand Hardware Info");
            _expandBtn.Click += delegate { TriggerExpand(); };
            buttons.Children.Add(_expandBtn);

            if (_embeddedInHost)
            {
                _closeIcon = MakeHudIcon("M 6,6 L 18,18 M 18,6 L 6,18", 11);
                _closeIcon.Margin = new Thickness(0);
                _closeBtn = CreateHudButton(_closeIcon, "Close Mini HUD");
                _closeBtn.Margin = new Thickness(6, 0, 0, 0);
                _closeBtn.Click += delegate
                {
                    AllowHostClose = true;
                    _expanding = true;
                    _timer.Stop();
                    Close();
                };
                buttons.Children.Add(_closeBtn);
            }

            Grid.SetColumn(buttons, 1);
            grid.Children.Add(buttons);

            _outerBorder.Child = grid;
            Content = _outerBorder;
        }

        private static Button CreateHudButton(UIElement content, string tooltip)
        {
            Button btn = new Button
            {
                Content = content,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5),
                Cursor = Cursors.Hand,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = tooltip
            };
            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            bd.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            bd.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            btn.Template = tpl;
            btn.MouseEnter += delegate { btn.Opacity = 0.84; };
            btn.MouseLeave += delegate { btn.Opacity = 1.0; };
            return btn;
        }
    }
}
