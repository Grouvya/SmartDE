using System.Windows;
using FlipperLogin.Core.Models;
using FlipperLogin.Core.Services;

namespace FlipperLogin.App.Views;

public partial class RegisterDialog : Window
{
    private readonly FlipperLoginBackend _backend;
    private CancellationTokenSource? _cts;

    public KeyRecord? RegisteredKey { get; private set; }

    public RegisterDialog(FlipperLoginBackend backend, string suggestedLabel)
    {
        InitializeComponent();
        _backend = backend;
        LabelInput.Text = string.IsNullOrWhiteSpace(suggestedLabel) ? "Flipper Zero" : suggestedLabel;
        if (FlipperThemeHost.CurrentTheme != null)
            ApplyHostTheme(FlipperThemeHost.CurrentTheme);
        FlipperThemeHost.ThemeUpdated += OnHostThemeUpdated;
        Closed += (_, _) => FlipperThemeHost.ThemeUpdated -= OnHostThemeUpdated;
        KeyDown += (_, ke) => { if (ke.Key == System.Windows.Input.Key.Escape) CancelBtn_Click(this, new RoutedEventArgs()); };
        FlipperThemeHost.CurrentTheme?.AttachHostWindow?.Invoke(this);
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

    private void CancelAndDisposeCts()
    {
        var cts = Interlocked.Exchange(ref _cts, null);
        if (cts == null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private async void RegisterBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) return;
        string label = string.IsNullOrWhiteSpace(LabelInput.Text) ? "Flipper Zero" : LabelInput.Text.Trim();
        RegisterBtn.IsEnabled = false;
        LabelInput.IsEnabled = false;
        StatusTitle.Text = "Waiting for Flipper Zero...";
        StatusMessage.Text = "Press the OK button on your Flipper Zero now to confirm registration.";

        var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            var key = await _backend.RegisterFlipperKeyAsync(
                label,
                prompt => Dispatcher.BeginInvoke(() => { if (IsLoaded) StatusMessage.Text = prompt; }),
                cts.Token);

            RegisteredKey = key;
            try { DialogResult = true; } catch { try { Close(); } catch { } }
        }
        catch (TimeoutException ex)
        {
            if (IsLoaded)
            {
                StatusTitle.Text = "Timed Out";
                StatusMessage.Text = ex.Message;
            }
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded)
            {
                StatusTitle.Text = "Cancelled";
                StatusMessage.Text = "Registration was cancelled.";
            }
        }
        catch (Exception ex)
        {
            if (IsLoaded)
            {
                StatusTitle.Text = "Registration Failed";
                StatusMessage.Text = ex.Message;
            }
        }
        finally
        {
            if (IsLoaded)
            {
                RegisterBtn.IsEnabled = true;
                LabelInput.IsEnabled = true;
            }
            if (Interlocked.CompareExchange(ref _cts, null, cts) == cts)
            {
                try { cts.Dispose(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        CancelAndDisposeCts();
        try { DialogResult = false; } catch { try { Close(); } catch { } }
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelAndDisposeCts();
        base.OnClosed(e);
    }
}
