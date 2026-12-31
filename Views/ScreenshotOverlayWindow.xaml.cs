using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using GrouvyaDesktop.Services;
using Rectangle = System.Drawing.Rectangle;

namespace GrouvyaDesktop.Views
{
    public partial class ScreenshotOverlayWindow : Window
    {
        private Point _start;
        private bool _dragging = false;
        private bool _recordMode = false;
        private Rectangle _screenBounds;
        private Rectangle _pendingRegion;
        private string? _lastCaptureError;
        private int _captureGeneration;
        private enum AnnotTool { None, Pen, Highlight }
        private AnnotTool _annotTool = AnnotTool.None;
        private System.Windows.Shapes.Polyline? _activeStroke;
        private readonly List<(System.Windows.Shapes.Polyline Line, bool IsHighlight)> _strokes = new();
        private readonly List<Border> _handles = new();
        private static Recorder? _recorder;

        private sealed record Stroke(System.Drawing.PointF[] Points, bool IsHighlight, float Width);

        public ScreenshotOverlayWindow()
        {
            InitializeComponent();
            Closing += (_, e) =>
            {
                if (!App.IsShuttingDown)
                {
                    e.Cancel = true;
                    Dismiss();
                }
            };
            LostMouseCapture += (_, e) =>
            {
                if (!ReferenceEquals(e.OriginalSource, this)) return;
                _activeStroke = null;
                if (_dragging)
                {
                    _dragging = false;
                    SelectionRect.Visibility = Visibility.Collapsed;
                }
            };
        }

        public void BeginCapture()
        {
            _captureGeneration++;
            ApplyTheme();
            _screenBounds = System.Windows.Forms.SystemInformation.VirtualScreen;
            if (_screenBounds.Width <= 0 || _screenBounds.Height <= 0)
                _screenBounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                    ?? new Rectangle(0, 0, 1920, 1080);

            EndDrag();
            ScreenCaptureHelper.CoverPixels(this, _screenBounds);

            SelectionRect.Visibility = Visibility.Collapsed;
            RegionSizePill.Visibility = Visibility.Collapsed;
            ActionBar.Visibility = Visibility.Collapsed;
            HintPill.Visibility = Visibility.Collapsed;
            _recordMode = false;
            RbAreaRegion.IsChecked = true;
            PopulateScreenOptions();
            ModePickerCard.Visibility = Visibility.Visible;
            Cursor = Cursors.Arrow;
            foreach (var hd in _handles) OverlayCanvas.Children.Remove(hd);
            _handles.Clear();
            ClearAnnotations();
            Show();
            ScreenCaptureHelper.CoverPixels(this, _screenBounds);
            UpdateLayout();

            // Use the monitor under the cursor; the middle of the whole desktop can fall between monitors.
            var area = MonitorArea(System.Windows.Forms.Cursor.Position);
            ModePickerCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double cardW = ModePickerCard.DesiredSize.Width;
            double cardH = ModePickerCard.DesiredSize.Height;
            Canvas.SetLeft(ModePickerCard, Math.Max(area.Left + 16, area.Left + (area.Width - cardW) / 2.0));
            Canvas.SetTop(ModePickerCard, Math.Max(area.Top + 16, area.Top + (area.Height - cardH) / 2.0));
            Canvas.SetLeft(HintPill, area.Left + 18);
            Canvas.SetTop(HintPill, area.Top + 18);
            Activate();
            Focus();
        }

        private Rect MonitorArea(System.Drawing.Point px)
        {
            var (sx, sy) = ScreenCaptureHelper.Scale(this);
            return ScreenCaptureHelper.ToDip(System.Windows.Forms.Screen.FromPoint(px).Bounds, _screenBounds, sx, sy);
        }

        private void EndDrag()
        {
            _dragging = false;
            _activeStroke = null;
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        public void CancelCapture() => Dismiss();

        private void Dismiss()
        {
            EndDrag();
            ActionBar.Visibility = Visibility.Collapsed;
            HintPill.Visibility = Visibility.Collapsed;
            ModePickerCard.Visibility = Visibility.Collapsed;
            Hide();
        }

        private sealed record ScreenOption(string Label, Rectangle Bounds)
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

        private Rectangle GetSelectedScreenBounds()
        {
            if (CmbTargetScreen.SelectedItem is ScreenOption opt && opt.Bounds.Width > 0 && opt.Bounds.Height > 0)
                return opt.Bounds;
            return _screenBounds;
        }

        private async Task CaptureSelectedScreenAsync()
        {
            var target = GetSelectedScreenBounds();
            bool record = _recordMode;
            var strokes = SnapshotStrokes();
            int generation = _captureGeneration;
            Dismiss();
            await ScreenCaptureHelper.WaitForOverlayHiddenAsync();
            if (generation != _captureGeneration || IsVisible) return;
            if (record) StartRecordingRegion(target);
            else SaveAndReport(target, strokes, "Screen Saved");
        }

        private async void BtnModeScreenshot_Click(object sender, RoutedEventArgs e)
        {
            _recordMode = false;
            ModePickerCard.Visibility = Visibility.Collapsed;
            if (RbAreaFullScreen.IsChecked == true)
            {
                await CaptureSelectedScreenAsync();
                return;
            }
            TxtHint.Text = "Drag to capture region  •  Press F for Selected Screen Screenshot  •  Esc to Cancel";
            HintPill.Visibility = Visibility.Visible;
            Cursor = Cursors.Cross;
            Focus();
        }

        private async void BtnModeRecord_Click(object sender, RoutedEventArgs e)
        {
            if (RejectSecondRecording()) return;
            _recordMode = true;
            ModePickerCard.Visibility = Visibility.Collapsed;
            if (RbAreaFullScreen.IsChecked == true)
            {
                await CaptureSelectedScreenAsync();
                return;
            }
            TxtHint.Text = "Drag to record region  •  Press F to Record Selected Screen  •  Esc to Cancel";
            HintPill.Visibility = Visibility.Visible;
            Cursor = Cursors.Cross;
            Focus();
        }

        private void BtnModeCancel_Click(object sender, RoutedEventArgs e) => Dismiss();

        private async void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (CmbTargetScreen.IsDropDownOpen) return;
                e.Handled = true;
                Dismiss();
            }
            else if (e.Key == Key.F && !e.IsRepeat)
            {
                if (ModePickerCard.Visibility == Visibility.Visible || ActionBar.Visibility == Visibility.Visible) return;
                e.Handled = true;
                await CaptureSelectedScreenAsync();
            }
            else if (ActionBar.Visibility == Visibility.Visible && !e.IsRepeat)
            {
                bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
                if (ctrl && e.Key == Key.Z) { e.Handled = true; BtnCapUndo_Click(this, e); }
                else if (ctrl && e.Key == Key.C) { e.Handled = true; BtnCapCopy_Click(this, e); }
                else if ((ctrl && e.Key == Key.S) || e.Key == Key.Enter) { e.Handled = true; BtnCapSave_Click(this, e); }
            }
        }

        private void ClearAnnotations()
        {
            _annotTool = AnnotTool.None;
            _activeStroke = null;
            BtnCapPen.Background = ThemeEngine.SurfaceBrush;
            BtnCapHighlight.Background = ThemeEngine.SurfaceBrush;
            foreach (var (line, _) in _strokes) OverlayCanvas.Children.Remove(line);
            _strokes.Clear();
        }

        private void SelectTool(AnnotTool tool)
        {
            _annotTool = _annotTool == tool ? AnnotTool.None : tool;
            BtnCapPen.Background = _annotTool == AnnotTool.Pen ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
            BtnCapHighlight.Background = _annotTool == AnnotTool.Highlight ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
        }

        private void BtnCapPen_Click(object sender, RoutedEventArgs e) => SelectTool(AnnotTool.Pen);
        private void BtnCapHighlight_Click(object sender, RoutedEventArgs e) => SelectTool(AnnotTool.Highlight);

        private void BtnCapUndo_Click(object sender, RoutedEventArgs e)
        {
            if (_strokes.Count == 0) return;
            var last = _strokes[^1];
            if (ReferenceEquals(last.Line, _activeStroke)) EndDrag();
            OverlayCanvas.Children.Remove(last.Line);
            _strokes.RemoveAt(_strokes.Count - 1);
        }

        private Rect SelectionDip => new(Canvas.GetLeft(SelectionRect), Canvas.GetTop(SelectionRect), SelectionRect.Width, SelectionRect.Height);

        private Rectangle RegionFromDip(Rect sel)
        {
            try
            {
                var topLeft = OverlayCanvas.PointToScreen(new Point(sel.Left, sel.Top));
                var bottomRight = OverlayCanvas.PointToScreen(new Point(sel.Right, sel.Bottom));
                return ScreenCaptureHelper.FromScreenPoints(topLeft, bottomRight, _screenBounds);
            }
            catch
            {
                var (sx, sy) = ScreenCaptureHelper.Scale(this);
                return ScreenCaptureHelper.ToPixels(sel, _screenBounds, sx, sy);
            }
        }

        private Point ClampToSelection(Point p)
        {
            var r = SelectionDip;
            return new Point(Math.Clamp(p.X, r.Left, r.Right), Math.Clamp(p.Y, r.Top, r.Bottom));
        }

        private void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (ModePickerCard.Visibility == Visibility.Visible) return;
            if (ActionBar.Visibility == Visibility.Visible)
            {
                if (_annotTool == AnnotTool.None || ActionBar.IsMouseOver) return;
                var pt = e.GetPosition(OverlayCanvas);
                if (!SelectionDip.Contains(pt)) return;
                bool isHi = _annotTool == AnnotTool.Highlight;
                _activeStroke = new System.Windows.Shapes.Polyline
                {
                    Stroke = isHi ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(140, 255, 230, 0)) : System.Windows.Media.Brushes.Red,
                    StrokeThickness = isHi ? 16 : 3,
                    StrokeLineJoin = System.Windows.Media.PenLineJoin.Round,
                    StrokeStartLineCap = System.Windows.Media.PenLineCap.Round,
                    StrokeEndLineCap = System.Windows.Media.PenLineCap.Round,
                    IsHitTestVisible = false,
                    Clip = new System.Windows.Media.RectangleGeometry(SelectionDip)
                };
                _activeStroke.Points.Add(pt);
                _strokes.Add((_activeStroke, isHi));
                OverlayCanvas.Children.Add(_activeStroke);
                CaptureMouse();
                return;
            }
            _start = e.GetPosition(OverlayCanvas);
            _dragging = true;
            Canvas.SetLeft(SelectionRect, _start.X);
            Canvas.SetTop(SelectionRect, _start.Y);
            SelectionRect.Width = 0;
            SelectionRect.Height = 0;
            SelectionRect.Visibility = Visibility.Visible;
            CaptureMouse();
        }

        private void UpdateSelection(Point cur)
        {
            cur = new Point(Math.Clamp(cur.X, 0, Math.Max(0, ActualWidth)), Math.Clamp(cur.Y, 0, Math.Max(0, ActualHeight)));
            Canvas.SetLeft(SelectionRect, Math.Min(_start.X, cur.X));
            Canvas.SetTop(SelectionRect, Math.Min(_start.Y, cur.Y));
            SelectionRect.Width = Math.Abs(cur.X - _start.X);
            SelectionRect.Height = Math.Abs(cur.Y - _start.Y);
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (_activeStroke != null)
            {
                _activeStroke.Points.Add(ClampToSelection(e.GetPosition(OverlayCanvas)));
                return;
            }
            if (_dragging) UpdateSelection(e.GetPosition(OverlayCanvas));
        }

        private async void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_activeStroke != null)
            {
                if (_activeStroke.Points.Count < 2) BtnCapUndo_Click(this, e);
                EndDrag();
                return;
            }
            if (!_dragging) return;
            UpdateSelection(e.GetPosition(OverlayCanvas));
            EndDrag();

            var sel = SelectionDip;
            double x = sel.X, y = sel.Y, w = sel.Width, h = sel.Height;
            if (w < 8 || h < 8)
            {
                // A stray click keeps the overlay open so the user can drag again.
                SelectionRect.Visibility = Visibility.Collapsed;
                return;
            }

            _pendingRegion = RegionFromDip(sel);
            if (_pendingRegion.Width <= 0 || _pendingRegion.Height <= 0)
            {
                Dismiss();
                return;
            }

            if (_recordMode)
            {
                var region = _pendingRegion;
                int generation = _captureGeneration;
                Dismiss();
                await ScreenCaptureHelper.WaitForOverlayHiddenAsync();
                if (generation != _captureGeneration || IsVisible) return;
                StartRecordingRegion(region);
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

            var area = MonitorArea(new System.Drawing.Point(_pendingRegion.Left + _pendingRegion.Width / 2, _pendingRegion.Top + _pendingRegion.Height / 2));
            ActionBar.Visibility = Visibility.Visible;
            TxtRegionSize.Text = $"{_pendingRegion.Width} × {_pendingRegion.Height} px";
            RegionSizePill.Visibility = Visibility.Visible;
            RegionSizePill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var pill = RegionSizePill.DesiredSize;
            ActionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var bar = ActionBar.DesiredSize;
            if (bar.Width < 100) bar = new Size(Math.Max(ActionBar.ActualWidth, 460), Math.Max(ActionBar.ActualHeight, 44));

            double pillX = Math.Clamp(x, area.Left + 12, Math.Max(area.Left + 12, area.Right - pill.Width - 12));
            double pillY = y - pill.Height - 8;
            if (pillY < area.Top + 8) pillY = Math.Max(y, area.Top) + 10;
            var barPos = ScreenCaptureHelper.PlaceToolbar(sel, bar, area);
            // When the toolbar has to go above the selection, move the size label inside it.
            if (new Rect(barPos, bar).IntersectsWith(new Rect(pillX, pillY, pill.Width, pill.Height)))
                pillY = Math.Max(y, area.Top) + 10;
            Canvas.SetLeft(RegionSizePill, pillX);
            Canvas.SetTop(RegionSizePill, pillY);
            Canvas.SetLeft(ActionBar, barPos.X);
            Canvas.SetTop(ActionBar, barPos.Y);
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

        private void BtnCapCancel_Click(object sender, RoutedEventArgs e) => Dismiss();

        private async Task<(Rectangle Region, List<Stroke> Strokes)?> TakeSelectionAsync()
        {
            // Snapshot now, because a new capture may start before this one finishes.
            int generation = _captureGeneration;
            var taken = (_pendingRegion, SnapshotStrokes());
            Dismiss();
            await ScreenCaptureHelper.WaitForOverlayHiddenAsync();
            if (generation != _captureGeneration || IsVisible) return null;
            return taken;
        }

        private void ReportFailure() =>
            NotificationService.AddToast("Screenshot", "Capture Failed", _lastCaptureError ?? "Could not capture the screen.");

        private static void CopyWithReport(BitmapSource bmp, string detail)
        {
            if (ClipboardService.CopyImageToClipboard(bmp)) NotificationService.AddToast("Screenshot", "Copied to Clipboard", detail);
            else NotificationService.AddToast("Screenshot", "Copy Failed", "Another app is using the clipboard. Try again.");
        }

        private async void BtnCapCopy_Click(object sender, RoutedEventArgs e)
        {
            if (await TakeSelectionAsync() is not { } taken) return;
            var (r, strokes) = taken;
            var bmp = CaptureRegion(r, strokes);
            if (bmp != null) CopyWithReport(bmp, $"{r.Width} × {r.Height} px");
            else ReportFailure();
        }

        private async void BtnCapSave_Click(object sender, RoutedEventArgs e)
        {
            if (await TakeSelectionAsync() is not { } taken) return;
            SaveAndReport(taken.Region, taken.Strokes, "Screenshot Saved");
        }

        private async void BtnCapDelay_Click(object sender, RoutedEventArgs e)
        {
            var r = _pendingRegion;
            var strokes = SnapshotStrokes();
            int generation = _captureGeneration;
            Dismiss();
            NotificationService.AddToast("Screenshot", "Delayed Capture", "Capturing region in 3 seconds...");
            await Task.Delay(3000);
            if (App.IsShuttingDown) return;
            // A new capture started during the wait; do not overwrite it or save the old region.
            if (generation != _captureGeneration || IsVisible) return;
            if (System.Windows.Application.Current?.Windows.OfType<ColorPickerOverlayWindow>().Any(w => w.IsVisible) == true)
            {
                NotificationService.AddToast("Screenshot", "Delayed Capture Cancelled", "Close the color picker, then capture again.");
                return;
            }
            SaveAndReport(r, strokes, "Captured!");
        }

        private async void BtnCapOcr_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (await TakeSelectionAsync() is not { } taken) return;
                var r = taken.Region;
                var bmpSrc = CaptureRegion(r, new List<Stroke>());
                if (bmpSrc == null) { ReportFailure(); return; }
                string text = await OcrService.ExtractTextFromImageAsync(bmpSrc);
                if (string.IsNullOrWhiteSpace(text))
                    NotificationService.AddToast("Screenshot OCR", "No text found", "Try capturing a clearer text region.");
                else if (ClipboardService.CopyToClipboard(text))
                    NotificationService.AddToast("Screenshot OCR", "Text extracted and copied", ClipboardService.Preview(text, 80));
                else
                    NotificationService.AddToast("Screenshot OCR", "Copy failed", "Another app is using the clipboard. Try again.");
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Screenshot OCR", "OCR failed", ex.Message);
            }
        }

        private async void BtnCapPin_Click(object sender, RoutedEventArgs e)
        {
            if (await TakeSelectionAsync() is not { } taken) return;
            var bmpSrc = CaptureRegion(taken.Region, taken.Strokes);
            if (bmpSrc == null) { ReportFailure(); return; }
            try { ShowPinnedCapture(bmpSrc); }
            catch (Exception ex) { NotificationService.AddToast("Screenshot", "Pin Failed", ex.Message); }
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
                    foreach (var pkgDir in Directory.EnumerateDirectories(wingetPkgs, "*FFmpeg*"))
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
            }
            catch { }

            // Read the saved PATH too, so an FFmpeg installed after Smart DE started is found.
            string pathEnv = string.Join(Path.PathSeparator,
                Environment.GetEnvironmentVariable("PATH") ?? "",
                Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? "",
                Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine) ?? "");
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string clean = Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"'));
                    if (!Path.IsPathFullyQualified(clean)) continue;
                    string candidate = Path.Combine(clean, "ffmpeg.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
            return null;
        }

        private async void BtnCapRecord_Click(object sender, RoutedEventArgs e)
        {
            if (await TakeSelectionAsync() is not { } taken) return;
            StartRecordingRegion(taken.Region);
        }

        private bool RejectSecondRecording()
        {
            if (_recorder == null) return false;
            Dismiss();
            NotificationService.AddToast("Screen Recorder", "Already recording", "Stop the current recording before starting another.");
            return true;
        }

        internal static List<string> BuildFfmpegArgs(Rectangle r, string outFile)
        {
            static string N(int v) => v.ToString(CultureInfo.InvariantCulture);
            return new List<string>
            {
                "-y", "-hide_banner", "-loglevel", "error", "-nostats",
                "-f", "gdigrab", "-framerate", "30",
                "-offset_x", N(r.Left), "-offset_y", N(r.Top),
                "-video_size", $"{N(r.Width / 2 * 2)}x{N(r.Height / 2 * 2)}",
                "-i", "desktop",
                "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
                // Fragmented MP4 stays playable even if recording is cut off abruptly.
                "-g", "60", "-movflags", "+frag_keyframe+empty_moov+default_base_moof",
                outFile
            };
        }

        private sealed class Recorder
        {
            public required System.Diagnostics.Process Process;
            public required string File;
            public required Window StopWindow;
            public string LastError = "";
            public Task? Stopping;
        }

        /// <summary>Finishes an active recording so the file is complete before Smart DE exits.</summary>
        public static void StopActiveRecording()
        {
            if (_recorder is { } rec) StopRecorder(rec, notify: false).Wait(TimeSpan.FromSeconds(6));
        }

        private static Task StopRecorder(Recorder rec, bool notify)
        {
            if (rec.Stopping != null) return rec.Stopping;
            if (ReferenceEquals(_recorder, rec)) _recorder = null;
            bool diedEarly = false;
            try { diedEarly = rec.Process.HasExited; } catch { }
            var dispatcher = rec.StopWindow.Dispatcher;
            rec.Stopping = Task.Run(() =>
            {
                bool clean = false;
                try
                {
                    if (!rec.Process.HasExited)
                    {
                        try { rec.Process.StandardInput.WriteLine("q"); rec.Process.StandardInput.Flush(); } catch { }
                        if (!rec.Process.WaitForExit(5000))
                        {
                            try { rec.Process.Kill(entireProcessTree: true); } catch { }
                            rec.Process.WaitForExit(1000);
                        }
                    }
                    rec.Process.WaitForExit();
                    clean = rec.Process.ExitCode == 0;
                }
                catch
                {
                    try { rec.Process.Kill(entireProcessTree: true); } catch { }
                }
                finally
                {
                    try { rec.Process.Dispose(); } catch { }
                }

                long size = 0;
                try { if (File.Exists(rec.File)) size = new FileInfo(rec.File).Length; } catch { }
                if (size == 0) try { File.Delete(rec.File); } catch { }
                if (!clean) AppLog.Write($"Screen recorder ended abnormally: {rec.LastError}");
                if (!notify) return;

                string name = Path.GetFileName(rec.File);
                string why = string.IsNullOrWhiteSpace(rec.LastError) ? "FFmpeg stopped unexpectedly." : rec.LastError;
                dispatcher.BeginInvoke(() =>
                {
                    if (size == 0) NotificationService.AddToast("Screen Recorder", "Recording failed", why);
                    else if (diedEarly || !clean) NotificationService.AddToast("Screen Recorder", "Recording stopped early", $"{why} Partial file: {name}");
                    else NotificationService.AddToast("Screen Recorder", "Recording saved", $"Videos\\Captures\\{name}");
                });
            });
            try { rec.StopWindow.Close(); } catch { }
            return rec.Stopping;
        }

        private void StartRecordingRegion(Rectangle region)
        {
            System.Diagnostics.Process? proc = null;
            try
            {
                if (RejectSecondRecording()) return;
                if (region.Width < 16 || region.Height < 16)
                {
                    NotificationService.AddToast("Screen Recorder", "Region too small", "Select an area of at least 16 × 16 px.");
                    return;
                }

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
                ScreenCaptureHelper.ExcludeShellTintsFromCapture();
                ScreenCaptureHelper.Flush();
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = ffmpegExe,
                    RedirectStandardInput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                foreach (var arg in BuildFfmpegArgs(region, outFile)) psi.ArgumentList.Add(arg);
                proc = System.Diagnostics.Process.Start(psi);
                if (proc == null)
                {
                    NotificationService.AddToast("Screen Recorder", "FFmpeg not found", "Install FFmpeg and add it to PATH to record a region.");
                    return;
                }

                var stopWin = new Window
                {
                    Width = 170,
                    Height = 42,
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    AllowsTransparency = true,
                    Background = System.Windows.Media.Brushes.Transparent,
                    Topmost = true,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Left = 18,
                    Top = Math.Max(90, Win32ShellService.EffectiveTopBarHeightDip + 12)
                };
                var rec = new Recorder { Process = proc, File = outFile, StopWindow = stopWin };
                proc.ErrorDataReceived += (_, ev) => { if (!string.IsNullOrWhiteSpace(ev.Data)) rec.LastError = ev.Data.Trim(); };
                proc.BeginErrorReadLine();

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
                stopPill.MouseLeftButtonUp += (_, _) => _ = StopRecorder(rec, notify: true);
                stopWin.Closed += (_, _) => _ = StopRecorder(rec, notify: !App.IsShuttingDown);
                stopWin.Content = stopPill;
                ScreenCaptureHelper.ExcludeFromCapture(stopWin);
                _recorder = rec;
                stopWin.Show();
                PlaceStopWindow(stopWin, region);

                _ = proc.WaitForExitAsync().ContinueWith(_ => stopWin.Dispatcher.BeginInvoke(() =>
                {
                    if (rec.Stopping == null) _ = StopRecorder(rec, notify: true);
                }), TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                if (_recorder != null && ReferenceEquals(_recorder.Process, proc)) _ = StopRecorder(_recorder, notify: false);
                else if (proc != null) { try { proc.Kill(true); proc.Dispose(); } catch { } }
                AppLog.Write($"Screen recorder could not start: {ex}");
                NotificationService.AddToast("Screen Recorder", "Record Failed", ex.Message);
            }
        }

        private static void PlaceStopWindow(Window stopWin, Rectangle region)
        {
            try
            {
                var monitor = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(
                    region.Left + Math.Max(0, region.Width / 2),
                    region.Top + Math.Max(0, region.Height / 2)));
                var work = monitor.WorkingArea;
                IntPtr hwnd = new WindowInteropHelper(stopWin).EnsureHandle();
                int width = Math.Max(1, (int)Math.Round(stopWin.ActualWidth > 1 ? stopWin.ActualWidth : stopWin.Width));
                int height = Math.Max(1, (int)Math.Round(stopWin.ActualHeight > 1 ? stopWin.ActualHeight : stopWin.Height));
                double scale = MonitorPlacement.GetScale(monitor.Bounds);
                width = Math.Max(1, (int)Math.Round(width * scale));
                height = Math.Max(1, (int)Math.Round(height * scale));
                SetWindowPos(hwnd, new IntPtr(-1), work.Left + 18, work.Top + 12, width, height, 0x0010);
            }
            catch { }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        private static void ShowPinnedCapture(BitmapSource bmp)
        {
            var win = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = System.Windows.Media.Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            var hdr = new DockPanel { Margin = new Thickness(6, 4, 6, 4), LastChildFill = true };
            var pinHdrRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
            var pinIcon = EmptyStateCard.MakeIcon("fm-pin.png", 12);
            pinIcon.Margin = new Thickness(0, 0, 5, 0);
            pinHdrRow.Children.Add(pinIcon);
            pinHdrRow.Children.Add(new TextBlock { Text = "Pinned screenshot", FontSize = 14.375, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center });
            var hdrActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var copyGlyph = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, Background = System.Windows.Media.Brushes.Transparent };
            var copyImg = EmptyStateCard.MakeIcon("fm-copy.png", 11);
            copyImg.Margin = new Thickness(0, 0, 4, 0);
            copyGlyph.Children.Add(copyImg);
            copyGlyph.Children.Add(new TextBlock { Text = "Copy", FontSize = 13.75, Foreground = ThemeEngine.AccentBrush, VerticalAlignment = VerticalAlignment.Center });
            void Copy() => CopyWithReport(bmp, $"{bmp.PixelWidth} × {bmp.PixelHeight} px");
            // Dragging the window would swallow the click, so these handle the press themselves.
            copyGlyph.MouseLeftButtonDown += (_, ev) => ev.Handled = true;
            copyGlyph.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; Copy(); };
            var closeGlyph = new Border
            {
                Background = System.Windows.Media.Brushes.Transparent,
                Padding = new Thickness(4),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = "Close",
                Child = EmptyStateCard.MakeIcon("fm-close.png", 11)
            };
            closeGlyph.MouseLeftButtonDown += (_, ev) => ev.Handled = true;
            closeGlyph.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; win.Close(); };
            hdrActions.Children.Add(copyGlyph);
            hdrActions.Children.Add(closeGlyph);
            DockPanel.SetDock(hdrActions, Dock.Right);
            hdr.Children.Add(hdrActions);
            hdr.Children.Add(pinHdrRow);
            var pinStack = new StackPanel();
            pinStack.Children.Add(hdr);
            var pinImage = new System.Windows.Controls.Image
            {
                Source = bmp,
                MaxWidth = Math.Min(720, bmp.PixelWidth),
                MaxHeight = Math.Min(520, bmp.PixelHeight),
                Stretch = System.Windows.Media.Stretch.Uniform
            };
            pinStack.Children.Add(pinImage);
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
            miCopy.Click += (_, _) => Copy();
            var miClose = new MenuItem { Header = "Close Pin" };
            miClose.Click += (_, _) => win.Close();
            menu.Items.Add(miCopy);
            menu.Items.Add(miClose);
            border.ContextMenu = menu;
            win.Content = border;
            win.MouseLeftButtonDown += (_, ev) => { if (ev.ButtonState == MouseButtonState.Pressed) try { win.DragMove(); } catch { } };
            win.KeyDown += (_, ev) =>
            {
                if (ev.Key == Key.Escape) win.Close();
                else if (ev.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) Copy();
            };
            win.Show();
            var (sx, sy) = ScreenCaptureHelper.Scale(win);
            pinImage.MaxWidth = Math.Min(720, bmp.PixelWidth / Math.Max(0.5, sx));
            pinImage.MaxHeight = Math.Min(520, bmp.PixelHeight / Math.Max(0.5, sy));
        }

        private List<Stroke> SnapshotStrokes()
        {
            var (sx, _) = ScreenCaptureHelper.Scale(this);
            return _strokes.Where(s => s.Line.Points.Count >= 2).Select(s => new Stroke(
                s.Line.Points.Select(p =>
                {
                    try
                    {
                        var screen = OverlayCanvas.PointToScreen(p);
                        return new System.Drawing.PointF((float)screen.X, (float)screen.Y);
                    }
                    catch
                    {
                        return new System.Drawing.PointF(
                            (float)(_screenBounds.Left + p.X * sx), (float)(_screenBounds.Top + p.Y * sx));
                    }
                }).ToArray(),
                s.IsHighlight, (float)((s.IsHighlight ? 16 : 3) * sx))).ToList();
        }

        private static void DrawAnnotations(System.Drawing.Graphics g, Rectangle r, List<Stroke> strokes)
        {
            if (strokes.Count == 0) return;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TranslateTransform(-r.Left, -r.Top);
            foreach (var s in strokes)
            {
                using var pen = new System.Drawing.Pen(
                    s.IsHighlight ? System.Drawing.Color.FromArgb(140, 255, 230, 0) : System.Drawing.Color.Red, s.Width)
                {
                    StartCap = System.Drawing.Drawing2D.LineCap.Round,
                    EndCap = System.Drawing.Drawing2D.LineCap.Round,
                    LineJoin = System.Drawing.Drawing2D.LineJoin.Round
                };
                g.DrawLines(pen, s.Points);
            }
        }

        private static System.Drawing.Bitmap Grab(Rectangle r, List<Stroke> strokes)
        {
            if (r.Width <= 0 || r.Height <= 0) throw new InvalidOperationException("The selected area is empty.");
            if (System.Windows.Application.Current?.Windows.OfType<ScreenshotOverlayWindow>().Any(w => w.IsVisible) == true)
                throw new InvalidOperationException("The screenshot overlay is still visible.");
            var bmp = new System.Drawing.Bitmap(r.Width, r.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                using var g = System.Drawing.Graphics.FromImage(bmp);
                ToastBannerWindow.HideFromCapture();
                ScreenCaptureHelper.ExcludeShellTintsFromCapture();
                ScreenCaptureHelper.Flush();
                g.CopyFromScreen(r.Left, r.Top, 0, 0, r.Size);
                DrawAnnotations(g, r, strokes);
                return bmp;
            }
            catch { bmp.Dispose(); throw; }
        }

        private static BitmapSource ToBitmapSource(System.Drawing.Bitmap bmp)
        {
            IntPtr hBmp = bmp.GetHbitmap();
            try
            {
                var bmpSrc = Imaging.CreateBitmapSourceFromHBitmap(hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bmpSrc.Freeze();
                return bmpSrc;
            }
            finally { DeleteObject(hBmp); }
        }

        private void NoteFailure(Exception ex)
        {
            _lastCaptureError = ex.Message;
            AppLog.Write($"Screenshot failed: {ex.GetType().Name}: {ex.Message}");
        }

        private BitmapSource? CaptureRegion(Rectangle r, List<Stroke> strokes)
        {
            try
            {
                using var bmp = Grab(r, strokes);
                return ToBitmapSource(bmp);
            }
            catch (Exception ex) { NoteFailure(ex); return null; }
        }

        private void SaveAndReport(Rectangle r, List<Stroke> strokes, string title)
        {
            string file;
            BitmapSource src;
            try
            {
                using var bmp = Grab(r, strokes);
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
                Directory.CreateDirectory(dir);
                file = GetUniqueCapturePath(dir, $"Grouvya_{DateTime.Now:yyyyMMdd_HHmmss}", ".png");
                bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                src = ToBitmapSource(bmp);
            }
            catch (Exception ex) { NoteFailure(ex); ReportFailure(); return; }

            bool copied = ClipboardService.CopyImageToClipboard(src);
            NotificationService.AddToast("Screenshot", title, $"{r.Width} × {r.Height} px saved to Pictures\\Screenshots" +
                (copied ? " and copied." : ". The clipboard was busy, so it was not copied."));
        }

        internal static string GetUniqueCapturePath(string directory, string stem, string extension)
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
