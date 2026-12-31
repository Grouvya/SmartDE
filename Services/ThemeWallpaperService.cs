using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Generates and applies a matching high-resolution themed Windows desktop wallpaper
    /// and syncs Windows Light/Dark mode whenever Smart DE's theme changes (when enabled).
    /// Saves the user's previous wallpaper so disabling the toggle restores it cleanly.
    /// </summary>
    public static class ThemeWallpaperService
    {
        public static bool SuppressSystemChanges { get; set; }

        private static int _applyGeneration;
        private static string _lastAppliedKey = "";

        private const int HWND_BROADCAST = 0xffff;
        private const uint WM_SETTINGCHANGE = 0x001A;
        private const uint SMTO_ABORTIFHUNG = 0x0002;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(
            IntPtr hWnd, uint Msg, UIntPtr wParam, string lParam,
            uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

        private static string CacheDirectory
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GrouvyaDesktop",
                    "theme-wallpapers");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static void ApplyForCurrentThemeAsync(bool force = false)
        {
            if (!ConfigService.Current.SyncWindowsBackgroundWithTheme) return;

            // Capture theme state on caller thread
            var pal = ThemeEngine.GetPalette();
            string themeName = ThemeEngine.IsClassicRetroMode
                ? (ThemeEngine.IsClassicRetroDark ? "Classic Retro Dark" : "Classic Retro")
                : (ThemeEngine.UseCustomColors ? "Custom" : ThemeEngine.CurrentTheme);
            string bgHex = pal.Bg;
            string surfaceHex = pal.Surface;
            string accentHex = ThemeEngine.AccentHex;
            string successHex = pal.Success;
            string borderHex = pal.Border;
            string? gradFrom = ThemeEngine.UseCustomColors ? null : pal.GlassGradientFrom;
            string? gradTo = ThemeEngine.UseCustomColors ? null : pal.GlassGradientTo;
            bool isLight = ThemeEngine.IsLightTheme;
            bool classic = ThemeEngine.IsClassicRetroMode;
            bool classicDark = ThemeEngine.IsClassicRetroDark;

            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new Rectangle(0, 0, 1920, 1080);
            double srcW = Math.Max(1, bounds.Width);
            double srcH = Math.Max(1, bounds.Height);
            // Scale proportionally so ultrawide / tall displays keep their native aspect ratio.
            double scaleDown = Math.Min(1.0, Math.Min(2560.0 / srcW, 1440.0 / srcH));
            double scaleUp = Math.Max(1.0, Math.Max(1280.0 / srcW, 720.0 / srcH));
            double scale = scaleDown < 1.0 ? scaleDown : Math.Min(scaleUp, Math.Min(2560.0 / srcW, 1440.0 / srcH));
            int width = Math.Clamp((int)Math.Round(srcW * scale), 640, 2560);
            int height = Math.Clamp((int)Math.Round(srcH * scale), 360, 1440);

            string key = $"{themeName}|{bgHex}|{surfaceHex}|{accentHex}|{gradFrom}|{gradTo}|{classic}|{classicDark}|{width}x{height}";
            if (!force && string.Equals(key, _lastAppliedKey, StringComparison.OrdinalIgnoreCase))
                return;

            int gen = Interlocked.Increment(ref _applyGeneration);

            _ = Task.Run(async () =>
            {
                try
                {
                    // Coalesce rapid theme/accent clicks
                    await Task.Delay(120).ConfigureAwait(false);
                    if (gen != Volatile.Read(ref _applyGeneration)) return;
                    if (!ConfigService.Current.SyncWindowsBackgroundWithTheme) return;

                    string pngPath = EnsureWallpaperImage(
                        key, themeName, bgHex, surfaceHex, accentHex, successHex, borderHex,
                        gradFrom, gradTo, classic, classicDark, width, height);

                    if (gen != Volatile.Read(ref _applyGeneration)) return;
                    if (SuppressSystemChanges) return;
                    if (!ConfigService.Current.SyncWindowsBackgroundWithTheme) return;

                    CapturePreviousWallpaperIfNeeded();
                    SetWallpaperFillStyle();
                    if (gen != Volatile.Read(ref _applyGeneration)) return;
                    if (!ConfigService.Current.SyncWindowsBackgroundWithTheme) return;
                    if (!ThemeEngine.SetWindowsWallpaper(pngPath)) return;
                    _lastAppliedKey = key;
                    SyncWindowsLightDarkMode(isLight);
                    PruneOldWallpapers(pngPath);
                }
                catch { }
            });
        }

        public static bool RestorePreviousWindowsWallpaper()
        {
            Interlocked.Increment(ref _applyGeneration);
            if (SuppressSystemChanges) return false;
            _lastAppliedKey = "";
            try
            {
                string prev = ConfigService.Current.PreviousWindowsWallpaperPath;
                if (!string.IsNullOrWhiteSpace(prev) && File.Exists(prev) && !IsGeneratedThemeWallpaper(prev))
                    return ThemeEngine.SetWindowsWallpaper(prev);
            }
            catch { }
            return false;
        }

        private static bool IsGeneratedThemeWallpaper(string path)
        {
            try
            {
                string full = Path.GetFullPath(path);
                string dir = Path.GetFullPath(CacheDirectory);
                return full.StartsWith(dir, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static void CapturePreviousWallpaperIfNeeded()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
                string? current = key?.GetValue("WallPaper")?.ToString();
                if (!string.IsNullOrWhiteSpace(current) && File.Exists(current) && !IsGeneratedThemeWallpaper(current))
                {
                    if (!string.Equals(ConfigService.Current.PreviousWindowsWallpaperPath, current, StringComparison.OrdinalIgnoreCase))
                    {
                        var disp = System.Windows.Application.Current?.Dispatcher;
                        if (disp != null && !disp.HasShutdownStarted)
                        {
                            disp.BeginInvoke(() =>
                            {
                                try
                                {
                                    ConfigService.Current.PreviousWindowsWallpaperPath = current;
                                    ConfigService.Save();
                                }
                                catch { }
                            });
                        }
                        else
                        {
                            ConfigService.Current.PreviousWindowsWallpaperPath = current;
                            ConfigService.Save();
                        }
                    }
                }
            }
            catch { }
        }

        private static void SetWallpaperFillStyle()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", writable: true);
                key?.SetValue("WallpaperStyle", "10", RegistryValueKind.String);
                key?.SetValue("TileWallpaper", "0", RegistryValueKind.String);
            }
            catch { }
        }

        private static void SyncWindowsLightDarkMode(bool isLight)
        {
            try
            {
                int val = isLight ? 1 : 0;
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: true);
                if (key == null) return;

                bool changed = false;
                if (key.GetValue("AppsUseLightTheme") is not int curApps || curApps != val)
                {
                    key.SetValue("AppsUseLightTheme", val, RegistryValueKind.DWord);
                    changed = true;
                }
                if (key.GetValue("SystemUsesLightTheme") is not int curSys || curSys != val)
                {
                    key.SetValue("SystemUsesLightTheme", val, RegistryValueKind.DWord);
                    changed = true;
                }
                if (changed)
                {
                    SendMessageTimeout(
                        new IntPtr(HWND_BROADCAST),
                        WM_SETTINGCHANGE,
                        UIntPtr.Zero,
                        "ImmersiveColorSet",
                        SMTO_ABORTIFHUNG,
                        300,
                        out _);
                }
            }
            catch { }
        }

        public static string EnsureWallpaperImage(
            string key, string themeName, string bgHex, string surfaceHex, string accentHex,
            string successHex, string borderHex, string? gradFrom, string? gradTo,
            bool classic, bool classicDark, int width, int height)
        {
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant();
            string safeName = string.Concat(themeName.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
            string outPath = Path.Combine(CacheDirectory, $"smartde_{safeName}_{hash}.png");
            if (File.Exists(outPath) && new FileInfo(outPath).Length > 1024)
                return outPath;

            using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            var bgCol = ParseDrawingColor(bgHex, Color.FromArgb(30, 30, 45));
            var surfCol = ParseDrawingColor(surfaceHex, Color.FromArgb(45, 45, 61));
            var accCol = ParseDrawingColor(accentHex, Color.FromArgb(98, 0, 234));
            var secCol = ParseDrawingColor(successHex, Color.FromArgb(0, 200, 83));
            var bdrCol = ParseDrawingColor(borderHex, Color.FromArgb(61, 61, 61));

            var fullRect = new Rectangle(0, 0, width, height);

            if (classic)
            {
                Color baseC = classicDark ? Color.FromArgb(18, 19, 24) : Color.FromArgb(245, 247, 251);
                Color gridC = classicDark ? Color.FromArgb(42, 116, 185, 218) : Color.FromArgb(34, 30, 41, 59);
                using var fill = new SolidBrush(baseC);
                g.FillRectangle(fill, fullRect);

                // Crisp retro dot/line grid
                int step = Math.Max(28, width / 54);
                using var dotBrush = new SolidBrush(gridC);
                for (int y = step / 2; y < height; y += step)
                    for (int x = step / 2; x < width; x += step)
                        g.FillEllipse(dotBrush, x - 1.5f, y - 1.5f, 3f, 3f);

                DrawSoftOrb(g, width * 0.80f, height * 0.22f, width * 0.34f, Color.FromArgb(classicDark ? 55 : 42, 116, 185, 218));
                DrawSoftOrb(g, width * 0.18f, height * 0.78f, width * 0.30f, Color.FromArgb(classicDark ? 40 : 32, 243, 183, 85));
            }
            else if (themeName.Equals("Pastel Dream", StringComparison.OrdinalIgnoreCase))
            {
                using var lg = new LinearGradientBrush(fullRect, Color.FromArgb(255, 196, 206), Color.FromArgb(196, 228, 255), 35f);
                var cb = new ColorBlend(6)
                {
                    Colors = new[]
                    {
                        Color.FromArgb(255, 186, 196),
                        Color.FromArgb(255, 224, 188),
                        Color.FromArgb(255, 250, 196),
                        Color.FromArgb(194, 250, 212),
                        Color.FromArgb(188, 224, 255),
                        Color.FromArgb(228, 206, 242)
                    },
                    Positions = new[] { 0f, 0.2f, 0.4f, 0.6f, 0.8f, 1f }
                };
                lg.InterpolationColors = cb;
                g.FillRectangle(lg, fullRect);
                DrawSoftOrb(g, width * 0.22f, height * 0.26f, width * 0.36f, Color.FromArgb(95, 255, 255, 255));
                DrawSoftOrb(g, width * 0.78f, height * 0.72f, width * 0.40f, Color.FromArgb(80, 255, 240, 250));
            }
            else if (themeName.Equals("Pride", StringComparison.OrdinalIgnoreCase))
            {
                using var lg = new LinearGradientBrush(fullRect, Color.FromArgb(16, 14, 24), Color.FromArgb(28, 18, 36), 42f);
                g.FillRectangle(lg, fullRect);
                Color[] pride =
                {
                    Color.FromArgb(115, 228, 3, 3),
                    Color.FromArgb(115, 255, 140, 0),
                    Color.FromArgb(105, 255, 237, 0),
                    Color.FromArgb(110, 0, 128, 38),
                    Color.FromArgb(120, 36, 64, 142),
                    Color.FromArgb(125, 115, 41, 130)
                };
                for (int i = 0; i < pride.Length; i++)
                {
                    float frac = (i + 0.5f) / pride.Length;
                    DrawSoftOrb(g, width * (0.14f + 0.72f * frac), height * (0.24f + 0.52f * frac), width * 0.34f, pride[i]);
                }
            }
            else if (themeName.Equals("Trans Pride", StringComparison.OrdinalIgnoreCase))
            {
                using var lg = new LinearGradientBrush(fullRect, Color.FromArgb(18, 24, 48), Color.FromArgb(28, 22, 54), 38f);
                g.FillRectangle(lg, fullRect);
                DrawSoftOrb(g, width * 0.18f, height * 0.25f, width * 0.44f, Color.FromArgb(135, 91, 206, 250));
                DrawSoftOrb(g, width * 0.82f, height * 0.75f, width * 0.44f, Color.FromArgb(135, 91, 206, 250));
                DrawSoftOrb(g, width * 0.36f, height * 0.62f, width * 0.38f, Color.FromArgb(125, 245, 169, 184));
                DrawSoftOrb(g, width * 0.66f, height * 0.36f, width * 0.38f, Color.FromArgb(125, 245, 169, 184));
                DrawSoftOrb(g, width * 0.50f, height * 0.50f, width * 0.30f, Color.FromArgb(75, 255, 255, 255));
            }
            else
            {
                // Modern layered mesh gradient for Dark, Light, Aurora, Midnight, Blush, Sage,
                // Slate Bento, Neon Night, Nordic Forest, Shattered Glass, and Custom Colors
                Color cStart = !string.IsNullOrWhiteSpace(gradFrom)
                    ? ParseDrawingColor(gradFrom!, bgCol)
                    : ShiftColor(bgCol, IsDark(bgCol) ? -8 : 6);
                Color cEnd = !string.IsNullOrWhiteSpace(gradTo)
                    ? ParseDrawingColor(gradTo!, surfCol)
                    : BlendColor(bgCol, surfCol, 0.75);

                using var lg = new LinearGradientBrush(fullRect, cStart, cEnd, 38f);
                g.FillRectangle(lg, fullRect);

                bool dark = IsDark(bgCol);
                int orbAlpha1 = dark ? 95 : 70;
                int orbAlpha2 = dark ? 72 : 54;
                int orbAlpha3 = dark ? 52 : 42;

                DrawSoftOrb(g, width * 0.78f, height * 0.24f, width * 0.42f, Color.FromArgb(orbAlpha1, accCol));
                DrawSoftOrb(g, width * 0.20f, height * 0.78f, width * 0.40f, Color.FromArgb(orbAlpha2, BlendColor(accCol, secCol, 0.45)));
                DrawSoftOrb(g, width * 0.52f, height * 0.46f, width * 0.34f, Color.FromArgb(orbAlpha3, BlendColor(surfCol, bdrCol, 0.5)));

                // Subtle diagonal glass highlight ribbon
                using var sheenPath = new GraphicsPath();
                sheenPath.AddPolygon(new[]
                {
                    new PointF(-width * 0.1f, height * 0.65f),
                    new PointF(width * 1.1f, height * 0.15f),
                    new PointF(width * 1.1f, height * 0.38f),
                    new PointF(-width * 0.1f, height * 0.88f)
                });
                using var sheenBrush = new LinearGradientBrush(
                    new PointF(0, 0), new PointF(width, height),
                    Color.FromArgb(dark ? 18 : 28, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255));
                g.FillPath(sheenBrush, sheenPath);
            }

            string tmp = $"{outPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                bmp.Save(tmp, ImageFormat.Png);
                File.Move(tmp, outPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
            return outPath;
        }

        private static void DrawSoftOrb(Graphics g, float cx, float cy, float radius, Color centerColor)
        {
            using var path = new GraphicsPath();
            path.AddEllipse(cx - radius, cy - radius, radius * 2f, radius * 2f);
            using var pgb = new PathGradientBrush(path)
            {
                CenterPoint = new PointF(cx, cy),
                CenterColor = centerColor,
                SurroundColors = new[] { Color.FromArgb(0, centerColor.R, centerColor.G, centerColor.B) },
                FocusScales = new PointF(0.15f, 0.15f)
            };
            g.FillPath(pgb, path);
        }

        private static void PruneOldWallpapers(string keepPath)
        {
            try
            {
                var files = Directory.GetFiles(CacheDirectory, "smartde_*.png")
                    .Select(p => new FileInfo(p))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Skip(16)
                    .ToList();
                foreach (var fi in files)
                {
                    if (!fi.FullName.Equals(keepPath, StringComparison.OrdinalIgnoreCase))
                        try { fi.Delete(); } catch { }
                }
            }
            catch { }
        }

        private static Color ParseDrawingColor(string hex, Color fallback)
        {
            try
            {
                var c = ThemeEngine.ParseColor(hex);
                return Color.FromArgb(255, c.R, c.G, c.B);
            }
            catch { return fallback; }
        }

        private static bool IsDark(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) < 132;

        private static Color ShiftColor(Color c, int delta) => Color.FromArgb(
            255,
            Math.Clamp(c.R + delta, 0, 255),
            Math.Clamp(c.G + delta, 0, 255),
            Math.Clamp(c.B + delta, 0, 255));

        private static Color BlendColor(Color a, Color b, double t) => Color.FromArgb(
            255,
            Math.Clamp((int)(a.R + (b.R - a.R) * t), 0, 255),
            Math.Clamp((int)(a.G + (b.G - a.G) * t), 0, 255),
            Math.Clamp((int)(a.B + (b.B - a.B) * t), 0, 255));
    }
}
