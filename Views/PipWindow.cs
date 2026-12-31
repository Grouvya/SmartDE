using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public class PipWindow : Window
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private readonly IntPtr _srcHwnd;
        private readonly Border _root;
        private readonly Border _slot;
        private readonly TextBlock _titleTb;
        private readonly Button _opBtn;
        private readonly Button _sizeBtn;
        private readonly Button _focusBtn;
        private readonly Button _closeBtn;
        private readonly Action _themeChangedHandler;
        private readonly System.Windows.Threading.DispatcherTimer _aliveTimer;
        private IntPtr _thumbId;

        public PipWindow(IntPtr srcHwnd, string title)
        {
            _srcHwnd = srcHwnd;
            Title = string.IsNullOrWhiteSpace(title) ? "PiP Window" : title;
            Width = 340;
            Height = 215;
            MinWidth = 220;
            MinHeight = 140;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.CanResizeWithGrip;

            _root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 12),
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 18,
                    ShadowDepth = 4,
                    Opacity = 0.45
                }
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var header = new Grid { Margin = new Thickness(4, 0, 2, 5), Cursor = Cursors.SizeAll };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var pipIcon = new Image
            {
                Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-pip.png")),
                Width = 13,
                Height = 13,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(pipIcon, BitmapScalingMode.HighQuality);
            _titleTb = new TextBlock
            {
                Text = $"PiP • {Title}",
                FontSize = 13.75,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(pipIcon);
            titleRow.Children.Add(_titleTb);
            Grid.SetColumn(titleRow, 0);

            int opIdx = 0;
            double[] opacities = { 1.0, 0.75, 0.50 };
            _opBtn = new Button
            {
                Content = "100%",
                FontSize = 11.875,
                Height = 20,
                Padding = new Thickness(5, 0, 5, 0),
                Margin = new Thickness(4, 0, 2, 0),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextSecondaryBrush,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Cycle PiP Opacity (100% / 75% / 50%)"
            };
            _opBtn.Click += (_, _) =>
            {
                opIdx = (opIdx + 1) % opacities.Length;
                Opacity = opacities[opIdx];
                _opBtn.Content = $"{(int)(opacities[opIdx] * 100)}%";
            };
            Grid.SetColumn(_opBtn, 1);

            int sizeIdx = 1;
            (string Label, double W, double H)[] sizes = { ("S", 260, 165), ("M", 340, 215), ("L", 480, 300) };
            _sizeBtn = new Button
            {
                Content = "M",
                FontSize = 11.875,
                Width = 20,
                Height = 20,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 2, 0),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextSecondaryBrush,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Cycle PiP Size (S / M / L)"
            };
            _sizeBtn.Click += (_, _) =>
            {
                sizeIdx = (sizeIdx + 1) % sizes.Length;
                Width = sizes[sizeIdx].W;
                Height = sizes[sizeIdx].H;
                _sizeBtn.Content = sizes[sizeIdx].Label;
            };
            Grid.SetColumn(_sizeBtn, 2);

            var focusIcon = new Image
            {
                Source = EmptyStateCard.GetIcon("fm-folder.png"),
                Width = 11,
                Height = 11
            };
            RenderOptions.SetBitmapScalingMode(focusIcon, BitmapScalingMode.HighQuality);
            _focusBtn = new Button
            {
                Content = focusIcon,
                Width = 20,
                Height = 20,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 2, 0),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Focus Source Window"
            };
            _focusBtn.Click += (_, _) => Win32ShellService.FocusWindow(_srcHwnd);
            Grid.SetColumn(_focusBtn, 3);

            _closeBtn = new Button
            {
                Content = EmptyStateCard.MakeIcon("fm-close.png", 10),
                Width = 20,
                Height = 20,
                Padding = new Thickness(0),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Close PiP"
            };
            _closeBtn.Click += (_, _) => Close();
            Grid.SetColumn(_closeBtn, 4);

            header.Children.Add(titleRow);
            header.Children.Add(_opBtn);
            header.Children.Add(_sizeBtn);
            header.Children.Add(_focusBtn);
            header.Children.Add(_closeBtn);
            Grid.SetRow(header, 0);

            _slot = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = ThemeEngine.InputBrush,
                Cursor = Cursors.Hand,
                ToolTip = "Click to focus source window"
            };
            _slot.MouseLeftButtonUp += (_, _) => Win32ShellService.FocusWindow(_srcHwnd);
            Grid.SetRow(_slot, 1);

            grid.Children.Add(header);
            grid.Children.Add(_slot);
            _root.Child = grid;
            Content = _root;

            _themeChangedHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += _themeChangedHandler;
            ApplyTheme();

            _aliveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _aliveTimer.Tick += (_, _) =>
            {
                if (!IsWindow(_srcHwnd))
                {
                    _aliveTimer.Stop();
                    Close();
                }
            };

            SourceInitialized += (_, _) => Win32ShellService.PinToAllWorkspaces(this);
            SizeChanged += (_, _) =>
            {
                if (_thumbId != IntPtr.Zero && IsLoaded)
                    DwmThumbnailHelper.UpdateThumbnailBounds(this, _thumbId, _slot);
            };
            Loaded += (_, _) =>
            {
                PlaceNearSource();
                _thumbId = DwmThumbnailHelper.AttachThumbnail(this, _srcHwnd, _slot);
                _aliveTimer.Start();
                UiAnimationHelper.AnimatePopIn(this, 150);
            };
            Closed += (_, _) =>
            {
                _aliveTimer.Stop();
                ThemeEngine.ThemeChanged -= _themeChangedHandler;
                DwmThumbnailHelper.DetachThumbnail(_thumbId);
                _thumbId = IntPtr.Zero;
            };
        }

        private void PlaceNearSource()
        {
            var screen = System.Windows.Forms.Screen.PrimaryScreen;
            if (GetWindowRect(_srcHwnd, out var wr) && wr.Right > wr.Left && wr.Bottom > wr.Top)
            {
                screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(
                    wr.Left + Math.Max(0, (wr.Right - wr.Left) / 2),
                    wr.Top + Math.Max(0, (wr.Bottom - wr.Top) / 2)));
            }
            var wa = screen?.WorkingArea ?? new System.Drawing.Rectangle(0, 42, 1920, 1000);
            double scale = MonitorPlacement.GetScale(screen?.Bounds ?? wa);
            UpdateLayout();
            int w = Math.Max(1, (int)Math.Round((ActualWidth > 1 ? ActualWidth : Width) * scale));
            int h = Math.Max(1, (int)Math.Round((ActualHeight > 1 ? ActualHeight : Height) * scale));
            int inset = Math.Max(1, (int)Math.Round(24 * scale));
            int left = Math.Max(wa.Left + inset, wa.Right - w - inset);
            int top = Math.Max(wa.Top + inset, wa.Bottom - h - inset);
            MonitorPlacement.Place(this, new System.Drawing.Rectangle(left, top, w, h));
        }

        private void ApplyTheme()
        {
            _root.Background = ThemeEngine.BlendedBgBrush;
            _root.BorderBrush = ThemeEngine.BorderBrush;
            _slot.Background = ThemeEngine.InputBrush;
            _titleTb.Foreground = ThemeEngine.TextBrush;
            _opBtn.Background = ThemeEngine.SurfaceBrush;
            _opBtn.Foreground = ThemeEngine.TextSecondaryBrush;
            _sizeBtn.Background = ThemeEngine.SurfaceBrush;
            _sizeBtn.Foreground = ThemeEngine.TextSecondaryBrush;
            _focusBtn.Background = ThemeEngine.SurfaceBrush;
            _focusBtn.Foreground = ThemeEngine.TextBrush;
            _closeBtn.Background = ThemeEngine.SurfaceBrush;
            _closeBtn.Foreground = ThemeEngine.TextBrush;
        }
    }
}
