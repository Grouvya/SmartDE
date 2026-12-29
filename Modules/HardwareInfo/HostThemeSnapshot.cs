using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace HardwareInfoApp
{
    /// <summary>
    /// Live snapshot of Smart DE's active theme passed into the embedded HardwareInfo
    /// MainWindow and CompactHudWindow so every surface, background, card, sparkline,
    /// and chrome element updates immediately when Smart DE changes theme.
    /// </summary>
    public sealed class HardwareHostThemeSnapshot
    {
        public string ThemeName { get; set; } = "Dark";
        public IReadOnlyList<string> AvailableThemeNames { get; set; } = Array.Empty<string>();
        public Brush WindowBackground { get; set; }
        public Brush PanelBackground { get; set; }
        public Brush SurfaceBrush { get; set; }
        public Brush SurfaceHoverBrush { get; set; }
        public Brush MutedSurfaceBrush { get; set; }
        public Brush TextBrush { get; set; }
        public Brush SecondaryTextBrush { get; set; }
        public Brush MutedTextBrush { get; set; }
        public Brush OutlineBrush { get; set; }
        public Brush DividerBrush { get; set; }
        public Brush BarTrackBrush { get; set; }
        public Brush AccentBrush { get; set; }
        public Brush AccentHeaderBrush { get; set; }
        public Brush AccentTextBrush { get; set; }
        public Color AccentColor { get; set; }
        public Brush SuccessBrush { get; set; }
        public Brush WarningBrush { get; set; }
        public Brush DangerBrush { get; set; }
        public Brush InfoBrush { get; set; }
        public Brush PurpleBrush { get; set; }
        public Brush IndigoBrush { get; set; }
        public bool IsLightTheme { get; set; }
        public bool IsClassicRetroMode { get; set; }
        public bool IsClassicRetroDark { get; set; }
        public double EffectiveTopBarHeightDip { get; set; } = 36;
        public Action<Window> AttachHostWindow { get; set; }
    }

    /// <summary>
    /// Shared live theme host for embedded HardwareInfo windows (MainWindow + CompactHudWindow).
    /// </summary>
    public static class HardwareThemeHost
    {
        public static HardwareHostThemeSnapshot CurrentTheme { get; private set; }
        public static bool IsCurrentlyDark => CurrentTheme == null || !CurrentTheme.IsLightTheme;
        public static event Action<HardwareHostThemeSnapshot> ThemeUpdated;

        public static void ApplyHostTheme(HardwareHostThemeSnapshot theme)
        {
            if (theme == null) return;
            CurrentTheme = theme;
            Action<HardwareHostThemeSnapshot> handler = ThemeUpdated;
            if (handler != null) handler(theme);
        }

        public static void ApplyChromeBorderStyle(
            Border rootBorder,
            Border titleBarBorder,
            TextBlock titleText,
            HardwareHostThemeSnapshot theme,
            bool maximized = false)
        {
            if (rootBorder == null) return;
            bool classic = theme != null && theme.IsClassicRetroMode;
            rootBorder.CornerRadius = new CornerRadius(maximized ? 0 : (classic ? 10 : 16));
            rootBorder.BorderThickness = new Thickness(maximized ? 0 : (classic ? 2 : 1));
            rootBorder.Margin = new Thickness(maximized ? 0 : 8);
            rootBorder.Background = theme != null && theme.WindowBackground != null
                ? theme.WindowBackground
                : new SolidColorBrush(Color.FromRgb(11, 14, 20));
            rootBorder.BorderBrush = theme != null && theme.OutlineBrush != null
                ? theme.OutlineBrush
                : new SolidColorBrush(Color.FromArgb(90, 255, 255, 255));
            rootBorder.Effect = maximized
                ? null
                : classic
                    ? new DropShadowEffect
                    {
                        Color = theme.IsClassicRetroDark
                            ? Color.FromRgb(116, 185, 218)
                            : Colors.Black,
                        BlurRadius = 0,
                        ShadowDepth = 4,
                        Direction = 315,
                        Opacity = 1.0
                    }
                    : new DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 24,
                        ShadowDepth = 6,
                        Opacity = 0.45
                    };

            if (titleBarBorder != null)
            {
                titleBarBorder.CornerRadius = new CornerRadius(
                    maximized ? 0 : (classic ? 8 : 15),
                    maximized ? 0 : (classic ? 8 : 15),
                    0, 0);
                titleBarBorder.Background = classic
                    ? new SolidColorBrush(Color.FromRgb(116, 185, 218))
                    : (theme != null && theme.SurfaceBrush != null
                        ? theme.SurfaceBrush
                        : new SolidColorBrush(Color.FromArgb(200, 18, 24, 38)));
                titleBarBorder.BorderBrush = theme != null && theme.OutlineBrush != null
                    ? theme.OutlineBrush
                    : new SolidColorBrush(Color.FromArgb(72, 255, 255, 255));
                titleBarBorder.BorderThickness = new Thickness(0, 0, 0, classic ? 2 : 1);
            }

            if (titleText != null && theme != null)
            {
                titleText.Foreground = classic ? Brushes.Black : theme.TextBrush;
            }
        }
    }
}
