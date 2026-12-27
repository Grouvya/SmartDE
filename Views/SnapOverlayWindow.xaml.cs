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
            SourceInitialized += (_, _) => Win32ShellService.PinToAllWorkspaces(this);
        }

        public void ShowZone(double xRatio, double yRatio, double wRatio, double hRatio)
        {
            var wa = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                ?? new System.Drawing.Rectangle(0, 42, 1920, 1000);
            var src = PresentationSource.FromVisual(Application.Current.MainWindow);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            Left = (wa.Left + wa.Width * xRatio) / sx;
            Top = (wa.Top + wa.Height * yRatio) / sy;
            Width = (wa.Width * wRatio) / sx;
            Height = (wa.Height * hRatio) / sy;

            GhostBorder.Background = ThemeEngine.BrushFromHex(ThemeEngine.AccentHex, 0.24);
            GhostBorder.BorderBrush = ThemeEngine.AccentBrush;
            int areaPct = (int)Math.Round(wRatio * hRatio * 100);
            TxtZonePct.Foreground = ThemeEngine.TextBrush;
            TxtZonePct.Text = $"{areaPct}%";

            if (!IsVisible) Show();
        }

        public void HideZone()
        {
            if (IsVisible) Hide();
        }
    }
}
