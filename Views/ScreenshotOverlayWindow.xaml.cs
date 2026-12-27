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
        private (int Px, int Py, int Pw, int Ph) _pendingRegion;
        private enum AnnotTool { None, Pen, Highlight }
        private AnnotTool _annotTool = AnnotTool.None;
        private System.Windows.Shapes.Polyline? _activeStroke;
        private readonly System.Collections.Generic.List<(System.Windows.Shapes.Polyline Line, bool IsHighlight)> _strokes = new();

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
            ActionBar.Visibility = Visibility.Collapsed;
            ClearAnnotations();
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

        private void ClearAnnotations()
        {
            _annotTool = AnnotTool.None;
            _activeStroke = null;
            foreach (var (line, _) in _strokes) OverlayCanvas.Children.Remove(line);
            _strokes.Clear();
        }

        private void BtnCapPen_Click(object sender, RoutedEventArgs e)
        {
            _annotTool = _annotTool == AnnotTool.Pen ? AnnotTool.None : AnnotTool.Pen;
            BtnCapPen.Background = _annotTool == AnnotTool.Pen ? ThemeEngine.AccentBrush : System.Windows.Media.Brushes.Transparent;
            BtnCapHighlight.Background = System.Windows.Media.Brushes.Transparent;
        }

        private void BtnCapHighlight_Click(object sender, RoutedEventArgs e)
        {
            _annotTool = _annotTool == AnnotTool.Highlight ? AnnotTool.None : AnnotTool.Highlight;
            BtnCapHighlight.Background = _annotTool == AnnotTool.Highlight ? ThemeEngine.AccentBrush : System.Windows.Media.Brushes.Transparent;
            BtnCapPen.Background = System.Windows.Media.Brushes.Transparent;
        }

        private void BtnCapUndo_Click(object sender, RoutedEventArgs e)
        {
            if (_strokes.Count == 0) return;
            var last = _strokes[^1];
            OverlayCanvas.Children.Remove(last.Line);
            _strokes.RemoveAt(_strokes.Count - 1);
        }

        private void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (ActionBar.Visibility == Visibility.Visible)
            {
                if (_annotTool == AnnotTool.None) return;
                var pt = e.GetPosition(OverlayCanvas);
                bool isHi = _annotTool == AnnotTool.Highlight;
                _activeStroke = new System.Windows.Shapes.Polyline
                {
                    Stroke = isHi ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 255, 230, 0)) : System.Windows.Media.Brushes.Red,
                    StrokeThickness = isHi ? 16 : 3,
                    StrokeLineJoin = System.Windows.Media.PenLineJoin.Round,
                    StrokeStartLineCap = System.Windows.Media.PenLineCap.Round,
                    StrokeEndLineCap = System.Windows.Media.PenLineCap.Round,
                    IsHitTestVisible = false
                };
                _activeStroke.Points.Add(pt);
                _strokes.Add((_activeStroke, isHi));
                OverlayCanvas.Children.Add(_activeStroke);
                return;
            }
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
            if (_activeStroke != null)
            {
                _activeStroke.Points.Add(e.GetPosition(OverlayCanvas));
                return;
            }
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
            if (_activeStroke != null)
            {
                _activeStroke = null;
                return;
            }
            if (!_dragging) return;
            _dragging = false;

            double x = Canvas.GetLeft(SelectionRect);
            double y = Canvas.GetTop(SelectionRect);
            double w = SelectionRect.Width;
            double h = SelectionRect.Height;

            var src = PresentationSource.FromVisual(this);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            if (w < 8 || h < 8)
            {
                Hide();
                return;
            }

            _pendingRegion = (
                _screenBounds.Left + (int)(x * sx),
                _screenBounds.Top + (int)(y * sy),
                (int)(w * sx),
                (int)(h * sy));

            Canvas.SetLeft(ActionBar, Math.Max(12, Math.Min(x, ActualWidth - 420)));
            Canvas.SetTop(ActionBar, y + h + 8 < ActualHeight - 48 ? y + h + 8 : Math.Max(12, y - 42));
            ActionBar.Visibility = Visibility.Visible;
        }

        private void BtnCapCancel_Click(object sender, RoutedEventArgs e)
        {
            ActionBar.Visibility = Visibility.Collapsed;
            Hide();
        }

        private void BtnCapCopy_Click(object sender, RoutedEventArgs e)
        {
            ActionBar.Visibility = Visibility.Collapsed;
            Hide();
            System.Threading.Thread.Sleep(100);
            var bmpSrc = CaptureRegion(_pendingRegion.Px, _pendingRegion.Py, _pendingRegion.Pw, _pendingRegion.Ph);
            if (bmpSrc != null)
            {
                ClipboardService.CopyImageToClipboard(bmpSrc);
                NotificationService.AddToast("Screenshot", "Copied to Clipboard", $"{_pendingRegion.Pw} × {_pendingRegion.Ph} px");
            }
        }

        private void BtnCapSave_Click(object sender, RoutedEventArgs e)
        {
            ActionBar.Visibility = Visibility.Collapsed;
            Hide();
            System.Threading.Thread.Sleep(100);
            CaptureAndSave(_pendingRegion.Px, _pendingRegion.Py, _pendingRegion.Pw, _pendingRegion.Ph);
        }

        private async void BtnCapDelay_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ActionBar.Visibility = Visibility.Collapsed;
                Hide();
                NotificationService.AddToast("Screenshot", "Delayed Capture", "Capturing region in 3 seconds...");
                await System.Threading.Tasks.Task.Delay(3000);
                CaptureAndSave(_pendingRegion.Px, _pendingRegion.Py, _pendingRegion.Pw, _pendingRegion.Ph);
                NotificationService.AddToast("Screenshot", "Captured!", $"{_pendingRegion.Pw} × {_pendingRegion.Ph} px saved & copied.");
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Screenshot", "Capture Failed", ex.Message);
            }
        }

        private async void BtnCapOcr_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ActionBar.Visibility = Visibility.Collapsed;
                Hide();
                await System.Threading.Tasks.Task.Delay(100);
                var bmpSrc = CaptureRegion(_pendingRegion.Px, _pendingRegion.Py, _pendingRegion.Pw, _pendingRegion.Ph);
                if (bmpSrc != null)
                {
                    string text = await OcrService.ExtractTextFromImageAsync(bmpSrc);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        ClipboardService.CopyToClipboard(text);
                        NotificationService.AddToast("Screenshot OCR", "Text Extracted & Copied", text.Length > 80 ? text[..80] + "…" : text);
                    }
                    else
                    {
                        NotificationService.AddToast("Screenshot OCR", "No Text Found", "Try capturing a clearer text region.");
                    }
                }
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Screenshot OCR", "OCR Failed", ex.Message);
            }
        }

        private async void BtnCapPin_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ActionBar.Visibility = Visibility.Collapsed;
                Hide();
                await System.Threading.Tasks.Task.Delay(100);
                var bmpSrc = CaptureRegion(_pendingRegion.Px, _pendingRegion.Py, _pendingRegion.Pw, _pendingRegion.Ph);
                if (bmpSrc != null)
                    ShowPinnedCapture(bmpSrc);
            }
            catch { }
        }

        private void BtnCapRecord_Click(object sender, RoutedEventArgs e)
        {
            ActionBar.Visibility = Visibility.Collapsed;
            Hide();
            try
            {
                int w = (_pendingRegion.Pw / 2) * 2;
                int h = (_pendingRegion.Ph / 2) * 2;
                if (w < 16 || h < 16) return;
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures");
                Directory.CreateDirectory(dir);
                string outFile = Path.Combine(dir, $"SmartDE_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
                var psi = new System.Diagnostics.ProcessStartInfo("ffmpeg",
                    $"-y -f gdigrab -framerate 30 -offset_x {_pendingRegion.Px} -offset_y {_pendingRegion.Py} -video_size {w}x{h} -i desktop -c:v libx264 -preset ultrafast -pix_fmt yuv420p \"{outFile}\"")
                {
                    RedirectStandardInput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                var proc = System.Diagnostics.Process.Start(psi);
                if (proc == null)
                {
                    NotificationService.AddToast("Screen Recorder", "ffmpeg not found", "Install ffmpeg on PATH to record video regions.");
                    return;
                }
                int stopGuard = 0;
                void StopRecorder(bool notify)
                {
                    if (System.Threading.Interlocked.Exchange(ref stopGuard, 1) != 0) return;
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        try
                        {
                            if (!proc.HasExited)
                            {
                                try { proc.StandardInput.WriteLine("q"); proc.StandardInput.Flush(); } catch { }
                                if (!proc.WaitForExit(3000))
                                {
                                    try { proc.Kill(entireProcessTree: true); } catch { }
                                }
                            }
                        }
                        catch
                        {
                            try { proc.Kill(entireProcessTree: true); } catch { }
                        }
                        finally
                        {
                            try { proc.Dispose(); } catch { }
                        }
                        if (notify)
                        {
                            Application.Current?.Dispatcher?.BeginInvoke(() =>
                                NotificationService.AddToast("Screen Recorder", "Recording Saved", Path.GetFileName(outFile)));
                        }
                    });
                }

                var stopWin = new Window
                {
                    Width = 170,
                    Height = 42,
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Background = System.Windows.Media.Brushes.Transparent,
                    Topmost = true,
                    ShowInTaskbar = false,
                    Left = 18,
                    Top = 90
                };
                var btn = new Button
                {
                    Content = "⏹ Stop Recording",
                    Background = ThemeEngine.DangerBrush,
                    Foreground = System.Windows.Media.Brushes.White,
                    FontWeight = FontWeights.Bold,
                    Padding = new Thickness(12, 6, 12, 6),
                    Cursor = Cursors.Hand
                };
                btn.Click += (_, _) =>
                {
                    StopRecorder(notify: true);
                    stopWin.Close();
                };
                stopWin.Closed += (_, _) => StopRecorder(notify: false);
                stopWin.Content = btn;
                stopWin.Show();
            }
            catch
            {
                NotificationService.AddToast("Screen Recorder", "ffmpeg not found", "Install ffmpeg on PATH to record video regions.");
            }
        }

        private static void ShowPinnedCapture(BitmapSource bmp)
        {
            var win = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = System.Windows.Media.Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            var border = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderBrush = ThemeEngine.AccentBrush,
                BorderThickness = new Thickness(1.5),
                Background = ThemeEngine.PanelBgBrush,
                Padding = new Thickness(4),
                Child = new System.Windows.Controls.Image { Source = bmp, MaxWidth = 720, MaxHeight = 520, Stretch = System.Windows.Media.Stretch.Uniform }
            };
            var menu = new ContextMenu();
            var miCopy = new MenuItem { Header = "Copy Image" };
            miCopy.Click += (_, _) => ClipboardService.CopyImageToClipboard(bmp);
            var miClose = new MenuItem { Header = "Close Pin" };
            miClose.Click += (_, _) => win.Close();
            menu.Items.Add(miCopy);
            menu.Items.Add(miClose);
            border.ContextMenu = menu;
            win.Content = border;
            win.MouseLeftButtonDown += (_, ev) => { if (ev.ButtonState == MouseButtonState.Pressed) try { win.DragMove(); } catch { } };
            win.MouseRightButtonUp += (_, _) => menu.IsOpen = true;
            win.KeyDown += (_, ev) => { if (ev.Key == Key.Escape) win.Close(); };
            win.Show();
        }

        private void DrawAnnotations(System.Drawing.Graphics g, int px, int py)
        {
            if (_strokes.Count == 0) return;
            var src = PresentationSource.FromVisual(this);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            foreach (var (line, isHi) in _strokes)
            {
                if (line.Points.Count < 2) continue;
                var pts = new System.Drawing.PointF[line.Points.Count];
                for (int i = 0; i < line.Points.Count; i++)
                    pts[i] = new System.Drawing.PointF(
                        (float)(_screenBounds.Left + line.Points[i].X * sx - px),
                        (float)(_screenBounds.Top + line.Points[i].Y * sy - py));
                using var pen = new System.Drawing.Pen(
                    isHi ? System.Drawing.Color.FromArgb(140, 255, 230, 0) : System.Drawing.Color.Red,
                    isHi ? (float)(16 * sx) : (float)(3 * sx))
                {
                    StartCap = System.Drawing.Drawing2D.LineCap.Round,
                    EndCap = System.Drawing.Drawing2D.LineCap.Round,
                    LineJoin = System.Drawing.Drawing2D.LineJoin.Round
                };
                g.DrawLines(pen, pts);
            }
        }

        private BitmapSource? CaptureRegion(int px, int py, int pw, int ph)
        {
            try
            {
                if (pw <= 0 || ph <= 0) return null;
                using var bmp = new System.Drawing.Bitmap(pw, ph);
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(px, py, 0, 0, new System.Drawing.Size(pw, ph));
                    DrawAnnotations(g, px, py);
                }
                IntPtr hBmp = bmp.GetHbitmap();
                try
                {
                    var bmpSrc = Imaging.CreateBitmapSourceFromHBitmap(hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bmpSrc.Freeze();
                    return bmpSrc;
                }
                finally { DeleteObject(hBmp); }
            }
            catch { return null; }
        }

        private void CaptureAndSave(int px, int py, int pw, int ph)
        {
            try
            {
                if (pw <= 0 || ph <= 0) return;
                using var bmp = new System.Drawing.Bitmap(pw, ph);
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(px, py, 0, 0, new System.Drawing.Size(pw, ph));
                    DrawAnnotations(g, px, py);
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
