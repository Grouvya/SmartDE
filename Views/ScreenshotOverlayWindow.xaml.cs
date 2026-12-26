using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class ScreenshotOverlayWindow : Window
    {
        private Point _start;
        private bool _dragging = false;
        private System.Drawing.Rectangle _screenBounds;

        public ScreenshotOverlayWindow()
        {
            InitializeComponent();
        }

        public void BeginCapture()
        {
            _screenBounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);

            Left = 0;
            Top = 0;
            Width = _screenBounds.Width;
            Height = _screenBounds.Height;

            var src = PresentationSource.FromVisual(Application.Current.MainWindow);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            Left = _screenBounds.Left / sx;
            Top = _screenBounds.Top / sy;
            Width = _screenBounds.Width / sx;
            Height = _screenBounds.Height / sy;

            SelectionRect.Visibility = Visibility.Collapsed;
            Show();
            Activate();
            Focus();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                _dragging = false;
                Hide();
            }
            else if (e.Key == Key.F)
            {
                Hide();
                System.Threading.Thread.Sleep(120);
                CaptureAndSave(_screenBounds.Left, _screenBounds.Top, _screenBounds.Width, _screenBounds.Height);
            }
        }

        private void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            _start = e.GetPosition(OverlayCanvas);
            _dragging = true;
            Canvas.SetLeft(SelectionRect, _start.X);
            Canvas.SetTop(SelectionRect, _start.Y);
            SelectionRect.Width = 0;
            SelectionRect.Height = 0;
            SelectionRect.Visibility = Visibility.Visible;
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            var cur = e.GetPosition(OverlayCanvas);
            double x = Math.Min(_start.X, cur.X);
            double y = Math.Min(_start.Y, cur.Y);
            double w = Math.Abs(cur.X - _start.X);
            double h = Math.Abs(cur.Y - _start.Y);
            Canvas.SetLeft(SelectionRect, x);
            Canvas.SetTop(SelectionRect, y);
            SelectionRect.Width = w;
            SelectionRect.Height = h;
        }

        private void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;

            double x = Canvas.GetLeft(SelectionRect);
            double y = Canvas.GetTop(SelectionRect);
            double w = SelectionRect.Width;
            double h = SelectionRect.Height;

            var src = PresentationSource.FromVisual(this);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            Hide();
            if (w < 8 || h < 8) return;

            System.Threading.Thread.Sleep(120);
            CaptureAndSave(
                _screenBounds.Left + (int)(x * sx),
                _screenBounds.Top + (int)(y * sy),
                (int)(w * sx),
                (int)(h * sy));
        }

        private static void CaptureAndSave(int px, int py, int pw, int ph)
        {
            try
            {
                if (pw <= 0 || ph <= 0) return;
                using var bmp = new System.Drawing.Bitmap(pw, ph);
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(px, py, 0, 0, new System.Drawing.Size(pw, ph));
                }

                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, $"Grouvya_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);

                IntPtr hBmp = bmp.GetHbitmap();
                try
                {
                    var bmpSrc = Imaging.CreateBitmapSourceFromHBitmap(
                        hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bmpSrc.Freeze();
                    Clipboard.SetImage(bmpSrc);
                }
                finally
                {
                    DeleteObject(hBmp);
                }
            }
            catch { }
        }

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
