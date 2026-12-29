using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace EmojiFolderIcon.UI
{
    /// <summary>
    /// Snapshot of Smart DE's active theme passed into the embedded EmojiFolderIcon
    /// window and its child dialogs so they match the host desktop environment live.
    /// </summary>
    public sealed class HostThemeSnapshot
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
        public required System.Windows.Media.Brush AccentGradientBrush { get; init; }
        public required System.Windows.Media.Brush AccentTextBrush { get; init; }
        public System.Windows.Media.Color SolidBgColor { get; init; }
        public System.Windows.Media.Color SolidTextColor { get; init; }
        public System.Windows.Media.Color SolidBorderColor { get; init; }
        public System.Windows.Media.Color SolidAccentColor { get; init; }
        public bool IsLightTheme { get; init; }
        public bool IsClassicRetroMode { get; init; }
        public bool IsClassicRetroDark { get; init; }
        public Action<Window>? AttachHostWindow { get; init; }
    }
}
