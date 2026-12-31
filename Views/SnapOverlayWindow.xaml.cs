using System;
using System.Windows;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class SnapOverlayWindow : Window
    {
        public SnapOverlayWindow()
        {
            InitializeComponent();
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            SourceInitialized += (_, _) => Win32ShellService.PinToAllWorkspaces(this);
        }

        public void ShowZone(double xRatio, double yRatio, double wRatio, double hRatio, System.Drawing.Rectangle? targetWorkArea = null)
        {
            var wa = targetWorkArea
                ?? System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                ?? new System.Drawing.Rectangle(0, 42, 1920, 1000);
            var zone = new System.Drawing.Rectangle(
                (int)System.Math.Round(wa.Left + wa.Width * xRatio), (int)System.Math.Round(wa.Top + wa.Height * yRatio),
                (int)System.Math.Round(wa.Width * wRatio), (int)System.Math.Round(wa.Height * hRatio));
            WindowStartupLocation = WindowStartupLocation.Manual;
            MonitorPlacement.Place(this, zone);

            GhostBorder.Background = ThemeEngine.BrushFromHex(ThemeEngine.AccentHex, 0.19);
            GhostBorder.BorderBrush = ThemeEngine.AccentBrush;
            int areaPct = (int)Math.Round(wRatio * hRatio * 100);
            TxtZonePct.Foreground = ThemeEngine.AccentBrush;
            string side = xRatio < 0.1 ? "left" : xRatio >= 0.48 ? "right" : "center";
            string label = wRatio > 0.9 ? "Maximize"
                : wRatio < 0.4 ? $"{char.ToUpperInvariant(side[0])}{side[1..]} third"
                : hRatio < 0.9 ? $"{(yRatio < 0.1 ? "Top" : "Bottom")} {side}"
                : $"{char.ToUpperInvariant(side[0])}{side[1..]} half";
            TxtZonePct.Text = $"{label}  ·  {areaPct}%";

            if (!IsVisible)
            {
                Show();
                MonitorPlacement.Place(this, zone);
            }
        }

        public void HideZone()
        {
            if (IsVisible) Hide();
        }
    }
}
