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
        private readonly IntPtr _srcHwnd;
        private readonly Border _slot;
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

            var root = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = ThemeEngine.BgBrush,
                BorderBrush = ThemeEngine.AccentBrush,
                BorderThickness = new Thickness(1.5),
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

            var titleTb = new TextBlock
            {
                Text = $"PiP • {Title}",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleTb, 0);

            int opIdx = 0;
            double[] opacities = { 1.0, 0.75, 0.50 };
            var opBtn = new Button
            {
                Content = "100%",
                FontSize = 9.5,
                Height = 20,
                Padding = new Thickness(5, 0, 5, 0),
                Margin = new Thickness(4, 0, 2, 0),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextSecondaryBrush,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Cycle PiP Opacity (100% / 75% / 50%)"
            };
            opBtn.Click += (_, _) =>
            {
                opIdx = (opIdx + 1) % opacities.Length;
                Opacity = opacities[opIdx];
                opBtn.Content = $"{(int)(opacities[opIdx] * 100)}%";
            };
            Grid.SetColumn(opBtn, 1);

            int sizeIdx = 1;
            (string Label, double W, double H)[] sizes = { ("S", 260, 165), ("M", 340, 215), ("L", 480, 300) };
            var sizeBtn = new Button
            {
                Content = "M",
                FontSize = 9.5,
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
            sizeBtn.Click += (_, _) =>
            {
                sizeIdx = (sizeIdx + 1) % sizes.Length;
                Width = sizes[sizeIdx].W;
                Height = sizes[sizeIdx].H;
                sizeBtn.Content = sizes[sizeIdx].Label;
            };
            Grid.SetColumn(sizeBtn, 2);

            var focusBtn = new Button
            {
                Content = "↗",
                FontSize = 11,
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
            focusBtn.Click += (_, _) => Win32ShellService.FocusWindow(_srcHwnd);
            Grid.SetColumn(focusBtn, 3);

            var closeBtn = new Button
            {
                Content = "✕",
                FontSize = 10,
                Width = 20,
                Height = 20,
                Padding = new Thickness(0),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Close PiP"
            };
            closeBtn.Click += (_, _) => Close();
            Grid.SetColumn(closeBtn, 4);

            header.Children.Add(titleTb);
            header.Children.Add(opBtn);
            header.Children.Add(sizeBtn);
            header.Children.Add(focusBtn);
            header.Children.Add(closeBtn);
            Grid.SetRow(header, 0);

            _slot = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = Brushes.Black,
                Cursor = Cursors.Hand,
                ToolTip = "Click to focus source window"
            };
            _slot.MouseLeftButtonUp += (_, _) => Win32ShellService.FocusWindow(_srcHwnd);
            Grid.SetRow(_slot, 1);

            grid.Children.Add(header);
            grid.Children.Add(_slot);
            root.Child = grid;
            Content = root;

            SourceInitialized += (_, _) => Win32ShellService.PinToAllWorkspaces(this);
            Loaded += (_, _) =>
            {
                var wa = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                    ?? new System.Drawing.Rectangle(0, 42, 1920, 1000);
                var src = PresentationSource.FromVisual(this);
                double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
                Left = Math.Max(wa.Left / sx + 12, wa.Right / sx - Width - 24);
                Top = Math.Max(wa.Top / sy + 12, wa.Bottom / sy - Height - 24);
                _thumbId = DwmThumbnailHelper.AttachThumbnail(this, _srcHwnd, _slot);
                UiAnimationHelper.AnimatePopIn(this, 150);
            };
            Closed += (_, _) =>
            {
                DwmThumbnailHelper.DetachThumbnail(_thumbId);
                _thumbId = IntPtr.Zero;
            };
        }
    }
}
