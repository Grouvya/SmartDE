using System.Windows;
using FlipperLogin.Core.Security;
using FlipperLogin.Core.Services;

namespace FlipperLogin.App.Views;

public partial class CredentialSetupDialog : Window
{
    private readonly FlipperLoginBackend _backend;
    private readonly bool _hasPin;

    public CredentialSetupDialog(FlipperLoginBackend backend)
    {
        InitializeComponent();
        _backend = backend;
        _hasPin = DpapiVault.HasWindowsHelloPin();

        if (_hasPin)
        {
            PinRadio.Content = "Windows Hello PIN (Detected)";
            PinRadio.IsChecked = true;
        }
        else
        {
            PasswordRadio.IsChecked = true;
        }

        UpdateFieldLabels();
        if (FlipperThemeHost.CurrentTheme != null)
            ApplyHostTheme(FlipperThemeHost.CurrentTheme);
        FlipperThemeHost.ThemeUpdated += OnHostThemeUpdated;
        Closed += (_, _) => FlipperThemeHost.ThemeUpdated -= OnHostThemeUpdated;
        KeyDown += (_, ke) => { if (ke.Key == System.Windows.Input.Key.Escape) { TryCloseDialog(false); } };
        FlipperThemeHost.CurrentTheme?.AttachHostWindow?.Invoke(this);
        Loaded += (_, _) => SecretInput.Focus();
    }

    private void TryCloseDialog(bool result)
    {
        try { DialogResult = result; }
        catch { try { Close(); } catch { } }
    }

    private void OnHostThemeUpdated(FlipperHostThemeSnapshot theme) => Dispatcher.BeginInvoke(() => ApplyHostTheme(theme));

    private void ApplyHostTheme(FlipperHostThemeSnapshot theme)
    {
        FlipperThemeHost.ApplySnapshotToResources(Resources, theme);
        FlipperThemeHost.ApplyChromeBorderStyle(RootBorder, HeaderStrip, HeaderTitleText, theme);
    }

    private void HeaderStrip_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
            try { DragMove(); } catch { }
    }

    private bool IsPinSelected => PinRadio.IsChecked == true;

    private void CredKind_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        UpdateFieldLabels();
    }

    private void UpdateFieldLabels()
    {
        if (IsPinSelected)
        {
            AccountLabel.Text = $"Windows Hello PIN for {_backend.Domain}\\{_backend.Username}";
            ConfirmPinPanel.Visibility = Visibility.Visible;
            SaveBtn.Content = "Save PIN";
        }
        else
        {
            AccountLabel.Text = $"Windows Password for {_backend.Domain}\\{_backend.Username}";
            ConfirmPinPanel.Visibility = Visibility.Collapsed;
            SaveBtn.Content = "Verify & Save";
        }
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        string secret = SecretInput.Password;

        if (string.IsNullOrEmpty(secret))
        {
            ErrorText.Text = IsPinSelected ? "Enter your Windows Hello PIN." : "Enter your Windows account password.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        if (IsPinSelected && secret != ConfirmPinInput.Password)
        {
            ErrorText.Text = "PIN entries do not match. Please re-enter your Windows Hello PIN.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            _backend.SaveWindowsCredential(
                secret,
                IsPinSelected ? CredentialSecretKind.Pin : CredentialSecretKind.Password);
            TryCloseDialog(true);
        }
        catch (Exception ex)
        {
            ErrorText.Text = ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        TryCloseDialog(false);
    }
}
