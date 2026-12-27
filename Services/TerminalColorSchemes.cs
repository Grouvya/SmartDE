using System;
using System.Collections.Generic;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Named colour schemes for the built-in terminal (19.9.0). A scheme
    /// drives the console background and the full 16-colour ANSI palette
    /// (SGR 30–37 / 90–97) that <c>DropdownTerminalWindow.ApplySgrCodes</c>
    /// renders with. Picking a scheme in the terminal's style bar also
    /// writes its Text/Prompt/Error colours into the matching DesktopConfig
    /// fields, so the existing per-colour pickers keep working as
    /// fine-tuning on top of the chosen scheme.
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
        public static readonly TerminalColorScheme GrouvyaDark = new()
        {
            Name = "Grouvya Dark",
            Background = "#131022",
            Text = "#E9E7F5",
            Prompt = "#A78BFA",
            Error = "#FB7185",
            Ansi = new[]
            {
                "#3F3F52", "#F87171", "#4ADE80", "#FACC15",
                "#818CF8", "#C084FC", "#22D3EE", "#EDEDF7",
                "#6B6B85", "#FB7185", "#34D399", "#FDE047",
                "#A5B4FC", "#E879F9", "#67E8F9", "#FFFFFF"
            }
        };

        public static readonly TerminalColorScheme GrouvyaLight = new()
        {
            Name = "Grouvya Light",
            Background = "#F5F3FF",
            Text = "#1E1B2E",
            Prompt = "#7C3AED",
            Error = "#E11D48",
            Ansi = new[]
            {
                "#27272A", "#DC2626", "#16A34A", "#CA8A04",
                "#4F46E5", "#9333EA", "#0891B2", "#52525B",
                "#71717A", "#F43F5E", "#059669", "#EAB308",
                "#6366F1", "#D946EF", "#06B6D4", "#18181B"
            }
        };

        public static IReadOnlyList<TerminalColorScheme> All { get; } =
            new[] { GrouvyaDark, GrouvyaLight };

        public static TerminalColorScheme Get(string? name)
        {
            foreach (var s in All)
                if (s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return s;
            return GrouvyaDark;
        }

        /// <summary>The scheme the terminal is currently configured with.</summary>
        public static TerminalColorScheme Current => Get(ConfigService.Current.TerminalSchemeName);
    }
}
