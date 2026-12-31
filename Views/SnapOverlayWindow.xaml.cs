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
            var src = PresentationSource.FromVisual(this)
                ?? (Application.Current?.MainWindow != null ? PresentationSource.FromVisual(Application.Current.MainWindow) : null);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            Left = (wa.Left + wa.Width * xRatio) / sx;
            Top = (wa.Top + wa.Height * yRatio) / sy;
            Width = (wa.Width * wRatio) / sx;
            Height = (wa.Height * hRatio) / sy;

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

            if (!IsVisible) Show();
        }

        public void HideZone()
        {
            if (IsVisible) Hide();
        }
    }
}
