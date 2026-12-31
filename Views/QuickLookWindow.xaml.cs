using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class QuickLookWindow : Window
    {
        private static readonly string[] ImageExts = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".ico" };
        private static readonly string[] MediaExts = { ".mp3", ".wav", ".m4a", ".mp4", ".webm", ".mkv", ".mov" };
        private bool _mediaPlaying;
        private static readonly string[] TextExts =
        {
            ".txt", ".md", ".cs", ".json", ".xml", ".xaml", ".ps1", ".py", ".js", ".ts", ".tsx", ".jsx",
            ".html", ".css", ".log", ".ini", ".cfg", ".yaml", ".yml", ".toml", ".sh", ".bat", ".cmd", ".iss", ".csproj"
        };

        private string _currentPath = "";
        private string _mediaPath = "";
        private readonly bool _isSingleton;
        private readonly Action _themeChangedHandler;
        private int _previewGeneration;
        private int _mediaGeneration;
        private Window? _findDialog;
        private bool _mediaEnded;

        public QuickLookWindow(bool isSingleton = true)
        {
            _isSingleton = isSingleton;
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this, preferredWidth: 1012, preferredHeight: 610);
            void ApplyDetailsWidth()
            {
                if (DetailsCol != null)
                    DetailsCol.Width = new GridLength(ActualWidth > 0 && ActualWidth < 860 ? 220 : 284);
            }
            SizeChanged += (_, _) => ApplyDetailsWidth();
            Loaded += (_, _) => ApplyDetailsWidth();
            Closing += (_, e) =>
            {
                ReleasePreview();
                if (_isSingleton && !App.IsShuttingDown) { e.Cancel = true; Hide(); }
            };
            IsVisibleChanged += (_, e) => { if (e.NewValue is false) ReleasePreview(); };
            MediaPreview.MediaFailed += OnMediaFailed;
            MediaPreview.MediaEnded += (_, _) => { _mediaEnded = true; SetMediaPlaying(false); };
            Closed += (_, _) => ThemeEngine.ThemeChanged -= _themeChangedHandler;
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && TxtPreview.Visibility == Visibility.Visible)
                {
                    e.Handled = true;
                    if (_findDialog != null) { _findDialog.Activate(); return; }
                    var dlg = _findDialog = new Window
                    {
                        Title = "Find in Preview",
                        Width = 310,
                        Height = 110,
                        WindowStyle = WindowStyle.None,
                        AllowsTransparency = true,
                        Background = System.Windows.Media.Brushes.Transparent,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        Owner = this,
                        Topmost = true
                    };
                    var card = new Border { Background = ThemeEngine.BlendedBgBrush, BorderBrush = ThemeEngine.AccentBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 12), Padding = new Thickness(12) };
                    var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var tb = new TextBox { Width = 200, Padding = new Thickness(7, 4, 7, 4), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, CaretBrush = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, Margin = new Thickness(0, 0, 6, 0) };
                    var findBtn = new Button { Padding = new Thickness(10, 4, 10, 4), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderThickness = new Thickness(0) };
                    {
                        var fSp = new StackPanel { Orientation = Orientation.Horizontal };
                        var fImg = EmptyStateCard.MakeIcon("fm-search.png", 12); fImg.Margin = new Thickness(0, 0, 5, 0);
                        fSp.Children.Add(fImg); fSp.Children.Add(new TextBlock { Text = "Find Next", VerticalAlignment = VerticalAlignment.Center });
                        findBtn.Content = fSp;
                    }
                    void DoFind()
                    {
                        string q = tb.Text;
                        if (string.IsNullOrEmpty(q)) return;
                        int start = Math.Min(TxtPreview.SelectionStart + TxtPreview.SelectionLength, TxtPreview.Text.Length);
                        int idx = TxtPreview.Text.IndexOf(q, start, StringComparison.OrdinalIgnoreCase);
                        if (idx < 0 && start > 0) idx = TxtPreview.Text.IndexOf(q, 0, StringComparison.OrdinalIgnoreCase);
                        tb.BorderBrush = idx >= 0 ? ThemeEngine.BorderBrush : ThemeEngine.DangerBrush;
                        if (idx >= 0)
                        {
                            TxtPreview.Select(idx, q.Length);
                            int line = TxtPreview.GetLineIndexFromCharacterIndex(idx);
                            TxtPreview.ScrollToLine(Math.Max(0, line - 3));
                        }
                    }
                    findBtn.Click += (_, _) => DoFind();
                    tb.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) DoFind(); else if (ke.Key == Key.Escape) dlg.Close(); };
                    row.Children.Add(tb);
                    row.Children.Add(findBtn);
                    card.Child = row;
                    dlg.Content = card;
                    TxtPreview.IsInactiveSelectionHighlightEnabled = true;
                    dlg.Loaded += (_, _) => tb.Focus();
                    dlg.Closed += (_, _) => _findDialog = null;
                    dlg.Show();
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape || e.Key == Key.Space)
                {
                    if (e.Key == Key.Space && TxtPreview.IsFocused) return;
                    Dismiss();
                    e.Handled = true;
                }
            };
            ApplyTheme();
            _themeChangedHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += _themeChangedHandler;
        }

        private void OnMediaFailed(object? sender, ExceptionRoutedEventArgs e)
        {
            if (_mediaGeneration != _previewGeneration) return;
            if (MediaPreviewPanel.Visibility != Visibility.Visible) return;
            if (!string.Equals(_mediaPath, _currentPath, StringComparison.OrdinalIgnoreCase)) return;
            StopMedia();
            MediaPreviewPanel.Visibility = Visibility.Collapsed;
            TxtBinaryInfo.Text = $"Unable to play this media file.\n{_currentPath}";
            TxtBinaryInfo.Visibility = Visibility.Visible;
        }

        private void StopMedia()
        {
            MediaPreview.MediaFailed -= OnMediaFailed;
            try { MediaPreview.Stop(); MediaPreview.Close(); MediaPreview.Source = null; } catch { }
            MediaPreview.MediaFailed += OnMediaFailed;
            _mediaPlaying = false;
            _mediaEnded = false;
            _mediaPath = "";
        }

        private void ReleasePreview()
        {
            System.Threading.Interlocked.Increment(ref _previewGeneration);
            _mediaGeneration = -1;
            BtnCopyHash.IsEnabled = true;
            TxtQuickHash.Text = "SHA-256";
            StopMedia();
            ImgPreview.Source = null;
            TxtPreview.Clear();
            FolderPreviewList.Children.Clear();
            try { _findDialog?.Close(); } catch { }
        }

        private void Dismiss()
        {
            if (_isSingleton) Hide(); else Close();
        }

        private static void CopyText(string text, string app, string title, string body)
        {
            if (ClipboardService.CopyToClipboard(text)) NotificationService.AddToast(app, title, body);
            else NotificationService.AddToast(app, "Copy Failed", "The clipboard is in use by another app. Try again.");
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            RootBorder.Background = ThemeEngine.BlendedBgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            RootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            RootBorder.CornerRadius = new CornerRadius(classic ? 0 : 16);
            RootBorder.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = System.Windows.Media.Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5 };
            ContentCard.Background = ThemeEngine.SurfaceBrush;
            ContentCard.BorderBrush = ThemeEngine.BorderBrush;
            ActionPanel.Background = ThemeEngine.SurfaceBrush;
            ActionPanel.BorderBrush = ThemeEngine.BorderBrush;

            var fg = ThemeEngine.TextBrush;
            TxtFileName.Foreground = fg;
            ExtBadge.Background = ThemeEngine.AccentBrush;
            TxtExtBadge.Foreground = ThemeEngine.ContrastOnAccentBrush;
            TxtPreview.Foreground = fg;
            TxtBinaryInfo.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtMetaFooter.Foreground = ThemeEngine.TextSecondaryBrush;

            foreach (var b in new[] { BtnCopyImage, BtnCrypto, BtnCopyPath, BtnShareQr, BtnCopyHash, BtnOpenFile, BtnClose, BtnMediaToggle, BtnMediaMute })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = fg;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
            BtnOpenFile.Background = ThemeEngine.AccentBrush;
            BtnOpenFile.Foreground = ThemeEngine.ContrastOnAccentBrush;
            BtnOpenFile.BorderBrush = ThemeEngine.AccentBrush;
            IconQuickLock.Source = EmptyStateCard.GetIcon("fm-lock.png");
            IconQuickOpen.Source = EmptyStateCard.GetIcon("fm-folder.png");
            IconQuickCopyImage.Source = EmptyStateCard.GetIcon("fm-pictures.png");
            IconQuickCopyPath.Source = EmptyStateCard.GetIcon("fm-copy.png");
            IconQuickQr.Source = EmptyStateCard.GetIcon("fm-qr.png");
            IconQuickHash.Source = EmptyStateCard.GetIcon("fm-hash.png");
        }

        private void BtnCopyPath_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_currentPath)) return;
            CopyText(_currentPath, "QuickLook", "Path Copied", _currentPath);
        }

        private void BtnCopyImage_Click(object sender, RoutedEventArgs e)
        {
            if (ImgPreview.Source is BitmapSource bs)
            {
                if (ClipboardService.CopyImageToClipboard(bs))
                    NotificationService.AddToast("QuickLook", "Image Copied", Path.GetFileName(_currentPath));
                else
                    NotificationService.AddToast("QuickLook", "Copy Failed", "The clipboard is in use by another app. Try again.");
            }
        }

        private void BtnCrypto_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_currentPath) || !File.Exists(_currentPath)) return;
            string srcPath = _currentPath;
            bool isEncrypted = srcPath.EndsWith(".sde", StringComparison.OrdinalIgnoreCase);

            var dlg = new Window
            {
                Title = isEncrypted ? "Decrypt File" : "Encrypt File (AES-256)",
                Width = 340,
                Height = 155,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = System.Windows.Media.Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Topmost = true
            };
            var card = new Border { Background = ThemeEngine.BlendedBgBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 14), Padding = new Thickness(16) };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = isEncrypted ? "Enter Passphrase to Decrypt:" : "Set Passphrase to Encrypt:", FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(0, 0, 0, 8) });
            var pb = new PasswordBox { Padding = new Thickness(8, 5, 8, 5), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, Margin = new Thickness(0, 0, 0, 10) };
            sp.Children.Add(pb);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = new Button { Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush };
            {
                var cSp = new StackPanel { Orientation = Orientation.Horizontal };
                var cImg = EmptyStateCard.MakeIcon("fm-close.png", 11); cImg.Margin = new Thickness(0, 0, 5, 0);
                cSp.Children.Add(cImg); cSp.Children.Add(new TextBlock { Text = "Cancel", VerticalAlignment = VerticalAlignment.Center });
                cancelBtn.Content = cSp;
            }
            cancelBtn.Click += (_, _) => dlg.Close();
            var okBtn = new Button { Padding = new Thickness(14, 5, 14, 5), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderThickness = new Thickness(0) };
            {
                var oSp = new StackPanel { Orientation = Orientation.Horizontal };
                var oImg = EmptyStateCard.MakeIcon(isEncrypted ? "fm-unlock.png" : "fm-lock.png", 11); oImg.Margin = new Thickness(0, 0, 5, 0);
                oSp.Children.Add(oImg); oSp.Children.Add(new TextBlock { Text = isEncrypted ? "Decrypt" : "Encrypt", VerticalAlignment = VerticalAlignment.Center });
                okBtn.Content = oSp;
            }
            async void SubmitCrypto()
            {
                string pass = pb.Password;
                if (string.IsNullOrEmpty(pass)) return;
                okBtn.IsEnabled = false;
                cancelBtn.IsEnabled = false;
                try
                {
                    string outPath = await System.Threading.Tasks.Task.Run(() =>
                        isEncrypted ? FileCryptoService.DecryptFile(srcPath, pass) : FileCryptoService.EncryptFile(srcPath, pass));
                    dlg.Close();
                    NotificationService.AddToast("File Crypto", isEncrypted ? "Decrypted" : "Encrypted", Path.GetFileName(outPath));
                    if (IsVisible) PreviewPath(outPath);
                }
                catch (Exception ex)
                {
                    okBtn.IsEnabled = true;
                    cancelBtn.IsEnabled = true;
                    NotificationService.AddToast("File Crypto", "Failed",
                        isEncrypted ? "Wrong passphrase or unreadable file." : ex.Message);
                }
            }
            okBtn.Click += (_, _) => SubmitCrypto();
            pb.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) { if (okBtn.IsEnabled) SubmitCrypto(); } else if (ke.Key == Key.Escape) dlg.Close(); };
            dlg.KeyDown += (_, ke) => { if (ke.Key == Key.Escape) dlg.Close(); };
            btns.Children.Add(cancelBtn);
            btns.Children.Add(okBtn);
            sp.Children.Add(btns);
            card.Child = sp;
            dlg.Content = card;
            dlg.Loaded += (_, _) => pb.Focus();
            dlg.ShowDialog();
        }

        private void BtnShareQr_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_currentPath) || !File.Exists(_currentPath))
            {
                NotificationService.AddToast("QR Share", "Select a File", "QR Share supports files (not folders).");
                return;
            }

            string filePath = _currentPath;
            string fileName = Path.GetFileName(filePath);
            var address = QuickLookService.FindLanAddress();
            if (address == null)
            {
                NotificationService.AddToast("QR Share", "No Network", "Connect this PC to Wi-Fi or Ethernet to share files.");
                return;
            }
            LocalFileShare share;
            try { share = new LocalFileShare(filePath, address); }
            catch (Exception ex)
            {
                NotificationService.AddToast("QR Share", "Share Failed", ex.Message);
                return;
            }
            string url = share.Url;
            var qrImg = QrCodeHelper.GenerateQr(url, 220);

            var shareWin = new Window
            {
                Title = "QR File Share",
                Width = 310,
                Height = 365,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = System.Windows.Media.Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Topmost = true
            };
            var card = new Border
            {
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 14),
                Padding = new Thickness(16)
            };
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = $"Share: {fileName}", FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) });
            if (qrImg != null)
            {
                sp.Children.Add(new Border
                {
                    Background = System.Windows.Media.Brushes.White,
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 10),
                    Padding = new Thickness(8),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = new Image { Source = qrImg, Width = 200, Height = 200 }
                });
            }
            sp.Children.Add(new TextBlock { Text = url, FontSize = 13.125, Foreground = ThemeEngine.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 260, Margin = new Thickness(0, 8, 0, 10) });
            var closeBtn = new Button
            {
                Content = "Stop Sharing & Close",
                Padding = new Thickness(14, 6, 14, 6),
                Background = ThemeEngine.AccentBrush,
                Foreground = ThemeEngine.ContrastOnAccentBrush,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            closeBtn.Click += (_, _) => shareWin.Close();
            sp.Children.Add(closeBtn);
            card.Child = sp;
            shareWin.Content = card;
            shareWin.KeyDown += (_, ke) => { if (ke.Key == Key.Escape) shareWin.Close(); };
            shareWin.Closed += (_, _) => share.Dispose();
            shareWin.Show();
        }

        private async void BtnCopyHash_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_currentPath)) return;
            if (!File.Exists(_currentPath))
            {
                NotificationService.AddToast("QuickLook", "Select a File", "SHA-256 is only available for files.");
                return;
            }
            BtnCopyHash.IsEnabled = false;
            TxtQuickHash.Text = "Hashing...";
            string path = _currentPath;
            int generation = _previewGeneration;
            try
            {
                string hex = await System.Threading.Tasks.Task.Run(() => QuickLookService.ComputeSha256(path));
                if (generation != _previewGeneration || !path.Equals(_currentPath, StringComparison.OrdinalIgnoreCase)) return;
                CopyText(hex, "SHA-256 Copied", Path.GetFileName(path), hex[..16] + "…");
            }
            catch (Exception ex)
            {
                if (generation == _previewGeneration)
                    NotificationService.AddToast("QuickLook", "Hash Failed", ex.Message);
            }
            finally
            {
                if (generation == _previewGeneration)
                {
                    TxtQuickHash.Text = "SHA-256";
                    BtnCopyHash.IsEnabled = true;
                }
            }
        }

        public void PreviewPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            ReleasePreview();
            _currentPath = path;
            int previewGen = _previewGeneration;

            ImgPreview.Visibility = Visibility.Collapsed;
            MediaPreviewPanel.Visibility = Visibility.Collapsed;
            BtnCopyImage.Visibility = Visibility.Collapsed;
            BtnCrypto.Visibility = Visibility.Collapsed;
            TxtPreview.Visibility = Visibility.Collapsed;
            FolderPreviewScroll.Visibility = Visibility.Collapsed;
            TxtBinaryInfo.Visibility = Visibility.Collapsed;

            bool isDir = Directory.Exists(path);
            TxtFileName.Text = Path.GetFileName(path);
            if (string.IsNullOrEmpty(TxtFileName.Text)) TxtFileName.Text = path;
            string badge = isDir ? "DIR" : Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            TxtExtBadge.Text = badge;
            ExtBadge.Visibility = string.IsNullOrEmpty(badge) ? Visibility.Collapsed : Visibility.Visible;
            ImgFileIcon.Source = IconHelper.GetIconForPath(path, isDir);

            try
            {
                if (isDir) ShowFolder(path, previewGen);
                else if (File.Exists(path)) ShowFile(path, previewGen);
                else ShowMessage($"Target: {path}", path);
            }
            catch (Exception ex)
            {
                ShowMessage($"Unable to preview this item.\n{ex.Message}", path);
            }

            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Focus();
        }

        private void ShowMessage(string message, string footer)
        {
            TxtBinaryInfo.Text = message;
            TxtBinaryInfo.Visibility = Visibility.Visible;
            TxtMetaFooter.Text = footer;
        }

        private async void ShowFolder(string path, int previewGen)
        {
            FolderPreviewScroll.Visibility = Visibility.Visible;
            TxtMetaFooter.Text = $"Folder  •  {path}";
            try
            {
                var (entries, total) = await System.Threading.Tasks.Task.Run(() =>
                {
                    var options = new EnumerationOptions { IgnoreInaccessible = true };
                    var list = new System.Collections.Generic.List<(string Path, string Name, bool Dir)>();
                    int count = 0;
                    foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
                    {
                        count++;
                        if (list.Count < 40) list.Add((entry.FullName, entry.Name, (entry.Attributes & FileAttributes.Directory) != 0));
                        if (count >= 10000) break;
                    }
                    return (list, count);
                });
                if (previewGen != _previewGeneration) return;
                foreach (var entry in entries)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 3, 2, 3) };
                    row.Children.Add(new Image { Source = IconHelper.GetIconForPath(entry.Path, entry.Dir), Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) });
                    row.Children.Add(new TextBlock { Text = entry.Name, Foreground = ThemeEngine.TextBrush, FontSize = 15.625 });
                    FolderPreviewList.Children.Add(row);
                }
                string summary = total == 0 ? "Empty" : total > entries.Count ? $"Showing {entries.Count} of {total}{(total >= 10000 ? "+" : "")} items" : $"{total} items";
                TxtMetaFooter.Text = $"Folder  •  {summary}  •  {path}";
            }
            catch (Exception ex)
            {
                if (previewGen == _previewGeneration) TxtMetaFooter.Text = $"Folder  •  {ex.Message}";
            }
        }

        private void ShowFile(string path, int previewGen)
        {
            const long hashLimit = 25 * 1024 * 1024;
            TxtQuickLock.Text = path.EndsWith(".sde", StringComparison.OrdinalIgnoreCase) ? "Decrypt" : "Encrypt";
            BtnCrypto.Visibility = Visibility.Visible;
            var fi = new FileInfo(path);
            string ext = fi.Extension.ToLowerInvariant();
            long length = fi.Length;
            DateTime modified = fi.LastWriteTime;
            string sizeStr = FormatSize(length);
            string shaPlaceholder = length > hashLimit ? "(>25 MB skipped)" : "computing…";
            string footerBase = "";
            string binaryBase = "";

            if (ImageExts.Contains(ext))
            {
                // Large photos can take long enough to freeze the window if decoded here.
                ShowMessage($"Loading image…\n{sizeStr}", $"{sizeStr}  •  {path}");
                _ = LoadPreviewImageAsync(path, previewGen, sizeStr, modified, length, hashLimit);
                return;
            }
            else if (MediaExts.Contains(ext))
            {
                // Start after the previous clip's failure event has been delivered.
                MediaPreviewPanel.Visibility = Visibility.Visible;
                ShowMessage($"Loading media…\n{sizeStr}", $"{sizeStr}  •  {path}");
                string mediaPath = path;
                int mediaGen = previewGen;
                string mediaExt = ext;
                string mediaSize = sizeStr;
                Dispatcher.BeginInvoke(() =>
                {
                    if (mediaGen != _previewGeneration) return;
                    try
                    {
                        _mediaGeneration = mediaGen;
                        _mediaPath = mediaPath;
                        MediaPreview.Source = QuickLookService.ToFileUri(mediaPath);
                        MediaPreview.IsMuted = false;
                        MediaPreviewPanel.Visibility = Visibility.Visible;
                        TxtBinaryInfo.Visibility = Visibility.Collapsed;
                        MediaPreview.Play();
                        SetMediaPlaying(true);
                        IconMediaMute.Source = EmptyStateCard.GetIcon("fm-volume.png");
                        TxtMediaMute.Text = "Mute";
                    }
                    catch
                    {
                        StopMedia();
                        MediaPreviewPanel.Visibility = Visibility.Collapsed;
                        ShowMessage($"Unable to play media.\n{mediaSize}", $"{mediaSize}  •  {mediaPath}");
                    }
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                footerBase = $"Media ({ext})  •  {sizeStr}";
            }
            else
            {
                bool knownText = TextExts.Contains(ext);
                string? content = null;
                bool truncated = false, unreadable = false;
                if (knownText || length < 128 * 1024)
                {
                    try { content = QuickLookService.ReadTextPreview(path, sniff: !knownText, out truncated); }
                    catch { unreadable = true; }
                }

                if (content != null)
                {
                    int lineCount = QuickLookService.CountLines(content);
                    TxtPreview.Text = content + (truncated ? "\n\n[Preview truncated]" : "");
                    TxtPreview.ScrollToHome();
                    TxtPreview.Visibility = Visibility.Visible;
                    footerBase = lineCount > 0
                        ? $"{lineCount}{(truncated ? "+" : "")} lines  •  {sizeStr}  •  Modified {modified:yyyy-MM-dd HH:mm}"
                        : $"Empty file  •  Modified {modified:yyyy-MM-dd HH:mm}";
                }
                else if (unreadable)
                {
                    ShowMessage($"This file can't be read. It may be in use or access is denied.\n{sizeStr}", $"{sizeStr}  •  {path}");
                }
                else
                {
                    binaryBase = $"{fi.Name}\nType: {(ext.Length > 0 ? ext : "unknown")}  •  Size: {sizeStr}\nModified: {modified:yyyy-MM-dd HH:mm:ss}";
                    ShowMessage($"{binaryBase}\nSHA-256: {shaPlaceholder}", $"{sizeStr}  •  {path}");
                }
            }

            if (footerBase.Length > 0) TxtMetaFooter.Text = $"{footerBase}  •  SHA256: {shaPlaceholder}";
            if (length > hashLimit || (footerBase.Length == 0 && binaryBase.Length == 0)) return;

            _ = System.Threading.Tasks.Task.Run(() =>
            {
                string sha;
                try { sha = QuickLookService.ComputeSha256(path)[..16] + "…"; }
                catch { sha = "n/a"; }
                Dispatcher.BeginInvoke(() =>
                {
                    if (previewGen != _previewGeneration) return;
                    if (footerBase.Length > 0) TxtMetaFooter.Text = $"{footerBase}  •  SHA256: {sha}";
                    else TxtBinaryInfo.Text = $"{binaryBase}\nSHA-256: {sha}";
                });
            });
        }

        private async System.Threading.Tasks.Task LoadPreviewImageAsync(string path, int previewGen, string sizeStr, DateTime modified, long length, long hashLimit)
        {
            BitmapSource? image = null;
            string? error = null;
            try { image = await System.Threading.Tasks.Task.Run(() => QuickLookService.LoadImage(path)); }
            catch (Exception ex) { error = ex.Message; }
            if (previewGen != _previewGeneration) return;
            if (image == null)
            {
                ShowMessage($"Unable to decode image.\n{sizeStr}", $"{sizeStr}  •  {path}");
                if (!string.IsNullOrWhiteSpace(error)) TxtMetaFooter.Text = $"{sizeStr}  •  {error}";
                return;
            }

            ImgPreview.Source = image;
            ImgPreview.Visibility = Visibility.Visible;
            BtnCopyImage.Visibility = Visibility.Visible;
            TxtBinaryInfo.Visibility = Visibility.Collapsed;
            string footerBase = $"{image.PixelWidth}×{image.PixelHeight}  •  {sizeStr}  •  Modified {modified:yyyy-MM-dd HH:mm}";
            string shaPlaceholder = length > hashLimit ? "(>25 MB skipped)" : "computing…";
            TxtMetaFooter.Text = $"{footerBase}  •  SHA256: {shaPlaceholder}";
            if (length > hashLimit) return;

            string sha;
            try { sha = await System.Threading.Tasks.Task.Run(() => QuickLookService.ComputeSha256(path)[..16] + "…"); }
            catch { sha = "n/a"; }
            if (previewGen == _previewGeneration)
                TxtMetaFooter.Text = $"{footerBase}  •  SHA256: {sha}";
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F1} MB";
            return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
        }

        private void BtnOpenFile_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_currentPath)) return;
            string path = _currentPath;
            Dismiss();
            if (Directory.Exists(path)) Win32ShellService.OpenFolder(path);
            else Win32ShellService.Launch(path);
        }

        private void SetMediaPlaying(bool playing)
        {
            _mediaPlaying = playing;
            IconMediaToggle.Source = EmptyStateCard.GetIcon(playing ? "fm-pause.png" : "fm-play.png");
            TxtMediaToggle.Text = playing ? "Pause" : "Play";
        }

        private void BtnMediaToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_mediaPlaying) { MediaPreview.Pause(); SetMediaPlaying(false); return; }
            if (_mediaEnded) { MediaPreview.Position = TimeSpan.Zero; _mediaEnded = false; }
            MediaPreview.Play();
            SetMediaPlaying(true);
        }

        private void BtnMediaMute_Click(object sender, RoutedEventArgs e)
        {
            MediaPreview.IsMuted = !MediaPreview.IsMuted;
            IconMediaMute.Source = EmptyStateCard.GetIcon(MediaPreview.IsMuted ? "fm-mute.png" : "fm-volume.png");
            TxtMediaMute.Text = MediaPreview.IsMuted ? "Unmute" : "Mute";
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Dismiss();
    }
}
