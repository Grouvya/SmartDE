using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class ColorPickerOverlayWindow : Window
    {
        private Bitmap? _screenBmp;
        private int _virtLeft;
        private int _virtTop;
        private double _dpiX = 1.0;
        private double _dpiY = 1.0;
        private bool _dragging = false;
        private System.Windows.Point _dragStart;
        private System.Drawing.Color _currentColor = System.Drawing.Color.White;

        public ColorPickerOverlayWindow()
        {
            InitializeComponent();
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; HideOverlay(); } };
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) HideOverlay();
                else if (e.Key == Key.C)
                {
                    string css = $"--accent: #{_currentColor.R:X2}{_currentColor.G:X2}{_currentColor.B:X2};";
                    try { Clipboard.SetText(css); } catch { }
                    NotificationService.AddToast("Color Picker", "CSS Variable Copied", css);
                    HideOverlay();
                }
            };
            MouseMove += OnMouseMove;
            MouseLeftButtonDown += OnMouseLeftDown;
            MouseLeftButtonUp += OnMouseLeftUp;
            MouseRightButtonDown += (_, _) =>
            {
                string rgb = $"rgb({_currentColor.R}, {_currentColor.G}, {_currentColor.B})";
                try { Clipboard.SetText(rgb); } catch { }
                NotificationService.AddToast("Color Picker", "RGB Copied", rgb);
                HideOverlay();
            };
        }

        public void BeginPick()
        {
            try
            {
                var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
                _virtLeft = vs.Left;
                _virtTop = vs.Top;

                _screenBmp?.Dispose();
                _screenBmp = new Bitmap(vs.Width, vs.Height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(_screenBmp))
                {
                    g.CopyFromScreen(vs.Left, vs.Top, 0, 0, new System.Drawing.Size(vs.Width, vs.Height));
                }

                ImgBackdrop.Source = BitmapToImageSource(_screenBmp);

                var src = PresentationSource.FromVisual(this);
                _dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                _dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

                Left = vs.Left / _dpiX;
                Top = vs.Top / _dpiY;
                Width = vs.Width / _dpiX;
                Height = vs.Height / _dpiY;

                _dragging = false;
                RulerBox.Visibility = Visibility.Collapsed;
                RulerLine.Visibility = Visibility.Collapsed;
                Show();
                Activate();
                Focus();
            }
            catch
            {
                HideOverlay();
            }
        }

        private void HideOverlay()
        {
            _dragging = false;
            Hide();
            _screenBmp?.Dispose();
            _screenBmp = null;
            ImgBackdrop.Source = null;
            ImgZoom.Source = null;
        }

        private void OnMouseLeftDown(object sender, MouseButtonEventArgs e)
        {
            _dragging = true;
            _dragStart = e.GetPosition(OverlayCanvas);
            CaptureMouse();
        }

        private void OnMouseLeftUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();

            var end = e.GetPosition(OverlayCanvas);
            double dx = Math.Abs(end.X - _dragStart.X) * _dpiX;
            double dy = Math.Abs(end.Y - _dragStart.Y) * _dpiY;

            if (dx > 6 || dy > 6)
            {
                double dist = Math.Sqrt(dx * dx + dy * dy);
                string measure = $"{dx:F0} × {dy:F0} px (dist {dist:F1} px)";
                try { Clipboard.SetText(measure); } catch { }
                NotificationService.AddToast("Pixel Ruler", "Measurement Copied", measure);
            }
            else
            {
                string hex = $"#{_currentColor.R:X2}{_currentColor.G:X2}{_currentColor.B:X2}";
                if (Keyboard.Modifiers == ModifierKeys.Control)
                {
                    ConfigService.Current.AccentColor = hex;
                    ConfigService.Save();
                    ThemeEngine.SetTheme(ThemeEngine.CurrentTheme, hex);
                    NotificationService.AddToast("Color Picker", "Smart DE Accent Updated", hex);
                }
                else if (Keyboard.Modifiers == ModifierKeys.Shift)
                {
                    string rgb = $"rgb({_currentColor.R}, {_currentColor.G}, {_currentColor.B})";
                    try { Clipboard.SetText(rgb); } catch { }
                    NotificationService.AddToast("Color Picker", "RGB Color Copied", rgb);
                }
                else
                {
                    try { Clipboard.SetText(hex); } catch { }
                    NotificationService.AddToast("Color Picker", "HEX Color Copied", $"{hex}  •  rgb({_currentColor.R}, {_currentColor.G}, {_currentColor.B})");
                }
            }
            HideOverlay();
        }

        private void OnMouseMove(object sender, MouseEventArgs e)
        {
            if (_screenBmp == null) return;
            var pos = e.GetPosition(OverlayCanvas);
            int px = Math.Clamp((int)Math.Round(pos.X * _dpiX), 0, _screenBmp.Width - 1);
            int py = Math.Clamp((int)Math.Round(pos.Y * _dpiY), 0, _screenBmp.Height - 1);

            _currentColor = _screenBmp.GetPixel(px, py);
            string hex = $"#{_currentColor.R:X2}{_currentColor.G:X2}{_currentColor.B:X2}";
            double lum = RelativeLuminance(_currentColor);
            double onWhite = (1.0 + 0.05) / (lum + 0.05);
            double onBlack = (lum + 0.05) / 0.05;
            double best = Math.Max(onWhite, onBlack);
            string wcag = best >= 7.0 ? "AAA" : (best >= 4.5 ? "AA" : (best >= 3.0 ? "AA-Lg" : "Low"));
            TxtHex.Text = $"{hex}  [{wcag}] (W {onWhite:F1}:1 / B {onBlack:F1}:1)";
            TxtRgb.Text = $"rgb({_currentColor.R}, {_currentColor.G}, {_currentColor.B})  •  Ctrl+Click: Accent";
            TxtHsl.Text = ToHslString(_currentColor);
            SwatchPreview.Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(_currentColor.R, _currentColor.G, _currentColor.B));

            // 15x11 zoomed patch
            int cropW = 15, cropH = 11;
            int sx = Math.Clamp(px - cropW / 2, 0, Math.Max(0, _screenBmp.Width - cropW));
            int sy = Math.Clamp(py - cropH / 2, 0, Math.Max(0, _screenBmp.Height - cropH));
            using (var patch = _screenBmp.Clone(new Rectangle(sx, sy, Math.Min(cropW, _screenBmp.Width - sx), Math.Min(cropH, _screenBmp.Height - sy)), PixelFormat.Format32bppArgb))
            {
                ImgZoom.Source = BitmapToImageSource(patch);
            }

            if (_dragging)
            {
                double x = Math.Min(_dragStart.X, pos.X);
                double y = Math.Min(_dragStart.Y, pos.Y);
                double w = Math.Abs(pos.X - _dragStart.X);
                double h = Math.Abs(pos.Y - _dragStart.Y);
                Canvas.SetLeft(RulerBox, x);
                Canvas.SetTop(RulerBox, y);
                RulerBox.Width = w;
                RulerBox.Height = h;
                RulerBox.Visibility = Visibility.Visible;

                RulerLine.X1 = _dragStart.X;
                RulerLine.Y1 = _dragStart.Y;
                RulerLine.X2 = pos.X;
                RulerLine.Y2 = pos.Y;
                RulerLine.Visibility = Visibility.Visible;

                double dxPx = w * _dpiX;
                double dyPx = h * _dpiY;
                double distPx = Math.Sqrt(dxPx * dxPx + dyPx * dyPx);
                TxtRulerInfo.Text = $"Ruler: {dxPx:F0} × {dyPx:F0} px  (d={distPx:F1} px)";
            }
            else
            {
                TxtRulerInfo.Text = "Click: Copy HEX  •  Right-Click: RGB\nDrag: Measure Pixels  •  Esc: Cancel";
            }

            double cardLeft = pos.X + 20;
            double cardTop = pos.Y + 20;
            if (cardLeft + 170 > ActualWidth) cardLeft = pos.X - 180;
            if (cardTop + 210 > ActualHeight) cardTop = pos.Y - 220;
            Canvas.SetLeft(LoupeCard, Math.Max(4, cardLeft));
            Canvas.SetTop(LoupeCard, Math.Max(4, cardTop));
        }

        private static double RelativeLuminance(System.Drawing.Color c)
        {
            static double Chan(byte v)
            {
                double s = v / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Chan(c.R) + 0.7152 * Chan(c.G) + 0.0722 * Chan(c.B);
        }

        private static string ToHslString(System.Drawing.Color c)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double l = (max + min) / 2.0;
            double h = 0, s = 0;
            if (max != min)
            {
                double d = max - min;
                s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
                if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
                else if (max == g) h = (b - r) / d + 2;
                else h = (r - g) / d + 4;
                h *= 60;
            }
            return $"hsl({h:F0}, {s * 100:F0}%, {l * 100:F0}%)";
        }

        private static BitmapImage BitmapToImageSource(Bitmap bmp)
        {
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            ms.Position = 0;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.StreamSource = ms;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
    }
}
