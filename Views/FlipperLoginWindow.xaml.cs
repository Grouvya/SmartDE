using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class FlipperLoginWindow : Window
    {
        private readonly DispatcherTimer _pollTimer;
        private bool _initializing = true;

        public FlipperLoginWindow()
        {
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this);
            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };

            ChkLockOnUnplug.IsChecked = ConfigService.Current.FlipperLockOnUnplug;
            _initializing = false;

            ApplyTheme();
            ThemeEngine.ThemeChanged += () => Dispatcher.BeginInvoke(ApplyTheme);

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _pollTimer.Tick += (_, _) => RefreshStatus();
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible) { RefreshStatus(); _pollTimer.Start(); }
                else _pollTimer.Stop();
            };
        }

        public void OpenWindow()
        {
            RefreshStatus();
            Show();
            UiAnimationHelper.AnimateFlyoutIn(this);
            Activate();
        }

        public void ApplyTheme()
        {
            RootBorder.Background = ThemeEngine.PanelBgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            StatusCard.Background = ThemeEngine.SurfaceBrush;
            StatusCard.BorderBrush = ThemeEngine.BorderBrush;
            OptionsCard.Background = ThemeEngine.SurfaceBrush;
            OptionsCard.BorderBrush = ThemeEngine.BorderBrush;

            var fg = ThemeEngine.TextBrush;
            var fgSec = ThemeEngine.TextSecondaryBrush;
            TxtTitle.Foreground = fg;
            TxtDeviceState.Foreground = fg;
            TxtDeviceDetail.Foreground = fgSec;
            TxtCredStatus.Foreground = fgSec;
            ChkLockOnUnplug.Foreground = fg;

            // BtnScanUsb / BtnLockNow / BtnLaunchFull use the shared
            // SecondaryButtonStyle / PrimaryButtonStyle (App.xaml) and follow
            // the theme accent via DynamicResource — no per-button colours here.
            BtnClose.Background = ThemeEngine.SurfaceBrush;
            BtnClose.Foreground = fg;
            BtnClose.BorderBrush = ThemeEngine.BorderBrush;
        }

        private void RefreshStatus()
        {
            var st = FlipperLoginService.DetectDevice();
            if (st.IsConnected)
            {
                TxtDeviceState.Text = $"Connected • {st.Mode}";
                TxtDeviceState.Foreground = ThemeEngine.SuccessBrush;
                string extra = !string.IsNullOrEmpty(st.ComPort) ? $" ({st.ComPort})" : (!string.IsNullOrEmpty(st.VidPid) ? $" [{st.VidPid}]" : "");
                TxtDeviceDetail.Text = $"{st.Product}{extra}";
            }
            else
            {
                TxtDeviceState.Text = "Disconnected";
                TxtDeviceState.Foreground = ThemeEngine.TextBrush;
                TxtDeviceDetail.Text = "Connect Flipper Zero via USB or FIDO U2F mode.";
            }

            bool credOk = FlipperLoginService.IsCredentialProviderInstalled();
            TxtCredStatus.Text = credOk
                ? "Windows Credential Provider: Installed"
                : "Windows Credential Provider: Not registered (use Full Manager as Admin to register)";
        }

        private void ChkLockOnUnplug_Changed(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            ConfigService.Current.FlipperLockOnUnplug = ChkLockOnUnplug.IsChecked == true;
            ConfigService.Save();
        }

        private void BtnScanUsb_Click(object sender, RoutedEventArgs e) => RefreshStatus();
        private void BtnLockNow_Click(object sender, RoutedEventArgs e) { Hide(); Win32ShellService.LockScreen(); }

        private void BtnLaunchFull_Click(object sender, RoutedEventArgs e)
        {
            string? exe = FlipperLoginService.FindFullFlipperLoginExe();
            if (!string.IsNullOrEmpty(exe))
            {
                Win32ShellService.Launch(exe);
                Hide();
            }
            else
            {
                NotificationService.AddToast("Flipper Login", "Full Manager Not Found", "FlipperLogin.exe was not found on disk.");
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Hide();
    }
}
