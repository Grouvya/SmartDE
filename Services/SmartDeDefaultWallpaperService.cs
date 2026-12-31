using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;

namespace GrouvyaDesktop.Services
{
    public sealed record BuiltInWallpaperItem(string Label, string SizeHint, string RelativePath);

    public static class SmartDeDefaultWallpaperService
    {
        public const string AssetRelativePath = "Assets\\Wallpapers\\SmartDE-Concept-16x9.png";

        public static IReadOnlyList<BuiltInWallpaperItem> BuiltInWallpapers { get; } = new[]
        {
            new BuiltInWallpaperItem("Ember 16:9", "1920×1080", "Assets\\Wallpapers\\SmartDE-Concept-16x9.png"),
            new BuiltInWallpaperItem("Ember 4K", "3840×2160", "Assets\\Wallpapers\\SmartDE-Concept-4K.png"),
            new BuiltInWallpaperItem("Ember 16:10", "2560×1600", "Assets\\Wallpapers\\SmartDE-Concept-16x10.png"),
            new BuiltInWallpaperItem("Ember 21:9", "3440×1440", "Assets\\Wallpapers\\SmartDE-Concept-21x9.png"),
            new BuiltInWallpaperItem("Ember 4:3", "1600×1200", "Assets\\Wallpapers\\SmartDE-Concept-4x3.png"),
            new BuiltInWallpaperItem("Classic Default", "Original", "Assets\\Wallpapers\\SmartDE-Concept-Default.png")
        };

        public static string AssetPath => GetBestDefaultPathForPrimaryScreen();

        public static string GetFullPath(string relativePath)
            => Path.Combine(AppContext.BaseDirectory, relativePath);

        public static string GetBestDefaultPathForPrimaryScreen()
        {
            string preferred = AssetRelativePath;
            try
            {
                double w = 0, h = 0;
                var screen = System.Windows.Forms.Screen.PrimaryScreen;
                if (screen != null && screen.Bounds.Width > 0 && screen.Bounds.Height > 0)
                {
                    w = screen.Bounds.Width;
                    h = screen.Bounds.Height;
                }
                else
                {
                    w = SystemParameters.PrimaryScreenWidth;
                    h = SystemParameters.PrimaryScreenHeight;
                }
                if (w > 0 && h > 0)
                {
                    double ratio = w / h;
                    if (ratio >= 2.05) preferred = "Assets\\Wallpapers\\SmartDE-Concept-21x9.png";
                    else if (ratio <= 1.42) preferred = "Assets\\Wallpapers\\SmartDE-Concept-4x3.png";
                    else if (ratio <= 1.65) preferred = "Assets\\Wallpapers\\SmartDE-Concept-16x10.png";
                    else if (w >= 3000) preferred = "Assets\\Wallpapers\\SmartDE-Concept-4K.png";
                }
            }
            catch { }

            string full = GetFullPath(preferred);
            if (File.Exists(full)) return full;

            foreach (var item in BuiltInWallpapers)
            {
                string candidate = GetFullPath(item.RelativePath);
                if (File.Exists(candidate)) return candidate;
            }
            return full;
        }

        public static bool IsBestFitForPrimaryScreen(string fullOrRelativePath)
        {
            try
            {
                string target = Path.IsPathRooted(fullOrRelativePath) ? fullOrRelativePath : GetFullPath(fullOrRelativePath);
                return Path.GetFullPath(target).Equals(Path.GetFullPath(GetBestDefaultPathForPrimaryScreen()), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static void ApplyForFirstRun()
        {
            string best = AssetPath;
            if (!File.Exists(best))
            {
                AppLog.Write($"Default Smart DE wallpaper was not found at '{best}'.");
                return;
            }

            string current = ConfigService.Current.DesktopWallpaperSource ?? "";
            bool isBlank = string.Equals(ConfigService.Current.DesktopWallpaperType, "None", StringComparison.OrdinalIgnoreCase) &&
                           string.IsNullOrWhiteSpace(current);
            bool isMissingFile = string.Equals(ConfigService.Current.DesktopWallpaperType, "Picture", StringComparison.OrdinalIgnoreCase) &&
                                 !string.IsNullOrWhiteSpace(current) && !File.Exists(current);
            bool isLegacyDefault = current.EndsWith("SmartDE-Concept-Default.png", StringComparison.OrdinalIgnoreCase);

            if (!ConfigService.Current.DefaultSmartDEWallpaperInitialized || isMissingFile || (isBlank && !ConfigService.Current.SyncWindowsBackgroundWithTheme && !ConfigService.Current.DesktopWallpaperClearedByUser))
            {
                if (isBlank || isMissingFile || isLegacyDefault)
                {
                    TrySetAsDesktopWallpaper();
                }
                ConfigService.Current.DefaultSmartDEWallpaperInitialized = true;
                ConfigService.Save();
            }
        }

        public static bool TrySetAsDesktopWallpaper()
            => TrySetBuiltInWallpaper(AssetPath);

        public static bool TrySetBuiltInWallpaper(string fullOrRelativePath)
        {
            string path = Path.IsPathRooted(fullOrRelativePath)
                ? fullOrRelativePath
                : GetFullPath(fullOrRelativePath);

            if (!File.Exists(path))
            {
                AppLog.Write($"Built-in Smart DE wallpaper was not found at '{path}'.");
                return false;
            }

            ConfigService.Current.DesktopWallpaperType = "Picture";
            ConfigService.Current.DesktopWallpaperSource = path;
            ConfigService.Current.DefaultSmartDEWallpaperInitialized = true;
            return true;
        }

        public static bool IsBuiltInWallpaper(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                string target = Path.GetFullPath(path);
                foreach (var item in BuiltInWallpapers)
                {
                    if (target.Equals(Path.GetFullPath(GetFullPath(item.RelativePath)), StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            return false;
        }
    }
}
