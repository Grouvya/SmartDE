using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GrouvyaDesktop.Views
{
    /// <summary>Small theme-aware empty and availability state used by the Ember surfaces.</summary>
    internal static class EmptyStateCard
    {
        private static readonly Dictionary<string, string> GlyphIconMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["💾"] = "fm-drive.png",
            ["⌨"] = "fm-keyboard.png",
            ["🪟"] = "fm-windows.png",
            ["☁"] = "fm-cloud.png",
            ["📋"] = "fm-copy.png",
            ["📅"] = "fm-calendar.png",
            ["⚙"] = "fm-props.png",
            ["⏏"] = "fm-eject.png",
            ["🔌"] = "fm-plug.png",
            ["🔎"] = "fm-search.png",
            ["⌕"] = "fm-search.png",
            ["🔍"] = "fm-search.png",
            ["📶"] = "fm-wifi.png",
            ["🔊"] = "fm-volume.png",
            ["📁"] = "fm-folder.png",
            ["🔔"] = "fm-bell.png",
            ["WSL"] = "fm-wsl.png",
            ["◷"] = "fm-clock.png",
            ["▤"] = "fm-process.png",
            ["□"] = "fm-package.png",
            ["↔"] = "fm-ports.png",
            ["≡"] = "fm-logs.png",
            ["⌁"] = "fm-usb.png",
            ["✓"] = "fm-shield.png",
            ["★"] = "fm-star.png",
            ["⚡"] = "fm-run.png",
            ["🗑"] = "fm-trash.png",
            ["☀"] = "fm-sun.png",
            ["↑"] = "fm-arrow-up.png",
            ["↓"] = "fm-arrow-down.png",
            ["⏱"] = "fm-timer.png",
            ["⚠"] = "fm-warning.png",
            ["ℹ"] = "fm-props.png",
            ["🔒"] = "fm-lock.png",
            ["🛡"] = "fm-shield.png"
        };

        private static readonly Dictionary<string, BitmapImage> IconCache = new(StringComparer.OrdinalIgnoreCase);

        public static string GetWeatherIconFile(string? condition, string? glyph = null)
        {
            string c = $"{condition} {glyph}".ToLowerInvariant();
            if (c.Contains("thunder") || c.Contains("storm") || c.Contains("⚡") || c.Contains("⛈"))
                return "fm-cloud-storm.png";
            if (c.Contains("snow") || c.Contains("sleet") || c.Contains("ice") || c.Contains("❄") || c.Contains("🌨"))
                return "fm-snow.png";
            if (c.Contains("fog") || c.Contains("mist") || c.Contains("haze") || c.Contains("🌫"))
                return "fm-fog.png";
            if (c.Contains("rain") || c.Contains("drizzle") || c.Contains("shower") || c.Contains("🌧"))
                return "fm-rain.png";
            if (c.Contains("partly") || c.Contains("mostly") || c.Contains("⛅") || c.Contains("🌤"))
                return "fm-partly-cloudy.png";
            if (c.Contains("cloud") || c.Contains("overcast") || c.Contains("☁"))
                return "fm-cloud.png";
            if (c.Contains("night") || c.Contains("moon") || c.Contains("🌙"))
                return "fm-moon.png";
            return "fm-sun.png";
        }

        public static BitmapImage GetIcon(string fileName)
        {
            if (!IconCache.TryGetValue(fileName, out var bmp))
            {
                bmp = new BitmapImage(new Uri($"pack://application:,,,/Assets/FileManager/{fileName}"));
                bmp.Freeze();
                IconCache[fileName] = bmp;
            }
            return bmp;
        }

        public static Image MakeIcon(string fileName, double size = 14)
        {
            var img = new Image
            {
                Source = GetIcon(fileName),
                Width = size,
                Height = size,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            return img;
        }

        public static FrameworkElement MakeIconText(string text, string fileName, double size = 13, double gap = 6)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var img = MakeIcon(fileName, size);
            img.Margin = new Thickness(0, 0, gap, 0);
            sp.Children.Add(img);
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }

        public static Border Create(string title, string detail, string glyph = "·", Thickness? margin = null, string? accentBrushKey = null, string? tintBrushKey = null)
        {
            var card = new Border
            {
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12),
                Margin = margin ?? new Thickness(0, 2, 0, 6)
            };
            card.SetResourceReference(Border.CornerRadiusProperty, "SectionCardCornerRadius");
            card.SetResourceReference(Border.BackgroundProperty, "ThemeSurfaceBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "ThemeBorderBrush");
            AutomationProperties.SetName(card, title);
            AutomationProperties.SetHelpText(card, detail);

            var row = new Grid { VerticalAlignment = VerticalAlignment.Center };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var icon = new Border
            {
                Width = 34,
                Height = 34,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            icon.SetResourceReference(Border.CornerRadiusProperty, "PillCornerRadius");
            icon.SetResourceReference(Border.BackgroundProperty, tintBrushKey ?? "ThemeInputBrush");
            if (GlyphIconMap.TryGetValue(glyph, out var iconFile))
            {
                var img = new Image
                {
                    Source = GetIcon(iconFile),
                    Width = 20,
                    Height = 20,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                icon.Child = img;
            }
            else
            {
                var symbol = new TextBlock
                {
                    Text = glyph,
                    FontSize = 17,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                symbol.SetResourceReference(TextBlock.ForegroundProperty, accentBrushKey ?? "ThemeAccentBrush");
                icon.Child = symbol;
            }
            row.Children.Add(icon);

            var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var heading = new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextBrush");
            var body = new TextBlock
            {
                Text = detail,
                FontSize = 11.5,
                Margin = new Thickness(0, 3, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            body.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextSecondaryBrush");
            copy.Children.Add(heading);
            copy.Children.Add(body);
            Grid.SetColumn(copy, 1);
            row.Children.Add(copy);
            card.Child = row;
            return card;
        }
    }
}
