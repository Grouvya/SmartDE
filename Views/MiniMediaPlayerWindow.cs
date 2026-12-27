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
            Width = 320;
            Height = 90;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;

            var wa = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                ?? new System.Drawing.Rectangle(0, 42, 1920, 1000);
            Left = Math.Max(20, wa.Right - Width - 20);
            Top = 54;

            _root = new Border
            {
                CornerRadius = new CornerRadius(14),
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

            var top = new Grid { Margin = new Thickness(0, 0, 0, 4), Cursor = Cursors.SizeAll };
            top.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
            var textStack = new StackPanel { Margin = new Thickness(0, 0, 22, 0) };
            _track = new TextBlock { Text = "Media Controls", FontSize = 11.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            _artist = new TextBlock { Text = "", FontSize = 10, TextTrimming = TextTrimming.CharacterEllipsis };
            textStack.Children.Add(_track);
            textStack.Children.Add(_artist);
            var close = new Button { Content = "✕", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand };
            close.Click += (_, _) => Close();
            top.Children.Add(textStack);
            top.Children.Add(close);
            stack.Children.Add(top);

            var controls = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
            Button MakeCtrl(string txt, Action act)
            {
                var b = new Button { Content = txt, Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(2, 0, 2, 0), BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                b.Click += (_, _) => act();
                return b;
            }
            var bPrev = MakeCtrl("⏮", MediaService.PrevTrack);
            var bPlay = MakeCtrl("⏯", MediaService.PlayPause);
            var bNext = MakeCtrl("⏭", MediaService.NextTrack);
            controls.Children.Add(bPrev);
            controls.Children.Add(bPlay);
            controls.Children.Add(bNext);
            stack.Children.Add(controls);

            _root.Child = mainGrid;
            Content = _root;

            void ApplyTheme()
            {
                _root.Background = ThemeEngine.BlendedBgBrush;
                _root.BorderBrush = ThemeEngine.AccentBrush;
                _track.Foreground = ThemeEngine.TextBrush;
                _artist.Foreground = ThemeEngine.TextSecondaryBrush;
                close.Foreground = ThemeEngine.TextSecondaryBrush;
                foreach (var b in new[] { bPrev, bPlay, bNext })
                {
                    b.Background = ThemeEngine.SurfaceBrush;
                    b.Foreground = ThemeEngine.TextBrush;
                    b.BorderBrush = ThemeEngine.BorderBrush;
                }
            }

            void RefreshMedia()
            {
                var smtc = MediaService.GetCachedSmtc();
                var info = MediaService.GetNowPlayingInfo();
                if (smtc.HasSession && !string.IsNullOrWhiteSpace(smtc.Title))
                {
                    _track.Text = smtc.Title;
                    _artist.Text = smtc.Artist;
                    _artist.Visibility = string.IsNullOrWhiteSpace(smtc.Artist) ? Visibility.Collapsed : Visibility.Visible;
                    _artImg.Source = smtc.Thumbnail ?? info.Icon;
                }
                else
                {
                    _track.Text = MediaService.GetNowPlayingLabel();
                    _artist.Visibility = Visibility.Collapsed;
                    _artImg.Source = info.Icon;
                }
            }

            MouseWheel += (_, e) =>
            {
                var (vol, _) = AudioService.GetMasterVolume();
                int next = Math.Clamp(vol + (e.Delta > 0 ? 4 : -4), 0, 100);
                AudioService.SetMasterVolume(next);
            };

            ApplyTheme();
            Action themeHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += themeHandler;
            SourceInitialized += (_, _) => Win32ShellService.PinToAllWorkspaces(this);

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _timer.Tick += (_, _) => RefreshMedia();
            Loaded += (_, _) => { RefreshMedia(); _timer.Start(); UiAnimationHelper.AnimatePopIn(this, 140); };
            Closed += (_, _) =>
            {
                _timer.Stop();
                ThemeEngine.ThemeChanged -= themeHandler;
            };
        }
    }
}
