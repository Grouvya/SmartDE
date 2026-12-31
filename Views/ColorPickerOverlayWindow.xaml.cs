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
        private readonly System.Collections.Generic.List<System.Windows.Shapes.Line> _rulerTicks = new();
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
                else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.None)
                {
                    string css = $"--accent: #{_currentColor.R:X2}{_currentColor.G:X2}{_currentColor.B:X2};";
                    CopyAndReport("Color Picker", "CSS Variable Copied", css);
                    HideOverlay();
                }
            };
            MouseRightButtonUp += (_, _) =>
            {
                string rgb = $"rgb({_currentColor.R}, {_currentColor.G}, {_currentColor.B})";
                CopyAndReport("Color Picker", "RGB Copied", rgb);
                HideOverlay();
            };
            LostMouseCapture += (_, _) => _dragging = false;
            MouseMove += OnMouseMove;
            MouseLeftButtonDown += OnMouseLeftDown;
            MouseLeftButtonUp += OnMouseLeftUp;
        }

        private static void CopyAndReport(string app, string title, string text, string? detail = null)
        {
            if (ClipboardService.CopyToClipboard(text)) NotificationService.AddToast(app, title, detail ?? text);
            else NotificationService.AddToast(app, "Copy Failed", $"The clipboard was busy. Value: {text}");
        }

        private void ClearRulerTicks()
        {
            foreach (var tk in _rulerTicks) OverlayCanvas.Children.Remove(tk);
            _rulerTicks.Clear();
        }

        public void BeginPick()
        {
            // A second press would otherwise capture the picker's own overlay.
            if (IsVisible) return;
            try
            {
                var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
                _virtLeft = vs.Left;
                _virtTop = vs.Top;

                _screenBmp?.Dispose();
                // 32bppArgb can keep a zero alpha from CopyFromScreen, which makes the backdrop invisible.
                _screenBmp = new Bitmap(vs.Width, vs.Height, PixelFormat.Format32bppRgb);
                ToastBannerWindow.HideFromCapture();
                ScreenCaptureHelper.ExcludeShellTintsFromCapture();
                ScreenCaptureHelper.Flush();
                using (var g = Graphics.FromImage(_screenBmp))
                {
                    g.CopyFromScreen(vs.Left, vs.Top, 0, 0, new System.Drawing.Size(vs.Width, vs.Height));
                }

                ImgBackdrop.Source = BitmapToImageSource(_screenBmp);

                ScreenCaptureHelper.CoverPixels(this, vs);
                _dragging = false;
                RulerBox.Visibility = Visibility.Collapsed;
                RulerLine.Visibility = Visibility.Collapsed;
                ClearRulerTicks();
                Show();
                ScreenCaptureHelper.CoverPixels(this, vs);
                (_dpiX, _dpiY) = ScreenCaptureHelper.Scale(this);
                UpdateLayout();
                Activate();
                Focus();

                // Sample right away so a click or key press before any mouse move uses the right color.
                var cursor = System.Windows.Forms.Cursor.Position;
                System.Windows.Point dip;
                try { dip = OverlayCanvas.PointFromScreen(new System.Windows.Point(cursor.X, cursor.Y)); }
                catch { dip = new System.Windows.Point((cursor.X - _virtLeft) / _dpiX, (cursor.Y - _virtTop) / _dpiY); }
                UpdateAt(dip);
            }
            catch (Exception ex)
            {
                HideOverlay();
                NotificationService.AddToast("Color Picker", "Could not read the screen", ex.Message);
            }
        }

        public void CancelPick() => HideOverlay();

        private void HideOverlay()
        {
            _dragging = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            Hide();
            _screenBmp?.Dispose();
            _screenBmp = null;
            ImgBackdrop.Source = null;
            ImgZoom.Source = null;
            ClearRulerTicks();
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
                CopyAndReport("Pixel Ruler", "Measurement Copied", measure);
            }
            else
            {
                UpdateAt(end);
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
                    CopyAndReport("Color Picker", "RGB Color Copied", rgb);
                }
                else
                {
                    CopyAndReport("Color Picker", "HEX Color Copied", hex, $"{hex}  •  rgb({_currentColor.R}, {_currentColor.G}, {_currentColor.B})");
                }
            }
            HideOverlay();
        }

        private void OnMouseMove(object sender, MouseEventArgs e) => UpdateAt(e.GetPosition(OverlayCanvas));

        private void UpdateAt(System.Windows.Point pos)
        {
            if (_screenBmp == null) return;
            (_dpiX, _dpiY) = ScreenCaptureHelper.Scale(this);
            int px, py;
            try
            {
                var screenPt = OverlayCanvas.PointToScreen(pos);
                px = Math.Clamp((int)Math.Floor(screenPt.X - _virtLeft + 0.01), 0, _screenBmp.Width - 1);
                py = Math.Clamp((int)Math.Floor(screenPt.Y - _virtTop + 0.01), 0, _screenBmp.Height - 1);
            }
            catch
            {
                px = Math.Clamp((int)Math.Round(pos.X * _dpiX), 0, _screenBmp.Width - 1);
                py = Math.Clamp((int)Math.Round(pos.Y * _dpiY), 0, _screenBmp.Height - 1);
            }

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
            // Always center the sampled pixel under the crosshair, also at screen edges.
            using (var patch = new Bitmap(cropW, cropH, PixelFormat.Format32bppRgb))
            {
                var want = new Rectangle(px - cropW / 2, py - cropH / 2, cropW, cropH);
                var have = Rectangle.Intersect(want, new Rectangle(0, 0, _screenBmp.Width, _screenBmp.Height));
                using (var g = Graphics.FromImage(patch))
                {
                    g.Clear(System.Drawing.Color.Black);
                    g.DrawImage(_screenBmp, new Rectangle(have.X - want.X, have.Y - want.Y, have.Width, have.Height), have, GraphicsUnit.Pixel);
                }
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

                foreach (var tk in _rulerTicks) OverlayCanvas.Children.Remove(tk);
                _rulerTicks.Clear();
                double rLen = Math.Sqrt(Math.Pow(pos.X - _dragStart.X, 2) + Math.Pow(pos.Y - _dragStart.Y, 2));
                if (rLen > 20)
                {
                    double ux = (pos.X - _dragStart.X) / rLen;
                    double uy = (pos.Y - _dragStart.Y) / rLen;
                    double nx = -uy * 8;
                    double ny = ux * 8;
                    for (double t = 0; t <= rLen; t += 36)
                    {
                        double cx = _dragStart.X + ux * t;
                        double cy = _dragStart.Y + uy * t;
                        var tick = new System.Windows.Shapes.Line
                        {
                            X1 = cx - nx, Y1 = cy - ny,
                            X2 = cx + nx, Y2 = cy + ny,
                            Stroke = ThemeEngine.TextBrush,
                            StrokeThickness = 1,
                            IsHitTestVisible = false
                        };
                        _rulerTicks.Add(tick);
                        OverlayCanvas.Children.Add(tick);
                    }
                }

                double dxPx = w * _dpiX;
                double dyPx = h * _dpiY;
                double distPx = Math.Sqrt(dxPx * dxPx + dyPx * dyPx);
                TxtRulerInfo.Text = $"Ruler: {dxPx:F0} × {dyPx:F0} px  (d={distPx:F1} px)";
            }
            else
            {
                TxtRulerInfo.Text = "Click: Copy HEX  •  Right-Click: RGB\nDrag: Measure Pixels  •  Esc: Cancel";
                foreach (var tk in _rulerTicks) OverlayCanvas.Children.Remove(tk);
                _rulerTicks.Clear();
            }

            LoupeCard.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            double cardW = LoupeCard.DesiredSize.Width > 10 ? LoupeCard.DesiredSize.Width : 230;
            double cardH = LoupeCard.DesiredSize.Height > 10 ? LoupeCard.DesiredSize.Height : 230;
            var screenPt2 = new System.Drawing.Point(px + _virtLeft, py + _virtTop);
            var area = ScreenCaptureHelper.ToDip(System.Windows.Forms.Screen.FromPoint(screenPt2).Bounds,
                new Rectangle(_virtLeft, _virtTop, _screenBmp.Width, _screenBmp.Height), _dpiX, _dpiY);
            double cardLeft = pos.X + 20;
            double cardTop = pos.Y + 20;
            if (cardLeft + cardW + 8 > area.Right) cardLeft = pos.X - cardW - 14;
            if (cardTop + cardH + 8 > area.Bottom) cardTop = pos.Y - cardH - 14;
            Canvas.SetLeft(LoupeCard, Math.Clamp(cardLeft, area.Left + 4, Math.Max(area.Left + 4, area.Right - cardW - 4)));
            Canvas.SetTop(LoupeCard, Math.Clamp(cardTop, area.Top + 4, Math.Max(area.Top + 4, area.Bottom - cardH - 4)));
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

        private static BitmapSource BitmapToImageSource(Bitmap bmp)
        {
            IntPtr hBmp = bmp.GetHbitmap();
            try
            {
                var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                return src;
            }
            finally
            {
                DeleteObject(hBmp);
            }
        }

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
