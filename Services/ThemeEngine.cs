using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace GrouvyaDesktop.Services
{
    public class ThemePalette
    {
        public string Name { get; set; } = "Dark";
        public string Bg { get; set; } = "#191B1E";
        public string Surface { get; set; } = "#25282B";
        public string? Input { get; set; } = "#101214";
        public string Text { get; set; } = "#FAF7EF";
        public string TextSecondary { get; set; } = "#B6B8B8";
        public string Border { get; set; } = "#373B3F";
        public string Success { get; set; } = "#88DDC1";
        public string Danger { get; set; } = "#FF938F";
        public string Warning { get; set; } = "#FFAD75";
        public bool IsSpecialGradient { get; set; }

        // 19.9.0 design pass — optional per-theme glass character:
        /// <summary>Optional diagonal gradient for panel/glass backgrounds
        /// (start colour). Null = flat Bg colour, as before.</summary>
        public string? GlassGradientFrom { get; set; }
        /// <summary>Optional diagonal gradient for panel/glass backgrounds
        /// (end colour). Null = flat Bg colour, as before.</summary>
        public string? GlassGradientTo { get; set; }
        /// <summary>Strength (0–100) of the dark readability scrim layered
        /// between a blended wallpaper picture and panel backgrounds.
        /// 28 = the long-standing default every older palette uses.</summary>
        public int WallpaperScrimPercent { get; set; } = 28;
        /// <summary>When set, selecting this theme also adopts this accent
        /// (Midnight's single neon accent). Null = keep the user's accent.</summary>
        public string? SuggestedAccentHex { get; set; }
    }

    public static class ThemeEngine
    {
        public static event Action? ThemeChanged;

        // Multiple setters can invalidate the same view before the next frame.
        // Paint the latest palette once and let queued input run first.
        internal static Action QueueRefresh(Window owner, Action refresh)
        {
            int queued = 0;
            var dispatcher = owner.Dispatcher;
            return () =>
            {
                if (dispatcher.HasShutdownStarted ||
                    System.Threading.Interlocked.Exchange(ref queued, 1) != 0) return;
                dispatcher.InvokeAsync(() =>
                {
                    System.Threading.Interlocked.Exchange(ref queued, 0);
                    if (!App.IsShuttingDown) refresh();
                }, System.Windows.Threading.DispatcherPriority.Background);
            };
        }

        static ThemeEngine()
        {
            try
            {
                SystemEvents.UserPreferenceChanged += (_, e) =>
                {
                    if (e.Category != UserPreferenceCategory.Accessibility && e.Category != UserPreferenceCategory.General) return;
                    try
                    {
                        var dispatcher = Application.Current?.Dispatcher;
                        if (dispatcher == null || dispatcher.CheckAccess())
                        {
                            UpdateAppResources();
                            ThemeChanged?.Invoke();
                        }
                        else dispatcher.BeginInvoke(() =>
                        {
                            UpdateAppResources();
                            ThemeChanged?.Invoke();
                        });
                    }
                    catch { }
                };
            }
            catch { }
        }

        public static bool IsSystemHighContrast
        {
            get { try { return SystemParameters.HighContrast; } catch { return false; } }
        }

        private static SolidColorBrush SystemBrush(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        public static string CurrentTheme { get; private set; } = "Ember";
        public static string AccentHex { get; private set; } = "#FFAD75";
        public static int TransparencyPercent { get; private set; } = 15; // 15% transparent = 85% opaque
        public static bool UseCustomColors { get; private set; } = false;
        public static ThemePalette CustomPalette { get; } = new();
        public static string BackgroundImagePath { get; private set; } = "";
        public static int BackgroundImageBlendPercent { get; private set; } = 35;
        private static BitmapImage? _cachedBgImage;
        private static string _cachedBgImagePath = "";
        private static Color? _cachedBgTint;
        private static string _cachedBgTintPath = "";

        public static readonly Dictionary<string, string> BilltrackerAccents = new()
        {
            { "Billtracker Purple", "#6200ea" },
            { "Lavender Indigo", "#7B74D4" },
            { "SkyBlue", "#60CDFF" },
            { "AeroCyan", "#22D3EE" },
            { "Emerald", "#34D399" },
            { "Violet", "#A78BFA" },
            { "Amber", "#FBBF24" },
            { "Rose", "#FB7185" }
        };

        public static readonly Dictionary<string, ThemePalette> Palettes = new()
        {
            ["Dark"] = new ThemePalette
            {
                Name = "Dark",
                Bg = "#1A1A26",
                Surface = "#2A2A3B",
                Text = "#FFFFFF",
                TextSecondary = "#C2C2D0",
                Border = "#4C4C63",
                Success = "#34D399",
                Danger = "#FF6B78",
                Warning = "#FFC043"
            },
            ["Light"] = new ThemePalette
            {
                Name = "Light",
                Bg = "#E9ECF2",
                Surface = "#FFFFFF",
                Text = "#0F1216",
                TextSecondary = "#4E5560",
                Border = "#C5CCD6",
                Success = "#1B7A3E",
                Danger = "#C62828",
                Warning = "#B45309"
            },
            ["Neon Night"] = new ThemePalette
            {
                Name = "Neon Night",
                Bg = "#0C0922",
                Surface = "#1C1A36",
                Text = "#F0F0F8",
                TextSecondary = "#B2B2EB",
                Border = "#453F82",
                Success = "#00F5C4",
                Danger = "#FF4F93",
                Warning = "#FFE64D"
            },
            ["Nordic Forest"] = new ThemePalette
            {
                Name = "Nordic Forest",
                Bg = "#272D38",
                Surface = "#38404F",
                Text = "#F0F3F8",
                TextSecondary = "#CBD3E0",
                Border = "#566176",
                Success = "#A3D18E",
                Danger = "#F28B93",
                Warning = "#F0D088"
            },
            ["Pride"] = new ThemePalette
            {
                Name = "Pride",
                Bg = "#101012",
                Surface = "#222228",
                Text = "#FFFFFF",
                TextSecondary = "#BEBECA",
                Border = "#8E44AD",
                Success = "#2ECC71",
                Danger = "#FF5C5C",
                Warning = "#FFED4A",
                IsSpecialGradient = true
            },
            ["Trans Pride"] = new ThemePalette
            {
                Name = "Trans Pride",
                Bg = "#151629",
                Surface = "#232B47",
                Text = "#FFFFFF",
                TextSecondary = "#8EDBFF",
                Border = "#F5A9B8",
                Success = "#5BCEFA",
                Danger = "#F5A9B8",
                Warning = "#FDFDFD",
                IsSpecialGradient = true
            },
            ["Shattered Glass"] = new ThemePalette
            {
                Name = "Shattered Glass",
                Bg = "#14141e",
                Surface = "#262638",
                Text = "#ffffff",
                TextSecondary = "#cccccc",
                Border = "#55ffffff",
                Success = "#00ffcc",
                Danger = "#ff007f",
                Warning = "#ffea00"
            },
            ["Pastel Dream"] = new ThemePalette
            {
                Name = "Pastel Dream",
                Bg = "#F5CFD4",
                Surface = "#FFF2E2",
                Text = "#221E20",
                TextSecondary = "#4E4549",
                Border = "#C9A3AB",
                Success = "#1B7A4B",
                Danger = "#B3263E",
                Warning = "#9A5B00"
            },
            // 19.9.0 design pass — four new presets. Each drives the same
            // token brushes as every other palette (bg/surface/text tiers/
            // border/accent companions), plus its own glass gradient and
            // wallpaper-scrim strength.
            ["Aurora"] = new ThemePalette
            {
                Name = "Aurora",
                Bg = "#10222E",
                Surface = "#1D3444",
                Text = "#EAF6F6",
                TextSecondary = "#A8C3C9",
                Border = "#2E5566",
                Success = "#34D399",
                Danger = "#FB7185",
                Warning = "#FBBF24",
                GlassGradientFrom = "#0D3B3E",
                GlassGradientTo = "#3B2A6D",
                WallpaperScrimPercent = 38
            },
            ["Midnight"] = new ThemePalette
            {
                Name = "Midnight",
                Bg = "#000000",
                Surface = "#16161C",
                Text = "#F7F7FA",
                TextSecondary = "#AEB4C0",
                Border = "#34343F",
                Success = "#00E676",
                Danger = "#FF5370",
                Warning = "#FFD60A",
                WallpaperScrimPercent = 42,
                SuggestedAccentHex = "#00E5FF"
            },
            ["Blush"] = new ThemePalette
            {
                Name = "Blush",
                Bg = "#F0DAD4",
                Surface = "#FFF8F4",
                Text = "#352522",
                TextSecondary = "#634A42",
                Border = "#C9A194",
                Success = "#236E2C",
                Danger = "#B83622",
                Warning = "#9A5A00",
                GlassGradientFrom = "#F5D7CB",
                GlassGradientTo = "#EFC2C8",
                WallpaperScrimPercent = 14
            },
            ["Sage"] = new ThemePalette
            {
                Name = "Sage",
                Bg = "#232A24",
                Surface = "#2F3830",
                Text = "#EDF2EA",
                TextSecondary = "#B3BFAE",
                Border = "#46543F",
                Success = "#A3BE8C",
                Danger = "#E08A7B",
                Warning = "#EBCB8B",
                GlassGradientFrom = "#26332A",
                GlassGradientTo = "#3A4436",
                WallpaperScrimPercent = 30
            },
            ["Slate Bento"] = new ThemePalette
            {
                Name = "Slate Bento",
                Bg = "#181922",
                Surface = "#262836",
                Text = "#F5F6FA",
                TextSecondary = "#B2B8CC",
                Border = "#444860",
                Success = "#2DD4BF",
                Danger = "#FF7B7B",
                Warning = "#F7A823",
                GlassGradientFrom = "#1D1F2A",
                GlassGradientTo = "#15161F",
                WallpaperScrimPercent = 35,
                SuggestedAccentHex = "#7B74D4"
            },
            ["Ember"] = new ThemePalette
            {
                Name = "Ember",
                Bg = "#191B1E",
                Surface = "#25282B",
                Input = "#101214",
                Text = "#FAF7EF",
                TextSecondary = "#B6B8B8",
                Border = "#373B3F",
                Success = "#88DDC1",
                Danger = "#FF938F",
                Warning = "#FFAD75",
                WallpaperScrimPercent = 22,
                SuggestedAccentHex = "#FFAD75"
            },
            ["Ember Light"] = new ThemePalette
            {
                Name = "Ember Light",
                Bg = "#ECEAE4",
                Surface = "#FFFFFF",
                Input = "#F7F6F3",
                Text = "#182024",
                TextSecondary = "#49545B",
                Border = "#C2C8CC",
                Success = "#086550",
                Danger = "#AB2329",
                Warning = "#8F390B",
                GlassGradientFrom = "#F2F0EB",
                GlassGradientTo = "#E8E6DF",
                WallpaperScrimPercent = 12,
                SuggestedAccentHex = "#8F390B"
            },
            ["Ember Hearth"] = new ThemePalette
            {
                Name = "Ember Hearth",
                Bg = "#181312",
                Surface = "#2C2320",
                Input = "#100C0B",
                Text = "#FAF4EC",
                TextSecondary = "#CCBDB6",
                Border = "#4C3C37",
                Success = "#88DDC1",
                Danger = "#FF8A80",
                Warning = "#FFB878",
                GlassGradientFrom = "#241A17",
                GlassGradientTo = "#15100F",
                WallpaperScrimPercent = 26,
                SuggestedAccentHex = "#FF9F68"
            },
            ["Ember Mint"] = new ThemePalette
            {
                Name = "Ember Mint",
                Bg = "#151C1B",
                Surface = "#202B29",
                Input = "#0E1312",
                Text = "#F3FAF7",
                TextSecondary = "#A6BDB7",
                Border = "#31423F",
                Success = "#88DDC1",
                Danger = "#FF938F",
                Warning = "#E3C980",
                GlassGradientFrom = "#1A2724",
                GlassGradientTo = "#111817",
                WallpaperScrimPercent = 26,
                SuggestedAccentHex = "#88DDC1"
            },
            ["Ember Dusk"] = new ThemePalette
            {
                Name = "Ember Dusk",
                Bg = "#181520",
                Surface = "#2A2538",
                Input = "#110E17",
                Text = "#F6F3FA",
                TextSecondary = "#C4BCD4",
                Border = "#483F5D",
                Success = "#88DDC1",
                Danger = "#FF93A6",
                Warning = "#FFAD75",
                GlassGradientFrom = "#221D30",
                GlassGradientTo = "#14111B",
                WallpaperScrimPercent = 28,
                SuggestedAccentHex = "#CAB7F4"
            },
            ["Ember Frost"] = new ThemePalette
            {
                Name = "Ember Frost",
                Bg = "#151B21",
                Surface = "#202933",
                Input = "#0E1318",
                Text = "#F2F7FB",
                TextSecondary = "#A8BAC9",
                Border = "#31404F",
                Success = "#88DDC1",
                Danger = "#FF938F",
                Warning = "#E3C980",
                GlassGradientFrom = "#1A2632",
                GlassGradientTo = "#11171D",
                WallpaperScrimPercent = 26,
                SuggestedAccentHex = "#9EC8E1"
            },
            ["Ember Obsidian"] = new ThemePalette
            {
                Name = "Ember Obsidian",
                Bg = "#060708",
                Surface = "#1A1C21",
                Input = "#030405",
                Text = "#FAF7EF",
                TextSecondary = "#AEB3B8",
                Border = "#353A42",
                Success = "#88DDC1",
                Danger = "#FF938F",
                Warning = "#E3C980",
                GlassGradientFrom = "#121417",
                GlassGradientTo = "#060708",
                WallpaperScrimPercent = 36,
                SuggestedAccentHex = "#E3C980"
            }
        };

        public static void SetTheme(string themeName, string? accentHex = null, int? transparencyPercent = null)
        {
            bool themeChanging = Palettes.ContainsKey(themeName) &&
                !themeName.Equals(CurrentTheme, StringComparison.OrdinalIgnoreCase);
            if (Palettes.ContainsKey(themeName))
                CurrentTheme = themeName;
            if (!string.IsNullOrWhiteSpace(accentHex))
                AccentHex = accentHex;
            else if (themeChanging &&
                     Palettes.TryGetValue(CurrentTheme, out var pal) &&
                     !string.IsNullOrWhiteSpace(pal.SuggestedAccentHex))
            {
                // A palette may carry one signature accent (Midnight's neon);
                // SWITCHING to that theme adopts it. Same-theme re-applies
                // (wallpaper/AI-bg refreshes call SetTheme(CurrentTheme))
                // must never stomp an accent the user picked afterwards.
                AccentHex = pal.SuggestedAccentHex!;
                try { ConfigService.Current.AccentColor = AccentHex; } catch { }
            }
            if (transparencyPercent.HasValue)
                TransparencyPercent = Math.Clamp(transparencyPercent.Value, 0, 80);

            AiBackgroundGeneratorService.InvalidateCache();
            UpdateAppResources();
            AdaptiveTextService.EnsureInitialized();
            ThemeChanged?.Invoke();
        }

        public static void SetCustomColors(bool enabled, string? bgHex = null, string? surfaceHex = null, string? textHex = null, string? borderHex = null)
        {
            UseCustomColors = enabled;
            if (!string.IsNullOrWhiteSpace(bgHex)) CustomPalette.Bg = bgHex;
            if (!string.IsNullOrWhiteSpace(surfaceHex)) CustomPalette.Surface = surfaceHex;
            if (!string.IsNullOrWhiteSpace(textHex)) CustomPalette.Text = textHex;
            if (!string.IsNullOrWhiteSpace(borderHex)) CustomPalette.Border = borderHex;
            CustomPalette.TextSecondary = CustomPalette.Text;
            AiBackgroundGeneratorService.InvalidateCache();
            UpdateAppResources();
            AdaptiveTextService.EnsureInitialized();
            ThemeChanged?.Invoke();
        }

        public static void UpdateAppResources()
        {
            AdaptiveTextService.EnsureInitialized();
            try
            {
                var res = Application.Current?.Resources;
                if (res == null) return;
                res["ThemeAccentBrush"] = AccentBrush;
                res["ThemeBgBrush"] = IsSystemHighContrast ? SystemBrush(SystemColors.WindowColor) : BrushFromHex(GetPalette().Bg, 0.96);
                res["ThemeInputBrush"] = InputBrush;
                res["ThemeBlendedBgBrush"] = BlendedBgBrush;
                res["ThemePanelBgBrush"] = PanelBgBrush;
                res["ThemeSurfaceBrush"] = SurfaceBrush;
                res["ThemeBorderBrush"] = BorderBrush;
                res["ThemeTextBrush"] = TextBrush;
                res["ThemeTextSecondaryBrush"] = TextSecondaryBrush;
                res["ThemeAccentTextBrush"] = AccentTextBrush;
                res["ThemeTextShadowEffect"] = CreateThemeTextShadowEffect();
                res["ThemeContrastOnAccentBrush"] = ContrastOnAccentBrush;
                res["HoverChipBrush"] = HoverChipBrush;
                res["ChipBrush"] = ChipBrush;
                res["ThemeSuccessBrush"] = SuccessBrush;
                res["ThemeDangerBrush"] = DangerBrush;
                res["ThemeWarningBrush"] = WarningBrush;
                res["ThemeInfoBrush"] = InfoBrush;
                res["ThemeInfoTintBrush"] = InfoTintBrush;
                res["ThemeSuccessTintBrush"] = SuccessTintBrush;
                res["ThemeDangerTintBrush"] = DangerTintBrush;
                res["ThemeSkyBrush"] = SkyBrush;
                res["ThemePurpleBrush"] = PurpleBrush;
                res["ThemeSelectionBrush"] = SelectionBrush;
                res["ThemeFocusBrush"] = FocusBrush;
                res["ThemePressedOverlayBrush"] = IsSystemHighContrast
                    ? SystemBrush(SystemColors.HighlightColor)
                    : SystemBrush(IsLightTheme ? Color.FromArgb(0x42, 0x1D, 0x24, 0x28) : Color.FromArgb(0x52, 0xFA, 0xF7, 0xEF));
                var sec = TextSecondaryBrush.Color;
                res["ThemeScrollThumbBrush"] = IsSystemHighContrast
                    ? SystemBrush(SystemColors.ControlDarkColor)
                    : SystemBrush(Color.FromArgb(0x8A, sec.R, sec.G, sec.B));
                res["ThemeScrollThumbHoverBrush"] = IsSystemHighContrast
                    ? SystemBrush(SystemColors.HighlightColor)
                    : SystemBrush(Color.FromArgb(0xF2, sec.R, sec.G, sec.B));
                res["ControlCornerRadius"] = new CornerRadius(IsClassicRetroMode ? 0 : 7);
                res["ChipCornerRadius"] = new CornerRadius(IsClassicRetroMode ? 0 : 7);
                res["PillCornerRadius"] = new CornerRadius(IsClassicRetroMode ? 0 : 10);
                res["SectionCardCornerRadius"] = new CornerRadius(IsClassicRetroMode ? 0 : 12);
                res["CardCornerRadius"] = new CornerRadius(IsClassicRetroMode ? 0 : 14);
            }
            catch { }
        }

        public static SolidColorBrush SelectionBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemBrush(SystemColors.HighlightColor);
                var acc = AccentBrush.Color;
                return SystemBrush(Color.FromArgb(IsLightTheme ? (byte)0x3E : (byte)0x58, acc.R, acc.G, acc.B));
            }
        }

        public static SolidColorBrush FocusBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemBrush(SystemColors.HighlightColor);
                return SystemBrush(IsLightTheme ? Color.FromRgb(0x14, 0x68, 0x59) : Color.FromRgb(0x88, 0xDD, 0xC1));
            }
        }

        // Ember 730 semantic & accent tint brushes (dark/light/high-contrast aware)
        public static SolidColorBrush InfoBrush
        {
            get
            {
                return EnsureThemeTextBrush(IsLightTheme ? Color.FromRgb(0x29, 0x5B, 0x99) : Color.FromRgb(0x89, 0xBB, 0xFC));
            }
        }

        public static SolidColorBrush InfoTintBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemBrush(SystemColors.ControlColor);
                return SystemBrush(IsLightTheme ? Color.FromRgb(0xCB, 0xE2, 0xF8) : Color.FromRgb(0x1E, 0x3A, 0x52));
            }
        }

        public static SolidColorBrush SuccessTintBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemBrush(SystemColors.ControlColor);
                return SystemBrush(IsLightTheme ? Color.FromRgb(0xC9, 0xEC, 0xDC) : Color.FromRgb(0x1B, 0x3F, 0x32));
            }
        }

        public static SolidColorBrush DangerTintBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemBrush(SystemColors.ControlColor);
                return SystemBrush(IsLightTheme ? Color.FromRgb(0xF9, 0xD8, 0xD8) : Color.FromRgb(0x4A, 0x20, 0x24));
            }
        }

        public static SolidColorBrush SkyBrush
        {
            get
            {
                return EnsureThemeTextBrush(IsLightTheme ? Color.FromRgb(0x31, 0x58, 0x8B) : Color.FromRgb(0x92, 0xC7, 0xE8));
            }
        }

        public static SolidColorBrush PurpleBrush
        {
            get
            {
                return EnsureThemeTextBrush(IsLightTheme ? Color.FromRgb(0x64, 0x48, 0x96) : Color.FromRgb(0xC3, 0xAF, 0xF6));
            }
        }

        /// <summary>
        /// Builds a live theme snapshot for the embedded EmojiFolderIcon module so its main window
        /// and every child dialog mirror Smart DE's active theme, gradients, picture blend, AI background,
        /// Classic Retro borders, and accent color.
        /// </summary>
        public static global::EmojiFolderIcon.UI.HostThemeSnapshot CreateEmojiHostThemeSnapshot(Action<Window>? attachHostWindow = null)
        {
            var pal = GetPalette();
            string activeName = IsSystemHighContrast ? "Windows High Contrast" : IsClassicRetroMode
                ? (IsClassicRetroDark ? "Classic Retro Dark" : "Classic Retro")
                : (UseCustomColors ? "Custom Colors" : CurrentTheme);

            var names = new List<string>(Palettes.Keys);
            if (!names.Contains(activeName, StringComparer.OrdinalIgnoreCase))
                names.Insert(0, activeName);

            var bgCol = IsSystemHighContrast ? SystemColors.WindowColor : ParseColor(pal.Bg);
            var textCol = TextBrush.Color;
            var borderCol = BorderBrush.Color;
            var accentCol = AccentBrush.Color;

            // Input & subtle well background: contrasts slightly against SurfaceBrush while staying readable
            var inputCol = IsClassicRetroMode
                ? (IsClassicRetroDark ? Color.FromRgb(0x16, 0x17, 0x20) : Color.FromRgb(0xF5, 0xF6, 0xFA))
                : !string.IsNullOrWhiteSpace(pal.Input)
                    ? ParseColor(pal.Input!)
                    : Color.FromArgb(
                    (byte)Math.Clamp((int)(255 * Math.Max(OpacityFactor * 0.94, 0.82)), 205, 250),
                    bgCol.R, bgCol.G, bgCol.B);
            var inputBrush = new SolidColorBrush(inputCol);
            inputBrush.Freeze();

            return new global::EmojiFolderIcon.UI.HostThemeSnapshot
            {
                ThemeName = activeName,
                AvailableThemeNames = names,
                WindowBackground = BlendedBgBrush,
                PanelBackground = PanelBgBrush,
                SurfaceBrush = SurfaceBrush,
                SurfaceHoverBrush = SurfaceHoverBrush,
                InputBackgroundBrush = inputBrush,
                TextBrush = TextBrush,
                SecondaryTextBrush = TextSecondaryBrush,
                OutlineBrush = BorderBrush,
                AccentBrush = AccentBrush,
                AccentGradientBrush = AccentOrThemeGradientBrush,
                AccentTextBrush = ContrastOnAccentBrush,
                SolidBgColor = bgCol,
                SolidTextColor = textCol,
                SolidBorderColor = borderCol,
                SolidAccentColor = accentCol,
                IsLightTheme = IsLightTheme,
                IsClassicRetroMode = IsClassicRetroMode,
                IsClassicRetroDark = IsClassicRetroDark,
                AttachHostWindow = attachHostWindow
            };
        }

        /// <summary>
        /// Builds a live theme snapshot for the embedded FlipperLogin module so its main window
        /// and every child dialog mirror Smart DE's active theme, window background, accent,
        /// Classic Retro chrome, and semantic status colors.
        /// </summary>
        public static global::FlipperLogin.App.FlipperHostThemeSnapshot CreateFlipperHostThemeSnapshot(Action<Window>? attachHostWindow = null)
        {
            var pal = GetPalette();
            string activeName = IsSystemHighContrast ? "Windows High Contrast" : IsClassicRetroMode
                ? (IsClassicRetroDark ? "Classic Retro Dark" : "Classic Retro")
                : (UseCustomColors ? "Custom Colors" : CurrentTheme);

            var names = new List<string>(Palettes.Keys);
            if (!names.Contains(activeName, StringComparer.OrdinalIgnoreCase))
                names.Insert(0, activeName);

            var bgCol = IsSystemHighContrast ? SystemColors.WindowColor : ParseColor(pal.Bg);
            var accCol = AccentBrush.Color;
            var sucCol = SuccessBrush.Color;
            var dngCol = DangerBrush.Color;
            var wrnCol = WarningBrush.Color;

            static SolidColorBrush MakeFrozen(Color c)
            {
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }

            static Color Shift(Color c, int delta) => Color.FromRgb(
                (byte)Math.Clamp(c.R + delta, 0, 255),
                (byte)Math.Clamp(c.G + delta, 0, 255),
                (byte)Math.Clamp(c.B + delta, 0, 255));

            var inputCol = IsClassicRetroMode
                ? (IsClassicRetroDark ? Color.FromRgb(0x16, 0x17, 0x20) : Color.FromRgb(0xF5, 0xF6, 0xFA))
                : !string.IsNullOrWhiteSpace(pal.Input)
                    ? ParseColor(pal.Input!)
                    : Color.FromArgb(
                    (byte)Math.Clamp((int)(255 * Math.Max(OpacityFactor * 0.94, 0.82)), 205, 250),
                    bgCol.R, bgCol.G, bgCol.B);

            return new global::FlipperLogin.App.FlipperHostThemeSnapshot
            {
                ThemeName = activeName,
                AvailableThemeNames = names,
                WindowBackground = BlendedBgBrush,
                PanelBackground = PanelBgBrush,
                SurfaceBrush = SurfaceBrush,
                SurfaceHoverBrush = SurfaceHoverBrush,
                InputBackgroundBrush = MakeFrozen(inputCol),
                TextBrush = TextBrush,
                SecondaryTextBrush = TextSecondaryBrush,
                OutlineBrush = BorderBrush,
                AccentBrush = AccentBrush,
                AccentHoverBrush = MakeFrozen(Shift(accCol, IsLightTheme ? -18 : 20)),
                AccentSoftBrush = MakeFrozen(Color.FromArgb(46, accCol.R, accCol.G, accCol.B)),
                AccentBorderBrush = MakeFrozen(Color.FromArgb(165, accCol.R, accCol.G, accCol.B)),
                AccentTextBrush = ContrastOnAccentBrush,
                SuccessBrush = SuccessBrush,
                SuccessSoftBrush = MakeFrozen(Color.FromArgb(42, sucCol.R, sucCol.G, sucCol.B)),
                SuccessBorderBrush = MakeFrozen(Color.FromArgb(145, sucCol.R, sucCol.G, sucCol.B)),
                DangerBrush = DangerBrush,
                DangerSoftBrush = MakeFrozen(Color.FromArgb(42, dngCol.R, dngCol.G, dngCol.B)),
                WarningBrush = WarningBrush,
                WarningSoftBrush = MakeFrozen(Color.FromArgb(44, wrnCol.R, wrnCol.G, wrnCol.B)),
                IsLightTheme = IsLightTheme,
                IsClassicRetroMode = IsClassicRetroMode,
                IsClassicRetroDark = IsClassicRetroDark,
                AttachHostWindow = attachHostWindow
            };
        }

        /// <summary>
        /// Builds a live theme snapshot for the embedded AniviaKM180Light module so its
        /// window, background, cards, controls, and dialogs mirror Smart DE's active theme live.
        /// </summary>
        public static global::AniviaKM180Light.AniviaHostThemeSnapshot CreateAniviaHostThemeSnapshot(Action<Window>? attachHostWindow = null)
        {
            var pal = GetPalette();
            string activeName = IsSystemHighContrast ? "Windows High Contrast" : IsClassicRetroMode
                ? (IsClassicRetroDark ? "Classic Retro Dark" : "Classic Retro")
                : (UseCustomColors ? "Custom Colors" : CurrentTheme);

            var names = new List<string>(Palettes.Keys);
            if (!names.Contains(activeName, StringComparer.OrdinalIgnoreCase))
                names.Insert(0, activeName);

            var bgCol = IsSystemHighContrast ? SystemColors.WindowColor : ParseColor(pal.Bg);
            var accCol = AccentBrush.Color;
            var sucCol = SuccessBrush.Color;

            static SolidColorBrush MakeFrozen(Color c)
            {
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }

            static Color Shift(Color c, int delta) => Color.FromRgb(
                (byte)Math.Clamp(c.R + delta, 0, 255),
                (byte)Math.Clamp(c.G + delta, 0, 255),
                (byte)Math.Clamp(c.B + delta, 0, 255));

            var mutedCol = IsClassicRetroMode
                ? (IsClassicRetroDark ? Color.FromRgb(0x28, 0x2A, 0x38) : Color.FromRgb(0xE2, 0xE6, 0xF0))
                : !string.IsNullOrWhiteSpace(pal.Input)
                    ? ParseColor(pal.Input!)
                    : Color.FromArgb(
                        (byte)Math.Clamp((int)(255 * Math.Max(OpacityFactor * 0.94, 0.82)), 205, 248),
                        (byte)Math.Clamp(bgCol.R + (IsLightTheme ? -22 : 28), 0, 255),
                        (byte)Math.Clamp(bgCol.G + (IsLightTheme ? -22 : 28), 0, 255),
                        (byte)Math.Clamp(bgCol.B + (IsLightTheme ? -22 : 28), 0, 255));

            var toastBgCol = IsSystemHighContrast
                ? SystemColors.WindowColor
                : IsLightTheme
                ? Color.FromArgb(240, 0x1F, 0x24, 0x33)
                : Color.FromArgb(240,
                    (byte)Math.Clamp(bgCol.R + 28, 0, 255),
                    (byte)Math.Clamp(bgCol.G + 28, 0, 255),
                    (byte)Math.Clamp(bgCol.B + 28, 0, 255));

            return new global::AniviaKM180Light.AniviaHostThemeSnapshot
            {
                ThemeName = activeName,
                AvailableThemeNames = names,
                WindowBackground = BlendedBgBrush,
                PanelBackground = PanelBgBrush,
                SurfaceBrush = SurfaceBrush,
                SurfaceHoverBrush = SurfaceHoverBrush,
                MutedSurfaceBrush = MakeFrozen(mutedCol),
                TextBrush = TextBrush,
                SecondaryTextBrush = TextSecondaryBrush,
                OutlineBrush = BorderBrush,
                AccentBrush = AccentBrush,
                AccentHoverBrush = MakeFrozen(Shift(accCol, IsLightTheme ? -18 : 20)),
                AccentTextBrush = ContrastOnAccentBrush,
                AccentColor = accCol,
                SuccessBrush = SuccessBrush,
                SuccessSoftBrush = MakeFrozen(Color.FromArgb(46, sucCol.R, sucCol.G, sucCol.B)),
                ToastBackgroundBrush = MakeFrozen(toastBgCol),
                ToastTextBrush = IsSystemHighContrast ? SystemBrush(SystemColors.WindowTextColor) : Brushes.White,
                IsLightTheme = IsLightTheme,
                IsClassicRetroMode = IsClassicRetroMode,
                IsClassicRetroDark = IsClassicRetroDark,
                AttachHostWindow = attachHostWindow
            };
        }

        /// <summary>
        /// Builds a live theme snapshot for the embedded HardwareInfo module so both its
        /// main window and floating Mini HUD mirror Smart DE's active theme and window background live.
        /// </summary>
        public static global::HardwareInfoApp.HardwareHostThemeSnapshot CreateHardwareHostThemeSnapshot(Action<Window>? attachHostWindow = null)
        {
            var pal = GetPalette();
            string activeName = IsSystemHighContrast ? "Windows High Contrast" : IsClassicRetroMode
                ? (IsClassicRetroDark ? "Classic Retro Dark" : "Classic Retro")
                : (UseCustomColors ? "Custom Colors" : CurrentTheme);

            var names = new List<string>(Palettes.Keys);
            if (!names.Contains(activeName, StringComparer.OrdinalIgnoreCase))
                names.Insert(0, activeName);

            var bgCol = IsSystemHighContrast ? SystemColors.WindowColor : ParseColor(pal.Bg);
            var accCol = AccentBrush.Color;
            bool isLight = IsLightTheme;

            static SolidColorBrush MakeFrozen(Color c)
            {
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }

            static SolidColorBrush AdaptSemantic(string hex, bool lightBg)
            {
                var c = ParseColor(hex);
                if (lightBg)
                {
                    c = Color.FromRgb(
                        (byte)(c.R * 0.68),
                        (byte)(c.G * 0.68),
                        (byte)(c.B * 0.68));
                }
                return MakeFrozen(c);
            }

            var mutedCol = IsClassicRetroMode
                ? (IsClassicRetroDark ? Color.FromRgb(0x28, 0x2A, 0x38) : Color.FromRgb(0xE8, 0xEC, 0xF4))
                : Color.FromArgb(
                    (byte)Math.Clamp((int)(255 * Math.Max(OpacityFactor * 0.94, 0.82)), 205, 248),
                    (byte)Math.Clamp(bgCol.R + (isLight ? -22 : 28), 0, 255),
                    (byte)Math.Clamp(bgCol.G + (isLight ? -22 : 28), 0, 255),
                    (byte)Math.Clamp(bgCol.B + (isLight ? -22 : 28), 0, 255));

            var mutedTextCol = isLight
                ? Color.FromRgb(0x47, 0x55, 0x69)
                : Color.FromRgb(0x94, 0xA3, 0xB8);

            var dividerCol = isLight
                ? Color.FromArgb(46, 15, 23, 42)
                : Color.FromArgb(44, 255, 255, 255);

            var barTrackCol = isLight
                ? Color.FromArgb(56, 15, 23, 42)
                : Color.FromArgb(140, 30, 41, 59);

            return new global::HardwareInfoApp.HardwareHostThemeSnapshot
            {
                ThemeName = activeName,
                AvailableThemeNames = names,
                WindowBackground = BlendedBgBrush,
                PanelBackground = PanelBgBrush,
                SurfaceBrush = SurfaceBrush,
                SurfaceHoverBrush = SurfaceHoverBrush,
                MutedSurfaceBrush = MakeFrozen(mutedCol),
                TextBrush = TextBrush,
                SecondaryTextBrush = TextSecondaryBrush,
                MutedTextBrush = MakeFrozen(mutedTextCol),
                OutlineBrush = BorderBrush,
                DividerBrush = MakeFrozen(dividerCol),
                BarTrackBrush = MakeFrozen(barTrackCol),
                AccentBrush = AccentBrush,
                AccentHeaderBrush = AccentOrThemeGradientBrush,
                AccentTextBrush = ContrastOnAccentBrush,
                AccentColor = accCol,
                SuccessBrush = AdaptSemantic(pal.Success, isLight),
                WarningBrush = AdaptSemantic(pal.Warning, isLight),
                DangerBrush = AdaptSemantic(pal.Danger, isLight),
                InfoBrush = AdaptSemantic("#22D3EE", isLight),
                PurpleBrush = AdaptSemantic("#A78BFA", isLight),
                IndigoBrush = AdaptSemantic("#818CF8", isLight),
                IsLightTheme = isLight,
                IsClassicRetroMode = IsClassicRetroMode,
                IsClassicRetroDark = IsClassicRetroDark,
                EffectiveTopBarHeightDip = Win32ShellService.EffectiveTopBarHeightDip,
                AttachHostWindow = attachHostWindow
            };
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, string pvParam, uint fWinIni);

        public static Color? GetPictureTintColor()
        {
            if (string.IsNullOrWhiteSpace(BackgroundImagePath) || !File.Exists(BackgroundImagePath))
                return null;
            if (_cachedBgTint.HasValue && _cachedBgTintPath.Equals(BackgroundImagePath, StringComparison.OrdinalIgnoreCase))
                return _cachedBgTint;

            try
            {
                using var bmp = new System.Drawing.Bitmap(BackgroundImagePath);
                long rSum = 0, gSum = 0, bSum = 0, count = 0;
                int stepX = Math.Max(1, bmp.Width / 24);
                int stepY = Math.Max(1, bmp.Height / 24);
                for (int y = 0; y < bmp.Height; y += stepY)
                {
                    for (int x = 0; x < bmp.Width; x += stepX)
                    {
                        var px = bmp.GetPixel(x, y);
                        rSum += px.R; gSum += px.G; bSum += px.B; count++;
                    }
                }
                if (count > 0)
                {
                    _cachedBgTint = Color.FromRgb((byte)(rSum / count), (byte)(gSum / count), (byte)(bSum / count));
                    _cachedBgTintPath = BackgroundImagePath;
                    return _cachedBgTint;
                }
            }
            catch { }
            return null;
        }

        public static string? ExtractDominantAccentHex(string imagePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath)) return null;
                using var orig = new System.Drawing.Bitmap(imagePath);
                using var small = new System.Drawing.Bitmap(orig, new System.Drawing.Size(24, 24));
                double bestScore = -1;
                System.Drawing.Color bestColor = System.Drawing.Color.FromArgb(96, 205, 255);

                for (int y = 0; y < small.Height; y++)
                {
                    for (int x = 0; x < small.Width; x++)
                    {
                        var c = small.GetPixel(x, y);
                        float sat = c.GetSaturation();
                        float bri = c.GetBrightness();
                        if (bri < 0.2f || bri > 0.85f || sat < 0.25f) continue;
                        double score = sat * (1.0 - Math.Abs(bri - 0.55));
                        if (score > bestScore)
                        {
                            bestScore = score;
                            bestColor = c;
                        }
                    }
                }
                return $"#{bestColor.R:X2}{bestColor.G:X2}{bestColor.B:X2}";
            }
            catch { return null; }
        }

        public static bool SetWindowsWallpaper(string imagePath)
        {
            try
            {
                return File.Exists(imagePath) &&
                       SystemParametersInfo(20 /* SPI_SETDESKWALLPAPER */, 0, imagePath, 0x01 | 0x02);
            }
            catch { return false; }
        }

        public static void SetBackgroundPicture(string? path, int? blendPercent = null)
        {
            if (path != null)
            {
                BackgroundImagePath = path;
                if (!string.Equals(_cachedBgImagePath, path, StringComparison.OrdinalIgnoreCase))
                {
                    _cachedBgImage = null;
                    _cachedBgImagePath = path;
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    {
                        try
                        {
                            var bmp = new BitmapImage();
                            bmp.BeginInit();
                            bmp.UriSource = new Uri(path, UriKind.Absolute);
                            bmp.CacheOption = BitmapCacheOption.OnLoad;
                            bmp.DecodePixelWidth = 1280;
                            bmp.EndInit();
                            bmp.Freeze();
                            _cachedBgImage = bmp;
                        }
                        catch { _cachedBgImage = null; }
                    }
                }
            }
            if (blendPercent.HasValue)
                BackgroundImageBlendPercent = Math.Clamp(blendPercent.Value, 0, 100);

            UpdateAppResources();
            ThemeChanged?.Invoke();
        }

        public static bool IsClassicRetroMode => ConfigService.Current.ClassicRetroMode;
        public static bool IsClassicRetroDark => ConfigService.Current.ClassicRetroMode && ConfigService.Current.ClassicRetroDark;

        public static ThemePalette ClassicRetroPalette { get; } = new()
        {
            Name = "Classic Retro",
            Bg = "#FFFFFF",
            Surface = "#FFFFFF",
            Text = "#000000",
            TextSecondary = "#27272A",
            Border = "#000000",
            Success = "#9DE074",
            Danger = "#D96B84",
            Warning = "#F3B755",
            SuggestedAccentHex = "#74B9DA",
            WallpaperScrimPercent = 0
        };

        public static ThemePalette ClassicRetroDarkPalette { get; } = new()
        {
            Name = "Classic Retro Dark",
            Bg = "#121318",
            Surface = "#1C1D26",
            Text = "#FFFFFF",
            TextSecondary = "#D4D4D8",
            Border = "#E4E4E7",
            Success = "#9DE074",
            Danger = "#D96B84",
            Warning = "#F3B755",
            SuggestedAccentHex = "#74B9DA",
            WallpaperScrimPercent = 0
        };

        public static void SetClassicRetroMode(bool enabled, bool? dark = null)
        {
            // The window layout is owned by AutoTilingService and is left as the user set it.
            ConfigService.Current.ClassicRetroMode = enabled;
            if (dark.HasValue) ConfigService.Current.ClassicRetroDark = dark.Value;
            ConfigService.Save();
            UpdateAppResources();
            ThemeChanged?.Invoke();
        }

        public static System.Windows.Media.Effects.DropShadowEffect CreateClassicShadowEffect() => new()
        {
            Color = IsClassicRetroDark ? Color.FromRgb(116, 185, 218) : Colors.Black,
            BlurRadius = 0,
            ShadowDepth = 4,
            Direction = 315,
            Opacity = 1.0
        };

        public static ThemePalette GetPalette()
        {
            if (IsClassicRetroMode) return IsClassicRetroDark ? ClassicRetroDarkPalette : ClassicRetroPalette;
            if (UseCustomColors) return CustomPalette;
            return Palettes.TryGetValue(CurrentTheme, out var p) ? p : Palettes["Dark"];
        }

        public static double OpacityFactor => IsSystemHighContrast || IsClassicRetroMode ? 1.0 : (100.0 - TransparencyPercent) / 100.0;

        public static Color ParseColor(string hex, byte? overrideAlpha = null)
        {
            hex = hex.TrimStart('#');
            if (hex.Length == 6)
            {
                byte r = Convert.ToByte(hex.Substring(0, 2), 16);
                byte g = Convert.ToByte(hex.Substring(2, 2), 16);
                byte b = Convert.ToByte(hex.Substring(4, 2), 16);
                return Color.FromArgb(overrideAlpha ?? 255, r, g, b);
            }
            if (hex.Length == 8)
            {
                byte a = overrideAlpha ?? Convert.ToByte(hex.Substring(0, 2), 16);
                byte r = Convert.ToByte(hex.Substring(2, 2), 16);
                byte g = Convert.ToByte(hex.Substring(4, 2), 16);
                byte b = Convert.ToByte(hex.Substring(6, 2), 16);
                return Color.FromArgb(a, r, g, b);
            }
            return Colors.Transparent;
        }

        public static SolidColorBrush BrushFromHex(string hex, double? alphaMultiplier = null)
        {
            var c = ParseColor(hex);
            if (alphaMultiplier.HasValue)
                c.A = (byte)Math.Clamp((int)(255 * alphaMultiplier.Value), 0, 255);
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public static SolidColorBrush InputBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemBrush(SystemColors.WindowColor);
                if (IsClassicRetroMode) return IsClassicRetroDark ? BrushFromHex("#121318") : Brushes.White;
                var palette = GetPalette();
                return BrushFromHex(string.IsNullOrWhiteSpace(palette.Input) ? palette.Bg : palette.Input!, Math.Max(OpacityFactor, 0.94));
            }
        }

        // Kept as the existing public name for controls that already use it
        // as an inset or editable surface.
        public static SolidColorBrush BgBrush => InputBrush;

        /// <summary>
        /// The base layer for panel/glass backgrounds (19.9.0): when the
        /// active palette defines a glass gradient (Aurora, Blush, Sage),
        /// panels get that diagonal two-stop gradient at the usual opacity
        /// factor; otherwise the flat Bg colour, exactly as before.
        /// </summary>
        public static Brush GlassBaseBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemColors.WindowBrush;
                var p = GetPalette();
                if (!UseCustomColors &&
                    !string.IsNullOrWhiteSpace(p.GlassGradientFrom) &&
                    !string.IsNullOrWhiteSpace(p.GlassGradientTo))
                {
                    byte alpha = (byte)Math.Clamp((int)(255 * OpacityFactor), 0, 255);
                    var lg = new LinearGradientBrush
                    {
                        StartPoint = new System.Windows.Point(0, 0),
                        EndPoint = new System.Windows.Point(1, 1)
                    };
                    var cFrom = ParseColor(p.GlassGradientFrom!); cFrom.A = alpha;
                    var cTo = ParseColor(p.GlassGradientTo!); cTo.A = alpha;
                    lg.GradientStops.Add(new GradientStop(cFrom, 0.0));
                    lg.GradientStops.Add(new GradientStop(cTo, 1.0));
                    lg.Freeze();
                    return lg;
                }
                return BgBrush;
            }
        }

        public static Brush BlendedBgBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemColors.WindowBrush;
                if (IsClassicRetroMode) return IsClassicRetroDark ? BrushFromHex("#121318") : Brushes.White;
                Brush baseBrush;
                if (ConfigService.Current.EnableAiAbstractBg)
                {
                    baseBrush = AiBackgroundGeneratorService.GetAiAbstractBrush(
                        ConfigService.Current.AiAbstractBgPrompt,
                        OpacityFactor);
                }
                else if (!UseCustomColors && CurrentTheme.Equals("Pastel Dream", StringComparison.OrdinalIgnoreCase))
                {
                    baseBrush = AiBackgroundGeneratorService.GetPastelStripesBrush(OpacityFactor);
                }
                else
                {
                    baseBrush = GlassBaseBrush;
                }

                if (_cachedBgImage == null || BackgroundImageBlendPercent <= 0)
                    return baseBrush;

                var group = new DrawingGroup();
                var bgRect = new System.Windows.Rect(0, 0, 100, 100);
                group.Children.Add(new GeometryDrawing(baseBrush, null, new RectangleGeometry(bgRect)));

                // Readability scrim (UI polish pass): a dark layer between the base
                // colour and the blended picture keeps panel text readable over
                // bright wallpapers. WPF transparent windows have no portable
                // backdrop-blur, so a layered scrim is the honest equivalent.
                // 19.9.0: the strength is per-theme (palette WallpaperScrimPercent;
                // 28 = the long-standing default for all older palettes).
                double scrimAlpha = Math.Clamp(BackgroundImageBlendPercent / 100.0, 0.0, 1.0)
                    * (GetPalette().WallpaperScrimPercent / 100.0);
                var scrim = new SolidColorBrush(Color.FromArgb((byte)(scrimAlpha * 255), 8, 10, 18));
                scrim.Freeze();
                group.Children.Add(new GeometryDrawing(scrim, null, new RectangleGeometry(bgRect)));

                double imgAlpha = Math.Clamp((BackgroundImageBlendPercent / 100.0) * OpacityFactor, 0.0, 1.0);
                var imgBrush = new ImageBrush(_cachedBgImage)
                {
                    Stretch = Stretch.UniformToFill,
                    Opacity = imgAlpha
                };
                imgBrush.Freeze();
                group.Children.Add(new GeometryDrawing(imgBrush, null, new RectangleGeometry(bgRect)));

                var db = new DrawingBrush(group) { Stretch = Stretch.UniformToFill };
                GpuAccelerationService.ConfigureBrushCaching(db);
                return db;
            }
        }
        public static SolidColorBrush SurfaceBrush => IsSystemHighContrast ? SystemBrush(SystemColors.ControlColor) : IsClassicRetroMode ? (IsClassicRetroDark ? BrushFromHex("#1C1D26") : Brushes.White) : BrushFromHex(GetPalette().Surface, Math.Clamp(OpacityFactor * 0.92, 0.15, 0.96));
        public static SolidColorBrush SurfaceHoverBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemBrush(SystemColors.HighlightColor);
                var p = GetPalette();
                var c = ParseColor(p.Surface);
                bool isLight = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) > 128;
                int delta = isLight ? -18 : 22;
                c = Color.FromArgb(
                    (byte)Math.Clamp((int)(255 * Math.Min(0.98, OpacityFactor + 0.08)), 0, 255),
                    (byte)Math.Clamp(c.R + delta, 0, 255),
                    (byte)Math.Clamp(c.G + delta, 0, 255),
                    (byte)Math.Clamp(c.B + delta, 0, 255));
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }
        }

        public static SolidColorBrush TextBrush
        {
            get
            {
                var bg = GetEffectiveBackgroundColor();
                var b = new SolidColorBrush(SubtractFromBackground(bg));
                b.Freeze();
                return b;
            }
        }

        public static SolidColorBrush TextSecondaryBrush
        {
            get
            {
                var bg = GetEffectiveBackgroundColor();
                var sub = SubtractFromBackground(bg);
                var muted = Color.FromRgb(
                    (byte)Math.Clamp((int)Math.Round(sub.R * 0.78 + bg.R * 0.22), 0, 255),
                    (byte)Math.Clamp((int)Math.Round(sub.G * 0.78 + bg.G * 0.22), 0, 255),
                    (byte)Math.Clamp((int)Math.Round(sub.B * 0.78 + bg.B * 0.22), 0, 255));
                var b = new SolidColorBrush(EnsureContrastColor(bg, muted));
                b.Freeze();
                return b;
            }
        }

        public static Color GetEffectiveBackgroundColor()
        {
            Color baseCol;
            if (ConfigService.Current.EnableAiAbstractBg && AiBackgroundGeneratorService.LastAiBaseColor.HasValue)
            {
                baseCol = AiBackgroundGeneratorService.LastAiBaseColor.Value;
            }
            else if (!UseCustomColors && CurrentTheme.Equals("Pastel Dream", StringComparison.OrdinalIgnoreCase))
            {
                baseCol = AiBackgroundGeneratorService.PastelEffectiveBg;
            }
            else
            {
                baseCol = ParseColor(GetPalette().Bg);
            }

            var tint = GetPictureTintColor();
            if (tint.HasValue && BackgroundImageBlendPercent > 0)
            {
                double t = Math.Clamp(BackgroundImageBlendPercent / 100.0, 0.0, 0.85);
                baseCol = Color.FromRgb(
                    (byte)Math.Clamp(baseCol.R + (tint.Value.R - baseCol.R) * t, 0, 255),
                    (byte)Math.Clamp(baseCol.G + (tint.Value.G - baseCol.G) * t, 0, 255),
                    (byte)Math.Clamp(baseCol.B + (tint.Value.B - baseCol.B) * t, 0, 255));
            }
            return baseCol;
        }

        private static readonly double[] LinearChannel = BuildLinearChannelTable();

        private static double[] BuildLinearChannelTable()
        {
            var table = new double[256];
            for (int i = 0; i < 256; i++)
            {
                double s = i / 255.0;
                table[i] = s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return table;
        }

        public static double RelativeLuminance(Color c) =>
            0.2126 * LinearChannel[c.R] + 0.7152 * LinearChannel[c.G] + 0.0722 * LinearChannel[c.B];

        public static double ContrastRatio(Color a, Color b)
        {
            double l1 = RelativeLuminance(a);
            double l2 = RelativeLuminance(b);
            if (l1 < l2) (l1, l2) = (l2, l1);
            return (l1 + 0.05) / (l2 + 0.05);
        }

        /// <summary>Computes a background-aware text color by subtracting the background RGB
        /// from 255 (complementary color). On mid-tone gray backgrounds where the pure complement
        /// lacks contrast, pushes it toward white or black until WCAG AA (4.5:1) is reached.</summary>
        public static Color SubtractFromBackground(Color bg, double minContrast = 4.5)
        {
            Color sub = Color.FromRgb(
                (byte)(255 - bg.R),
                (byte)(255 - bg.G),
                (byte)(255 - bg.B));
            if (ContrastRatio(bg, sub) >= minContrast)
                return sub;

            Color black = Color.FromRgb(0, 0, 0);
            Color white = Color.FromRgb(255, 255, 255);
            Color pole = ContrastRatio(bg, white) >= ContrastRatio(bg, black) ? white : black;

            for (int step = 1; step <= 10; step++)
            {
                double t = step / 10.0;
                var candidate = Color.FromRgb(
                    (byte)Math.Clamp((int)Math.Round(sub.R + (pole.R - sub.R) * t), 0, 255),
                    (byte)Math.Clamp((int)Math.Round(sub.G + (pole.G - sub.G) * t), 0, 255),
                    (byte)Math.Clamp((int)Math.Round(sub.B + (pole.B - sub.B) * t), 0, 255));
                if (ContrastRatio(bg, candidate) >= minContrast)
                    return candidate;
            }
            return pole;
        }

        private static Color EnsureContrastColor(Color bg, Color preferred)
        {
            if (ContrastRatio(bg, preferred) >= 4.5)
                return preferred;
            return SubtractFromBackground(bg, 4.5);
        }

        private static SolidColorBrush EnsureThemeTextBrush(Color preferred)
        {
            if (IsSystemHighContrast) return SystemBrush(SystemColors.WindowTextColor);
            var brush = new SolidColorBrush(EnsureContrastColor(GetEffectiveBackgroundColor(), preferred));
            brush.Freeze();
            return brush;
        }

        /// <summary>Readable accent color for text and small glyphs on themed surfaces.</summary>
        public static SolidColorBrush AccentTextBrush => EnsureThemeTextBrush(ParseColor(AccentHex));

        private static System.Windows.Media.Effects.DropShadowEffect CreateThemeTextShadowEffect()
        {
            // A small opposite-value edge keeps text distinct over the app's
            // translucent cards and wallpaper. System High Contrast owns its
            // own rendering and must not be decorated with a shadow.
            var effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = IsSystemHighContrast
                    ? Colors.Transparent
                    : RelativeLuminance(GetEffectiveBackgroundColor()) > 0.179
                        ? Colors.White
                        : Colors.Black,
                BlurRadius = IsSystemHighContrast ? 0 : 1.6,
                ShadowDepth = IsSystemHighContrast ? 0 : 0.7,
                Opacity = IsSystemHighContrast ? 0 : 0.48
            };
            effect.Freeze();
            return effect;
        }
        public static SolidColorBrush BorderBrush => IsSystemHighContrast ? SystemBrush(SystemColors.WindowTextColor) : IsClassicRetroMode ? (IsClassicRetroDark ? BrushFromHex("#E4E4E7") : Brushes.Black) : BrushFromHex(GetPalette().Border, 0.75);
        public static SolidColorBrush AccentBrush => IsSystemHighContrast ? SystemBrush(SystemColors.HighlightColor) : IsClassicRetroMode ? BrushFromHex("#74B9DA") : BrushFromHex(AccentHex);

        /// <summary>The theme accent at 55% alpha — the "resting" state of
        /// accent indicators (e.g. Dock running dots for inactive apps,
        /// 19.9.0) next to the full-strength active accent.</summary>
        public static SolidColorBrush AccentDimBrush => IsSystemHighContrast ? SystemBrush(SystemColors.HighlightColor) : BrushFromHex(AccentHex, 0.55);

        #region UI polish tokens (v19.8.0)

        /// <summary>True when the active palette's background is light.</summary>
        public static bool IsLightTheme
        {
            get
            {
                if (IsSystemHighContrast)
                    return (0.2126 * SystemColors.WindowColor.R + 0.7152 * SystemColors.WindowColor.G + 0.0722 * SystemColors.WindowColor.B) > 128;
                var c = ParseColor(GetPalette().Bg);
                return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) > 128;
            }
        }

        private static readonly SolidColorBrush _hoverChipLight = CreateFrozenBrush(Color.FromArgb(38, 15, 23, 42));
        private static readonly SolidColorBrush _hoverChipDark = CreateFrozenBrush(Color.FromArgb(52, 255, 255, 255));
        private static readonly SolidColorBrush _chipLight = CreateFrozenBrush(Color.FromArgb(14, 15, 23, 42));
        private static readonly SolidColorBrush _chipDark = CreateFrozenBrush(Color.FromArgb(18, 255, 255, 255));

        private static SolidColorBrush CreateFrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        /// <summary>The one shared hover highlight ("chip") for bar/dock items.
        /// White-alpha on dark themes, black-alpha on light themes.</summary>
        public static SolidColorBrush HoverChipBrush => IsSystemHighContrast ? SystemBrush(SystemColors.HighlightColor) : IsLightTheme ? _hoverChipLight : _hoverChipDark;

        /// <summary>Subtle always-on chip background that groups small icons
        /// (e.g. tray tiles) into one visual family.</summary>
        public static SolidColorBrush ChipBrush => IsSystemHighContrast ? SystemBrush(SystemColors.ControlColor) : IsLightTheme ? _chipLight : _chipDark;

        /// <summary>Dark scrim used behind desktop icon labels/tiles. It sits on
        /// the wallpaper (not on a themed surface), so it stays dark in both
        /// themes — that's what keeps white label text readable.</summary>
        public static SolidColorBrush ScrimBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemBrush(SystemColors.WindowColor);
                var b = new SolidColorBrush(Color.FromArgb(166, 15, 23, 42));
                b.Freeze();
                return b;
            }
        }

        /// <summary>Glass tile background for desktop stack/drive tiles: the dark
        /// scrim layered under the themed surface colour, so tiles stay readable
        /// over bright wallpaper areas while still following the theme.</summary>
        public static Brush GlassTileBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemColors.ControlBrush;
                var group = new DrawingGroup();
                var rect = new System.Windows.Rect(0, 0, 100, 100);
                group.Children.Add(new GeometryDrawing(ScrimBrush, null, new RectangleGeometry(rect)));
                group.Children.Add(new GeometryDrawing(SurfaceBrush, null, new RectangleGeometry(rect)));
                var db = new DrawingBrush(group) { Stretch = Stretch.Fill };
                db.Freeze();
                return db;
            }
        }

        /// <summary>Panel background with a readability floor: blended/AI/image
        /// backgrounds keep BlendedBgBrush (which now carries its own scrim);
        /// plain themed panels are never more transparent than 94% opacity.</summary>
        public static Brush PanelBgBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemColors.WindowBrush;
                if (IsClassicRetroMode)
                    return IsClassicRetroDark ? BrushFromHex("#121318") : Brushes.White;
                if (_cachedBgImage != null && BackgroundImageBlendPercent > 0)
                    return BlendedBgBrush;
                if (ConfigService.Current.EnableAiAbstractBg)
                    return BlendedBgBrush;
                if (!UseCustomColors && CurrentTheme.Equals("Pastel Dream", StringComparison.OrdinalIgnoreCase))
                    return AiBackgroundGeneratorService.GetPastelStripesBrush(Math.Max(OpacityFactor, 0.94));
                var p = GetPalette();
                if (!UseCustomColors &&
                    !string.IsNullOrWhiteSpace(p.GlassGradientFrom) &&
                    !string.IsNullOrWhiteSpace(p.GlassGradientTo))
                {
                    // 19.9.0: gradient-glass palettes keep their gradient on
                    // plain panels too, at the 94% readability floor.
                    byte alpha = (byte)Math.Clamp((int)(255 * Math.Max(OpacityFactor, 0.94)), 0, 255);
                    var lg = new LinearGradientBrush
                    {
                        StartPoint = new System.Windows.Point(0, 0),
                        EndPoint = new System.Windows.Point(1, 1)
                    };
                    var cFrom = ParseColor(p.GlassGradientFrom!); cFrom.A = alpha;
                    var cTo = ParseColor(p.GlassGradientTo!); cTo.A = alpha;
                    lg.GradientStops.Add(new GradientStop(cFrom, 0.0));
                    lg.GradientStops.Add(new GradientStop(cTo, 1.0));
                    lg.Freeze();
                    return lg;
                }
                return BrushFromHex(GetPalette().Bg, Math.Max(OpacityFactor, 0.94));
            }
        }

        #endregion
        public static SolidColorBrush SuccessBrush => EnsureThemeTextBrush(ParseColor(GetPalette().Success));
        public static SolidColorBrush DangerBrush => EnsureThemeTextBrush(ParseColor(GetPalette().Danger));
        public static SolidColorBrush WarningBrush => EnsureThemeTextBrush(ParseColor(GetPalette().Warning));

        public static Brush AccentOrThemeGradientBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemBrush(SystemColors.HighlightColor);
                if (CurrentTheme == "Pride")
                {
                    var lg = new LinearGradientBrush
                    {
                        StartPoint = new System.Windows.Point(0, 0),
                        EndPoint = new System.Windows.Point(1, 0)
                    };
                    lg.GradientStops.Add(new GradientStop(ParseColor("#E40303"), 0.0));
                    lg.GradientStops.Add(new GradientStop(ParseColor("#FF8C00"), 0.2));
                    lg.GradientStops.Add(new GradientStop(ParseColor("#FFED00"), 0.4));
                    lg.GradientStops.Add(new GradientStop(ParseColor("#008026"), 0.6));
                    lg.GradientStops.Add(new GradientStop(ParseColor("#24408E"), 0.8));
                    lg.GradientStops.Add(new GradientStop(ParseColor("#732982"), 1.0));
                    lg.Freeze();
                    return lg;
                }
                if (CurrentTheme == "Trans Pride")
                {
                    var lg = new LinearGradientBrush
                    {
                        StartPoint = new System.Windows.Point(0, 0),
                        EndPoint = new System.Windows.Point(1, 0)
                    };
                    lg.GradientStops.Add(new GradientStop(ParseColor("#5BCEFA"), 0.0));
                    lg.GradientStops.Add(new GradientStop(ParseColor("#F5A9B8"), 0.25));
                    lg.GradientStops.Add(new GradientStop(ParseColor("#FFFFFF"), 0.5));
                    lg.GradientStops.Add(new GradientStop(ParseColor("#F5A9B8"), 0.75));
                    lg.GradientStops.Add(new GradientStop(ParseColor("#5BCEFA"), 1.0));
                    lg.Freeze();
                    return lg;
                }
                return AccentBrush;
            }
        }

        public static SolidColorBrush ContrastOnAccentBrush
        {
            get
            {
                if (IsSystemHighContrast) return SystemBrush(SystemColors.HighlightTextColor);
                var c = ParseColor(AccentHex);
                // Exact WCAG crossover where black and white yield equal contrast is L ≈ 0.179.
                return RelativeLuminance(c) > 0.179
                    ? Brushes.Black
                    : Brushes.White;
            }
        }

        #region DWM Glass / Acrylic Backdrop

        [StructLayout(LayoutKind.Sequential)]
        private struct ACCENTPOLICY
        {
            public int AccentState;
            public int AccentFlags;
            public uint GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINCOMPATTRDATA
        {
            public int Attribute;
            public IntPtr Data;
            public UIntPtr SizeOfData;
        }

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINCOMPATTRDATA data);

        public static void ApplyGlassBackdrop(Window window, bool rounded = true)
        {
            try
            {
                GpuAccelerationService.AttachWindow(window);
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                if (IsSystemHighContrast)
                {
                    int systemDark = (0.2126 * SystemColors.WindowColor.R + 0.7152 * SystemColors.WindowColor.G + 0.0722 * SystemColors.WindowColor.B) <= 128 ? 1 : 0;
                    DwmSetWindowAttribute(hwnd, 20, ref systemDark, sizeof(int));
                    return;
                }

                var p = GetPalette();
                var bgCol = ParseColor(p.Bg);
                bool isLight = (0.2126 * bgCol.R + 0.7152 * bgCol.G + 0.0722 * bgCol.B) > 128;

                int dark = isLight ? 0 : 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));

                int corner = rounded ? 2 : 1;
                DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));

                // Ensure any previous DWM accent policy is cleared so WPF AllowsTransparency
                // renders true per-pixel alpha transparency without opaque DWM backing.
                var accent = new ACCENTPOLICY { AccentState = 0, AccentFlags = 0, GradientColor = 0, AnimationId = 0 };
                int size = Marshal.SizeOf(accent);
                IntPtr ptr = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(accent, ptr, false);
                    var data = new WINCOMPATTRDATA { Attribute = 19, Data = ptr, SizeOfData = (UIntPtr)size };
                    SetWindowCompositionAttribute(hwnd, ref data);
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }
            catch { }
        }

        #endregion
    }
}

