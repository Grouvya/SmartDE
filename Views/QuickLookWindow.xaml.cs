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
        private readonly bool _isSingleton;
        private readonly Action _themeChangedHandler;
        private int _previewGeneration;

        public QuickLookWindow(bool isSingleton = true)
        {
            _isSingleton = isSingleton;
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this, preferredWidth: 1012, preferredHeight: 610);
            Closing += (_, e) =>
            {
                try { MediaPreview.Stop(); MediaPreview.Source = null; _mediaPlaying = false; } catch { }
                if (_isSingleton && !App.IsShuttingDown) { e.Cancel = true; Hide(); }
            };
            Closed += (_, _) => ThemeEngine.ThemeChanged -= _themeChangedHandler;
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && TxtPreview.Visibility == Visibility.Visible)
                {
                    var dlg = new Window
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
                        if (idx >= 0)
                        {
                            TxtPreview.Focus();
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
                    dlg.Loaded += (_, _) => tb.Focus();
                    dlg.Show();
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape || e.Key == Key.Space)
                {
                    if (e.Key == Key.Space && TxtPreview.IsFocused) return;
                    try { MediaPreview.Stop(); MediaPreview.Source = null; } catch { }
                    if (_isSingleton) Hide(); else Close();
                    e.Handled = true;
                }
            };
            ApplyTheme();
            _themeChangedHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += _themeChangedHandler;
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
            ClipboardService.CopyToClipboard(_currentPath);
            NotificationService.AddToast("QuickLook", "Path Copied", _currentPath);
        }

        private void BtnCopyImage_Click(object sender, RoutedEventArgs e)
        {
            if (ImgPreview.Source is BitmapSource bs)
            {
                ClipboardService.CopyImageToClipboard(bs);
                NotificationService.AddToast("QuickLook", "Image Copied", Path.GetFileName(_currentPath));
            }
        }

        private void BtnCrypto_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_currentPath) || !File.Exists(_currentPath)) return;
            bool isEncrypted = _currentPath.EndsWith(".sde", StringComparison.OrdinalIgnoreCase);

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
                string srcPath = _currentPath;
                try
                {
                    string outPath = await System.Threading.Tasks.Task.Run(() =>
                        isEncrypted ? FileCryptoService.DecryptFile(srcPath, pass) : FileCryptoService.EncryptFile(srcPath, pass));
                    dlg.Close();
                    NotificationService.AddToast("File Crypto", isEncrypted ? "Decrypted" : "Encrypted", Path.GetFileName(outPath));
                    PreviewPath(outPath);
                }
                catch
                {
                    okBtn.IsEnabled = true;
                    cancelBtn.IsEnabled = true;
                    NotificationService.AddToast("File Crypto", "Failed", "Wrong passphrase or unreadable file.");
                }
            }
            okBtn.Click += (_, _) => SubmitCrypto();
            pb.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) SubmitCrypto(); else if (ke.Key == Key.Escape) dlg.Close(); };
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
            string safeHeaderFileName = new string(fileName.Where(c => c >= 32 && c != '"' && c != '\r' && c != '\n').ToArray());
            if (string.IsNullOrWhiteSpace(safeHeaderFileName)) safeHeaderFileName = "download.bin";

            var cts = new System.Threading.CancellationTokenSource();
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, 0);
            try
            {
                listener.Start();
            }
            catch (Exception ex)
            {
                cts.Dispose();
                NotificationService.AddToast("QR Share", "Share Failed", ex.Message);
                return;
            }
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

            string localIp = "127.0.0.1";
            try
            {
                localIp = System.Net.Dns.GetHostEntry(System.Net.Dns.GetHostName()).AddressList
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a))
                    ?.ToString() ?? "127.0.0.1";
            }
            catch { }

            string shareToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
            string escapedName = Uri.EscapeDataString(fileName);
            string expectedPath = $"/{shareToken}/{escapedName}";
            string url = $"http://{localIp}:{port}{expectedPath}";
            var qrImg = QrCodeHelper.GenerateQr(url, 220);
            var token = cts.Token;

            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        var client = await listener.AcceptTcpClientAsync(token);
                        _ = System.Threading.Tasks.Task.Run(async () =>
                        {
                            try
                            {
                                using (client)
                                {
                                    client.ReceiveTimeout = 5000;
                                    client.SendTimeout = 30000;
                                    using var stream = client.GetStream();
                                    byte[] buf = new byte[2048];
                                    int read = await stream.ReadAsync(buf, 0, buf.Length, token);
                                    if (read <= 0) return;
                                    string req = System.Text.Encoding.ASCII.GetString(buf, 0, read);
                                    string firstLine = req.Split('\r', '\n')[0];
                                    string[] parts = firstLine.Split(' ');
                                    if (parts.Length < 2 || !parts[0].Equals("GET", StringComparison.Ordinal) ||
                                        !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                                            System.Text.Encoding.UTF8.GetBytes(parts[1]),
                                            System.Text.Encoding.UTF8.GetBytes(expectedPath)))
                                    {
                                        byte[] deny = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                                        await stream.WriteAsync(deny, 0, deny.Length, token);
                                        return;
                                    }
                                    var fi = new FileInfo(filePath);
                                    string header = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\nContent-Length: {fi.Length}\r\nContent-Disposition: attachment; filename=\"{safeHeaderFileName}\"\r\nConnection: close\r\n\r\n";
                                    byte[] hBytes = System.Text.Encoding.UTF8.GetBytes(header);
                                    await stream.WriteAsync(hBytes, 0, hBytes.Length, token);
                                    using var fs = File.OpenRead(filePath);
                                    await fs.CopyToAsync(stream, token);
                                }
                            }
                            catch { }
                        }, token);
                    }
                }
                catch { }
                finally
                {
                    try { listener.Stop(); } catch { }
                    try { cts.Dispose(); } catch { }
                }
            });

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
            shareWin.Closed += (_, _) => { try { cts.Cancel(); } catch { } try { listener.Stop(); } catch { } };
            shareWin.Show();
        }

        private async void BtnCopyHash_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_currentPath) || !File.Exists(_currentPath)) return;
            BtnCopyHash.IsEnabled = false;
            TxtQuickHash.Text = "Hashing...";
            try
            {
                string path = _currentPath;
                string hex = await System.Threading.Tasks.Task.Run(() =>
                {
                    using var fs = File.OpenRead(path);
                    byte[] hash = SHA256.HashData(fs);
                    return Convert.ToHexString(hash).ToLowerInvariant();
                });
                ClipboardService.CopyToClipboard(hex);
                NotificationService.AddToast("SHA-256 Copied", Path.GetFileName(_currentPath), hex[..16] + "…");
            }
            catch { }
            finally
            {
                TxtQuickHash.Text = "SHA-256";
                BtnCopyHash.IsEnabled = true;
            }
        }

        public void PreviewPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            _currentPath = path;

            ImgPreview.Visibility = Visibility.Collapsed;
            MediaPreviewPanel.Visibility = Visibility.Collapsed;
            try { MediaPreview.Stop(); MediaPreview.Source = null; } catch { }
            _mediaPlaying = false;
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

            if (isDir)
            {
                FolderPreviewList.Children.Clear();
                try
                {
                    var entries = Directory.EnumerateFileSystemEntries(path).Take(40).ToList();
                    foreach (var entry in entries)
                    {
                        bool subDir = Directory.Exists(entry);
                        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 3, 2, 3) };
                        row.Children.Add(new Image { Source = IconHelper.GetIconForPath(entry, subDir), Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) });
                        row.Children.Add(new TextBlock { Text = Path.GetFileName(entry), Foreground = ThemeEngine.TextBrush, FontSize = 15.625 });
                        FolderPreviewList.Children.Add(row);
                    }
                    TxtMetaFooter.Text = $"Folder  •  Showing {entries.Count} items  •  {path}";
                }
                catch (Exception ex)
                {
                    TxtMetaFooter.Text = $"Folder  •  {ex.Message}";
                }
                FolderPreviewScroll.Visibility = Visibility.Visible;
            }
            else if (File.Exists(path))
            {
                int previewGen = System.Threading.Interlocked.Increment(ref _previewGeneration);
                TxtQuickLock.Text = path.EndsWith(".sde", StringComparison.OrdinalIgnoreCase) ? "Decrypt" : "Encrypt";
                BtnCrypto.Visibility = Visibility.Visible;
                var fi = new FileInfo(path);
                string ext = fi.Extension.ToLowerInvariant();
                string sizeStr = FormatSize(fi.Length);
                string shaPlaceholder = fi.Length > 25 * 1024 * 1024 ? "(>25 MB skipped)" : "computing…";
                string footerBase = "";
                bool updateBinaryInfo = false;

                if (ImageExts.Contains(ext))
                {
                    try
                    {
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.UriSource = new Uri(path, UriKind.Absolute);
                        bi.EndInit();
                        ImgPreview.Source = bi;
                        ImgPreview.Visibility = Visibility.Visible;
                        BtnCopyImage.Visibility = Visibility.Visible;
                        footerBase = $"{bi.PixelWidth}×{bi.PixelHeight}  •  {sizeStr}  •  Modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}";
                        TxtMetaFooter.Text = $"{footerBase}  •  SHA256: {shaPlaceholder}";
                    }
                    catch
                    {
                        TxtBinaryInfo.Text = $"Unable to decode image.\n{sizeStr}";
                        TxtBinaryInfo.Visibility = Visibility.Visible;
                        TxtMetaFooter.Text = $"{sizeStr}  •  {path}";
                    }
                }
                else if (MediaExts.Contains(ext))
                {
                    try
                    {
                        MediaPreview.Source = new Uri(path, UriKind.Absolute);
                        MediaPreview.IsMuted = false;
                        MediaPreviewPanel.Visibility = Visibility.Visible;
                        MediaPreview.Play();
                        _mediaPlaying = true;
                        IconMediaToggle.Source = EmptyStateCard.GetIcon("fm-pause.png");
                        TxtMediaToggle.Text = "Pause";
                        IconMediaMute.Source = EmptyStateCard.GetIcon("fm-volume.png");
                        TxtMediaMute.Text = "Mute";
                        footerBase = $"Media ({ext})  •  {sizeStr}";
                        TxtMetaFooter.Text = $"{footerBase}  •  SHA256: {shaPlaceholder}";
                    }
                    catch
                    {
                        TxtBinaryInfo.Text = $"Unable to play media.\n{sizeStr}";
                        TxtBinaryInfo.Visibility = Visibility.Visible;
                    }
                }
                else if (TextExts.Contains(ext) || fi.Length < 128 * 1024)
                {
                    int lineCount = 0;
                    try
                    {
                        using var sr = new StreamReader(path);
                        char[] buf = new char[65536];
                        int read = sr.Read(buf, 0, buf.Length);
                        string content = new string(buf, 0, read);
                        lineCount = content.Count(c => c == '\n') + (content.Length > 0 ? 1 : 0);
                        TxtPreview.Text = content + (read == buf.Length ? "\n\n[Truncated at 64 KB]" : "");
                        TxtPreview.Visibility = Visibility.Visible;
                    }
                    catch
                    {
                        TxtBinaryInfo.Text = $"Binary / unreadable file ({ext})\n{sizeStr}";
                        TxtBinaryInfo.Visibility = Visibility.Visible;
                    }
                    footerBase = lineCount > 0
                        ? $"{lineCount} lines  •  {sizeStr}  •  Modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}"
                        : $"{sizeStr}  •  Modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}";
                    TxtMetaFooter.Text = $"{footerBase}  •  SHA256: {shaPlaceholder}";
                }
                else
                {
                    updateBinaryInfo = true;
                    TxtBinaryInfo.Text = $"{fi.Name}\nType: {ext}  •  Size: {sizeStr}\nModified: {fi.LastWriteTime:yyyy-MM-dd HH:mm:ss}\nSHA-256: {shaPlaceholder}";
                    TxtBinaryInfo.Visibility = Visibility.Visible;
                    TxtMetaFooter.Text = $"{sizeStr}  •  {path}";
                }

                if (fi.Length <= 25 * 1024 * 1024 && (!string.IsNullOrEmpty(footerBase) || updateBinaryInfo))
                {
                    _ = System.Threading.Tasks.Task.Run(() =>
                    {
                        string sha = ComputeShortSha256(fi);
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (previewGen != System.Threading.Volatile.Read(ref _previewGeneration)) return;
                            if (!string.IsNullOrEmpty(footerBase))
                                TxtMetaFooter.Text = $"{footerBase}  •  SHA256: {sha}";
                            if (updateBinaryInfo)
                                TxtBinaryInfo.Text = $"{fi.Name}\nType: {ext}  •  Size: {sizeStr}\nModified: {fi.LastWriteTime:yyyy-MM-dd HH:mm:ss}\nSHA-256: {sha}";
                        });
                    });
                }
            }
            else
            {
                TxtBinaryInfo.Text = $"Target: {path}";
                TxtBinaryInfo.Visibility = Visibility.Visible;
                TxtMetaFooter.Text = path;
            }

            Show();
            Activate();
            Focus();
        }

        private static string ComputeShortSha256(FileInfo fi)
        {
            if (fi.Length > 25 * 1024 * 1024) return "(>25 MB skipped)";
            try
            {
                using var fs = fi.OpenRead();
                byte[] hash = SHA256.HashData(fs);
                return Convert.ToHexString(hash).Substring(0, 16).ToLowerInvariant() + "…";
            }
            catch { return "n/a"; }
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
            if (!string.IsNullOrEmpty(_currentPath))
            {
                try { MediaPreview.Stop(); MediaPreview.Source = null; _mediaPlaying = false; } catch { }
                Win32ShellService.Launch(_currentPath);
                Hide();
            }
        }

        private void BtnMediaToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_mediaPlaying) { MediaPreview.Pause(); _mediaPlaying = false; IconMediaToggle.Source = EmptyStateCard.GetIcon("fm-play.png"); TxtMediaToggle.Text = "Play"; }
            else { MediaPreview.Play(); _mediaPlaying = true; IconMediaToggle.Source = EmptyStateCard.GetIcon("fm-pause.png"); TxtMediaToggle.Text = "Pause"; }
        }

        private void BtnMediaMute_Click(object sender, RoutedEventArgs e)
        {
            MediaPreview.IsMuted = !MediaPreview.IsMuted;
            IconMediaMute.Source = EmptyStateCard.GetIcon(MediaPreview.IsMuted ? "fm-mute.png" : "fm-volume.png");
            TxtMediaMute.Text = MediaPreview.IsMuted ? "Unmute" : "Mute";
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            try { MediaPreview.Stop(); MediaPreview.Source = null; } catch { }
            Hide();
        }
    }
}
