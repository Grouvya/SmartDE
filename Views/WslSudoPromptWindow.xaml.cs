using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class WslSudoPromptWindow : Window
    {
        private readonly string _distro;
        private readonly string _execCommand;
        private readonly bool _isTerminal;
        private bool _showPassword;
        private bool _syncingPassword;
        private bool _verifying;
        private bool _cancelled;

        public WslSudoPromptWindow(string distro, string execCommand, bool isTerminal = false, string? displayName = null)
        {
            InitializeComponent();
            _distro = string.IsNullOrWhiteSpace(distro) ? "Ubuntu" : distro;
            _execCommand = execCommand;
            _isTerminal = isTerminal;

            string innerCmd = WslService.StripElevationWrapper(execCommand);
            TxtDistro.Text = $"WSL: {_distro}";
            TxtAppName.Text = string.IsNullOrWhiteSpace(displayName) ? innerCmd : displayName;
            TxtCommand.Text = $"sudo {innerCmd}";

            ApplyTheme();
            Action themeHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) =>
            {
                _cancelled = true;
                ThemeEngine.ThemeChanged -= themeHandler;
                _syncingPassword = true;
                PwdBox.Password = "";
                TxtVisiblePwd.Text = "";
                _syncingPassword = false;
            };

            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: !ThemeEngine.IsClassicRetroMode);
            };
            Loaded += (_, _) =>
            {
                PositionTopCenterBar();
                PwdBox.Focus();
            };
        }

        private void PositionTopCenterBar()
        {
            try
            {
                var wa = ContentAwareWindowHelper.GetWorkAreaDip(this);
                MinWidth = Math.Min(MinWidth, Math.Max(280, wa.Width - 32));
                MaxWidth = Math.Max(MinWidth, wa.Width - 32);
                Width = Math.Min(520, MaxWidth);
                MaxHeight = Math.Max(220, wa.Height - 32);
                UpdateLayout();
                Left = wa.Left + Math.Max(16, (wa.Width - ActualWidth) / 2.0);
                Top = wa.Top + Math.Max(18, Math.Min(96, (wa.Height - ActualHeight) * 0.22));
            }
            catch { }
        }

        private void ApplyTheme()
        {
            RootBorder.Background = ThemeEngine.PanelBgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            IconBadge.Background = Brushes.Transparent;

            DistroBadge.Background = ThemeEngine.SurfaceBrush;
            DistroBadge.BorderBrush = ThemeEngine.AccentBrush;
            TxtDistro.Foreground = ThemeEngine.AccentBrush;

            CmdCard.Background = ThemeEngine.SurfaceBrush;
            CmdCard.BorderBrush = ThemeEngine.BorderBrush;

            InputBar.Background = ThemeEngine.BgBrush;
            InputBar.BorderBrush = ThemeEngine.AccentBrush;

            var fg = ThemeEngine.TextBrush;
            var fgSec = ThemeEngine.TextSecondaryBrush;
            TxtTitle.Foreground = fg;
            TxtSubtitle.Foreground = fgSec;
            TxtAppName.Foreground = fg;
            TxtCommand.Foreground = fgSec;
            TxtPromptLabel.Foreground = ThemeEngine.AccentBrush;
            PwdBox.Foreground = fg;
            PwdBox.CaretBrush = fg;
            TxtVisiblePwd.Foreground = fg;
            TxtVisiblePwd.CaretBrush = fg;
            TxtPwdPlaceholder.Foreground = fgSec;
            TxtHint.Foreground = fgSec;

            BtnToggleShow.Background = ThemeEngine.SurfaceBrush;
            BtnToggleShow.Foreground = fg;
            BtnToggleShow.BorderBrush = ThemeEngine.BorderBrush;
            BtnClose.Background = ThemeEngine.SurfaceBrush;
            BtnClose.Foreground = fg;
            BtnClose.BorderBrush = ThemeEngine.BorderBrush;
            BtnCancel.Background = ThemeEngine.SurfaceBrush;
            BtnCancel.Foreground = fg;
            BtnCancel.BorderBrush = ThemeEngine.BorderBrush;

            BtnAuth.Background = ThemeEngine.AccentBrush;
            BtnAuth.Foreground = ThemeEngine.ContrastOnAccentBrush;
        }

        private string GetCurrentPassword() => _showPassword ? TxtVisiblePwd.Text : PwdBox.Password;

        private void UpdatePlaceholder()
        {
            TxtPwdPlaceholder.Visibility = string.IsNullOrEmpty(GetCurrentPassword())
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void PwdBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (_syncingPassword) return;
            // Do not mirror plaintext password into TxtVisiblePwd while hidden.
            UpdatePlaceholder();
        }

        private void TxtVisiblePwd_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            if (_syncingPassword) return;
            _syncingPassword = true;
            PwdBox.Password = TxtVisiblePwd.Text;
            _syncingPassword = false;
            UpdatePlaceholder();
        }

        private void BtnToggleShow_Click(object sender, RoutedEventArgs e)
        {
            _showPassword = !_showPassword;
            IconToggleShow.Source = new System.Windows.Media.Imaging.BitmapImage(new System.Uri($"pack://application:,,,/Assets/FileManager/{(_showPassword ? "fm-eye-off.png" : "fm-preview.png")}"));
            TxtToggleShow.Text = _showPassword ? "Hide" : "Show";
            _syncingPassword = true;
            try
            {
                if (_showPassword)
                {
                    TxtVisiblePwd.Text = PwdBox.Password;
                    PwdBox.Visibility = Visibility.Collapsed;
                    TxtVisiblePwd.Visibility = Visibility.Visible;
                    TxtVisiblePwd.Focus();
                    TxtVisiblePwd.CaretIndex = TxtVisiblePwd.Text.Length;
                }
                else
                {
                    PwdBox.Password = TxtVisiblePwd.Text;
                    TxtVisiblePwd.Text = "";
                    TxtVisiblePwd.Visibility = Visibility.Collapsed;
                    PwdBox.Visibility = Visibility.Visible;
                    PwdBox.Focus();
                }
            }
            finally
            {
                _syncingPassword = false;
            }
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }

        private void PwdInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                _ = AuthenticateAndLaunchAsync();
            }
        }

        private void BtnAuth_Click(object sender, RoutedEventArgs e) => _ = AuthenticateAndLaunchAsync();

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();

        private async Task AuthenticateAndLaunchAsync()
        {
            if (_verifying) return;
            _verifying = true;
            string pwd = GetCurrentPassword();

            BtnAuth.IsEnabled = false;
            TxtBtnAuthLabel.Text = "Authenticating...";
            PwdBox.IsEnabled = false;
            TxtVisiblePwd.IsEnabled = false;
            TxtError.Visibility = Visibility.Collapsed;

            try
            {
                var (ok, errMsg) = await Task.Run(() => WslService.VerifySudoPassword(_distro, pwd));
                if (_cancelled || !IsLoaded) return;
                if (!ok)
                {
                    TxtError.Text = string.IsNullOrWhiteSpace(errMsg)
                        ? $"Incorrect sudo password for {_distro}. Please try again."
                        : errMsg;
                    TxtError.Foreground = ThemeEngine.DangerBrush;
                    TxtError.Visibility = Visibility.Visible;

                    _syncingPassword = true;
                    PwdBox.Password = "";
                    TxtVisiblePwd.Text = "";
                    _syncingPassword = false;
                    UpdatePlaceholder();
                    return;
                }

                // Authenticated — launch the WSL app with sudo
                bool launched = await Task.Run(() => WslService.LaunchWslAppWithSudo(_distro, _execCommand, pwd, _isTerminal));
                if (!launched)
                {
                    TxtError.Text = "The administrator app could not be launched.";
                    TxtError.Foreground = ThemeEngine.DangerBrush;
                    TxtError.Visibility = Visibility.Visible;
                    return;
                }
                if (!_cancelled && IsLoaded) Close();
            }
            catch (Exception ex)
            {
                TxtError.Text = $"Authentication error: {ex.Message}";
                TxtError.Foreground = ThemeEngine.DangerBrush;
                TxtError.Visibility = Visibility.Visible;
            }
            finally
            {
                _verifying = false;
                BtnAuth.IsEnabled = true;
                TxtBtnAuthLabel.Text = "Authenticate & Launch";
                PwdBox.IsEnabled = true;
                TxtVisiblePwd.IsEnabled = true;
                if (IsVisible)
                {
                    if (_showPassword) TxtVisiblePwd.Focus();
                    else PwdBox.Focus();
                }
            }
        }
    }
}
