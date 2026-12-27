using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Generates crisp, high-resolution, colourful multi-stop gradient vector icons (DrawingImage)
    /// for all Smart DE shell UI elements, replacing monochrome MDL2 glyphs.
    /// </summary>
    public static class ColorfulIconHelper
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ImageSource> Cache = new(StringComparer.OrdinalIgnoreCase);

        static ColorfulIconHelper()
        {
            ThemeEngine.ThemeChanged += () => Cache.Clear();
        }

        public static bool IsMonochrome => ConfigService.Current.UseMonochromeIcons;

        public static void ClearCache() => Cache.Clear();

        private static ImageSource ToMonochromeIfNeeded(BitmapSource src)
        {
            if (!IsMonochrome) return src;
            var gray = new FormatConvertedBitmap(src, PixelFormats.Gray8, null, 0);
            gray.Freeze();
            return gray;
        }

        /// <summary>The developer's photo for the Settings → About Me card
        /// (Assets/about-author.png, embedded like the logos). Deliberately
        /// NOT passed through the monochrome conversion — it is a photo,
        /// not an icon. Same loose-file fallback as GetAppLogo for
        /// loose-file deployments.</summary>
        public static ImageSource? GetAuthorPhoto()
        {
            const string key = "__author_photo__";
            if (Cache.TryGetValue(key, out var cached)) return cached;
            try
            {
                using var stream = System.Reflection.Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("GrouvyaDesktop.Assets.about-author.png");
                if (stream != null)
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = stream;
                    bi.EndInit();
                    bi.Freeze();
                    Cache[key] = bi;
                    return bi;
                }
            }
            catch { }
            try
            {
                string pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "about-author.png");
                if (File.Exists(pngPath))
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.UriSource = new Uri(pngPath, UriKind.Absolute);
                    bi.EndInit();
                    bi.Freeze();
                    Cache[key] = bi;
                    return bi;
                }
            }
            catch { }
            return null;
        }

        public static ImageSource? GetAppLogo()
        {
            string key = IsMonochrome ? "__app_logo_mono__" : "__app_logo__";
            if (Cache.TryGetValue(key, out var cached)) return cached;

            try
            {
                using var stream = System.Reflection.Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("GrouvyaDesktop.Assets.app.png");
                if (stream != null)
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = stream;
                    bi.EndInit();
                    bi.Freeze();
                    var res = ToMonochromeIfNeeded(bi);
                    Cache[key] = res;
                    return res;
                }
            }
            catch { }

            try
            {
                string pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.png");
                if (File.Exists(pngPath))
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.UriSource = new Uri(pngPath, UriKind.Absolute);
                    bi.EndInit();
                    bi.Freeze();
                    var res = ToMonochromeIfNeeded(bi);
                    Cache[key] = res;
                    return res;
                }
            }
            catch { }

            return GetIcon("menu");
        }

        public static ImageSource GetSettingsLogo() => GetIcon("settings");

        public static ImageSource GetIcon(string name)
        {
            bool mono = IsMonochrome;
            var effBg = ThemeEngine.GetEffectiveBackgroundColor();
            bool bgIsLight = (0.2126 * effBg.R + 0.7152 * effBg.G + 0.0722 * effBg.B) > 135;
            string cacheKey = mono
                ? $"mono:{ThemeEngine.TextBrush.Color}:{name}"
                : $"color:{(bgIsLight ? "L" : "D")}:{name}";
            if (Cache.TryGetValue(cacheKey, out var cached)) return cached;

            DrawingImage img = name.ToLowerInvariant() switch
            {
                "menu" => BuildBadge("#06B6D4", "#8B5CF6", "M 6,7 H 18 M 6,12 H 18 M 6,17 H 18", mono, bgIsLight),
                "search" => BuildBadge("#38BDF8", "#3B82F6", "M 10.5,5 A 5.5,5.5 0 1 1 10.49,5 Z M 14.5,14.5 L 19.5,19.5", mono, bgIsLight),
                "terminal" => BuildBadge("#10B981", "#059669", "M 5.5,7.5 L 10,12 L 5.5,16.5 M 11.5,16.5 H 18.5", mono, bgIsLight),
                "taskmgr" => BuildBadge("#F97316", "#EF4444", "M 4,14 H 7.5 L 10,7 L 13.5,17 L 16,11.5 L 19.5,14", mono, bgIsLight),
                "usb" => BuildBadge("#14B8A6", "#0EA5E9", "M 12,4 V 19 M 9,7 L 12,4 L 15,7 M 7,12 H 12 M 17,10 H 12 M 12,19 A 2,2 0 1 1 11.99,19 Z", mono, bgIsLight),
                "bluetooth" => BuildBadge("#3B82F6", "#6366F1", "M 11,4 V 20 L 16.5,15.5 L 8,8.5 M 8,15.5 L 16.5,8.5 L 11,4", mono, bgIsLight),
                "network" => BuildBadge("#22D3EE", "#0284C7", "M 4.5,9.5 A 11,11 0 0 1 19.5,9.5 M 7.5,13 A 6.5,6.5 0 0 1 16.5,13 M 10.5,16.5 A 2.2,2.2 0 0 1 13.5,16.5", mono, bgIsLight),
                "volume" => BuildBadge("#8B5CF6", "#EC4899", "M 5,10 H 8.5 L 13,6 V 18 L 8.5,14 H 5 Z M 16,9.5 A 4,4 0 0 1 16,14.5 M 18.5,7.5 A 7,7 0 0 1 18.5,16.5", mono, bgIsLight),
                "screenshot" => BuildBadge("#F59E0B", "#EA580C", "M 4,7.5 H 7.5 L 9,5.5 H 15 L 16.5,7.5 H 20 V 18.5 H 4 Z M 12,10 A 3,3 0 1 1 11.99,10 Z", mono, bgIsLight),
                "colorpicker" => BuildBadge("#EC4899", "#F43F5E", "M 16.5,4.5 L 19.5,7.5 L 9.5,17.5 L 5.5,18.5 L 6.5,14.5 Z M 13.5,7.5 L 16.5,10.5", mono, bgIsLight),
                "clipboard" => BuildBadge("#6366F1", "#8B5CF6", "M 8,5 H 16 V 19 H 8 Z M 9.5,3.5 H 14.5 V 6 H 9.5 Z M 10.5,10 H 13.5 M 10.5,13.5 H 13.5", mono, bgIsLight),
                "quicksettings" => BuildBadge("#0EA5E9", "#2563EB", "M 5,8 H 19 M 5,16 H 19 M 9,6 V 10 M 15,14 V 18", mono, bgIsLight),
                "focus" => BuildBadge("#A855F7", "#6366F1", "M 15.5,5.5 A 6.5,6.5 0 1 0 18.5,14.5 A 5,5 0 0 1 15.5,5.5 Z", mono, bgIsLight),
                "notifications" => BuildBadge("#F43F5E", "#FB923C", "M 12,4.5 A 4.5,4.5 0 0 1 16.5,9 V 14 L 18.5,16.5 H 5.5 L 7.5,14 V 9 A 4.5,4.5 0 0 1 12,4.5 Z M 10.5,18.5 H 13.5", mono, bgIsLight),
                "folder" => BuildBadge("#FBBF24", "#D97706", "M 4,6.5 H 10 L 12,8.5 H 20 V 18 H 4 Z", mono, bgIsLight),
                "settings" => BuildBadge("#38BDF8", "#6366F1", "M 12,8 A 4,4 0 1 1 11.99,8 Z M 12,3.5 V 5.5 M 12,18.5 V 20.5 M 3.5,12 H 5.5 M 18.5,12 H 20.5 M 6,6 L 7.5,7.5 M 16.5,16.5 L 18,18 M 18,6 L 16.5,7.5 M 7.5,16.5 L 6,18", mono, bgIsLight),
                "controlpanel" => BuildBadge("#10B981", "#14B8A6", "M 5,7 H 19 M 5,12 H 19 M 5,17 H 19 M 9,5 V 9 M 15,10 V 14 M 11,15 V 19", mono, bgIsLight),
                "godmode" => BuildBadge("#F59E0B", "#EF4444", "M 12,4 L 14.5,9 L 20,9.8 L 16,13.6 L 17,19 L 12,16.3 L 7,19 L 8,13.6 L 4,9.8 L 9.5,9 Z", mono, bgIsLight),
                "admintools" => BuildBadge("#6366F1", "#EC4899", "M 12,3.5 L 18.5,6.2 V 11.5 C 18.5,15.8 15.7,19 12,20.5 C 8.3,19 5.5,15.8 5.5,11.5 V 6.2 Z M 9.5,12 L 11.3,13.8 L 15,9.8", mono, bgIsLight),
                "themes" => BuildBadge("#EC4899", "#8B5CF6", "M 12,4 A 8,8 0 1 0 19.5,14.5 A 2.5,2.5 0 0 1 16,12 A 2,2 0 0 1 18,10 A 5.5,5.5 0 0 0 12,4 Z", mono, bgIsLight),
                "about" => BuildBadge("#06B6D4", "#3B82F6", "M 12,4 A 8,8 0 1 1 11.99,4 Z M 12,10.5 V 16.5 M 12,7.5 V 8", mono, bgIsLight),
                _ => BuildBadge("#64748B", "#475569", "M 6,6 H 18 V 18 H 6 Z", mono, bgIsLight)
            };

            img.Freeze();
            Cache[cacheKey] = img;
            return img;
        }

        private static Color AdaptIconColor(Color c, bool bgIsLight)
        {
            if (bgIsLight)
            {
                // Make icon deeper/darker on light backgrounds for crisp contrast
                return Color.FromRgb((byte)(c.R * 0.58), (byte)(c.G * 0.58), (byte)(c.B * 0.58));
            }
            // Make icon brighter/luminous on dark backgrounds
            return Color.FromRgb(
                (byte)Math.Min(255, c.R + (255 - c.R) * 0.42),
                (byte)Math.Min(255, c.G + (255 - c.G) * 0.42),
                (byte)Math.Min(255, c.B + (255 - c.B) * 0.42));
        }

        private static DrawingImage BuildBadge(string hex1, string hex2, string pathData, bool mono, bool bgIsLight)
        {
            var group = new DrawingGroup();

            // Transparent 24x24 canvas bounds for uniform alignment (no opaque box background)
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));

            Brush strokeBrush;
            Brush fillBrush;
            if (mono)
            {
                var fgCol = bgIsLight ? Color.FromRgb(15, 23, 42) : Color.FromRgb(248, 250, 252);
                strokeBrush = new SolidColorBrush(fgCol);
                fillBrush = new SolidColorBrush(Color.FromArgb(40, fgCol.R, fgCol.G, fgCol.B));
            }
            else
            {
                var c1 = AdaptIconColor((Color)ColorConverter.ConvertFromString(hex1), bgIsLight);
                var c2 = AdaptIconColor((Color)ColorConverter.ConvertFromString(hex2), bgIsLight);
                strokeBrush = new LinearGradientBrush(c1, c2, new Point(0, 0), new Point(1, 1));
                fillBrush = new LinearGradientBrush(
                    Color.FromArgb(68, c1.R, c1.G, c1.B),
                    Color.FromArgb(48, c2.R, c2.G, c2.B),
                    new Point(0, 0), new Point(1, 1));
            }

            var glyphGeo = Geometry.Parse(pathData);
            group.Children.Add(new GeometryDrawing(fillBrush, null, glyphGeo));

            var pen = new Pen(strokeBrush, 2.35)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            group.Children.Add(new GeometryDrawing(null, pen, glyphGeo));

            if (!mono)
            {
                var rimCol = bgIsLight ? Color.FromArgb(45, 0, 0, 0) : Color.FromArgb(105, 255, 255, 255);
                var rimPen = new Pen(new SolidColorBrush(rimCol), 0.7)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round
                };
                group.Children.Add(new GeometryDrawing(null, rimPen, glyphGeo));
            }

            return new DrawingImage(group);
        }
    }
}
