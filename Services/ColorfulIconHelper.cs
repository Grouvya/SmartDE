using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ImageSource> PackColorCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ImageSource> PackMonoCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConditionalWeakTable<ImageSource, ImageSource> MonoToColorMap = new();
        private static readonly ConditionalWeakTable<ImageSource, object> KnownIconSources = new();
        private static readonly object IconMarker = new();
        private static bool _windowHandlerRegistered;

        static ColorfulIconHelper()
        {
            ThemeEngine.ThemeChanged += () => Cache.Clear();
            EnsureWindowLoadedHandler();
        }

        private static void EnsureWindowLoadedHandler()
        {
            if (_windowHandlerRegistered) return;
            _windowHandlerRegistered = true;
            try
            {
                EventManager.RegisterClassHandler(
                    typeof(Window),
                    FrameworkElement.LoadedEvent,
                    new RoutedEventHandler((sender, _) =>
                    {
                        if (IsMonochrome && sender is DependencyObject d)
                            ApplyMonochromeModeToVisualTree(d);
                    }));
                EventManager.RegisterClassHandler(
                    typeof(ContextMenu),
                    ContextMenu.OpenedEvent,
                    new RoutedEventHandler((sender, _) =>
                    {
                        if (IsMonochrome && sender is DependencyObject d)
                            ApplyMonochromeModeToVisualTree(d);
                    }));
            }
            catch { }
        }

        public static bool IsMonochrome => ConfigService.Current.UseMonochromeIcons;

        public static void ClearCache() => Cache.Clear();

        public static ImageSource ToMonochromeIfNeeded(BitmapSource src)
        {
            if (!IsMonochrome) return src;
            try
            {
                // Convert to grayscale while PRESERVING the alpha channel (PixelFormats.Gray8 strips alpha!)
                var bgra = src.Format == PixelFormats.Bgra32
                    ? src
                    : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
                int w = bgra.PixelWidth;
                int h = bgra.PixelHeight;
                if (w <= 0 || h <= 0) return src;
                int stride = w * 4;
                byte[] pixels = new byte[stride * h];
                bgra.CopyPixels(pixels, stride, 0);
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    byte lum = (byte)Math.Clamp((int)Math.Round(0.114 * pixels[i] + 0.587 * pixels[i + 1] + 0.299 * pixels[i + 2]), 0, 255);
                    pixels[i] = lum;
                    pixels[i + 1] = lum;
                    pixels[i + 2] = lum;
                    // pixels[i + 3] alpha stays intact
                }
                var wb = new WriteableBitmap(w, h, bgra.DpiX > 0 ? bgra.DpiX : 96, bgra.DpiY > 0 ? bgra.DpiY : 96, PixelFormats.Bgra32, null);
                wb.WritePixels(new Int32Rect(0, 0, w, h), pixels, stride, 0);
                wb.Freeze();
                MonoToColorMap.AddOrUpdate(wb, src);
                return wb;
            }
            catch
            {
                return src;
            }
        }

        /// <summary>Marks a dynamically extracted shell/app icon so Monochrome Icon Mode can
        /// live-toggle it later without affecting wallpapers, photos, or preview thumbnails.
        /// Converts immediately when Monochrome Icon Mode is already active.</summary>
        public static ImageSource ToMonochromeOrTrack(BitmapSource src)
        {
            KnownIconSources.AddOrUpdate(src, IconMarker);
            if (!IsMonochrome) return src;
            var mono = ToMonochromeIfNeeded(src);
            KnownIconSources.AddOrUpdate(mono, IconMarker);
            return mono;
        }

        /// <summary>Loads an embedded pack:// icon URI and converts it to monochrome when
        /// Monochrome Icon Mode is enabled. Both color and monochrome versions are cached.</summary>
        public static ImageSource GetPackIcon(string packUri)
        {
            if (!PackColorCache.TryGetValue(packUri, out var colorSrc))
            {
                try
                {
                    var bi = new BitmapImage(new Uri(packUri));
                    bi.Freeze();
                    colorSrc = bi;
                    PackColorCache[packUri] = colorSrc;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"GetPackIcon failed for '{packUri}': {ex.Message}");
                    return GetIcon("warning");
                }
            }
            if (!IsMonochrome) return colorSrc;

            if (PackMonoCache.TryGetValue(packUri, out var monoSrc))
                return monoSrc;

            if (colorSrc is BitmapSource bs)
            {
                monoSrc = ToMonochromeIfNeeded(bs);
                PackMonoCache[packUri] = monoSrc;
                return monoSrc;
            }
            return colorSrc;
        }

        private static bool IsConvertibleAssetUriString(string? s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            if (s.IndexOf("about-author.png", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (s.IndexOf("/Assets/FileManager/", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (Uri.TryCreate(s, UriKind.Absolute, out var uri)
                && uri.Scheme.Equals("pack", StringComparison.OrdinalIgnoreCase)
                && s.IndexOf("/Assets/", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return false;
        }

        private static string? TryGetSourceUriString(ImageSource src)
        {
            if (src is BitmapImage bi)
                return bi.UriSource?.OriginalString;
            if (src is BitmapFrame bf)
            {
                string s = bf.ToString();
                if (!string.IsNullOrEmpty(s) && s.IndexOf("/Assets/", StringComparison.OrdinalIgnoreCase) >= 0)
                    return s;
            }
            return null;
        }

        /// <summary>Updates all open windows to reflect the current Monochrome Icon Mode setting,
        /// converting static XAML pack:// asset icons and tracked shell/app icons to grayscale
        /// or restoring their original color.</summary>
        public static void RefreshAllOpenWindowsMonochrome()
        {
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.Invoke(() =>
            {
                foreach (Window win in app.Windows)
                {
                    try { ApplyMonochromeModeToVisualTree(win); } catch { }
                }
            });
        }

        /// <summary>Walks a visual tree (including Popups, ContextMenus, and MenuItem icons) and
        /// applies or reverts monochrome conversion on all Smart DE asset and shell/app icon Images.</summary>
        public static void ApplyMonochromeModeToVisualTree(DependencyObject? root)
        {
            if (root == null) return;
            bool mono = IsMonochrome;
            var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
            var stack = new Stack<DependencyObject>();
            stack.Push(root);

            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (!visited.Add(node)) continue;

                if (node is Image img && img.Source != null)
                {
                    if (mono)
                    {
                        string? rawUri = TryGetSourceUriString(img.Source);
                        if (rawUri != null && IsConvertibleAssetUriString(rawUri))
                        {
                            string uri = Uri.TryCreate(rawUri, UriKind.Absolute, out var parsed)
                                ? parsed.AbsoluteUri
                                : $"pack://application:,,,{rawUri}";
                            if (!PackColorCache.ContainsKey(uri))
                                PackColorCache[uri] = img.Source;
                            if (!PackMonoCache.TryGetValue(uri, out var monoSrc))
                            {
                                if (img.Source is BitmapSource bs)
                                {
                                    monoSrc = ToMonochromeIfNeeded(bs);
                                    PackMonoCache[uri] = monoSrc;
                                }
                                else
                                {
                                    monoSrc = img.Source;
                                }
                            }
                            if (!ReferenceEquals(img.Source, monoSrc))
                                img.Source = monoSrc;
                        }
                        else if (KnownIconSources.TryGetValue(img.Source, out _) && !MonoToColorMap.TryGetValue(img.Source, out _) && img.Source is BitmapSource trackedBs)
                        {
                            var monoSrc = ToMonochromeIfNeeded(trackedBs);
                            KnownIconSources.AddOrUpdate(monoSrc, IconMarker);
                            if (!ReferenceEquals(img.Source, monoSrc))
                                img.Source = monoSrc;
                        }
                    }
                    else
                    {
                        if (MonoToColorMap.TryGetValue(img.Source, out var origColor) && !ReferenceEquals(img.Source, origColor))
                            img.Source = origColor;
                    }
                }

                if (node is FrameworkElement fe)
                {
                    if (fe.ContextMenu != null)
                        stack.Push(fe.ContextMenu);
                    if (fe.ToolTip is DependencyObject ttObj)
                        stack.Push(ttObj);
                }

                if (node is Window win && win.Icon != null)
                {
                    if (mono)
                    {
                        string? rawUri = TryGetSourceUriString(win.Icon);
                        if ((rawUri != null && IsConvertibleAssetUriString(rawUri))
                            || (KnownIconSources.TryGetValue(win.Icon, out _) && !MonoToColorMap.TryGetValue(win.Icon, out _)))
                        {
                            if (win.Icon is BitmapSource winBs)
                            {
                                var monoIcon = ToMonochromeIfNeeded(winBs);
                                KnownIconSources.AddOrUpdate(monoIcon, IconMarker);
                                if (!ReferenceEquals(win.Icon, monoIcon))
                                    win.Icon = monoIcon;
                            }
                        }
                    }
                    else if (MonoToColorMap.TryGetValue(win.Icon, out var origWinIcon) && !ReferenceEquals(win.Icon, origWinIcon))
                    {
                        win.Icon = origWinIcon;
                    }
                }

                if (node is Popup popup && popup.Child != null)
                    stack.Push(popup.Child);

                if (node is TabControl tc)
                {
                    foreach (var item in tc.Items)
                    {
                        if (item is DependencyObject tabObj)
                            stack.Push(tabObj);
                    }
                }

                if (node is HeaderedContentControl hcc)
                {
                    if (hcc.Header is DependencyObject hdrObj)
                        stack.Push(hdrObj);
                    if (hcc.Content is DependencyObject hccContentObj)
                        stack.Push(hccContentObj);
                }
                else if (node is ContentControl cc && cc.Content is DependencyObject contentObj)
                {
                    stack.Push(contentObj);
                }

                if (node is Decorator dec && dec.Child != null)
                    stack.Push(dec.Child);

                if (node is Panel panel)
                {
                    foreach (UIElement childEl in panel.Children)
                    {
                        if (childEl != null) stack.Push(childEl);
                    }
                }

                if (node is MenuItem mi)
                {
                    if (mi.Icon is DependencyObject iconObj)
                        stack.Push(iconObj);
                    foreach (var item in mi.Items)
                    {
                        if (item is DependencyObject childObj)
                            stack.Push(childObj);
                    }
                }

                if (node is ContextMenu cm)
                {
                    foreach (var item in cm.Items)
                    {
                        if (item is DependencyObject childObj)
                            stack.Push(childObj);
                    }
                }

                int count = 0;
                try { count = VisualTreeHelper.GetChildrenCount(node); } catch { }
                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        var child = VisualTreeHelper.GetChild(node, i);
                        if (child != null) stack.Push(child);
                    }
                    catch { }
                }
            }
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
                    var res = ToMonochromeOrTrack(bi);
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
                    var res = ToMonochromeOrTrack(bi);
                    Cache[key] = res;
                    return res;
                }
            }
            catch { }

            return GetIcon("menu");
        }

        public static ImageSource GetSettingsLogo()
        {
            string key = IsMonochrome ? "__settings_logo_mono__" : "__settings_logo__";
            if (Cache.TryGetValue(key, out var cached)) return cached;
            try
            {
                using var stream = System.Reflection.Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("GrouvyaDesktop.Assets.settings.png");
                if (stream != null)
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = stream;
                    bi.EndInit();
                    bi.Freeze();
                    var res = ToMonochromeOrTrack(bi);
                    Cache[key] = res;
                    return res;
                }
            }
            catch { }
            return GetIcon("settings");
        }

        public static ImageSource GetEmojiFolderLogo()
        {
            string key = IsMonochrome ? "__emoji_folder_logo_mono__" : "__emoji_folder_logo__";
            if (Cache.TryGetValue(key, out var cached)) return cached;

            try
            {
                using var stream = System.Reflection.Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("GrouvyaDesktop.Assets.emoji-folder-icon.png");
                if (stream != null)
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = stream;
                    bi.EndInit();
                    bi.Freeze();
                    var res = ToMonochromeOrTrack(bi);
                    Cache[key] = res;
                    return res;
                }
            }
            catch { }

            return GetIcon("folder");
        }

        public static ImageSource GetFlipperLogo()
        {
            string key = IsMonochrome ? "__flipper_logo_mono__" : "__flipper_logo__";
            if (Cache.TryGetValue(key, out var cached)) return cached;

            try
            {
                using var stream = System.Reflection.Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("GrouvyaDesktop.Assets.flipper-login.png");
                if (stream != null)
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = stream;
                    bi.EndInit();
                    bi.Freeze();
                    var res = ToMonochromeOrTrack(bi);
                    Cache[key] = res;
                    return res;
                }
            }
            catch { }

            return GetIcon("flipper");
        }

        public static ImageSource GetAniviaLightLogo()
        {
            string key = IsMonochrome ? "__anivia_light_logo_mono__" : "__anivia_light_logo__";
            if (Cache.TryGetValue(key, out var cached)) return cached;

            try
            {
                using var stream = System.Reflection.Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("GrouvyaDesktop.Assets.anivia-km180.png");
                if (stream != null)
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = stream;
                    bi.EndInit();
                    bi.Freeze();
                    var res = ToMonochromeOrTrack(bi);
                    Cache[key] = res;
                    return res;
                }
            }
            catch { }

            return GetIcon("quicksettings");
        }

        public static ImageSource GetHardwareInfoLogo()
        {
            string key = IsMonochrome ? "__hardware_info_logo_mono__" : "__hardware_info_logo__";
            if (Cache.TryGetValue(key, out var cached)) return cached;

            try
            {
                using var stream = System.Reflection.Assembly.GetExecutingAssembly()
                    .GetManifestResourceStream("GrouvyaDesktop.Assets.hardware-info.png");
                if (stream != null)
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = stream;
                    bi.EndInit();
                    bi.Freeze();
                    var res = ToMonochromeOrTrack(bi);
                    Cache[key] = res;
                    return res;
                }
            }
            catch { }

            return GetIcon("taskmgr");
        }

        public static ImageSource GetEmojiPickerIcon()
        {
            string key = IsMonochrome ? "__emoji_picker_icon_mono__" : "__emoji_picker_icon__";
            if (Cache.TryGetValue(key, out var cached)) return cached;

            try
            {
                var bmp = EmojiFolderIconService.RenderEmojiIcon("😀", 64);
                var res = ToMonochromeOrTrack(bmp);
                Cache[key] = res;
                return res;
            }
            catch { }

            return GetIcon("themes");
        }

        public static ImageSource GetIcon(string name)
        {
            bool mono = IsMonochrome;
            var effBg = ThemeEngine.GetEffectiveBackgroundColor();
            bool bgIsLight = (0.2126 * effBg.R + 0.7152 * effBg.G + 0.0722 * effBg.B) > 135;
            string cacheKey = mono
                ? $"mono:{ThemeEngine.TextBrush.Color}:{name}"
                : $"color:{(bgIsLight ? "L" : "D")}:{name}";
            if (Cache.TryGetValue(cacheKey, out var cached)) return cached;

            // Ember Studio cohesive icon palette (#FFAD75 ember, #88DDC1 mint, #9EC8E1 sky, #CAB7F4 lavender, #E3C980 sand, #FF938F coral, #FAF7EF cream)
            DrawingImage img = name.ToLowerInvariant() switch
            {
                "menu" => BuildBadge("#FFAD75", "#E3C980", "M 6,7 H 18 M 6,12 H 18 M 6,17 H 18", mono, bgIsLight),
                "search" => BuildBadge("#FAF7EF", "#FFAD75", "M 10.5,5 A 5.5,5.5 0 1 1 10.49,5 Z M 14.5,14.5 L 19.5,19.5", mono, bgIsLight),
                "terminal" => BuildBadge("#88DDC1", "#5BBFA0", "M 5.5,7.5 L 10,12 L 5.5,16.5 M 11.5,16.5 H 18.5", mono, bgIsLight),
                "taskmgr" => BuildBadge("#88DDC1", "#FFAD75", "M 4,14 H 7.5 L 10,7 L 13.5,17 L 16,11.5 L 19.5,14", mono, bgIsLight),
                "usb" => BuildBadge("#88DDC1", "#9EC8E1", "M 12,4 V 19 M 9,7 L 12,4 L 15,7 M 7,12 H 12 M 17,10 H 12 M 12,19 A 2,2 0 1 1 11.99,19 Z", mono, bgIsLight),
                "bluetooth" => BuildBadge("#9EC8E1", "#CAB7F4", "M 11,4 V 20 L 16.5,15.5 L 8,8.5 M 8,15.5 L 16.5,8.5 L 11,4", mono, bgIsLight),
                "network" => BuildBadge("#9EC8E1", "#88DDC1", "M 4.5,9.5 A 11,11 0 0 1 19.5,9.5 M 7.5,13 A 6.5,6.5 0 0 1 16.5,13 M 10.5,16.5 A 2.2,2.2 0 0 1 13.5,16.5", mono, bgIsLight),
                "volume" => BuildBadge("#FFAD75", "#FAF7EF", "M 5,10 H 8.5 L 13,6 V 18 L 8.5,14 H 5 Z M 16,9.5 A 4,4 0 0 1 16,14.5 M 18.5,7.5 A 7,7 0 0 1 18.5,16.5", mono, bgIsLight),
                "screenshot" => BuildBadge("#FFAD75", "#E3C980", "M 4,7.5 H 7.5 L 9,5.5 H 15 L 16.5,7.5 H 20 V 18.5 H 4 Z M 12,10 A 3,3 0 1 1 11.99,10 Z", mono, bgIsLight),
                "colorpicker" => BuildBadge("#FFAD75", "#FF938F", "M 16.5,4.5 L 19.5,7.5 L 9.5,17.5 L 5.5,18.5 L 6.5,14.5 Z M 13.5,7.5 L 16.5,10.5", mono, bgIsLight),
                "clipboard" => BuildBadge("#E3C980", "#FFAD75", "M 8,5 H 16 V 19 H 8 Z M 9.5,3.5 H 14.5 V 6 H 9.5 Z M 10.5,10 H 13.5 M 10.5,13.5 H 13.5", mono, bgIsLight),
                "quicksettings" => BuildBadge("#FFAD75", "#9EC8E1", "M 5,8 H 19 M 5,16 H 19 M 9,6 V 10 M 15,14 V 18", mono, bgIsLight),
                "focus" => BuildBadge("#CAB7F4", "#FFAD75", "M 15.5,5.5 A 6.5,6.5 0 1 0 18.5,14.5 A 5,5 0 0 1 15.5,5.5 Z", mono, bgIsLight),
                "notifications" => BuildBadge("#FF938F", "#FFAD75", "M 12,4.5 A 4.5,4.5 0 0 1 16.5,9 V 14 L 18.5,16.5 H 5.5 L 7.5,14 V 9 A 4.5,4.5 0 0 1 12,4.5 Z M 10.5,18.5 H 13.5", mono, bgIsLight),
                "folder" => BuildBadge("#E3C980", "#FFAD75", "M 4,6.5 H 10 L 12,8.5 H 20 V 18 H 4 Z", mono, bgIsLight),
                "settings" => BuildBadge("#FFAD75", "#FAF7EF", "M 12,8 A 4,4 0 1 1 11.99,8 Z M 12,3.5 V 5.5 M 12,18.5 V 20.5 M 3.5,12 H 5.5 M 18.5,12 H 20.5 M 6,6 L 7.5,7.5 M 16.5,16.5 L 18,18 M 18,6 L 16.5,7.5 M 7.5,16.5 L 6,18", mono, bgIsLight),
                "controlpanel" => BuildBadge("#88DDC1", "#E3C980", "M 5,7 H 19 M 5,12 H 19 M 5,17 H 19 M 9,5 V 9 M 15,10 V 14 M 11,15 V 19", mono, bgIsLight),
                "godmode" => BuildBadge("#E3C980", "#FFAD75", "M 12,4 L 14.5,9 L 20,9.8 L 16,13.6 L 17,19 L 12,16.3 L 7,19 L 8,13.6 L 4,9.8 L 9.5,9 Z", mono, bgIsLight),
                "admintools" => BuildBadge("#FFAD75", "#88DDC1", "M 12,3.5 L 18.5,6.2 V 11.5 C 18.5,15.8 15.7,19 12,20.5 C 8.3,19 5.5,15.8 5.5,11.5 V 6.2 Z M 9.5,12 L 11.3,13.8 L 15,9.8", mono, bgIsLight),
                "themes" => BuildBadge("#FFAD75", "#CAB7F4", "M 12,4 A 8,8 0 1 0 19.5,14.5 A 2.5,2.5 0 0 1 16,12 A 2,2 0 0 1 18,10 A 5.5,5.5 0 0 0 12,4 Z", mono, bgIsLight),
                "about" => BuildBadge("#9EC8E1", "#88DDC1", "M 12,4 A 8,8 0 1 1 11.99,4 Z M 12,10.5 V 16.5 M 12,7.5 V 8", mono, bgIsLight),
                "batchrename" => BuildBadge("#FFAD75", "#FF938F", "M 5,17.5 L 15.5,7 L 18,9.5 L 7.5,20 L 4,20 Z M 13.5,5 L 16,2.5 L 18.5,5 M 4,8 H 9 M 4,11.5 H 7.5", mono, bgIsLight),
                "commandpalette" => BuildBadge("#FFAD75", "#88DDC1", "M 4.5,6.5 H 19.5 V 17.5 H 4.5 Z M 7.5,10 L 10.5,12.5 L 7.5,15 M 12,15 H 16.5", mono, bgIsLight),
                "dropshelf" => BuildBadge("#9EC8E1", "#FFAD75", "M 4.5,13.5 V 18.5 H 19.5 V 13.5 M 12,4.5 V 14 M 8.5,10.5 L 12,14 L 15.5,10.5", mono, bgIsLight),
                "scratchpad" => BuildBadge("#E3C980", "#88DDC1", "M 6,4.5 H 18 V 19.5 H 6 Z M 9,9 H 15 M 9,12.5 H 15 M 9,16 H 12.5", mono, bgIsLight),
                "flipper" => BuildBadge("#FFAD75", "#E3C980", "M 8.5,12 A 3.5,3.5 0 1 1 8.49,12 Z M 12,12 H 20 M 17,12 V 15 M 19.5,12 V 14.5", mono, bgIsLight),
                "wsl" => BuildBadge("#88DDC1", "#FFAD75", "M 4.5,6 H 19.5 V 18 H 4.5 Z M 7.5,9.5 L 11,12 L 7.5,14.5 M 12.5,14.5 H 16.5", mono, bgIsLight),
                "containers" => BuildBadge("#9EC8E1", "#88DDC1", "M 4,8.5 L 12,4.5 L 20,8.5 L 12,12.5 Z M 4,8.5 V 15.5 L 12,19.5 V 12.5 M 20,8.5 V 15.5 L 12,19.5", mono, bgIsLight),
                "ports" => BuildBadge("#88DDC1", "#9EC8E1", "M 7,12 A 2,2 0 1 1 6.99,12 Z M 17,7 A 2,2 0 1 1 16.99,7 Z M 17,17 A 2,2 0 1 1 16.99,17 Z M 9,11 L 15,8 M 9,13 L 15,16", mono, bgIsLight),
                "wallpaper" => BuildBadge("#FFAD75", "#CAB7F4", "M 4,6 H 20 V 18 H 4 Z M 6.5,15 L 10.5,11 L 13.5,14 L 16,11.5 L 18.5,15 Z M 8.5,9 A 1.2,1.2 0 1 1 8.49,9 Z", mono, bgIsLight),
                "windows" => BuildBadge("#9EC8E1", "#FFAD75", "M 4,5.5 H 11 V 11.5 H 4 Z M 13,5.5 H 20 V 11.5 H 13 Z M 4,13.5 H 11 V 19 H 4 Z M 13,13.5 H 20 V 19 H 13 Z", mono, bgIsLight),
                "storage" => BuildBadge("#E3C980", "#FFAD75", "M 4.5,6.5 H 19.5 V 17.5 H 4.5 Z M 4.5,13 H 19.5 M 16.5,15.3 H 17", mono, bgIsLight),
                "calendar" => BuildBadge("#FFAD75", "#FAF7EF", "M 5,6.5 H 19 V 19 H 5 Z M 5,10.5 H 19 M 8.5,4 V 7 M 15.5,4 V 7", mono, bgIsLight),
                "clock" => BuildBadge("#E3C980", "#88DDC1", "M 12,4.5 A 7.5,7.5 0 1 1 11.99,4.5 Z M 12,8 V 12 L 15,14", mono, bgIsLight),
                "lock" => BuildBadge("#FF938F", "#FFAD75", "M 7,11 H 17 V 19 H 7 Z M 9,11 V 8 A 3,3 0 0 1 15,8 V 11", mono, bgIsLight),
                "power" => BuildBadge("#FF938F", "#E3C980", "M 12,4 V 11.5 M 7.2,6.8 A 6.5,6.5 0 1 0 16.8,6.8", mono, bgIsLight),
                "services" => BuildBadge("#CAB7F4", "#9EC8E1", "M 6,7 H 18 M 6,12 H 18 M 6,17 H 18 M 9,5.5 A 1.5,1.5 0 1 1 8.99,5.5 Z M 15,10.5 A 1.5,1.5 0 1 1 14.99,10.5 Z M 10.5,15.5 A 1.5,1.5 0 1 1 10.49,15.5 Z", mono, bgIsLight),
                "startup" => BuildBadge("#88DDC1", "#FFAD75", "M 13,3.5 L 6,13 H 11.5 L 10.5,20.5 L 18,10.5 H 12.5 Z", mono, bgIsLight),
                "env" => BuildBadge("#E3C980", "#88DDC1", "M 9,5 C 7,5 6.5,6.5 6.5,8.5 C 6.5,10.5 6,11.5 4.5,12 C 6,12.5 6.5,13.5 6.5,15.5 C 6.5,17.5 7,19 9,19 M 15,5 C 17,5 17.5,6.5 17.5,8.5 C 17.5,10.5 18,11.5 19.5,12 C 18,12.5 17.5,13.5 17.5,15.5 C 17.5,17.5 17,19 15,19", mono, bgIsLight),
                "users" => BuildBadge("#9EC8E1", "#FFAD75", "M 12,5.5 A 3.2,3.2 0 1 1 11.99,5.5 Z M 5.5,18.5 C 5.5,15 8.2,13 12,13 C 15.8,13 18.5,15 18.5,18.5", mono, bgIsLight),
                "logs" => BuildBadge("#88DDC1", "#FAF7EF", "M 5,5.5 H 19 V 18.5 H 5 Z M 7.5,10 H 10 L 11.5,7.5 L 13,12.5 L 14.5,10 H 16.5 M 7.5,15 H 14", mono, bgIsLight),
                "logout" => BuildBadge("#E3C980", "#FFAD75", "M 14,5 H 7 V 19 H 14 M 11,12 H 19.5 M 16.5,9 L 19.5,12 L 16.5,15", mono, bgIsLight),
                "restart" => BuildBadge("#FFAD75", "#88DDC1", "M 18.5,11 A 6.5,6.5 0 1 1 16.5,7.2 M 18.5,4.5 V 8.2 H 14.8", mono, bgIsLight),
                "sleep" => BuildBadge("#CAB7F4", "#9EC8E1", "M 15.5,5.5 A 6.5,6.5 0 1 0 18.5,14.5 A 5,5 0 0 1 15.5,5.5 Z M 18,6 V 6.2", mono, bgIsLight),
                "hibernate" => BuildBadge("#9EC8E1", "#CAB7F4", "M 12,4 V 20 M 4.5,12 H 19.5 M 6.8,6.8 L 17.2,17.2 M 17.2,6.8 L 6.8,17.2", mono, bgIsLight),
                "timer" => BuildBadge("#E3C980", "#FF938F", "M 9.5,3.5 H 14.5 M 12,6.5 A 6.5,6.5 0 1 1 11.99,6.5 Z M 12,10 V 13 L 14.5,14.5", mono, bgIsLight),
                "cancel" => BuildBadge("#FF938F", "#FAF7EF", "M 12,4.5 A 7.5,7.5 0 1 1 11.99,4.5 Z M 9,9 L 15,15 M 15,9 L 9,15", mono, bgIsLight),
                "qr" => BuildBadge("#FAF7EF", "#FFAD75", "M 5,5 H 10 V 10 H 5 Z M 14,5 H 19 V 10 H 14 Z M 5,14 H 10 V 19 H 5 Z M 14,14 H 16.5 V 16.5 M 19,14 V 19 H 16.5", mono, bgIsLight),
                "hash" => BuildBadge("#88DDC1", "#CAB7F4", "M 9.5,4.5 L 7.5,19.5 M 16.5,4.5 L 14.5,19.5 M 5,9.5 H 19 M 4.5,14.5 H 18.5", mono, bgIsLight),
                "keyboard" => BuildBadge("#FAF7EF", "#FFAD75", "M 3.5,6.5 H 20.5 V 17.5 H 3.5 Z M 7,10 H 8 M 11,10 H 12 M 15,10 H 16 M 7,14 H 17", mono, bgIsLight),
                "copy" => BuildBadge("#9EC8E1", "#FAF7EF", "M 9,9 H 18.5 V 19.5 H 9 Z M 5.5,15 V 5.5 H 15", mono, bgIsLight),
                "image" => BuildBadge("#FFAD75", "#88DDC1", "M 4.5,5.5 H 19.5 V 18.5 H 4.5 Z M 6.5,16 L 10.5,11.5 L 13.5,14.5 L 15.5,12.5 L 18,16 M 8.5,9 A 1.2,1.2 0 1 1 8.49,9 Z", mono, bgIsLight),
                "open" => BuildBadge("#88DDC1", "#9EC8E1", "M 13.5,5 H 19 V 10.5 M 19,5 L 11,13 M 18,14 V 18.5 H 5.5 V 6 H 10", mono, bgIsLight),
                "run" => BuildBadge("#FFAD75", "#88DDC1", "M 5,6 H 19 V 18 H 5 Z M 8,9.5 L 11.5,12 L 8,14.5 M 13.5,9.5 L 17,12 L 13.5,14.5", mono, bgIsLight),
                "refresh" => BuildBadge("#88DDC1", "#9EC8E1", "M 18.5,10 A 6.5,6.5 0 0 0 6.5,8.5 M 18.5,5.5 V 10 H 14 M 5.5,14 A 6.5,6.5 0 0 0 17.5,15.5 M 5.5,18.5 V 14 H 10", mono, bgIsLight),
                "plus" => BuildBadge("#FFAD75", "#FAF7EF", "M 12,5 V 19 M 5,12 H 19", mono, bgIsLight),
                "split" => BuildBadge("#9EC8E1", "#88DDC1", "M 4.5,5.5 H 19.5 V 18.5 H 4.5 Z M 12,5.5 V 18.5", mono, bgIsLight),
                "save" => BuildBadge("#88DDC1", "#E3C980", "M 5.5,5 H 16 L 19,8 V 19 H 5.5 Z M 8.5,5 V 10 H 15 V 5 M 8.5,19 V 13.5 H 15.5 V 19", mono, bgIsLight),
                "history" => BuildBadge("#CAB7F4", "#FAF7EF", "M 5.5,12 A 6.5,6.5 0 1 0 7.5,7.2 M 5,4.5 V 8.2 H 8.8 M 12,8.5 V 12 L 14.8,13.8", mono, bgIsLight),
                "spark" => BuildBadge("#FFAD75", "#CAB7F4", "M 12,3.5 L 14,9.5 L 20,11.5 L 14,13.5 L 12,19.5 L 10,13.5 L 4,11.5 L 10,9.5 Z", mono, bgIsLight),
                "clear" => BuildBadge("#FF938F", "#E3C980", "M 5,19 L 19,5 M 6,6 H 12 M 12,18 H 18 M 5,11 H 9", mono, bgIsLight),
                "bookmark" => BuildBadge("#E3C980", "#FFAD75", "M 7,4.5 H 17 V 19.5 L 12,15.8 L 7,19.5 Z", mono, bgIsLight),
                "clone" => BuildBadge("#9EC8E1", "#FFAD75", "M 8.5,8.5 H 18.5 V 18.5 H 8.5 Z M 5.5,15.5 V 5.5 H 15.5 M 13.5,11.5 V 15.5 M 11.5,13.5 H 15.5", mono, bgIsLight),
                "compact" => BuildBadge("#88DDC1", "#CAB7F4", "M 6,5 V 9 H 10 M 18,5 V 9 H 14 M 6,19 V 15 H 10 M 18,19 V 15 H 14 M 5,4 L 10,9 M 19,4 L 14,9 M 5,20 L 10,15 M 19,20 L 14,15", mono, bgIsLight),
                "git" => BuildBadge("#FFAD75", "#88DDC1", "M 7,5.5 A 2,2 0 1 1 6.99,5.5 Z M 7,18.5 A 2,2 0 1 1 6.99,18.5 Z M 17,7.5 A 2,2 0 1 1 16.99,7.5 Z M 7,7.5 V 16.5 M 17,9.5 C 17,13 11,13 7,16.5", mono, bgIsLight),
                "update" => BuildBadge("#88DDC1", "#FFAD75", "M 12,16 V 6.5 M 8.5,10 L 12,6.5 L 15.5,10 M 5.5,15.5 A 7,7 0 0 0 18.5,15.5", mono, bgIsLight),
                "clean" => BuildBadge("#E3C980", "#88DDC1", "M 14.5,4.5 L 10.5,11 M 6.5,12.5 L 15.5,10.5 L 18.5,18.5 L 5.5,18.5 Z M 9.5,15.5 V 18.5 M 13.5,15 V 18.5", mono, bgIsLight),
                "move" => BuildBadge("#FFAD75", "#9EC8E1", "M 4,7 H 9.5 L 11.5,9 H 19 V 18.5 H 4 Z M 10.5,13.5 H 16 M 13.5,11 L 16,13.5 L 13.5,16", mono, bgIsLight),
                "trash" => BuildBadge("#FF938F", "#FFAD75", "M 6,7 H 18 M 9.5,4.5 H 14.5 M 7.5,7 L 8.5,19 H 15.5 L 16.5,7 M 10.5,10.5 V 16 M 13.5,10.5 V 16", mono, bgIsLight),
                "cascade" => BuildBadge("#9EC8E1", "#CAB7F4", "M 4.5,5.5 H 14.5 V 13.5 H 4.5 Z M 9.5,10.5 H 19.5 V 18.5 H 9.5 Z", mono, bgIsLight),
                "tile" => BuildBadge("#FFAD75", "#88DDC1", "M 4.5,5 H 10.8 V 11 H 4.5 Z M 13.2,5 H 19.5 V 11 H 13.2 Z M 4.5,13 H 10.8 V 19 H 4.5 Z M 13.2,13 H 19.5 V 19 H 13.2 Z", mono, bgIsLight),
                "sync" => BuildBadge("#88DDC1", "#9EC8E1", "M 5.5,9.5 H 18 M 14.5,6 L 18,9.5 L 14.5,13 M 18.5,14.5 H 6 M 9.5,11 L 6,14.5 L 9.5,18", mono, bgIsLight),
                "battery" => BuildBadge("#88DDC1", "#E3C980", "M 4,8 H 18 V 16 H 4 Z M 19.5,10.5 V 13.5 M 7,10.8 H 14 V 13.2 H 7 Z", mono, bgIsLight),
                "music" => BuildBadge("#CAB7F4", "#FFAD75", "M 9,16.5 A 2,2 0 1 1 8.99,16.5 Z M 17,15 A 2,2 0 1 1 16.99,15 Z M 11,16.5 V 6.5 L 19,5 V 15", mono, bgIsLight),
                "tasks" => BuildBadge("#88DDC1", "#FAF7EF", "M 5,5.5 H 19 V 18.5 H 5 Z M 8.5,12 L 11,14.5 L 15.8,9.2", mono, bgIsLight),
                "customize" => BuildBadge("#FFAD75", "#CAB7F4", "M 4.5,8 H 19.5 M 4.5,16 H 19.5 M 9,6 A 2,2 0 1 1 8.99,6 Z M 15,14 A 2,2 0 1 1 14.99,14 Z", mono, bgIsLight),
                "prev" => BuildBadge("#FAF7EF", "#FFAD75", "M 7,6.5 V 17.5 M 17.5,6.5 L 9.5,12 L 17.5,17.5 Z", mono, bgIsLight),
                "play" => BuildBadge("#FFAD75", "#88DDC1", "M 8,6 L 18,12 L 8,18 Z", mono, bgIsLight),
                "next" => BuildBadge("#FAF7EF", "#FFAD75", "M 17,6.5 V 17.5 M 6.5,6.5 L 14.5,12 L 6.5,17.5 Z", mono, bgIsLight),
                "cpu" => BuildBadge("#88DDC1", "#FFAD75", "M 7,7 H 17 V 17 H 7 Z M 10,4 V 7 M 14,4 V 7 M 10,17 V 20 M 14,17 V 20 M 4,10 H 7 M 4,14 H 7 M 17,10 H 20 M 17,14 H 20", mono, bgIsLight),
                "gpu" => BuildBadge("#FFAD75", "#CAB7F4", "M 4,7 H 20 V 16.5 H 4 Z M 4,16.5 V 19.5 M 9,11.8 A 2.5,2.5 0 1 1 8.99,11.8 Z M 15.5,11.8 A 2.2,2.2 0 1 1 15.49,11.8 Z", mono, bgIsLight),
                "ram" => BuildBadge("#E3C980", "#88DDC1", "M 3.5,8 H 20.5 V 15.5 H 3.5 Z M 7,15.5 V 18.5 M 10.5,15.5 V 18.5 M 13.5,15.5 V 18.5 M 17,15.5 V 18.5 M 7,10.5 V 13 M 12,10.5 V 13 M 17,10.5 V 13", mono, bgIsLight),
                "chart" => BuildBadge("#FFAD75", "#88DDC1", "M 4,19 H 20 M 6.5,19 V 12.5 H 9.5 V 19 M 11,19 V 6 H 14 V 19 M 15.5,19 V 9.5 H 18.5 V 19", mono, bgIsLight),
                "restore" => BuildBadge("#88DDC1", "#FFAD75", "M 6.5,10 A 6.5,6.5 0 1 1 6.8,14.5 M 5.5,6.5 V 10.5 H 9.5", mono, bgIsLight),
                "warning" => BuildBadge("#E3C980", "#FFAD75", "M 12,4.5 L 20,18.5 H 4 Z M 12,9.5 V 13.5 M 12,16 V 16.3", mono, bgIsLight),
                "error" => BuildBadge("#FF938F", "#FFAD75", "M 12,4 A 8,8 0 1 1 11.99,4 Z M 9,9 L 15,15 M 15,9 L 9,15", mono, bgIsLight),
                "question" => BuildBadge("#9EC8E1", "#CAB7F4", "M 12,4 A 8,8 0 1 1 11.99,4 Z M 9.5,9.5 A 2.5,2.5 0 1 1 12,12 V 14 M 12,16.5 V 16.8", mono, bgIsLight),
                "largefile" => BuildBadge("#E3C980", "#FF938F", "M 6,4 H 14 L 18,8 V 20 H 6 Z M 12,16 V 10 M 9.5,12.5 L 12,10 L 14.5,12.5", mono, bgIsLight),
                "heart" => BuildBadge("#FF938F", "#FFAD75", "M 12,19.5 C 12,19.5 4.5,14.5 4.5,9.2 C 4.5,6.6 6.5,4.8 8.9,4.8 C 10.5,4.8 11.6,5.8 12,6.8 C 12.4,5.8 13.5,4.8 15.1,4.8 C 17.5,4.8 19.5,6.6 19.5,9.2 C 19.5,14.5 12,19.5 12,19.5 Z", mono, bgIsLight),
                "globe" => BuildBadge("#9EC8E1", "#FFAD75", "M 12,4 A 8,8 0 1 1 11.99,4 Z M 4,12 H 20 M 12,4 C 9,7.5 9,16.5 12,20 M 12,4 C 15,7.5 15,16.5 12,20", mono, bgIsLight),
                "export" => BuildBadge("#88DDC1", "#9EC8E1", "M 5,14.5 V 19 H 19 V 14.5 M 12,14 V 4.5 M 8.5,8 L 12,4.5 L 15.5,8", mono, bgIsLight),
                "import" => BuildBadge("#FFAD75", "#E3C980", "M 5,14.5 V 19 H 19 V 14.5 M 12,4.5 V 14 M 8.5,10.5 L 12,14 L 15.5,10.5", mono, bgIsLight),
                "pause" => BuildBadge("#FFAD75", "#FAF7EF", "M 8.5,5.5 V 18.5 M 15.5,5.5 V 18.5", mono, bgIsLight),
                "check" => BuildBadge("#88DDC1", "#FAF7EF", "M 5,12.5 L 9.8,17.2 L 19,7", mono, bgIsLight),
                "reset" => BuildBadge("#E3C980", "#FFAD75", "M 5.5,11 A 6.5,6.5 0 1 0 7.8,6.8 M 5,4 V 8 H 9", mono, bgIsLight),
                "record" => BuildBadge("#FF938F", "#FFAD75", "M 12,4.5 A 7.5,7.5 0 1 1 11.99,4.5 Z M 12,9 A 3,3 0 1 1 11.99,9 Z", mono, bgIsLight),
                "pin" => BuildBadge("#FFAD75", "#FF938F", "M 9,4.5 H 15 L 14,10 L 17,13 H 7 L 10,10 Z M 12,13 V 20", mono, bgIsLight),
                "eye" => BuildBadge("#88DDC1", "#9EC8E1", "M 3,12 C 6,6.5 18,6.5 21,12 C 18,17.5 6,17.5 3,12 Z M 12,9.5 A 2.5,2.5 0 1 1 11.99,9.5 Z", mono, bgIsLight),
                "eyeoff" => BuildBadge("#E3C980", "#FFAD75", "M 3,12 C 6,6.5 18,6.5 21,12 C 18,17.5 6,17.5 3,12 Z M 4.5,19.5 L 19.5,4.5", mono, bgIsLight),
                "video" => BuildBadge("#CAB7F4", "#FFAD75", "M 4,6 H 20 V 18 H 4 Z M 10,9.5 L 15.5,12 L 10,14.5 Z", mono, bgIsLight),
                "wand" => BuildBadge("#FFAD75", "#CAB7F4", "M 5,19 L 15,9 M 18,4 L 18.8,6.2 L 21,7 L 18.8,7.8 L 18,10 L 17.2,7.8 L 15,7 L 17.2,6.2 Z", mono, bgIsLight),
                "crop" => BuildBadge("#FAF7EF", "#FFAD75", "M 7,3.5 V 17 H 20.5 M 3.5,7 H 17 V 20.5", mono, bgIsLight),
                "rotate" => BuildBadge("#9EC8E1", "#88DDC1", "M 18.5,10 A 6.5,6.5 0 1 1 14,5.8 M 18.5,5 V 10 H 13.5", mono, bgIsLight),
                "nextarrow" => BuildBadge("#FFAD75", "#FAF7EF", "M 5,12 H 19 M 13,6 L 19,12 L 13,18", mono, bgIsLight),
                _ => BuildBadge("#B6B8B8", "#373B3F", "M 6,6 H 18 V 18 H 6 Z", mono, bgIsLight)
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
            // Keep Ember tones rich on dark backgrounds with only subtle lift.
            return Color.FromRgb(
                (byte)Math.Min(255, c.R + (255 - c.R) * 0.14),
                (byte)Math.Min(255, c.G + (255 - c.G) * 0.14),
                (byte)Math.Min(255, c.B + (255 - c.B) * 0.14));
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
