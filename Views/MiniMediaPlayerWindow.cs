using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public class MiniMediaPlayerWindow : Window
    {
        private readonly Border _root;
        private readonly TextBlock _track;
        private readonly TextBlock _artist;
        private readonly Image _artImg;
        private readonly DispatcherTimer _timer;

        public MiniMediaPlayerWindow()
        {
            Title = "Mini Media Player";
            Width = 380;
            Height = 112;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;

            var wa = ContentAwareWindowHelper.GetWorkAreaDip(this);
            Left = Math.Max(wa.Left + 12, wa.Right - Width - 20);
            Top = Math.Max(wa.Top + 6, Win32ShellService.EffectiveTopBarHeightDip + 8);

            _root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 14),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(4),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 16, ShadowDepth = 4, Opacity = 0.45 }
            };

            var mainGrid = new Grid();
            mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _artImg = new Image { Width = 52, Height = 52, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(_artImg, BitmapScalingMode.HighQuality);
            var artBorder = new Border
            {
                Width = 52,
                Height = 52,
                CornerRadius = new CornerRadius(8),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _artImg
            };
            mainGrid.Children.Add(artBorder);

            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(stack, 1);
            mainGrid.Children.Add(stack);

            var top = new Grid { Margin = new Thickness(0, 0, 0, 4), Cursor = Cursors.SizeAll, Background = Brushes.Transparent };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _root.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
            var textStack = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            _track = new TextBlock { Text = "Media Controls", FontSize = 14.375, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            _artist = new TextBlock { Text = "", FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
            textStack.Children.Add(_track);
            textStack.Children.Add(_artist);
            var hdrBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
            double[] opacities = { 1.0, 0.75, 0.55 };
            int opIdx = 0;
            var opBtn = new Button { Content = "100%", FontSize = 11.875, Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(0, 0, 4, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = "Cycle player opacity" };
            opBtn.Click += (_, _) => { opIdx = (opIdx + 1) % opacities.Length; _root.Opacity = opacities[opIdx]; opBtn.Content = $"{Math.Round(opacities[opIdx] * 100)}%"; };
            var minBtn = new Button { Content = EmptyStateCard.MakeIcon("fm-minimize.png", 10), Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 4, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = "Minimize" };
            // With no taskbar button, a minimized player would be stranded; hiding lets "Pop Out" bring it back.
            minBtn.Click += (_, _) => Hide();
            var close = new Button { Content = EmptyStateCard.MakeIcon("fm-close.png", 10), Padding = new Thickness(2), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, ToolTip = "Close" };
            close.Click += (_, _) => Close();
            hdrBtns.Children.Add(opBtn);
            hdrBtns.Children.Add(minBtn);
            hdrBtns.Children.Add(close);
            Grid.SetColumn(hdrBtns, 1);
            top.Children.Add(textStack);
            top.Children.Add(hdrBtns);
            stack.Children.Add(top);

            var controls = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
            (Button Btn, Image Img) MakeCtrl(string fmFile, string tip, Action act)
            {
                var img = EmptyStateCard.MakeIcon(fmFile, 14);
                var b = new Button { Content = img, ToolTip = tip, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(2, 0, 2, 0), BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                b.Click += (_, _) => act();
                return (b, img);
            }
            var (bPrev, imgPrev) = MakeCtrl("fm-prev.png", "Previous track", MediaService.PrevTrack);
            var (bPlay, imgPlay) = MakeCtrl("fm-play.png", "Play / Pause", MediaService.PlayPause);
            var (bNext, imgNext) = MakeCtrl("fm-next.png", "Next track", MediaService.NextTrack);
            controls.Children.Add(bPrev);
            controls.Children.Add(bPlay);
            controls.Children.Add(bNext);
            stack.Children.Add(controls);

            _root.Child = mainGrid;
            Content = _root;

            string playIcon = "fm-play.png";
            void ApplyTheme()
            {
                _root.CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 14);
                _root.Background = ThemeEngine.BlendedBgBrush;
                _root.BorderBrush = ThemeEngine.BorderBrush;
                _track.Foreground = ThemeEngine.TextBrush;
                _artist.Foreground = ThemeEngine.TextSecondaryBrush;
                opBtn.Foreground = ThemeEngine.TextSecondaryBrush;
                minBtn.Foreground = ThemeEngine.TextSecondaryBrush;
                close.Foreground = ThemeEngine.TextSecondaryBrush;
                imgPrev.Source = EmptyStateCard.GetIcon("fm-prev.png");
                imgPlay.Source = EmptyStateCard.GetIcon(playIcon);
                imgNext.Source = EmptyStateCard.GetIcon("fm-next.png");
                foreach (var b in new[] { bPrev, bPlay, bNext })
                {
                    b.Background = ThemeEngine.SurfaceBrush;
                    b.Foreground = ThemeEngine.TextBrush;
                    b.BorderBrush = ThemeEngine.BorderBrush;
                }
            }

            void RefreshMedia()
            {
                var info = MediaService.GetNowPlayingInfo();
                var smtc = MediaService.GetCachedSmtc();
                string icon = smtc.HasSession && smtc.IsPlaying ? "fm-pause.png" : "fm-play.png";
                if (icon != playIcon) { playIcon = icon; imgPlay.Source = EmptyStateCard.GetIcon(icon); }
                if (smtc.HasSession)
                {
                    _track.Text = !string.IsNullOrWhiteSpace(smtc.Title) ? smtc.Title : info.Label;
                    _artist.Text = smtc.Artist;
                    _artist.Visibility = string.IsNullOrWhiteSpace(smtc.Artist) || string.Equals(_track.Text, smtc.Artist, StringComparison.Ordinal) ? Visibility.Collapsed : Visibility.Visible;
                    _artImg.Source = smtc.Thumbnail ?? info.Icon;
                }
                else
                {
                    _track.Text = info.HasMedia ? info.Label : "Media Controls";
                    _artist.Visibility = Visibility.Collapsed;
                    _artImg.Source = info.Icon;
                }
                _track.ToolTip = _track.Text;
                artBorder.Visibility = _artImg.Source == null ? Visibility.Collapsed : Visibility.Visible;
            }

            VolumeOsdWindow? osd = null;
            MouseWheel += (_, e) =>
            {
                if (e.Delta == 0) return;
                var (vol, muted) = AudioService.GetMasterVolume();
                if (!AudioService.HasMasterVolume) return;
                int next = Math.Clamp(vol + (e.Delta > 0 ? 4 : -4), 0, 100);
                if (muted && e.Delta > 0) { AudioService.SetMute(false); muted = false; }
                AudioService.SetMasterVolume(next);
                var applied = AudioService.GetMasterVolume();
                (osd ??= new VolumeOsdWindow()).ShowVolume(applied.Percent, applied.IsMuted);
            };
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) Close();
                else if (e.Key == Key.Space && Keyboard.FocusedElement is not Button) { e.Handled = true; MediaService.PlayPause(); }
            };

            void PlaceOnCursorMonitor()
            {
                var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
                var wa = screen.WorkingArea;
                double scale = MonitorPlacement.GetScale(screen.Bounds);
                int w = Math.Max(1, (int)Math.Round(Width * scale));
                int h = Math.Max(1, (int)Math.Round(Height * scale));
                int inset = Math.Max(1, (int)Math.Round(20 * scale));
                int reservedTop = screen.Primary
                    ? screen.Bounds.Top + (int)Math.Round(Win32ShellService.EffectiveTopBarHeightDip * scale)
                    : screen.Bounds.Top + (int)Math.Round(48 * scale);
                int left = Math.Max(wa.Left + inset, wa.Right - w - inset);
                int top = Math.Max(wa.Top, reservedTop) + Math.Max(1, (int)Math.Round(8 * scale));
                if (top + h > wa.Bottom - inset) top = Math.Max(wa.Top + inset, wa.Bottom - h - inset);
                MonitorPlacement.Place(this, new System.Drawing.Rectangle(left, top, w, h));
            }

            ApplyTheme();
            Action themeHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += themeHandler;
            Action mediaHandler = () => Dispatcher.BeginInvoke(RefreshMedia);
            MediaService.Changed += mediaHandler;
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                PlaceOnCursorMonitor();
            };

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _timer.Tick += (_, _) => RefreshMedia();
            Loaded += (_, _) => { RefreshMedia(); _timer.Start(); UiAnimationHelper.AnimatePopIn(this, 140); };
            IsVisibleChanged += (_, _) =>
            {
                if (!IsLoaded) return;
                if (IsVisible) { RefreshMedia(); _timer.Start(); } else _timer.Stop();
            };
            Closed += (_, _) =>
            {
                _timer.Stop();
                ThemeEngine.ThemeChanged -= themeHandler;
                MediaService.Changed -= mediaHandler;
            };
        }
    }
}
