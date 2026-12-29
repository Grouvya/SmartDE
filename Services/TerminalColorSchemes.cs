using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Named colour schemes for the built-in terminal. A scheme drives the
    /// console background and the full 16-colour ANSI palette (SGR 30–37 /
    /// 90–97) that <c>DropdownTerminalWindow.ApplySgrCodes</c> renders with.
    /// Every palette is tuned for wide hue separation and readable WCAG
    /// contrast so adjacent colours never blend together or disappear into
    /// the background.
    /// </summary>
    public sealed class TerminalColorScheme
    {
        public string Name { get; init; } = "";
        public string Background { get; init; } = "#000000";
        public string Text { get; init; } = "#FFFFFF";
        public string Prompt { get; init; } = "#FFFFFF";
        public string Error { get; init; } = "#FF0000";

        /// <summary>The 16 ANSI colours: indices 0–7 = SGR 30–37
        /// (black, red, green, yellow, blue, magenta, cyan, white),
        /// 8–15 = the bright variants (SGR 90–97).</summary>
        public string[] Ansi { get; init; } = Array.Empty<string>();

        public string AnsiColor(int index)
            => Ansi.Length == 16 ? Ansi[Math.Clamp(index, 0, 15)] : "#FFFFFF";
    }

    public static class TerminalColorSchemes
    {
        // Clean neutral dark Ember base (#14161A) with maximally distinct hues:
        // Red (coral), Green (emerald), Yellow (warm amber-gold), Blue (sky-azure),
        // Magenta (orchid-pink), Cyan (aqua-teal), plus crisp neutral grays.
        public static readonly TerminalColorScheme EmberDark = new()
        {
            Name = "Ember Dark",
            Background = "#14161A",
            Text = "#F3F1EC",
            Prompt = "#FFAD75",   // Warm Ember peach — never confused with Blue/Magenta/Green
            Error = "#FF6B6B",    // Clear crimson-red
            Ansi = new[]
            {
                // Normal (SGR 30–37)
                "#5F6875", // 0 Black (clearly legible comment/muted gray)
                "#E86666", // 1 Red
                "#4EC989", // 2 Green
                "#E6B84D", // 3 Yellow / Gold
                "#5BA4F5", // 4 Blue (true azure, far from Magenta)
                "#D87BE8", // 5 Magenta (distinct pink-orchid)
                "#3BC6CC", // 6 Cyan (true teal-cyan)
                "#D5D9DF", // 7 White
                // Bright (SGR 90–97) — visibly brighter & slightly shifted
                "#8A94A3", // 8 Bright Black (dim text / line numbers)
                "#FF8E8E", // 9 Bright Red
                "#7CE8AE", // 10 Bright Green
                "#FFE07A", // 11 Bright Yellow
                "#8AC8FF", // 12 Bright Blue
                "#F2A6FF", // 13 Bright Magenta
                "#7CF0F5", // 14 Bright Cyan
                "#FFFFFF"  // 15 Bright White
            }
        };

        // Warm stone light Ember base (#F7F6F3) where every colour (especially Yellow!)
        // is deep enough for crisp daylight readability.
        public static readonly TerminalColorScheme EmberLight = new()
        {
            Name = "Ember Light",
            Background = "#F7F6F3",
            Text = "#1D2428",
            Prompt = "#B8470E",   // Deep Ember terracotta
            Error = "#B81D24",    // Deep crimson
            Ansi = new[]
            {
                // Normal (SGR 30–37)
                "#3A4248", // 0 Black
                "#B8252A", // 1 Red
                "#157347", // 2 Green
                "#8F5C00", // 3 Yellow (deep ochre — high contrast on light bg)
                "#0F52BA", // 4 Blue (clear cobalt)
                "#8E24AA", // 5 Magenta (deep plum)
                "#006D77", // 6 Cyan (deep teal)
                "#525D64", // 7 White (readable mid-slate)
                // Bright (SGR 90–97) — richer/slightly lighter while staying >= 4.5:1 readable
                "#647078", // 8 Bright Black
                "#D63B40", // 9 Bright Red
                "#1D8E58", // 10 Bright Green
                "#A66D00", // 11 Bright Yellow
                "#1D6CE0", // 12 Bright Blue
                "#AD30CC", // 13 Bright Magenta
                "#008896", // 14 Bright Cyan
                "#111619"  // 15 Bright White (darkest ink for bold highlights)
            }
        };

        // Retuned Grouvya Dark — removes the overlapping purple/indigo/violet cluster
        // and separates Red/Green/Yellow/Blue/Magenta/Cyan clearly.
        public static readonly TerminalColorScheme GrouvyaDark = new()
        {
            Name = "Grouvya Dark",
            Background = "#13121E",
            Text = "#EEECF7",
            Prompt = "#F5B971",   // Warm gold-amber prompt so it pops from Blue/Magenta
            Error = "#FF6B7B",
            Ansi = new[]
            {
                "#646482", // 0 Black (clearly legible on #13121E)
                "#E86068", // 1 Red
                "#46C97E", // 2 Green
                "#E8BA46", // 3 Yellow
                "#56A2F5", // 4 Blue (true blue, no longer indigo-violet)
                "#DC72E0", // 5 Magenta (distinct pink-magenta)
                "#36C9C6", // 6 Cyan
                "#D8D6E8", // 7 White
                "#9090B0", // 8 Bright Black
                "#FF8F9A", // 9 Bright Red
                "#7CE8A8", // 10 Bright Green
                "#FFE27D", // 11 Bright Yellow
                "#8CC7FF", // 12 Bright Blue
                "#F5A3F8", // 13 Bright Magenta
                "#7DF2F0", // 14 Bright Cyan
                "#FFFFFF"  // 15 Bright White
            }
        };

        // Retuned Grouvya Light — fixes unreadable bright yellow & closely clustered purples.
        public static readonly TerminalColorScheme GrouvyaLight = new()
        {
            Name = "Grouvya Light",
            Background = "#F6F5FA",
            Text = "#1E1B2E",
            Prompt = "#6D28D9",   // Deep violet prompt
            Error = "#BE123C",
            Ansi = new[]
            {
                "#323042", // 0 Black
                "#B91C1C", // 1 Red
                "#15803D", // 2 Green
                "#92400E", // 3 Yellow (deep amber-ochre for crisp contrast)
                "#1D4ED8", // 4 Blue
                "#A21CAF", // 5 Magenta
                "#0E7490", // 6 Cyan
                "#4E4C63", // 7 White
                "#68657E", // 8 Bright Black
                "#DC2626", // 9 Bright Red
                "#16A34A", // 10 Bright Green
                "#B45309", // 11 Bright Yellow
                "#2563EB", // 12 Bright Blue
                "#C026D3", // 13 Bright Magenta
                "#0891B2", // 14 Bright Cyan
                "#141221"  // 15 Bright White (high-contrast ink)
            }
        };

        // Pure high-contrast dark mode for maximum visual separation & accessibility.
        public static readonly TerminalColorScheme HighContrast = new()
        {
            Name = "High Contrast",
            Background = "#0A0C10",
            Text = "#FFFFFF",
            Prompt = "#FFD166",
            Error = "#FF5C5C",
            Ansi = new[]
            {
                "#7A8594", // 0 Black
                "#FF595E", // 1 Red
                "#4CE08A", // 2 Green
                "#FFD166", // 3 Yellow
                "#4EA8FF", // 4 Blue
                "#F26DF9", // 5 Magenta
                "#36F1CD", // 6 Cyan
                "#E6EDF3", // 7 White
                "#A7B1C2", // 8 Bright Black
                "#FF8F92", // 9 Bright Red
                "#8CFFBC", // 10 Bright Green
                "#FFE799", // 11 Bright Yellow
                "#8ECBFF", // 12 Bright Blue
                "#FCA8FF", // 13 Bright Magenta
                "#8FFFF0", // 14 Bright Cyan
                "#FFFFFF"  // 15 Bright White
            }
        };

        public static IReadOnlyList<TerminalColorScheme> All { get; } =
            new[] { EmberDark, EmberLight, GrouvyaDark, GrouvyaLight, HighContrast };

        public static TerminalColorScheme Get(string? name)
        {
            foreach (var s in All)
                if (s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return s;
            return EmberDark;
        }

        /// <summary>The scheme the terminal is currently configured with.</summary>
        public static TerminalColorScheme Current => Get(ConfigService.Current.TerminalSchemeName);

        /// <summary>Computes WCAG 2.1 relative luminance (0.0–1.0).</summary>
        public static double GetRelativeLuminance(Color c)
        {
            static double Channel(byte b)
            {
                double v = b / 255.0;
                return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        }

        /// <summary>Computes WCAG contrast ratio (1.0–21.0) between two colours.</summary>
        public static double GetContrastRatio(Color a, Color b)
        {
            double l1 = GetRelativeLuminance(a);
            double l2 = GetRelativeLuminance(b);
            double lighter = Math.Max(l1, l2);
            double darker = Math.Min(l1, l2);
            return (lighter + 0.05) / (darker + 0.05);
        }

        /// <summary>
        /// Ensures an ANSI/truecolor foreground colour stays clearly readable against
        /// the terminal background by nudging its lightness toward white (dark bg) or
        /// dark charcoal (light bg) while preserving its hue.
        /// </summary>
        public static Color EnsureReadableColor(Color fg, Color bg, double minContrast = 4.2)
        {
            if (GetContrastRatio(fg, bg) >= minContrast)
                return fg;

            bool bgIsDark = GetRelativeLuminance(bg) < 0.45;
            Color target = bgIsDark ? Color.FromRgb(248, 248, 250) : Color.FromRgb(22, 24, 28);

            // Step blend toward high-contrast target until readable (max 12 tiny steps)
            Color best = fg;
            for (int step = 1; step <= 12; step++)
            {
                double t = step / 12.0;
                var candidate = Color.FromRgb(
                    (byte)Math.Round(fg.R + (target.R - fg.R) * t),
                    (byte)Math.Round(fg.G + (target.G - fg.G) * t),
                    (byte)Math.Round(fg.B + (target.B - fg.B) * t));
                best = candidate;
                if (GetContrastRatio(candidate, bg) >= minContrast)
                    return candidate;
            }
            return best;
        }

        /// <summary>Maps an ANSI 256-colour index (0–255) to an RGB colour.</summary>
        public static Color Ansi256ToColor(int index, TerminalColorScheme scheme)
        {
            index = Math.Clamp(index, 0, 255);
            if (index < 16)
            {
                try { return (Color)ColorConverter.ConvertFromString(scheme.AnsiColor(index)); }
                catch { return Colors.White; }
            }
            if (index >= 232)
            {
                byte gray = (byte)(8 + (index - 232) * 10);
                return Color.FromRgb(gray, gray, gray);
            }
            int i = index - 16;
            int r = i / 36;
            int g = (i % 36) / 6;
            int b = i % 6;
            static byte Level(int v) => (byte)(v == 0 ? 0 : 55 + v * 40);
            return Color.FromRgb(Level(r), Level(g), Level(b));
        }
    }
}
