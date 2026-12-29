using System.Windows;
using System.Windows.Input;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class PowerOverlayWindow : Window
    {
        public PowerOverlayWindow()
        {
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this);
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: true);
            };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    var up = System.TimeSpan.FromMilliseconds(System.Environment.TickCount64);
                    TxtUptime.Text = up.TotalHours >= 1
                        ? $"OS Uptime: {(int)up.TotalHours}h {up.Minutes}m"
                        : $"OS Uptime: {up.Minutes}m";
                    UiAnimationHelper.AnimateFadeIn(this, 130);
                }
            };
            Deactivated += (_, _) => Hide();
            Action themeHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) => ThemeEngine.ThemeChanged -= themeHandler;
            ApplyTheme();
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
            TxtTitle.Foreground = ThemeEngine.TextBrush;
            TxtUptime.Foreground = ThemeEngine.TextSecondaryBrush;

            foreach (var b in new[] { BtnTaskMgr, BtnHibernate, BtnTimerShutdown, BtnTimerCancel, BtnCancel })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = ThemeEngine.TextBrush;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
            IconPowerTaskMgr.Source = EmptyStateCard.GetIcon("fm-process.png");
            IconPowerHibernate.Source = EmptyStateCard.GetIcon("fm-sleep.png");
            IconPowerTimer.Source = EmptyStateCard.GetIcon("fm-timer.png");
            IconPowerTimerCancel.Source = EmptyStateCard.GetIcon("fm-stop.png");
        }

        private void Window_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) Hide(); }
        private void BtnTaskMgr_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.OpenTaskManager(); }
        private void BtnHibernate_Click(object sender, RoutedEventArgs e)
        {
            Hide();
            try { using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shutdown.exe", "/h") { CreateNoWindow = true, UseShellExecute = false }); } catch { }
        }
        private void BtnTimerShutdown_Click(object sender, RoutedEventArgs e)
        {
            Hide();
            try
            {
                using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shutdown.exe", "/s /t 1800") { CreateNoWindow = true, UseShellExecute = false });
                NotificationService.AddToast("Power Timer", "Shutdown Scheduled", "PC will shut down in 30 minutes.");
            }
            catch { }
        }
        private void BtnTimerCancel_Click(object sender, RoutedEventArgs e)
        {
            Hide();
            try
            {
                using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shutdown.exe", "/a") { CreateNoWindow = true, UseShellExecute = false });
                NotificationService.AddToast("Power Timer", "Timer Cancelled", "Scheduled shutdown cancelled.");
            }
            catch { }
        }
        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Hide();
    }
}
