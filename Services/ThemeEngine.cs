using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Color = System.Windows.Media.Color;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace GrouvyaDesktop.Services
{
    public class ThemePalette
    {
        public string Name { get; set; } = "Dark";
        public string Bg { get; set; } = "#1e1e2d";
        public string Surface { get; set; } = "#2d2d3d";
        public string Text { get; set; } = "#ffffff";
        public string TextSecondary { get; set; } = "#b0b0b0";
        public string Border { get; set; } = "#3d3d3d";
        public string Success { get; set; } = "#00c853";
        public string Danger { get; set; } = "#e63946";
        public string Warning { get; set; } = "#ffaa00";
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

        public static string CurrentTheme { get; private set; } = "Dark";
        public static string AccentHex { get; private set; } = "#6200ea";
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
                Bg = "#1e1e2d",
                Surface = "#2d2d3d",
                Text = "#ffffff",
                TextSecondary = "#b0b0b0",
                Border = "#3d3d3d",
                Success = "#00c853",
                Danger = "#e63946",
                Warning = "#ffaa00"
            },
            ["Light"] = new ThemePalette
            {
                Name = "Light",
                Bg = "#f5f6fa",
                Surface = "#ffffff",
                Text = "#000000",
                TextSecondary = "#5f6368",
                Border = "#e0e0e0",
                Success = "#2e7d32",
                Danger = "#d32f2f",
                Warning = "#f57c00"
            },
            ["Neon Night"] = new ThemePalette
            {
                Name = "Neon Night",
                Bg = "#0f0c29",
                Surface = "#1a1a2e",
                Text = "#e0e0e0",
                TextSecondary = "#9a9ae0",
                Border = "#302b63",
                Success = "#00ffcc",
                Danger = "#ff007f",
                Warning = "#ffea00"
            },
            ["Nordic Forest"] = new ThemePalette
            {
                Name = "Nordic Forest",
                Bg = "#2e3440",
                Surface = "#3b4252",
                Text = "#eceff4",
                TextSecondary = "#d8dee9",
                Border = "#4c566a",
                Success = "#a3be8c",
                Danger = "#bf616a",
                Warning = "#ebcb8b"
            },
            ["Pride"] = new ThemePalette
            {
                Name = "Pride",
                Bg = "#121212",
                Surface = "#1e1e1e",
                Text = "#ffffff",
                TextSecondary = "#A0A0A0",
                Border = "#732982",
                Success = "#008026",
                Danger = "#E40303",
                Warning = "#FFED00",
                IsSpecialGradient = true
            },
            ["Trans Pride"] = new ThemePalette
            {
                Name = "Trans Pride",
                Bg = "#1a1a2e",
                Surface = "#16213e",
                Text = "#ffffff",
                TextSecondary = "#5BCEFA",
                Border = "#F5A9B8",
                Success = "#5BCEFA",
                Danger = "#F5A9B8",
                Warning = "#fdfdfd",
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
                Bg = "#ffb3ba",
                Surface = "#ffdfba",
                Text = "#2d2d2d",
                TextSecondary = "#555555",
                Border = "#ffffba",
                Success = "#baffc9",
                Danger = "#ffb3ba",
                Warning = "#ffffba"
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
                Surface = "#0B0B0E",
                Text = "#F5F5F7",
                TextSecondary = "#9CA3AF",
                Border = "#26262B",
                Success = "#00E676",
                Danger = "#FF2D55",
                Warning = "#FFD60A",
                WallpaperScrimPercent = 42,
                SuggestedAccentHex = "#00E5FF"
            },
            ["Blush"] = new ThemePalette
            {
                Name = "Blush",
                Bg = "#F7E8E4",
                Surface = "#FFF6F1",
                Text = "#3D2C29",
                TextSecondary = "#8A6D64",
                Border = "#E8C4B8",
                Success = "#2E7D32",
                Danger = "#C2432B",
                Warning = "#B26A00",
                GlassGradientFrom = "#F9DED2",
                GlassGradientTo = "#F3C9CE",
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
                Bg = "#1D1E26",
                Surface = "#252632",
                Text = "#F3F4F8",
                TextSecondary = "#9CA3B8",
                Border = "#323444",
                Success = "#2DD4BF",
                Danger = "#F87171",
                Warning = "#F59E0B",
                GlassGradientFrom = "#20212B",
                GlassGradientTo = "#191A22",
                WallpaperScrimPercent = 35,
                SuggestedAccentHex = "#7B74D4"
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
            ThemeChanged?.Invoke();
        }

        public static void UpdateAppResources()
        {
            try
            {
                var res = Application.Current?.Resources;
                if (res == null) return;
                res["ThemeAccentBrush"] = AccentBrush;
                res["ThemeBgBrush"] = BrushFromHex(GetPalette().Bg, 0.96);
                res["ThemeSurfaceBrush"] = SurfaceBrush;
                res["ThemeBorderBrush"] = BorderBrush;
                res["ThemeTextBrush"] = TextBrush;
                res["ThemeTextSecondaryBrush"] = TextSecondaryBrush;
                res["ThemeContrastOnAccentBrush"] = ContrastOnAccentBrush;
                res["HoverChipBrush"] = HoverChipBrush;
                res["ChipBrush"] = ChipBrush;
            }
            catch { }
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

        public static void SetWindowsWallpaper(string imagePath)
        {
            try
            {
                if (File.Exists(imagePath))
                    SystemParametersInfo(20 /* SPI_SETDESKWALLPAPER */, 0, imagePath, 0x01 | 0x02);
            }
            catch { }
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
            ConfigService.Current.ClassicRetroMode = enabled;
            if (dark.HasValue) ConfigService.Current.ClassicRetroDark = dark.Value;
            ConfigService.Current.WindowLayoutStyle = enabled ? "Centered Cascade" : "Floating (Themed)";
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

        public static double OpacityFactor => IsClassicRetroMode ? 1.0 : (100.0 - TransparencyPercent) / 100.0;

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

        public static SolidColorBrush BgBrush => BrushFromHex(GetPalette().Bg, OpacityFactor);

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
        public static SolidColorBrush SurfaceBrush => IsClassicRetroMode ? (IsClassicRetroDark ? BrushFromHex("#1C1D26") : Brushes.White) : BrushFromHex(GetPalette().Surface, Math.Clamp(OpacityFactor * 0.92, 0.15, 0.96));
        public static SolidColorBrush SurfaceHoverBrush
        {
            get
            {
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
                if (IsClassicRetroMode) return IsClassicRetroDark ? Brushes.White : Brushes.Black;
                var bg = GetEffectiveBackgroundColor();
                var pref = ParseColor(GetPalette().Text);
                var c = EnsureContrastColor(bg, pref, isSecondary: false);
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }
        }

        public static SolidColorBrush TextSecondaryBrush
        {
            get
            {
                var bg = GetEffectiveBackgroundColor();
                var pref = ParseColor(GetPalette().TextSecondary);
                var c = EnsureContrastColor(bg, pref, isSecondary: true);
                var b = new SolidColorBrush(c);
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

        public static double RelativeLuminance(Color c)
        {
            static double Lin(byte ch)
            {
                double s = ch / 255.0;
                return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        }

        private static double ContrastRatio(Color a, Color b)
        {
            double l1 = RelativeLuminance(a);
            double l2 = RelativeLuminance(b);
            if (l1 < l2) (l1, l2) = (l2, l1);
            return (l1 + 0.05) / (l2 + 0.05);
        }

        private static Color EnsureContrastColor(Color bg, Color preferred, bool isSecondary)
        {
            bool bgIsLight = RelativeLuminance(bg) > 0.34;
            if (!isSecondary)
                return bgIsLight ? Color.FromRgb(0, 0, 0) : Color.FromRgb(255, 255, 255);

            bool prefIsLight = RelativeLuminance(preferred) > 0.45;
            if (bgIsLight != prefIsLight && ContrastRatio(bg, preferred) >= 3.8)
                return preferred;

            return bgIsLight ? Color.FromRgb(39, 39, 42) : Color.FromRgb(176, 182, 200);
        }
        public static SolidColorBrush BorderBrush => IsClassicRetroMode ? (IsClassicRetroDark ? BrushFromHex("#E4E4E7") : Brushes.Black) : BrushFromHex(GetPalette().Border, 0.75);
        public static SolidColorBrush AccentBrush => IsClassicRetroMode ? BrushFromHex("#74B9DA") : BrushFromHex(AccentHex);

        /// <summary>The theme accent at 55% alpha — the "resting" state of
        /// accent indicators (e.g. Dock running dots for inactive apps,
        /// 19.9.0) next to the full-strength active accent.</summary>
        public static SolidColorBrush AccentDimBrush => BrushFromHex(AccentHex, 0.55);

        #region UI polish tokens (v19.8.0)

        /// <summary>True when the active palette's background is light.</summary>
        public static bool IsLightTheme
        {
            get
            {
                var c = ParseColor(GetPalette().Bg);
                return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) > 128;
            }
        }

        private static readonly SolidColorBrush _hoverChipLight = CreateFrozenBrush(Color.FromArgb(26, 15, 23, 42));
        private static readonly SolidColorBrush _hoverChipDark = CreateFrozenBrush(Color.FromArgb(36, 255, 255, 255));
        private static readonly SolidColorBrush _chipLight = CreateFrozenBrush(Color.FromArgb(16, 15, 23, 42));
        private static readonly SolidColorBrush _chipDark = CreateFrozenBrush(Color.FromArgb(20, 255, 255, 255));

        private static SolidColorBrush CreateFrozenBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        /// <summary>The one shared hover highlight ("chip") for bar/dock items.
        /// White-alpha on dark themes, black-alpha on light themes.</summary>
        public static SolidColorBrush HoverChipBrush => IsLightTheme ? _hoverChipLight : _hoverChipDark;

        /// <summary>Subtle always-on chip background that groups small icons
        /// (e.g. tray tiles) into one visual family.</summary>
        public static SolidColorBrush ChipBrush => IsLightTheme ? _chipLight : _chipDark;

        /// <summary>Dark scrim used behind desktop icon labels/tiles. It sits on
        /// the wallpaper (not on a themed surface), so it stays dark in both
        /// themes — that's what keeps white label text readable.</summary>
        public static SolidColorBrush ScrimBrush
        {
            get
            {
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
                if (_cachedBgImage != null && BackgroundImageBlendPercent > 0)
                    return BlendedBgBrush;
                if (ConfigService.Current.EnableAiAbstractBg)
                    return BlendedBgBrush;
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
        public static SolidColorBrush SuccessBrush => BrushFromHex(GetPalette().Success);
        public static SolidColorBrush DangerBrush => BrushFromHex(GetPalette().Danger);
        public static SolidColorBrush WarningBrush => BrushFromHex(GetPalette().Warning);

        public static Brush AccentOrThemeGradientBrush
        {
            get
            {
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
                if (IsClassicRetroMode) return IsClassicRetroDark ? Brushes.White : Brushes.Black;
                var c = ParseColor(AccentHex);
                return RelativeLuminance(c) > 0.35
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
            public int SizeOfData;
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
                    var data = new WINCOMPATTRDATA { Attribute = 19, Data = ptr, SizeOfData = size };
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
