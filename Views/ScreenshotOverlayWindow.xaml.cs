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
        private bool _recordMode = false;
        private System.Drawing.Rectangle _screenBounds;
        private (int Px, int Py, int Pw, int Ph) _pendingRegion;
        private enum AnnotTool { None, Pen, Highlight }
        private AnnotTool _annotTool = AnnotTool.None;
        private System.Windows.Shapes.Polyline? _activeStroke;
        private readonly System.Collections.Generic.List<(System.Windows.Shapes.Polyline Line, bool IsHighlight)> _strokes = new();
        private readonly System.Collections.Generic.List<Border> _handles = new();

        public ScreenshotOverlayWindow()
        {
            InitializeComponent();
            Closing += (_, e) =>
            {
                if (!App.IsShuttingDown)
                {
                    e.Cancel = true;
                    _dragging = false;
                    _activeStroke = null;
                    ActionBar.Visibility = Visibility.Collapsed;
                    Hide();
                }
            };
        }

        public void BeginCapture()
        {
            ApplyTheme();
            _screenBounds = System.Windows.Forms.SystemInformation.VirtualScreen;
            if (_screenBounds.Width <= 0 || _screenBounds.Height <= 0)
                _screenBounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                    ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);

            var src = PresentationSource.FromVisual(this)
                ?? (Application.Current?.MainWindow != null ? PresentationSource.FromVisual(Application.Current.MainWindow) : null);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            Left = _screenBounds.Left / sx;
            Top = _screenBounds.Top / sy;
            Width = _screenBounds.Width / sx;
            Height = _screenBounds.Height / sy;

            SelectionRect.Visibility = Visibility.Collapsed;
            RegionSizePill.Visibility = Visibility.Collapsed;
            ActionBar.Visibility = Visibility.Collapsed;
            HintPill.Visibility = Visibility.Collapsed;
            _recordMode = false;
            PopulateScreenOptions();
            ModePickerCard.Visibility = Visibility.Visible;
            Cursor = Cursors.Arrow;
            foreach (var hd in _handles) OverlayCanvas.Children.Remove(hd);
            _handles.Clear();
            ClearAnnotations();
            Show();
            var liveSrc = PresentationSource.FromVisual(this);
            if (liveSrc?.CompositionTarget != null)
            {
                double lx = liveSrc.CompositionTarget.TransformToDevice.M11;
                double ly = liveSrc.CompositionTarget.TransformToDevice.M22;
                if (Math.Abs(lx - sx) > 0.001 || Math.Abs(ly - sy) > 0.001)
                {
                    Left = _screenBounds.Left / lx;
                    Top = _screenBounds.Top / ly;
                    Width = _screenBounds.Width / lx;
                    Height = _screenBounds.Height / ly;
                }
            }
            ModePickerCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double cardW = ModePickerCard.DesiredSize.Width;
            double cardH = ModePickerCard.DesiredSize.Height;
            Canvas.SetLeft(ModePickerCard, Math.Max(16, (Width - cardW) / 2.0));
            Canvas.SetTop(ModePickerCard, Math.Max(16, (Height - cardH) / 2.0));
            Activate();
            Focus();
        }

        private sealed record ScreenOption(string Label, System.Drawing.Rectangle Bounds)
        {
            public override string ToString() => Label;
        }

        private void PopulateScreenOptions()
        {
            int prevIdx = CmbTargetScreen.SelectedIndex;
            CmbTargetScreen.Items.Clear();
            CmbTargetScreen.Items.Add(new ScreenOption(
                $"All Displays ({_screenBounds.Width} × {_screenBounds.Height})",
                _screenBounds));
            var screens = System.Windows.Forms.Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                var sc = screens[i];
                string primaryTag = sc.Primary ? " · Primary" : "";
                CmbTargetScreen.Items.Add(new ScreenOption(
                    $"Display {i + 1}{primaryTag} ({sc.Bounds.Width} × {sc.Bounds.Height})",
                    sc.Bounds));
            }
            CmbTargetScreen.SelectedIndex = prevIdx >= 0 && prevIdx < CmbTargetScreen.Items.Count ? prevIdx : 0;
        }

        private System.Drawing.Rectangle GetSelectedScreenBounds()
        {
            if (CmbTargetScreen.SelectedItem is ScreenOption opt && opt.Bounds.Width > 0 && opt.Bounds.Height > 0)
                return opt.Bounds;
            return _screenBounds;
        }

        private async void BtnModeScreenshot_Click(object sender, RoutedEventArgs e)
        {
            _recordMode = false;
            var target = GetSelectedScreenBounds();
            ModePickerCard.Visibility = Visibility.Collapsed;
            if (RbAreaFullScreen.IsChecked == true)
            {
                try
                {
                    ActionBar.Visibility = Visibility.Collapsed;
                    HintPill.Visibility = Visibility.Collapsed;
                    Hide();
                    await System.Threading.Tasks.Task.Delay(120);
                    if (CaptureAndSave(target.Left, target.Top, target.Width, target.Height))
                        NotificationService.AddToast("Screenshot", "Screen Saved", $"{target.Width} × {target.Height} px saved & copied.");
                    else
                        NotificationService.AddToast("Screenshot", "Capture Failed", "Could not save screenshot.");
                }
                catch (Exception ex)
                {
                    NotificationService.AddToast("Screenshot", "Capture Failed", ex.Message);
                }
                return;
            }
            TxtHint.Text = "Drag to capture region  •  Press F for Selected Screen Screenshot  •  Esc to Cancel";
            HintPill.Visibility = Visibility.Visible;
            Cursor = Cursors.Cross;
            Focus();
        }

        private async void BtnModeRecord_Click(object sender, RoutedEventArgs e)
        {
            _recordMode = true;
            var target = GetSelectedScreenBounds();
            ModePickerCard.Visibility = Visibility.Collapsed;
            if (RbAreaFullScreen.IsChecked == true)
            {
                try
                {
                    ActionBar.Visibility = Visibility.Collapsed;
                    HintPill.Visibility = Visibility.Collapsed;
                    Hide();
                    await System.Threading.Tasks.Task.Delay(120);
                    StartRecordingRegion(target.Left, target.Top, target.Width, target.Height);
                }
                catch (Exception ex)
                {
                    NotificationService.AddToast("Screen Recorder", "Record Failed", ex.Message);
                }
                return;
            }
            TxtHint.Text = "Drag to record region  •  Press F to Record Selected Screen  •  Esc to Cancel";
            HintPill.Visibility = Visibility.Visible;
            Cursor = Cursors.Cross;
            Focus();
        }

        private void BtnModeCancel_Click(object sender, RoutedEventArgs e)
        {
            _dragging = false;
            _activeStroke = null;
            ModePickerCard.Visibility = Visibility.Collapsed;
            Hide();
        }

        private async void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                _dragging = false;
                _activeStroke = null;
                ModePickerCard.Visibility = Visibility.Collapsed;
                Hide();
            }
            else if (e.Key == Key.F)
            {
                if (ModePickerCard.Visibility == Visibility.Visible) return;
                var target = GetSelectedScreenBounds();
                if (_recordMode)
                {
                    try
                    {
                        ActionBar.Visibility = Visibility.Collapsed;
                        HintPill.Visibility = Visibility.Collapsed;
                        Hide();
                        await System.Threading.Tasks.Task.Delay(120);
                        StartRecordingRegion(target.Left, target.Top, target.Width, target.Height);
                    }
                    catch (Exception ex)
                    {
                        NotificationService.AddToast("Screen Recorder", "Record Failed", ex.Message);
                    }
                    return;
                }
                try
                {
                    ActionBar.Visibility = Visibility.Collapsed;
                    Hide();
                    await System.Threading.Tasks.Task.Delay(120);
                    if (CaptureAndSave(target.Left, target.Top, target.Width, target.Height))
                        NotificationService.AddToast("Screenshot", "Screen Saved", $"{target.Width} × {target.Height} px saved & copied.");
                    else
                        NotificationService.AddToast("Screenshot", "Capture Failed", "Could not save full-screen screenshot.");
                }
                catch { }
            }
        }

        private void ClearAnnotations()
        {
            _annotTool = AnnotTool.None;
            _activeStroke = null;
            BtnCapPen.Background = System.Windows.Media.Brushes.Transparent;
            BtnCapHighlight.Background = System.Windows.Media.Brushes.Transparent;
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
            if (ModePickerCard.Visibility == Visibility.Visible) return;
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

            if (_recordMode)
            {
                ActionBar.Visibility = Visibility.Collapsed;
                HintPill.Visibility = Visibility.Collapsed;
                SelectionRect.Visibility = Visibility.Collapsed;
                RegionSizePill.Visibility = Visibility.Collapsed;
                Hide();
                StartRecordingRegion(_pendingRegion.Px, _pendingRegion.Py, _pendingRegion.Pw, _pendingRegion.Ph);
                return;
            }

            HintPill.Visibility = Visibility.Collapsed;
            foreach (var hd in _handles) OverlayCanvas.Children.Remove(hd);
            _handles.Clear();
            foreach (var hx in new[] { x, x + w / 2.0, x + w })
            {
                foreach (var hy in new[] { y, y + h })
                {
                    var handle = new Border
                    {
                        Width = 12,
                        Height = 12,
                        CornerRadius = new CornerRadius(3),
                        Background = System.Windows.Media.Brushes.White,
                        BorderBrush = ThemeEngine.AccentBrush,
                        BorderThickness = new Thickness(1),
                        IsHitTestVisible = false
                    };
                    Canvas.SetLeft(handle, hx - 6);
                    Canvas.SetTop(handle, hy - 6);
                    Panel.SetZIndex(handle, 97);
                    _handles.Add(handle);
                    OverlayCanvas.Children.Add(handle);
                }
            }

            ActionBar.Visibility = Visibility.Visible;
            TxtRegionSize.Text = $"{_pendingRegion.Pw} × {_pendingRegion.Ph} px";
            RegionSizePill.Visibility = Visibility.Visible;
            RegionSizePill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(RegionSizePill, Math.Clamp(x, 12, Math.Max(12, ActualWidth - RegionSizePill.DesiredSize.Width - 12)));
            Canvas.SetTop(RegionSizePill, Math.Max(12, y - RegionSizePill.DesiredSize.Height - 8));
            ActionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double barW = Math.Max(ActionBar.ActualWidth, ActionBar.DesiredSize.Width);
            if (barW < 100) barW = 460;
            double barH = Math.Max(ActionBar.ActualHeight, ActionBar.DesiredSize.Height);
            if (barH < 24) barH = 44;
            Canvas.SetLeft(ActionBar, Math.Clamp(x, 12, Math.Max(12, ActualWidth - barW - 12)));
            Canvas.SetTop(ActionBar, y + h + 8 < ActualHeight - barH - 8 ? y + h + 8 : Math.Max(12, y - barH - 6));
        }

        private void ApplyTheme()
        {
            var accent = ThemeEngine.AccentBrush.Color;
            SelectionRect.BorderBrush = ThemeEngine.AccentBrush;
            SelectionRect.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(42, accent.R, accent.G, accent.B));
            HintPill.Background = ThemeEngine.PanelBgBrush;
            HintPill.BorderBrush = ThemeEngine.BorderBrush;
            HintPill.BorderThickness = new Thickness(1);
            ActionBar.Background = ThemeEngine.PanelBgBrush;
            ActionBar.BorderBrush = ThemeEngine.BorderBrush;
            RegionSizePill.Background = ThemeEngine.PanelBgBrush;
            RegionSizePill.BorderBrush = ThemeEngine.BorderBrush;
            RegionSizePill.BorderThickness = new Thickness(1);
            TxtRegionSize.Foreground = ThemeEngine.AccentBrush;
            foreach (var button in new[] { BtnCapPen, BtnCapHighlight, BtnCapUndo, BtnCapCopy, BtnCapSave, BtnCapDelay, BtnCapOcr, BtnCapPin, BtnCapRecord, BtnCapCancel })
            {
                button.Background = ThemeEngine.SurfaceBrush;
                button.Foreground = ThemeEngine.TextBrush;
                button.BorderBrush = ThemeEngine.BorderBrush;
                button.BorderThickness = new Thickness(1);
            }
            BtnCapSave.Background = ThemeEngine.AccentBrush;
            BtnCapSave.Foreground = ThemeEngine.ContrastOnAccentBrush;
            if (HintPill.Child is TextBlock hintText)
                hintText.Foreground = ThemeEngine.TextBrush;
        }

        private void BtnCapCancel_Click(object sender, RoutedEventArgs e)
        {
            ActionBar.Visibility = Visibility.Collapsed;
            Hide();
        }

        private async void BtnCapCopy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ActionBar.Visibility = Visibility.Collapsed;
                Hide();
                await System.Threading.Tasks.Task.Delay(100);
                var bmpSrc = CaptureRegion(_pendingRegion.Px, _pendingRegion.Py, _pendingRegion.Pw, _pendingRegion.Ph);
                if (bmpSrc != null)
                {
                    ClipboardService.CopyImageToClipboard(bmpSrc);
                    NotificationService.AddToast("Screenshot", "Copied to Clipboard", $"{_pendingRegion.Pw} × {_pendingRegion.Ph} px");
                }
            }
            catch { }
        }

        private async void BtnCapSave_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ActionBar.Visibility = Visibility.Collapsed;
                Hide();
                await System.Threading.Tasks.Task.Delay(100);
                if (CaptureAndSave(_pendingRegion.Px, _pendingRegion.Py, _pendingRegion.Pw, _pendingRegion.Ph))
                    NotificationService.AddToast("Screenshot", "Saved & Copied", $"{_pendingRegion.Pw} × {_pendingRegion.Ph} px saved to Pictures\\Screenshots.");
                else
                    NotificationService.AddToast("Screenshot", "Save Failed", "Could not save screenshot file.");
            }
            catch { }
        }

        private async void BtnCapDelay_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ActionBar.Visibility = Visibility.Collapsed;
                Hide();
                NotificationService.AddToast("Screenshot", "Delayed Capture", "Capturing region in 3 seconds...");
                await System.Threading.Tasks.Task.Delay(3000);
                if (CaptureAndSave(_pendingRegion.Px, _pendingRegion.Py, _pendingRegion.Pw, _pendingRegion.Ph))
                    NotificationService.AddToast("Screenshot", "Captured!", $"{_pendingRegion.Pw} × {_pendingRegion.Ph} px saved & copied.");
                else
                    NotificationService.AddToast("Screenshot", "Capture Failed", "Could not save delayed screenshot.");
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
                        NotificationService.AddToast("Screenshot OCR", "Text extracted and copied", text.Length > 80 ? text[..80] + "…" : text);
                    }
                    else
                    {
                        NotificationService.AddToast("Screenshot OCR", "No text found", "Try capturing a clearer text region.");
                    }
                }
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Screenshot OCR", "OCR failed", ex.Message);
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

        private static string? ResolveFfmpegPath()
        {
            try
            {
                string bundled = Path.Combine(AppContext.BaseDirectory, "Tools", "ffmpeg", "ffmpeg.exe");
                if (File.Exists(bundled)) return bundled;

                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string wingetLink = Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "ffmpeg.exe");
                if (File.Exists(wingetLink)) return wingetLink;

                string wingetPkgs = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
                if (Directory.Exists(wingetPkgs))
                {
                    foreach (var pkgDir in Directory.EnumerateDirectories(wingetPkgs, "Gyan.FFmpeg*"))
                    {
                        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                        foreach (var hit in Directory.EnumerateFiles(pkgDir, "ffmpeg.exe", opts))
                            return hit;
                    }
                }

                foreach (var fixedPath in new[] { @"C:\ffmpeg\bin\ffmpeg.exe", @"C:\Program Files\ffmpeg\bin\ffmpeg.exe" })
                {
                    if (File.Exists(fixedPath)) return fixedPath;
                }

                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    try
                    {
                        string candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
                        if (File.Exists(candidate)) return candidate;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        private void BtnCapRecord_Click(object sender, RoutedEventArgs e)
        {
            ActionBar.Visibility = Visibility.Collapsed;
            Hide();
            StartRecordingRegion(_pendingRegion.Px, _pendingRegion.Py, _pendingRegion.Pw, _pendingRegion.Ph);
        }

        private void StartRecordingRegion(int rx, int ry, int rw, int rh)
        {
            try
            {
                int w = (rw / 2) * 2;
                int h = (rh / 2) * 2;
                if (w < 16 || h < 16) return;

                string? ffmpegExe = ResolveFfmpegPath();
                if (string.IsNullOrEmpty(ffmpegExe))
                {
                    NotificationService.AddToast("Screen Recorder", "FFmpeg not installed",
                        "Install FFmpeg via 'winget install Gyan.FFmpeg' (or rerun Smart DE setup with FFmpeg checked) and try again.");
                    return;
                }

                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures");
                Directory.CreateDirectory(dir);
                string outFile = GetUniqueCapturePath(dir, $"SmartDE_{DateTime.Now:yyyyMMdd_HHmmss}", ".mp4");
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = ffmpegExe,
                    RedirectStandardInput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add("-y");
                psi.ArgumentList.Add("-f");
                psi.ArgumentList.Add("gdigrab");
                psi.ArgumentList.Add("-framerate");
                psi.ArgumentList.Add("30");
                psi.ArgumentList.Add("-offset_x");
                psi.ArgumentList.Add(rx.ToString());
                psi.ArgumentList.Add("-offset_y");
                psi.ArgumentList.Add(ry.ToString());
                psi.ArgumentList.Add("-video_size");
                psi.ArgumentList.Add($"{w}x{h}");
                psi.ArgumentList.Add("-i");
                psi.ArgumentList.Add("desktop");
                psi.ArgumentList.Add("-c:v");
                psi.ArgumentList.Add("libx264");
                psi.ArgumentList.Add("-preset");
                psi.ArgumentList.Add("ultrafast");
                psi.ArgumentList.Add("-pix_fmt");
                psi.ArgumentList.Add("yuv420p");
                psi.ArgumentList.Add(outFile);
                var proc = System.Diagnostics.Process.Start(psi);
                if (proc == null)
                {
                    NotificationService.AddToast("Screen Recorder", "FFmpeg not found", "Install FFmpeg and add it to PATH to record a region.");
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
                                NotificationService.AddToast("Screen Recorder", "Recording saved", Path.GetFileName(outFile)));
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
                var stopRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                stopRow.Children.Add(new Border
                {
                    Width = 12,
                    Height = 12,
                    CornerRadius = new CornerRadius(2),
                    Background = System.Windows.Media.Brushes.White,
                    Margin = new Thickness(0, 0, 9, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                stopRow.Children.Add(new TextBlock
                {
                    Text = "Stop recording",
                    Foreground = System.Windows.Media.Brushes.White,
                    FontSize = 16.875,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var stopPill = new Border
                {
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB5, 0x2D, 0x36)),
                    CornerRadius = new CornerRadius(9),
                    Cursor = Cursors.Hand,
                    Child = stopRow
                };
                stopPill.MouseLeftButtonUp += (_, _) =>
                {
                    StopRecorder(notify: true);
                    stopWin.Close();
                };
                stopWin.Closed += (_, _) => StopRecorder(notify: false);
                stopWin.Content = stopPill;
                stopWin.Show();
            }
            catch
            {
                NotificationService.AddToast("Screen Recorder", "FFmpeg not found", "Install FFmpeg and add it to PATH to record a region.");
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
            var hdr = new Grid { Margin = new Thickness(6, 4, 6, 4) };
            var pinHdrRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var pinIcon = EmptyStateCard.MakeIcon("fm-pin.png", 12);
            pinIcon.Margin = new Thickness(0, 0, 5, 0);
            pinHdrRow.Children.Add(pinIcon);
            pinHdrRow.Children.Add(new TextBlock { Text = "Pinned screenshot", FontSize = 14.375, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
            hdr.Children.Add(pinHdrRow);
            var hdrActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var copyGlyph = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            var copyImg = EmptyStateCard.MakeIcon("fm-copy.png", 11);
            copyImg.Margin = new Thickness(0, 0, 4, 0);
            copyGlyph.Children.Add(copyImg);
            copyGlyph.Children.Add(new TextBlock { Text = "Copy", FontSize = 13.75, Foreground = ThemeEngine.AccentBrush, VerticalAlignment = VerticalAlignment.Center });
            copyGlyph.MouseLeftButtonUp += (_, _) => ClipboardService.CopyImageToClipboard(bmp);
            var closeGlyph = EmptyStateCard.MakeIcon("fm-close.png", 11);
            closeGlyph.VerticalAlignment = VerticalAlignment.Center;
            closeGlyph.Cursor = Cursors.Hand;
            closeGlyph.ToolTip = "Close";
            closeGlyph.MouseLeftButtonUp += (_, _) => win.Close();
            hdrActions.Children.Add(copyGlyph);
            hdrActions.Children.Add(closeGlyph);
            hdr.Children.Add(hdrActions);
            var pinStack = new StackPanel();
            pinStack.Children.Add(hdr);
            pinStack.Children.Add(new System.Windows.Controls.Image { Source = bmp, MaxWidth = 720, MaxHeight = 520, Stretch = System.Windows.Media.Stretch.Uniform });
            var border = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 12),
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Background = ThemeEngine.PanelBgBrush,
                Padding = new Thickness(6),
                Child = pinStack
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

        private bool CaptureAndSave(int px, int py, int pw, int ph)
        {
            try
            {
                if (pw <= 0 || ph <= 0) return false;
                using var bmp = new System.Drawing.Bitmap(pw, ph);
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(px, py, 0, 0, new System.Drawing.Size(pw, ph));
                    DrawAnnotations(g, px, py);
                }

                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
                Directory.CreateDirectory(dir);
                string file = GetUniqueCapturePath(dir, $"Grouvya_{DateTime.Now:yyyyMMdd_HHmmss}", ".png");
                bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);

                IntPtr hBmp = bmp.GetHbitmap();
                try
                {
                    var bmpSrc = Imaging.CreateBitmapSourceFromHBitmap(
                        hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bmpSrc.Freeze();
                    try { Clipboard.SetImage(bmpSrc); } catch { }
                }
                finally
                {
                    DeleteObject(hBmp);
                }
                return true;
            }
            catch { return false; }
        }

        private static string GetUniqueCapturePath(string directory, string stem, string extension)
        {
            string candidate = Path.Combine(directory, stem + extension);
            for (int index = 2; File.Exists(candidate) || Directory.Exists(candidate); index++)
                candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
            return candidate;
        }

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
    }
}
