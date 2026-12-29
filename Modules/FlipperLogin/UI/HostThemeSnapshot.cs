using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace FlipperLogin.App
{
    /// <summary>
    /// Snapshot of Smart DE's active theme passed into the embedded FlipperLogin
    /// window and all of its child dialogs so every window and background follows
    /// Smart DE's themes live.
    /// </summary>
    public sealed class FlipperHostThemeSnapshot
    {
        public string ThemeName { get; init; } = "Dark";
        public IReadOnlyList<string> AvailableThemeNames { get; init; } = Array.Empty<string>();
        public required System.Windows.Media.Brush WindowBackground { get; init; }
        public required System.Windows.Media.Brush PanelBackground { get; init; }
        public required System.Windows.Media.Brush SurfaceBrush { get; init; }
        public required System.Windows.Media.Brush SurfaceHoverBrush { get; init; }
        public required System.Windows.Media.Brush InputBackgroundBrush { get; init; }
        public required System.Windows.Media.Brush TextBrush { get; init; }
        public required System.Windows.Media.Brush SecondaryTextBrush { get; init; }
        public required System.Windows.Media.Brush OutlineBrush { get; init; }
        public required System.Windows.Media.Brush AccentBrush { get; init; }
        public required System.Windows.Media.Brush AccentHoverBrush { get; init; }
        public required System.Windows.Media.Brush AccentSoftBrush { get; init; }
        public required System.Windows.Media.Brush AccentBorderBrush { get; init; }
        public required System.Windows.Media.Brush AccentTextBrush { get; init; }
        public required System.Windows.Media.Brush SuccessBrush { get; init; }
        public required System.Windows.Media.Brush SuccessSoftBrush { get; init; }
        public required System.Windows.Media.Brush SuccessBorderBrush { get; init; }
        public required System.Windows.Media.Brush DangerBrush { get; init; }
        public required System.Windows.Media.Brush DangerSoftBrush { get; init; }
        public required System.Windows.Media.Brush WarningBrush { get; init; }
        public required System.Windows.Media.Brush WarningSoftBrush { get; init; }
        public bool IsLightTheme { get; init; }
        public bool IsClassicRetroMode { get; init; }
        public bool IsClassicRetroDark { get; init; }
        public Action<Window>? AttachHostWindow { get; init; }
    }

    /// <summary>
    /// Shared host-theme helper for FlipperLogin.UI windows and dialogs.
    /// Replaces standalone App.ApplyWindowTitleBarTheme / App.ApplyTheme calls cleanly.
    /// </summary>
    public static class FlipperThemeHost
    {
        public static FlipperHostThemeSnapshot? CurrentTheme { get; private set; }
        public static bool IsCurrentlyDark => CurrentTheme == null || !CurrentTheme.IsLightTheme;
        public static event Action<FlipperHostThemeSnapshot>? ThemeUpdated;

        public static void ApplyHostTheme(FlipperHostThemeSnapshot theme)
        {
            CurrentTheme = theme;
            ThemeUpdated?.Invoke(theme);
        }

        public static void ApplySnapshotToResources(ResourceDictionary res, FlipperHostThemeSnapshot theme)
        {
            res["WindowBgBrush"] = theme.WindowBackground;
            res["HeaderBgBrush"] = theme.SurfaceBrush;
            res["CardBgBrush"] = theme.SurfaceBrush;
            res["CardHoverBrush"] = theme.SurfaceHoverBrush;
            res["CardBorderBrush"] = theme.OutlineBrush;
            res["DividerBrush"] = theme.OutlineBrush;

            res["TextPrimaryBrush"] = theme.TextBrush;
            res["TextSecondaryBrush"] = theme.SecondaryTextBrush;

            res["FlipperOrangeBrush"] = theme.AccentBrush;
            res["FlipperOrangeHoverBrush"] = theme.AccentHoverBrush;
            res["FlipperOrangeSoftBrush"] = theme.AccentSoftBrush;
            res["FlipperOrangeBorderBrush"] = theme.AccentBorderBrush;
            res["AccentTextBrush"] = theme.AccentTextBrush;

            res["ReadyGreenBrush"] = theme.SuccessBrush;
            res["ReadyGreenSoftBrush"] = theme.SuccessSoftBrush;
            res["ReadyGreenBorderBrush"] = theme.SuccessBorderBrush;

            res["DangerRedBrush"] = theme.DangerBrush;
            res["DangerSoftBrush"] = theme.DangerSoftBrush;
            res["WarningYellowBrush"] = theme.WarningBrush;
            res["WarningSoftBrush"] = theme.WarningSoftBrush;

            res["SecondaryBtnBgBrush"] = theme.SurfaceBrush;
            res["SecondaryBtnHoverBrush"] = theme.SurfaceHoverBrush;
            res["KbdBgBrush"] = theme.InputBackgroundBrush;
            res["KbdBorderBrush"] = theme.OutlineBrush;
            res["InputBgBrush"] = theme.InputBackgroundBrush;

            var switchOff = theme.IsLightTheme
                ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(90, 15, 23, 42))
                : new SolidColorBrush(System.Windows.Media.Color.FromArgb(90, 255, 255, 255));
            switchOff.Freeze();
            res["SwitchOffTrackBrush"] = switchOff;

            var offlineSoft = theme.IsLightTheme
                ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(26, 28, 37, 41))
                : new SolidColorBrush(System.Windows.Media.Color.FromArgb(40, 182, 184, 184));
            offlineSoft.Freeze();
            res["OfflineSoftBrush"] = offlineSoft;
        }

        public static void ApplyChromeBorderStyle(
            System.Windows.Controls.Border rootBorder,
            System.Windows.Controls.Border? headerBorder,
            System.Windows.Controls.TextBlock? titleText,
            FlipperHostThemeSnapshot? theme,
            bool maximized = false)
        {
            bool classic = theme?.IsClassicRetroMode == true;
            rootBorder.CornerRadius = new CornerRadius(maximized ? 0 : (classic ? 10 : 16));
            rootBorder.BorderThickness = new Thickness(maximized ? 0 : (classic ? 2 : 1));
            rootBorder.Margin = new Thickness(maximized ? 0 : 8);
            rootBorder.Effect = maximized
                ? null
                : classic
                    ? new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = theme?.IsClassicRetroDark == true
                            ? System.Windows.Media.Color.FromRgb(116, 185, 218)
                            : System.Windows.Media.Colors.Black,
                        BlurRadius = 0,
                        ShadowDepth = 4,
                        Direction = 315,
                        Opacity = 1.0
                    }
                    : new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = System.Windows.Media.Colors.Black,
                        BlurRadius = 24,
                        ShadowDepth = 6,
                        Opacity = 0.48
                    };

            if (headerBorder != null)
            {
                double innerRadius = maximized ? 0 : (classic ? 8 : 15);
                headerBorder.CornerRadius = new CornerRadius(innerRadius, innerRadius, 0, 0);
                headerBorder.Background = classic
                    ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(116, 185, 218))
                    : (theme?.SurfaceBrush ?? (System.Windows.Media.Brush)headerBorder.FindResource("HeaderBgBrush"));
                headerBorder.BorderThickness = new Thickness(0, 0, 0, classic ? 2 : 1);
                if (theme != null)
                    headerBorder.SetValue(System.Windows.Documents.TextElement.ForegroundProperty,
                        classic ? System.Windows.Media.Brushes.Black : theme.TextBrush);
            }
            if (titleText != null && theme != null)
            {
                titleText.Foreground = classic ? System.Windows.Media.Brushes.Black : theme.TextBrush;
            }
        }
    }
}
