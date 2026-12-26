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
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: true);
            };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            IsVisibleChanged += (_, _) => { if (IsVisible) UiAnimationHelper.AnimateFadeIn(this, 130); };
            Deactivated += (_, _) => Hide();
            ThemeEngine.ThemeChanged += () => Dispatcher.BeginInvoke(ApplyTheme);
            ApplyTheme();
        }

        public void ApplyTheme()
        {
            RootBorder.Background = ThemeEngine.BlendedBgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            TxtTitle.Foreground = ThemeEngine.TextBrush;

            foreach (var b in new[] { BtnLock, BtnSleep, BtnSignOut, BtnRestart, BtnShutdown, BtnTaskMgr, BtnCancel })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = ThemeEngine.TextBrush;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
            BtnLock.BorderBrush = ThemeEngine.AccentBrush;
            BtnSleep.BorderBrush = ThemeEngine.WarningBrush;
            BtnRestart.BorderBrush = ThemeEngine.DangerBrush;
            BtnShutdown.BorderBrush = ThemeEngine.DangerBrush;
            BtnShutdown.Foreground = ThemeEngine.DangerBrush;
        }

        private void Window_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) Hide(); }
        private void BtnLock_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.LockScreen(); }
        private void BtnSleep_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.Sleep(); }
        private void BtnSignOut_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.SignOut(); }
        private void BtnRestart_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.Restart(); }
        private void BtnShutdown_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.Shutdown(); }
        private void BtnTaskMgr_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.OpenTaskManager(); }
        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Hide();
    }
}
