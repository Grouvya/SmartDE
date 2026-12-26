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
        private static readonly string[] TextExts =
        {
            ".txt", ".md", ".cs", ".json", ".xml", ".xaml", ".ps1", ".py", ".js", ".ts", ".tsx", ".jsx",
            ".html", ".css", ".log", ".ini", ".cfg", ".yaml", ".yml", ".toml", ".sh", ".bat", ".cmd", ".iss", ".csproj"
        };

        private string _currentPath = "";

        public QuickLookWindow()
        {
            InitializeComponent();
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape || e.Key == Key.Space)
                {
                    Hide();
                    e.Handled = true;
                }
            };
            ApplyTheme();
            ThemeEngine.ThemeChanged += () => Dispatcher.Invoke(ApplyTheme);
        }

        public void ApplyTheme()
        {
            RootBorder.Background = ThemeEngine.BlendedBgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            ContentCard.Background = ThemeEngine.SurfaceBrush;
            ContentCard.BorderBrush = ThemeEngine.BorderBrush;

            var fg = ThemeEngine.TextBrush;
            TxtFileName.Foreground = fg;
            TxtPreview.Foreground = fg;
            TxtBinaryInfo.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtMetaFooter.Foreground = ThemeEngine.TextSecondaryBrush;

            foreach (var b in new[] { BtnCopyHash, BtnOpenFile, BtnClose })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = fg;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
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
            TxtPreview.Visibility = Visibility.Collapsed;
            FolderPreviewScroll.Visibility = Visibility.Collapsed;
            TxtBinaryInfo.Visibility = Visibility.Collapsed;

            bool isDir = Directory.Exists(path);
            TxtFileName.Text = Path.GetFileName(path);
            if (string.IsNullOrEmpty(TxtFileName.Text)) TxtFileName.Text = path;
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
                        TxtMetaFooter.Text = $"{bi.PixelWidth}×{bi.PixelHeight}  •  {sizeStr}  •  Modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}  •  SHA256: {sha}";
                    }
                    catch
                    {
                        TxtBinaryInfo.Text = $"Unable to decode image.\n{sizeStr}";
                        TxtBinaryInfo.Visibility = Visibility.Visible;
                        TxtMetaFooter.Text = $"{sizeStr}  •  {path}";
                    }
                }
                else if (TextExts.Contains(ext) || fi.Length < 128 * 1024)
                {
                    try
                    {
                        using var sr = new StreamReader(path);
                        char[] buf = new char[65536];
                        int read = sr.Read(buf, 0, buf.Length);
                        TxtPreview.Text = new string(buf, 0, read) + (read == buf.Length ? "\n\n[Truncated at 64 KB]" : "");
                        TxtPreview.Visibility = Visibility.Visible;
                    }
                    catch
                    {
                        TxtBinaryInfo.Text = $"Binary / unreadable file ({ext})\n{sizeStr}";
                        TxtBinaryInfo.Visibility = Visibility.Visible;
                    }
                    TxtMetaFooter.Text = $"{sizeStr}  •  Modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}  •  SHA256: {sha}";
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

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Hide();
    }
}
