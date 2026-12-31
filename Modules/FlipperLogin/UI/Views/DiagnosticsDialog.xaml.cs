using System.Text;
using System.Windows;
using FlipperLogin.Core.Models;
using FlipperLogin.Core.Security;
using FlipperLogin.Core.Services;

namespace FlipperLogin.App.Views;

public partial class DiagnosticsDialog : Window
{
    private readonly SystemSnapshot _snap;

    public DiagnosticsDialog(SystemSnapshot snap)
    {
        InitializeComponent();
        _snap = snap;
        if (FlipperThemeHost.CurrentTheme != null)
            ApplyHostTheme(FlipperThemeHost.CurrentTheme);
        FlipperThemeHost.ThemeUpdated += OnHostThemeUpdated;
        Closed += (_, _) => FlipperThemeHost.ThemeUpdated -= OnHostThemeUpdated;
        KeyDown += (_, ke) => { if (ke.Key == System.Windows.Input.Key.Escape) Close(); };
        FlipperThemeHost.CurrentTheme?.AttachHostWindow?.Invoke(this);
        RenderDiagnostics();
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

    private void RenderDiagnostics()
    {
        var snap = _snap;
        var sb = new StringBuilder();
        sb.AppendLine($"Flipper Login for Windows v{AppConstants.AppVersion}");
        sb.AppendLine($"Account:               {snap.Domain}\\{snap.Username}");
        sb.AppendLine($"Administrator Mode:    {(snap.IsElevated ? "Yes (Elevated)" : "No (Standard User)")}");
        sb.AppendLine($"Package Type:          {(CredentialProviderRegistrar.IsRunningAsMsix() ? "MSIX (Microsoft Store)" : "Desktop / Unpackaged")}");
        sb.AppendLine($"Provider DLL Present:  {(snap.ProviderDllPresent ? "Yes" : "Missing")}");
        sb.AppendLine($"System32 DLL Path:     {CredentialProviderRegistrar.SystemDllPath}");
        sb.AppendLine($"Provider Registered:   {(snap.ProviderRegistered ? "Yes" : "No")}");
        sb.AppendLine($"Standalone Filter:     {(snap.StandaloneFilterRegistered ? "Active (Safe Mode exempt)" : "Inactive")}");
        sb.AppendLine($"Windows Hello PIN:     {(snap.HasWindowsHelloPin ? "Detected" : "Not detected")}");
        sb.AppendLine($"DPAPI Vault Linked:    {(snap.HasStoredPassword ? $"Yes ({snap.StoredCredentialKind})" : "No")}");
        sb.AppendLine($"Registered U2F Keys:   {snap.Keys.Count}");
        sb.AppendLine($"U2F App ID:            {AppConstants.U2fAppId}");
        sb.AppendLine($"Provider CLSID:        {AppConstants.CredentialProviderClsid}");
        sb.AppendLine($"Filter CLSID:          {AppConstants.CredentialProviderFilterClsid}");
        sb.AppendLine($"Config Directory:      {AppConstants.ProgramDataDir}");
        sb.AppendLine();
        sb.AppendLine("USB / HID Device:");
        sb.AppendLine($"  Mode:                {snap.Flipper.Mode}");
        sb.AppendLine($"  Display Name:        {snap.Flipper.DisplayName}");
        sb.AppendLine($"  VID:PID:             {snap.Flipper.VendorId}:{snap.Flipper.ProductId}");
        sb.AppendLine($"  HID RW Accessible:   {snap.Flipper.HidAccessible}");
        sb.AppendLine();
        sb.AppendLine("Emergency Recovery Commands (run as Administrator, e.g. in Safe Mode):");
        foreach (var command in FlipperLoginBackend.EmergencyRestoreCommand.Split(Environment.NewLine))
            sb.AppendLine($"  {command}");

        string providerLog = System.IO.Path.Combine(AppConstants.ProgramDataDir, "provider.log");
        if (System.IO.File.Exists(providerLog))
        {
            try
            {
                using var stream = new System.IO.FileStream(providerLog, System.IO.FileMode.Open, System.IO.FileAccess.Read,
                    System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
                using var reader = new System.IO.StreamReader(stream);
                var lines = new Queue<string>();
                while (reader.ReadLine() is { } next)
                {
                    lines.Enqueue(next);
                    if (lines.Count > 25) lines.Dequeue();
                }
                sb.AppendLine();
                sb.AppendLine("Recent Credential Provider Audit Log (provider.log):");
                foreach (var line in lines)
                    sb.AppendLine("  " + line);
            }
            catch { /* ignore */ }
        }

        DiagnosticsBox.Text = sb.ToString();
    }

    private void CopyRecovery_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(FlipperLoginBackend.EmergencyRestoreCommand);
            ThemedMessageDialog.Show(
                this,
                "Emergency recovery command copied to clipboard.",
                "Flipper Login",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(
                this,
                $"Could not access clipboard: {ex.Message}",
                "Flipper Login",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        string providerLog = System.IO.Path.Combine(AppConstants.ProgramDataDir, "provider.log");
        string oldLog = System.IO.Path.Combine(AppConstants.ProgramDataDir, "provider.log.old");
        try
        {
            if (System.IO.File.Exists(providerLog)) System.IO.File.Delete(providerLog);
            if (System.IO.File.Exists(oldLog)) System.IO.File.Delete(oldLog);
            RenderDiagnostics();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(
                this,
                $"Could not clear log (try running as Administrator): {ex.Message}",
                "Flipper Login",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
