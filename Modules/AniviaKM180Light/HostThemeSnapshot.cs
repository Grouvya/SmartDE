using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace AniviaKM180Light;

/// <summary>
/// Snapshot of Smart DE's active theme passed into the embedded AniviaKM180Light
/// window and its dialogs so every window and background mirrors Smart DE live.
/// </summary>
public sealed class AniviaHostThemeSnapshot
{
    public string ThemeName { get; init; } = "Dark";
    public IReadOnlyList<string> AvailableThemeNames { get; init; } = Array.Empty<string>();
    public required System.Windows.Media.Brush WindowBackground { get; init; }
    public required System.Windows.Media.Brush PanelBackground { get; init; }
    public required System.Windows.Media.Brush SurfaceBrush { get; init; }
    public required System.Windows.Media.Brush SurfaceHoverBrush { get; init; }
    public required System.Windows.Media.Brush MutedSurfaceBrush { get; init; }
    public required System.Windows.Media.Brush TextBrush { get; init; }
    public required System.Windows.Media.Brush SecondaryTextBrush { get; init; }
    public required System.Windows.Media.Brush OutlineBrush { get; init; }
    public required System.Windows.Media.Brush AccentBrush { get; init; }
    public required System.Windows.Media.Brush AccentHoverBrush { get; init; }
    public required System.Windows.Media.Brush AccentTextBrush { get; init; }
    public required System.Windows.Media.Color AccentColor { get; init; }
    public required System.Windows.Media.Brush SuccessBrush { get; init; }
    public required System.Windows.Media.Brush SuccessSoftBrush { get; init; }
    public required System.Windows.Media.Brush ToastBackgroundBrush { get; init; }
    public required System.Windows.Media.Brush ToastTextBrush { get; init; }
    public bool IsLightTheme { get; init; }
    public bool IsClassicRetroMode { get; init; }
    public bool IsClassicRetroDark { get; init; }
    public Action<Window>? AttachHostWindow { get; init; }
}

/// <summary>
/// Shared live theme host for AniviaKM180Light windows and dialogs.
/// </summary>
public static class AniviaThemeHost
{
    public static AniviaHostThemeSnapshot? CurrentTheme { get; private set; }
    public static bool IsCurrentlyDark => CurrentTheme == null || !CurrentTheme.IsLightTheme;
    public static event Action<AniviaHostThemeSnapshot>? ThemeUpdated;

    public static void ApplyHostTheme(AniviaHostThemeSnapshot theme)
    {
        CurrentTheme = theme;
        ThemeUpdated?.Invoke(theme);
    }

    public static void ApplySnapshotToResources(ResourceDictionary res, AniviaHostThemeSnapshot theme)
    {
        res["AppBackgroundBrush"] = theme.WindowBackground;
        res["HeaderBgBrush"] = theme.IsClassicRetroMode
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(116, 185, 218))
            : theme.SurfaceBrush;
        res["HeaderForegroundBrush"] = theme.IsClassicRetroMode
            ? System.Windows.Media.Brushes.Black
            : theme.TextBrush;
        res["CardBackgroundBrush"] = theme.SurfaceBrush;
        res["CardBorderBrush"] = theme.OutlineBrush;
        res["RowHoverBrush"] = theme.SurfaceHoverBrush;
        res["PrimaryTextBrush"] = theme.TextBrush;
        res["SecondaryTextBrush"] = theme.SecondaryTextBrush;
        res["MutedSurfaceBrush"] = theme.MutedSurfaceBrush;
        res["AccentBrush"] = theme.AccentBrush;
        res["AccentHoverBrush"] = theme.AccentHoverBrush;
        res["AccentTextBrush"] = theme.AccentTextBrush;
        res["SuccessBgBrush"] = theme.SuccessSoftBrush;
        res["SuccessTextBrush"] = theme.SuccessBrush;
        res["ToastBgBrush"] = theme.ToastBackgroundBrush;
        res["ToastTextBrush"] = theme.ToastTextBrush;
    }

    public static void ApplyChromeBorderStyle(
        Border rootBorder,
        Border? headerBorder,
        TextBlock? titleText,
        AniviaHostThemeSnapshot? theme,
        bool maximized = false)
    {
        bool classic = theme?.IsClassicRetroMode == true;
        double outerRadius = maximized ? 0 : (classic ? 10 : 16);
        double innerRadius = maximized ? 0 : (classic ? 8 : 15);
        rootBorder.CornerRadius = new CornerRadius(outerRadius);
        rootBorder.BorderThickness = new Thickness(maximized ? 0 : (classic ? 2 : 1));
        rootBorder.Margin = new Thickness(maximized ? 0 : 8);
        rootBorder.Effect = maximized
            ? null
            : classic
                ? new DropShadowEffect
                {
                    Color = theme?.IsClassicRetroDark == true
                        ? System.Windows.Media.Color.FromRgb(116, 185, 218)
                        : System.Windows.Media.Colors.Black,
                    BlurRadius = 0,
                    ShadowDepth = 4,
                    Direction = 315,
                    Opacity = 1.0
                }
                : new DropShadowEffect
                {
                    Color = System.Windows.Media.Colors.Black,
                    BlurRadius = 24,
                    ShadowDepth = 6,
                    Opacity = 0.48
                };

        if (headerBorder != null)
        {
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
