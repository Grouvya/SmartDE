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

        public QuickLookWindow()
        {
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this, preferredWidth: 760, preferredHeight: 560);
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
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
                    var card = new Border { Background = ThemeEngine.BlendedBgBrush, BorderBrush = ThemeEngine.AccentBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12) };
                    var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var tb = new TextBox { Width = 200, Padding = new Thickness(7, 4, 7, 4), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, CaretBrush = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, Margin = new Thickness(0, 0, 6, 0) };
                    var findBtn = new Button { Content = "Find Next", Padding = new Thickness(10, 4, 10, 4), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderThickness = new Thickness(0) };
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
                    tb.Focus();
                    dlg.Show();
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape || e.Key == Key.Space)
                {
                    if (e.Key == Key.Space && TxtPreview.IsFocused) return;
                    try { MediaPreview.Stop(); MediaPreview.Source = null; } catch { }
                    Hide();
                    e.Handled = true;
                }
            };
            ApplyTheme();
            ThemeEngine.ThemeChanged += () => Dispatcher.BeginInvoke(ApplyTheme);
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            RootBorder.Background = ThemeEngine.BlendedBgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            RootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            RootBorder.CornerRadius = new CornerRadius(classic ? 10 : 16);
            RootBorder.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = System.Windows.Media.Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5 };
            ContentCard.Background = ThemeEngine.SurfaceBrush;
            ContentCard.BorderBrush = ThemeEngine.BorderBrush;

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
            var card = new Border { Background = ThemeEngine.BlendedBgBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(16) };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = isEncrypted ? "Enter Passphrase to Decrypt:" : "Set Passphrase to Encrypt:", FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(0, 0, 0, 8) });
            var pb = new PasswordBox { Padding = new Thickness(8, 5, 8, 5), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, Margin = new Thickness(0, 0, 0, 10) };
            sp.Children.Add(pb);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = new Button { Content = "Cancel", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush };
            cancelBtn.Click += (_, _) => dlg.Close();
            var okBtn = new Button { Content = isEncrypted ? "Decrypt" : "Encrypt", Padding = new Thickness(14, 5, 14, 5), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderThickness = new Thickness(0) };
            okBtn.Click += (_, _) =>
            {
                string pass = pb.Password;
                if (string.IsNullOrEmpty(pass)) return;
                try
                {
                    string outPath = isEncrypted ? FileCryptoService.DecryptFile(_currentPath, pass) : FileCryptoService.EncryptFile(_currentPath, pass);
                    dlg.Close();
                    NotificationService.AddToast("File Crypto", isEncrypted ? "Decrypted" : "Encrypted", Path.GetFileName(outPath));
                    PreviewPath(outPath);
                }
                catch
                {
                    NotificationService.AddToast("File Crypto", "Failed", "Wrong passphrase or unreadable file.");
                }
            };
            btns.Children.Add(cancelBtn);
            btns.Children.Add(okBtn);
            sp.Children.Add(btns);
            card.Child = sp;
            dlg.Content = card;
            pb.Focus();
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
            var cts = new System.Threading.CancellationTokenSource();
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

            string localIp = "127.0.0.1";
            try
            {
                localIp = System.Net.Dns.GetHostEntry(System.Net.Dns.GetHostName()).AddressList
                    .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a))
                    ?.ToString() ?? "127.0.0.1";
            }
            catch { }

            string url = $"http://{localIp}:{port}/{Uri.EscapeDataString(fileName)}";
            var qrImg = QrCodeHelper.GenerateQr(url, 220);

            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    while (!cts.Token.IsCancellationRequested)
                    {
                        var client = await listener.AcceptTcpClientAsync(cts.Token);
                        _ = System.Threading.Tasks.Task.Run(async () =>
                        {
                            try
                            {
                                using (client)
                                using (var stream = client.GetStream())
                                {
                                    byte[] buf = new byte[2048];
                                    _ = await stream.ReadAsync(buf, 0, buf.Length, cts.Token);
                                    var fi = new FileInfo(filePath);
                                    string header = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {fi.Length}\r\nContent-Disposition: attachment; filename=\"{fileName.Replace("\"", "")}\"\r\nConnection: close\r\n\r\n";
                                    byte[] hBytes = System.Text.Encoding.UTF8.GetBytes(header);
                                    await stream.WriteAsync(hBytes, 0, hBytes.Length, cts.Token);
                                    using var fs = File.OpenRead(filePath);
                                    await fs.CopyToAsync(stream, cts.Token);
                                }
                            }
                            catch { }
                        }, cts.Token);
                    }
                }
                catch { }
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
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16)
            };
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = $"Share: {fileName}", FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) });
            if (qrImg != null)
            {
                sp.Children.Add(new Border
                {
                    Background = System.Windows.Media.Brushes.White,
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(8),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = new Image { Source = qrImg, Width = 200, Height = 200 }
                });
            }
            sp.Children.Add(new TextBlock { Text = url, FontSize = 10.5, Foreground = ThemeEngine.TextSecondaryBrush, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 260, Margin = new Thickness(0, 8, 0, 10) });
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
            shareWin.Closed += (_, _) => { try { cts.Cancel(); listener.Stop(); } catch { } };
            shareWin.Show();
        }

        private async void BtnCopyHash_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_currentPath) || !File.Exists(_currentPath)) return;
            BtnCopyHash.IsEnabled = false;
            BtnCopyHash.Content = "Hashing...";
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
                BtnCopyHash.Content = "SHA-256";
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
                        row.Children.Add(new TextBlock { Text = Path.GetFileName(entry), Foreground = ThemeEngine.TextBrush, FontSize = 12.5 });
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
                BtnCrypto.Content = path.EndsWith(".sde", StringComparison.OrdinalIgnoreCase) ? "Decrypt" : "Encrypt";
                BtnCrypto.Visibility = Visibility.Visible;
                var fi = new FileInfo(path);
                string ext = fi.Extension.ToLowerInvariant();
                string sizeStr = FormatSize(fi.Length);
                string sha = ComputeShortSha256(fi);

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
                        TxtMetaFooter.Text = $"{bi.PixelWidth}×{bi.PixelHeight}  •  {sizeStr}  •  Modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}  •  SHA256: {sha}";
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
                        BtnMediaToggle.Content = "⏸ Pause";
                        BtnMediaMute.Content = "🔊 Mute";
                        TxtMetaFooter.Text = $"Media ({ext})  •  {sizeStr}  •  SHA256: {sha}";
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
                    TxtMetaFooter.Text = lineCount > 0
                        ? $"{lineCount} lines  •  {sizeStr}  •  Modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}  •  SHA256: {sha}"
                        : $"{sizeStr}  •  Modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}  •  SHA256: {sha}";
                }
                else
                {
                    TxtBinaryInfo.Text = $"{fi.Name}\nType: {ext}  •  Size: {sizeStr}\nModified: {fi.LastWriteTime:yyyy-MM-dd HH:mm:ss}\nSHA-256: {sha}";
                    TxtBinaryInfo.Visibility = Visibility.Visible;
                    TxtMetaFooter.Text = $"{sizeStr}  •  {path}";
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
                Win32ShellService.Launch(_currentPath);
                Hide();
            }
        }

        private void BtnMediaToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_mediaPlaying) { MediaPreview.Pause(); _mediaPlaying = false; BtnMediaToggle.Content = "▶ Play"; }
            else { MediaPreview.Play(); _mediaPlaying = true; BtnMediaToggle.Content = "⏸ Pause"; }
        }

        private void BtnMediaMute_Click(object sender, RoutedEventArgs e)
        {
            MediaPreview.IsMuted = !MediaPreview.IsMuted;
            BtnMediaMute.Content = MediaPreview.IsMuted ? "🔇 Unmute" : "🔊 Mute";
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            try { MediaPreview.Stop(); MediaPreview.Source = null; } catch { }
            Hide();
        }
    }
}
