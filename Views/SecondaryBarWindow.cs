using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public class SecondaryBarWindow : Window
    {
        private const double BarHeight = 48;
        public bool AllowHostClose { get; set; }
        private readonly Border _root;
        private readonly TextBlock _clockTxt;
        private readonly TextBlock _screenTxt;

        public SecondaryBarWindow(System.Windows.Forms.Screen screen, int monitorNumber)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            ShowActivated = false;
            Height = BarHeight;

            var leftRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            leftRow.Children.Add(new Image { Source = ColorfulIconHelper.GetAppLogo(), Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            _screenTxt = new TextBlock
            {
                Text = $"Workspace {monitorNumber}",
                FontSize = 16.25,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            leftRow.Children.Add(_screenTxt);

            _clockTxt = new TextBlock
            {
                Text = DateTime.Now.ToString("HH:mm"),
                FontSize = 16.25,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };

            var sysTxt = new TextBlock
            {
                Text = "",
                FontSize = 14.375,
                VerticalAlignment = VerticalAlignment.Center
            };
            var batIcon = EmptyStateCard.MakeIcon("fm-battery.png", 13);
            batIcon.Margin = new Thickness(8, 0, 4, 0);
            batIcon.Visibility = Visibility.Collapsed;
            var batTxt = new TextBlock
            {
                Text = "",
                FontSize = 14.375,
                VerticalAlignment = VerticalAlignment.Center
            };
            var sysRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 16, 0)
            };
            sysRow.Children.Add(sysTxt);
            sysRow.Children.Add(batIcon);
            sysRow.Children.Add(batTxt);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(sysRow, 1);
            Grid.SetColumn(_clockTxt, 2);
            grid.Children.Add(leftRow);
            grid.Children.Add(sysRow);
            grid.Children.Add(_clockTxt);

            _root = new Border
            {
                CornerRadius = new CornerRadius(0),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Margin = new Thickness(0),
                Padding = new Thickness(14, 0, 14, 0),
                Child = grid
            };
            Content = _root;

            Closing += (_, e) => { if (!AllowHostClose && !App.IsShuttingDown) e.Cancel = true; };
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: true);
            };
            var bounds = screen.Bounds;
            MonitorPlacement.Pin(this, () => MonitorPlacement.EdgeStrip(bounds, BarHeight, MonitorPlacement.GetScale(bounds), bottom: false));

            ApplyTheme();
            Action themeHandler = () => Dispatcher.BeginInvoke(() => { ApplyTheme(); sysTxt.Foreground = ThemeEngine.TextSecondaryBrush; batTxt.Foreground = ThemeEngine.TextSecondaryBrush; });
            ThemeEngine.ThemeChanged += themeHandler;

            bool? lastCharging = null;
            void UpdateSys()
            {
                string clock = DateTime.Now.ToString("HH:mm  ddd d");
                if (_clockTxt.Text != clock) _clockTxt.Text = clock;
                try
                {
                    var ps = System.Windows.Forms.SystemInformation.PowerStatus;
                    sysTxt.Foreground = ThemeEngine.TextSecondaryBrush;
                    sysTxt.Text = ThemeEngine.CurrentTheme;
                    // Unknown (255) includes the NoSystemBattery bit; 255% is also reported for unknown charge.
                    if (ps.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) || ps.BatteryLifePercent > 1)
                    {
                        batIcon.Visibility = Visibility.Collapsed;
                        batTxt.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        int bat = (int)Math.Round(ps.BatteryLifePercent * 100);
                        bool charging = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                        if (lastCharging != charging)
                        {
                            lastCharging = charging;
                            batIcon.Source = EmptyStateCard.MakeIcon(charging ? "fm-bolt.png" : "fm-battery.png", 13).Source;
                        }
                        batIcon.Visibility = Visibility.Visible;
                        batTxt.Visibility = Visibility.Visible;
                        batTxt.Foreground = ThemeEngine.TextSecondaryBrush;
                        batTxt.Text = $"{bat}%";
                    }
                }
                catch { }
            }
            UpdateSys();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => UpdateSys();
            timer.Start();
            Closed += (_, _) =>
            {
                timer.Stop();
                ThemeEngine.ThemeChanged -= themeHandler;
            };
        }

        public void CloseForDisplayChange()
        {
            AllowHostClose = true;
            Close();
        }

        public void ApplyTheme()
        {
            _root.Background = ThemeEngine.BlendedBgBrush;
            _root.BorderBrush = ThemeEngine.BorderBrush;
            _screenTxt.Foreground = ThemeEngine.TextSecondaryBrush;
            _clockTxt.Foreground = ThemeEngine.TextBrush;
        }
    }
}
