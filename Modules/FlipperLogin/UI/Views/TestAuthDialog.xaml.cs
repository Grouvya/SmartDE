using System.Windows;
using System.Windows.Media;
using FlipperLogin.Core.Services;

namespace FlipperLogin.App.Views;

public partial class TestAuthDialog : Window
{
    private readonly FlipperLoginBackend _backend;
    private CancellationTokenSource? _cts;

    public TestAuthDialog(FlipperLoginBackend backend)
    {
        InitializeComponent();
        _backend = backend;
        if (FlipperThemeHost.CurrentTheme != null)
            ApplyHostTheme(FlipperThemeHost.CurrentTheme);
        FlipperThemeHost.ThemeUpdated += OnHostThemeUpdated;
        Closed += (_, _) => FlipperThemeHost.ThemeUpdated -= OnHostThemeUpdated;
        KeyDown += (_, ke) => { if (ke.Key == System.Windows.Input.Key.Escape) CloseBtn_Click(this, new RoutedEventArgs()); };
        FlipperThemeHost.CurrentTheme?.AttachHostWindow?.Invoke(this);
        Loaded += async (_, _) => await RunTestAsync();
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

    private async Task RunTestAsync()
    {
        if (_cts != null) return;
        RetryBtn.Visibility = Visibility.Collapsed;
        ResultCard.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
        ResultTitle.Text = "Authenticating...";
        ResultTitle.SetResourceReference(ForegroundProperty, "FlipperOrangeBrush");
        ResultDetail.Text = "Sending challenge to Flipper Zero. Press OK on your Flipper Zero...";

        var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            var result = await _backend.TestAuthenticationAsync(
                prompt => Dispatcher.BeginInvoke(() => { if (IsLoaded) ResultDetail.Text = prompt; }),
                cts.Token);

            if (!IsLoaded) return;
            if (result.Success)
            {
                ResultTitle.Text = "✓ Verification Succeeded";
                ResultTitle.SetResourceReference(ForegroundProperty, "ReadyGreenBrush");
                ResultCard.SetResourceReference(BorderBrushProperty, "ReadyGreenBorderBrush");
                ResultDetail.Text = result.Message;
            }
            else
            {
                ResultTitle.Text = "✗ Verification Failed";
                ResultTitle.SetResourceReference(ForegroundProperty, "DangerRedBrush");
                ResultCard.SetResourceReference(BorderBrushProperty, "DangerRedBrush");
                ResultDetail.Text = result.Message;
            }
        }
        catch (TimeoutException ex)
        {
            if (IsLoaded)
            {
                ResultTitle.Text = "Timed Out";
                ResultTitle.SetResourceReference(ForegroundProperty, "DangerRedBrush");
                ResultCard.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
                ResultDetail.Text = ex.Message;
            }
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded)
            {
                ResultTitle.Text = "Cancelled";
                ResultCard.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
                ResultDetail.Text = "Authentication test cancelled.";
            }
        }
        catch (Exception ex)
        {
            if (IsLoaded)
            {
                ResultTitle.Text = "✗ Error";
                ResultTitle.SetResourceReference(ForegroundProperty, "DangerRedBrush");
                ResultCard.SetResourceReference(BorderBrushProperty, "DangerRedBrush");
                ResultDetail.Text = ex.Message;
            }
        }
        finally
        {
            if (IsLoaded)
            {
                WaitProgress.Visibility = Visibility.Collapsed;
                RetryBtn.Visibility = Visibility.Visible;
            }
            if (Interlocked.CompareExchange(ref _cts, null, cts) == cts)
            {
                try { cts.Dispose(); } catch (ObjectDisposedException) { }
            }
        }
    }

    private async void RetryBtn_Click(object sender, RoutedEventArgs e)
    {
        WaitProgress.Visibility = Visibility.Visible;
        await RunTestAsync();
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        CancelAndDisposeCts();
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelAndDisposeCts();
        base.OnClosed(e);
    }
}
