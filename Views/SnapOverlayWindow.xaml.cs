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
            TxtZonePct.Text = wRatio <= 0.52 && xRatio < 0.1 ? $"Left half  ·  {areaPct}%"
                : wRatio <= 0.52 && xRatio >= 0.48 ? $"Right half  ·  {areaPct}%"
                : $"{areaPct}%";

            if (!IsVisible) Show();
        }

        public void HideZone()
        {
            if (IsVisible) Hide();
        }
    }
}
