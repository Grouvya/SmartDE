using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class EmojiFolderIconWindow : Window
    {
        public event Action? FolderIconApplied;

        private string _selectedEmoji = "📁";
        private string? _selectedBgHex = null;

        private static readonly (string Label, string? Hex)[] BadgeOptions =
        {
            ("Transparent", null),
            ("Accent", "#38BDF8"),
            ("Dark Slate", "#1E293B"),
            ("Emerald", "#10B981"),
            ("Violet", "#8B5CF6"),
            ("Rose", "#F43F5E"),
            ("Amber", "#F59E0B")
        };

        public EmojiFolderIconWindow()
        {
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this, preferredWidth: 700, preferredHeight: 580);
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };

            foreach (var (label, _) in BadgeOptions) CmbBadgeColor.Items.Add(label);
            CmbBadgeColor.SelectedIndex = 0;

            ApplyTheme();
            ThemeEngine.ThemeChanged += () => Dispatcher.BeginInvoke(ApplyTheme);
            RenderEmojis("");
            UpdatePreview();
        }

        public void OpenForFolder(string? folderPath = null)
        {
            if (!string.IsNullOrWhiteSpace(folderPath) && System.IO.Directory.Exists(folderPath))
                TxtFolderPath.Text = folderPath;

            Topmost = true;
            UiAnimationHelper.AnimatePopIn(this, 130);
            Show();
            Activate();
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
                : new System.Windows.Media.Effects.DropShadowEffect { Color = System.Windows.Media.Colors.Black, BlurRadius = 22, ShadowDepth = 5, Opacity = 0.45 };
            TargetCard.Background = ThemeEngine.SurfaceBrush;
            TargetCard.BorderBrush = ThemeEngine.BorderBrush;
            PreviewBorder.Background = ThemeEngine.BgBrush;
            PreviewBorder.BorderBrush = ThemeEngine.BorderBrush;
            GridBorder.Background = ThemeEngine.SurfaceBrush;
            GridBorder.BorderBrush = ThemeEngine.BorderBrush;

            var fg = ThemeEngine.TextBrush;
            var fgSec = ThemeEngine.TextSecondaryBrush;
            TxtTitle.Foreground = fg;
            LblFolder.Foreground = fgSec;
            LblBadge.Foreground = fgSec;
            LblRecent.Foreground = fgSec;
            TxtStatus.Foreground = fgSec;

            TxtFolderPath.Background = ThemeEngine.BgBrush;
            TxtFolderPath.Foreground = fg;
            TxtFolderPath.BorderBrush = ThemeEngine.BorderBrush;
            TxtEmojiSearch.Background = ThemeEngine.SurfaceBrush;
            TxtEmojiSearch.Foreground = fg;
            TxtEmojiSearch.BorderBrush = ThemeEngine.BorderBrush;

            foreach (var b in new[] { BtnClose, BtnBrowseFolder, BtnOpenFolder, BtnResetIcon })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = fg;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
            BtnApplyIcon.Background = ThemeEngine.AccentBrush;
            BtnApplyIcon.Foreground = ThemeEngine.ContrastOnAccentBrush;
            BtnApplyIcon.BorderBrush = ThemeEngine.AccentBrush;
            RenderRecentEmojis();
        }

        private void RenderRecentEmojis()
        {
            RecentEmojiPanel.Children.Clear();
            var recent = ConfigService.Current.RecentFolderEmojis;
            if (recent == null || recent.Count == 0)
            {
                RecentSection.Visibility = Visibility.Collapsed;
                return;
            }
            RecentSection.Visibility = Visibility.Visible;
            foreach (var emoji in recent)
            {
                string captured = emoji;
                var btn = new Button
                {
                    Content = captured,
                    FontFamily = new FontFamily("Segoe UI Emoji"),
                    FontSize = 19,
                    Width = 36,
                    Height = 36,
                    Margin = new Thickness(3),
                    Background = captured == _selectedEmoji ? ThemeEngine.AccentBrush : ThemeEngine.BgBrush,
                    BorderBrush = captured == _selectedEmoji ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                btn.Click += (_, _) =>
                {
                    _selectedEmoji = captured;
                    UpdatePreview();
                    RenderRecentEmojis();
                    RenderEmojis(TxtEmojiSearch.Text);
                };
                RecentEmojiPanel.Children.Add(btn);
            }
        }

        private void RenderEmojis(string query)
        {
            EmojiPanel.Children.Clear();
            foreach (var emoji in EmojiFolderIconService.Search(query))
            {
                string captured = emoji;
                var btn = new Button
                {
                    Content = captured,
                    FontFamily = new FontFamily("Segoe UI Emoji"),
                    FontSize = 24,
                    Width = 46,
                    Height = 46,
                    Margin = new Thickness(3),
                    Background = captured == _selectedEmoji ? ThemeEngine.AccentBrush : ThemeEngine.BgBrush,
                    BorderBrush = captured == _selectedEmoji ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                btn.Click += (_, _) =>
                {
                    _selectedEmoji = captured;
                    UpdatePreview();
                    RenderRecentEmojis();
                    RenderEmojis(TxtEmojiSearch.Text);
                };
                EmojiPanel.Children.Add(btn);
            }
        }

        private void UpdatePreview()
        {
            ImgPreview.Source = EmojiFolderIconService.RenderEmojiBitmap(_selectedEmoji, 64, _selectedBgHex);
        }

        private void TxtEmojiSearch_TextChanged(object sender, TextChangedEventArgs e) => RenderEmojis(TxtEmojiSearch.Text);

        private void CmbBadgeColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            int idx = CmbBadgeColor.SelectedIndex;
            if (idx >= 0 && idx < BadgeOptions.Length)
            {
                _selectedBgHex = BadgeOptions[idx].Hex;
                UpdatePreview();
            }
        }

        private void BtnBrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog();
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                TxtFolderPath.Text = dlg.SelectedPath;
        }

        private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            string folder = TxtFolderPath.Text.Trim();
            if (string.IsNullOrWhiteSpace(folder) || !System.IO.Directory.Exists(folder))
            {
                TxtStatus.Text = "Please choose a valid folder first.";
                return;
            }
            Win32ShellService.Launch("explorer.exe", $"\"{folder}\"");
        }

        private void BtnApplyIcon_Click(object sender, RoutedEventArgs e)
        {
            string folder = TxtFolderPath.Text.Trim();
            if (string.IsNullOrWhiteSpace(folder) || !System.IO.Directory.Exists(folder))
            {
                TxtStatus.Text = "Please choose a valid folder first.";
                return;
            }
            try
            {
                EmojiFolderIconService.ApplyEmojiToFolder(folder, _selectedEmoji, _selectedBgHex);
                var recent = ConfigService.Current.RecentFolderEmojis;
                recent.Remove(_selectedEmoji);
                recent.Insert(0, _selectedEmoji);
                if (recent.Count > 8) recent.RemoveRange(8, recent.Count - 8);
                ConfigService.Save();
                RenderRecentEmojis();
                TxtStatus.Text = $"Applied {_selectedEmoji} to {System.IO.Path.GetFileName(folder)}!";
                NotificationService.AddToast("Emoji Folder Icon", "Folder Icon Updated", $"{_selectedEmoji} applied to {System.IO.Path.GetFileName(folder)}");
                FolderIconApplied?.Invoke();
            }
            catch (Exception ex)
            {
                TxtStatus.Text = $"Error: {ex.Message}";
            }
        }

        private void BtnResetIcon_Click(object sender, RoutedEventArgs e)
        {
            string folder = TxtFolderPath.Text.Trim();
            if (string.IsNullOrWhiteSpace(folder) || !System.IO.Directory.Exists(folder)) return;
            EmojiFolderIconService.ResetFolderIcon(folder);
            TxtStatus.Text = "Restored default folder icon.";
            NotificationService.AddToast("Emoji Folder Icon", "Folder Icon Restored", System.IO.Path.GetFileName(folder));
            FolderIconApplied?.Invoke();
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                var dirs = Array.FindAll(files, System.IO.Directory.Exists);
                if (dirs.Length == 1)
                {
                    TxtFolderPath.Text = dirs[0];
                }
                else if (dirs.Length > 1)
                {
                    TxtFolderPath.Text = dirs[0];
                    int ok = 0;
                    foreach (var d in dirs)
                    {
                        try { EmojiFolderIconService.ApplyEmojiToFolder(d, _selectedEmoji, _selectedBgHex); ok++; } catch { }
                    }
                    TxtStatus.Text = $"Applied {_selectedEmoji} to {ok} dropped folder(s)!";
                    NotificationService.AddToast("Emoji Folder Icon", "Batch Applied", $"{_selectedEmoji} applied to {ok} folder(s).");
                    FolderIconApplied?.Invoke();
                }
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Hide();
    }
}
