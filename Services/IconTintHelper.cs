using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Icon tint (19.9.0, item D; composite rewritten 19.9.1). One
    /// shared setting (<c>DesktopConfig.IconTintColor</c> +
    /// <c>IconTintStrength</c>, 0 = off) tints the icons Smart DE
    /// renders in its menus (Start Menu first and foremost), on the
    /// desktop, and inside desktop fences — every surface calls
    /// <see cref="Tint"/> at render time, so the tint is always live
    /// and there is no second copy of any icon.
    ///
    /// How it works (19.9.1): the source is converted to a plain
    /// Bgra32 pixel buffer and every pixel with alpha &gt; 0 is blended
    /// toward the tint colour by exactly strength/100:
    /// <c>out = src + (tint − src) × k</c>, alpha untouched. At 100 %
    /// the icon becomes the flat tint colour in the icon's own
    /// silhouette — unmistakable; at 50 % it is a half-way wash.
    ///
    /// Why not the 19.9.0 approach: that version composited a
    /// DrawingGroup whose tint layer was masked by an ImageBrush over
    /// the source and rendered the group into a RenderTargetBitmap.
    /// On Nia's machine that composite produced no visible tint for
    /// ANY icon (frozen HICON bitmaps and DrawingImages alike), and
    /// because every failure was swallowed by a bare catch, the
    /// feature no-opped invisibly. Per-pixel blending has no mask
    /// brush and no nested drawing groups — there is no equivalent
    /// silent failure mode — and genuine failures are now logged
    /// (once per source type, so a bad icon can't flood app.log).
    /// At strength 0 the ORIGINAL source is returned untouched.
    /// Results are cached per source instance; the cache is dropped
    /// whenever the setting changes (<see cref="Invalidate"/>).
    /// </summary>
    public static class IconTintHelper
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageSource, ImageSource> Cache = new();
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> LoggedFailureTypes = new();
        private static string _lastLoggedSetting = "";

        public static bool IsActive => Math.Clamp(ConfigService.Current.IconTintStrength, 0, 100) > 0;

        /// <summary>Drop all tinted copies (call after any tint setting
        /// change). Surfaces re-render through Tint() and pick the new
        /// values up.</summary>
        public static void Invalidate()
        {
            try { Cache.Clear(); } catch { }
        }

        public static ImageSource? Tint(ImageSource? source)
        {
            if (source == null) return null;
            int strength = Math.Clamp(ConfigService.Current.IconTintStrength, 0, 100);
            if (strength <= 0) return source;
            try
            {
                if (Cache.TryGetValue(source, out var cached)) return cached;
                string colourHex = ConfigService.Current.IconTintColor;
                var rendered = RenderTinted(source,
                    ThemeEngine.ParseColor(colourHex),
                    strength / 100.0);
                Cache.AddOrUpdate(source, rendered);
                string key = $"{colourHex}@{strength}";
                if (_lastLoggedSetting != key)
                {
                    _lastLoggedSetting = key;
                    AppLog.Write($"IconTint: tint active — colour {colourHex}, strength {strength}% (pixel blend).");
                }
                return rendered;
            }
            catch (Exception ex)
            {
                // Never cost the icon — but never fail silently either:
                // one app.log line per source type, then the original.
                string typeName = source.GetType().Name;
                if (LoggedFailureTypes.TryAdd(typeName, 0))
                    AppLog.Write($"IconTint: tint failed for a {typeName} icon ({ex.GetType().Name}: {ex.Message}); showing the original icon. Further failures of this type are not logged.");
                return source;
            }
        }

        private static ImageSource RenderTinted(ImageSource source, Color tint, double k)
        {
            var bmp = source as BitmapSource ?? Rasterize(source);
            if (bmp.Format != PixelFormats.Bgra32)
            {
                var converted = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
                converted.Freeze();
                bmp = converted;
            }

            int w = bmp.PixelWidth, h = bmp.PixelHeight;
            if (w <= 0 || h <= 0) return source;
            int stride = w * 4;
            var pixels = new byte[stride * h];
            bmp.CopyPixels(pixels, stride, 0);

            byte tr = tint.R, tg = tint.G, tb = tint.B;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte a = pixels[i + 3];
                if (a == 0) continue;
                // Bgra32 channel order: B, G, R, A. Alpha is preserved
                // exactly; only the colour moves toward the tint.
                pixels[i]     = (byte)(pixels[i]     + (tb - pixels[i])     * k);
                pixels[i + 1] = (byte)(pixels[i + 1] + (tg - pixels[i + 1]) * k);
                pixels[i + 2] = (byte)(pixels[i + 2] + (tr - pixels[i + 2]) * k);
            }

            var result = BitmapSource.Create(w, h, bmp.DpiX, bmp.DpiY,
                PixelFormats.Bgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }

        /// <summary>Non-bitmap sources (the generated glyph
        /// DrawingImages) are rasterised once with a plain image draw —
        /// no masks, no groups — then blended like any bitmap.</summary>
        private static BitmapSource Rasterize(ImageSource source)
        {
            double w = source.Width, h = source.Height;
            if (double.IsNaN(w) || double.IsNaN(h) || w <= 0 || h <= 0) { w = 48; h = 48; }
            int pw = (int)Math.Clamp(Math.Ceiling(w), 16, 256);
            int ph = (int)Math.Clamp(Math.Ceiling(h), 16, 256);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawImage(source, new Rect(0, 0, pw, ph));
            var bmp = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            bmp.Freeze();
            return bmp;
        }
    }
}
