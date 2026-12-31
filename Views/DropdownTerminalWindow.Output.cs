using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class DropdownTerminalWindow
    {
        private const int MaxRenderedInlines = 4000;

        private struct AnsiStyle
        {
            public Brush? Foreground;
            public bool Bold;
            public bool Dim;
            public bool Error;
        }

        private AnsiStyle _ansiStyle;
        private AnsiStyle _lineStartStyle;
        private Inline? _lineStartInline;
        private int _lineStartOffset;
        private readonly Dictionary<(Color, Color, double), SolidColorBrush> _ansiBrushes = new();
        private readonly Dictionary<Brush, Brush> _dimBrushes = new();
        private readonly Dictionary<string, bool> _pathExistsCache = new(StringComparer.OrdinalIgnoreCase);
        private Color _consoleBackground = Colors.Black;
        private Brush _cachedSuccessBrush = Brushes.LightGreen;
        private Brush _cachedLinkBrush = Brushes.DeepSkyBlue;

        private static readonly Regex SemanticErrorRegex = new(
            @"(?<!\b0\s)(?<!\bno\s)\b(?:errors?|exceptions?|not found|failed|fatal)\b(?!\s*[:=]\s*0\b)|\w+Exception\b|^(?:CategoryInfo|FullyQualifiedErrorId)\s*:|is not recognized as (?:the name of a cmdlet|an internal or external command)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SemanticPromptRegex = new(
            @"^(?:PS [^\n>]*>|CMD >|WSL \$ |[^\s$]+ \$ |[^\s@]+@[^\s:]+[:\s][^\n]*?[$#>](?:\s|$))", RegexOptions.Compiled);

        private static string StripEscapes(string text) => TerminalLineFilter.Strip(text);

        private static string TailText(StringBuilder buffer, int max = 1200)
        {
            int len = Math.Min(max, buffer.Length);
            return len > 0 ? StripEscapes(buffer.ToString(buffer.Length - len, len)) : "";
        }

        internal static bool IsShellPrompt(string tail) => PromptEndRegex.IsMatch(tail);

        private static void TrimBuffer(StringBuilder buffer, int max = 80000, int keep = 60000)
        {
            if (buffer.Length <= max) return;
            int cut = buffer.Length - keep;
            int limit = Math.Min(buffer.Length, cut + 4000);
            for (int i = cut; i < limit; i++)
                if (buffer[i] == '\n') { cut = i + 1; break; }
            if (cut < buffer.Length && char.IsLowSurrogate(buffer[cut])) cut++;
            buffer.Remove(0, cut);
        }

        private void RenderFullBuffer(string fullText)
        {
            _activeParagraph = new Paragraph();
            TxtOutput.Document.Blocks.Clear();
            TxtOutput.Document.Blocks.Add(_activeParagraph);
            _ansiStyle = _lineStartStyle = default;
            _lineStartInline = null;
            _lineStartOffset = 0;
            _pathExistsCache.Clear();
            AppendAnsiColoredText(fullText, isErr: false);
            OutputScroll.ScrollToEnd();
        }

        private void MarkLineStart()
        {
            _lineStartStyle = _ansiStyle;
            _lineStartInline = _activeParagraph.Inlines.LastInline;
            _lineStartOffset = _lineStartInline is Run run ? run.Text.Length : 0;
        }

        /// <summary>Replaces the unfinished last line after a carriage return or backspace rewrote it.</summary>
        private void RerenderFromLine(StringBuilder buffer, int from)
        {
            var inlines = _activeParagraph.Inlines;
            if (_lineStartInline != null && _lineStartInline.Parent != _activeParagraph)
            {
                RenderFullBuffer(buffer.ToString());
                return;
            }
            while (inlines.LastInline != null && inlines.LastInline != _lineStartInline)
                inlines.Remove(inlines.LastInline);
            if (_lineStartInline is Run run && run.Text.Length > _lineStartOffset)
                run.Text = run.Text[.._lineStartOffset];
            _ansiStyle = _lineStartStyle;
            AppendAnsiColoredText(buffer.ToString(from, buffer.Length - from), isErr: false);
        }

        private void AppendAnsiColoredText(string text, bool isErr)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (isErr) _ansiStyle.Error = true;
            int lastIdx = 0;
            foreach (Match m in TokenRegex.Matches(text))
            {
                if (m.Index > lastIdx) AddText(text.Substring(lastIdx, m.Index - lastIdx));
                string seq = m.Value;
                if (seq is "\x1B[2J" or "\x1B[3J" or "\x1Bc")
                {
                    _activeParagraph.Inlines.Clear();
                    MarkLineStart();
                }
                else if (seq == TerminalLineFilter.ErrorStart) _ansiStyle.Error = true;
                else if (seq == TerminalLineFilter.ErrorEnd) _ansiStyle.Error = false;
                else if (seq.Length >= 3 && seq[1] == '[' && seq[^1] == 'm')
                {
                    string codes = seq.Substring(2, seq.Length - 3);
                    if (codes.Length == 0 || codes[0] is >= '0' and <= ';' or ':')
                        ApplySgrCodes(codes, ref _ansiStyle);
                }
                lastIdx = m.Index + m.Length;
            }
            if (lastIdx < text.Length) AddText(text[lastIdx..]);
            if (isErr) _ansiStyle.Error = false;

            var inlines = _activeParagraph.Inlines;
            while (inlines.Count > MaxRenderedInlines && inlines.FirstInline != null)
                inlines.Remove(inlines.FirstInline);
        }

        private void AddText(string segment)
        {
            Brush brush = _ansiStyle.Foreground ?? (_ansiStyle.Error ? _cachedErrorBrush : _cachedTextBrush);
            if (_ansiStyle.Dim) brush = DimBrush(brush);
            FontWeight weight = _ansiStyle.Bold ? FontWeights.Bold : FontWeights.Normal;
            bool semantic = _ansiStyle.Foreground == null && !_ansiStyle.Error && !_ansiStyle.Dim;

            int pos = 0;
            while (pos < segment.Length)
            {
                int newline = segment.IndexOf('\n', pos);
                int end = newline < 0 ? segment.Length : newline + 1;
                string line = segment[pos..end];
                bool atLineStart = _activeParagraph.Inlines.LastInline == _lineStartInline &&
                    (_lineStartInline is not Run r || r.Text.Length == _lineStartOffset);
                AddStyledSegment(line, semantic ? SemanticBrush(line, atLineStart) : brush, weight);
                if (newline >= 0) MarkLineStart();
                pos = end;
            }
        }

        private Brush SemanticBrush(string line, bool atLineStart)
        {
            string trimmed = line.TrimStart();
            if (atLineStart)
            {
                if (SemanticPromptRegex.IsMatch(trimmed)) return _cachedPromptBrush;
                if (trimmed.StartsWith("--- ", StringComparison.Ordinal)) return _cachedSuccessBrush;
            }
            return SemanticErrorRegex.IsMatch(trimmed) ? _cachedErrorBrush : _cachedTextBrush;
        }

        private Brush DimBrush(Brush brush)
        {
            if (brush is not SolidColorBrush source) return brush;
            if (_dimBrushes.TryGetValue(brush, out var cached)) return cached;
            // Dim / faint — keep clearly legible at ~72% opacity
            var dim = new SolidColorBrush(Color.FromArgb((byte)Math.Round(source.Color.A * 0.72), source.Color.R, source.Color.G, source.Color.B));
            dim.Freeze();
            if (_dimBrushes.Count > 256) _dimBrushes.Clear();
            return _dimBrushes[brush] = dim;
        }

        private void AppendPlain(string text, Brush brush, FontWeight weight)
        {
            if (text.Length == 0) return;
            if (_activeParagraph.Inlines.LastInline is Run last && ReferenceEquals(last.Foreground, brush) &&
                last.FontWeight == weight && last.Text.Length < 4000 && IsPlainText(text))
            {
                last.Text += text;
                return;
            }
            AppColorEmojiService.AppendColoredInlines(_activeParagraph.Inlines, text, TxtOutput.FontSize, brush, weight);
        }

        private static bool IsPlainText(string text)
        {
            foreach (char c in text) if (c >= '\u2000') return false;
            return true;
        }

        private bool PathExists(string path)
        {
            if (_pathExistsCache.TryGetValue(path, out bool known)) return known;
            bool exists;
            try { exists = File.Exists(path) || Directory.Exists(path); }
            catch { exists = false; }
            if (_pathExistsCache.Count > 2000) _pathExistsCache.Clear();
            return _pathExistsCache[path] = exists;
        }

        private (string Path, int Length)? FindLongestExistingPathAt(string text, int start)
        {
            // Probing network shares on the UI thread can stall for seconds.
            if (string.CompareOrdinal(text, start, @"\\", 0, 2) == 0) return null;
            int end = text.IndexOfAny(new[] { '\r', '\n', '<', '>', '"', '\'', '|' }, start);
            end = Math.Min(end < 0 ? text.Length : end, start + 260);
            int probes = 0;
            while (end > start && probes++ < 12)
            {
                string candidate = text[start..end].TrimEnd(',', ';', ')', ']', '}', ' ', '\t', '.');
                if (candidate.Length > 3 && PathExists(Environment.ExpandEnvironmentVariables(candidate)))
                    return (candidate, candidate.Length);
                int boundary = text.LastIndexOfAny(new[] { ' ', '\t' }, Math.Max(start, end - 1), end - start);
                if (boundary <= start) break;
                end = boundary;
            }
            return null;
        }

        private static Color GetDefaultAnsiColor(int index) => index switch
        {
            0 => Color.FromRgb(0x4E, 0x52, 0x5A),
            1 => Color.FromRgb(0xE0, 0x6C, 0x75),
            2 => Color.FromRgb(0x7E, 0xC6, 0x99),
            3 => Color.FromRgb(0xE5, 0xC0, 0x7B),
            4 => Color.FromRgb(0x61, 0xAF, 0xEF),
            5 => Color.FromRgb(0xC6, 0x78, 0xDD),
            6 => Color.FromRgb(0x56, 0xB6, 0xC2),
            7 => Color.FromRgb(0xDC, 0xDF, 0xE4),
            8 => Color.FromRgb(0x7F, 0x84, 0x8E),
            9 => Color.FromRgb(0xFF, 0x8A, 0x93),
            10 => Color.FromRgb(0x98, 0xE0, 0xB0),
            11 => Color.FromRgb(0xFF, 0xDB, 0x96),
            12 => Color.FromRgb(0x82, 0xC8, 0xFF),
            13 => Color.FromRgb(0xDE, 0x96, 0xF5),
            14 => Color.FromRgb(0x76, 0xD2, 0xDE),
            _ => Color.FromRgb(0xFA, 0xF7, 0xEF)
        };

        private static readonly byte[] AnsiCubeSteps = { 0, 95, 135, 175, 215, 255 };

        private static Color Ansi256ToColor(int index)
        {
            index = Math.Clamp(index, 0, 255);
            if (index < 16) return GetDefaultAnsiColor(index);
            if (index < 232)
            {
                int n = index - 16;
                return Color.FromRgb(AnsiCubeSteps[n / 36], AnsiCubeSteps[(n / 6) % 6], AnsiCubeSteps[n % 6]);
            }
            byte g = (byte)(8 + (index - 232) * 10);
            return Color.FromRgb(g, g, g);
        }

        private SolidColorBrush ReadableBrush(Color raw, double minContrast = 4.2)
        {
            var key = (raw, _consoleBackground, minContrast);
            if (_ansiBrushes.TryGetValue(key, out var cached)) return cached;
            var brush = new SolidColorBrush(AdaptiveTextService.EnsureContrast(raw, _consoleBackground, minContrast));
            brush.Freeze();
            if (_ansiBrushes.Count > 512) _ansiBrushes.Clear();
            return _ansiBrushes[key] = brush;
        }

        private static int SgrValue(string s) => int.TryParse(s, out int v) ? v : 0;
        private static byte SgrByte(string s) => (byte)Math.Clamp(SgrValue(s), 0, 255);

        private void ApplySgrCodes(string codes, ref AnsiStyle style)
        {
            if (string.IsNullOrEmpty(codes))
            {
                style = new AnsiStyle { Error = style.Error };
                return;
            }
            var parts = codes.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Contains(':'))
                {
                    var sub = parts[i].Split(':');
                    if (sub[0] != "38" || sub.Length < 3) continue;
                    if (sub[1] == "5") style.Foreground = ReadableBrush(Ansi256ToColor(SgrValue(sub[2])));
                    else if (sub[1] == "2" && sub.Length >= 5)
                        style.Foreground = ReadableBrush(Color.FromRgb(SgrByte(sub[^3]), SgrByte(sub[^2]), SgrByte(sub[^1])));
                    continue;
                }
                int c = SgrValue(parts[i]);
                switch (c)
                {
                    case 0: style = new AnsiStyle { Error = style.Error }; break;
                    case 1: style.Bold = true; break;
                    case 2: style.Dim = true; break;
                    case 22: style.Bold = style.Dim = false; break;
                    case 39: style.Foreground = null; break;
                    case >= 30 and <= 37:
                        style.Foreground = ReadableBrush(GetDefaultAnsiColor(c - 30), c == 30 ? 3.0 : 4.2);
                        break;
                    case >= 90 and <= 97:
                        style.Foreground = ReadableBrush(GetDefaultAnsiColor(c - 90 + 8), c == 90 ? 3.4 : 4.5);
                        break;
                    case 38 or 48 or 58:
                        // Background and underline colors are consumed so their values
                        // are not mistaken for separate codes.
                        Color? color = null;
                        if (i + 2 < parts.Length && parts[i + 1] == "5")
                        {
                            color = Ansi256ToColor(SgrValue(parts[i + 2]));
                            i += 2;
                        }
                        else if (i + 4 < parts.Length && parts[i + 1] == "2")
                        {
                            color = Color.FromRgb(SgrByte(parts[i + 2]), SgrByte(parts[i + 3]), SgrByte(parts[i + 4]));
                            i += 4;
                        }
                        else i = parts.Length;
                        if (c == 38 && color is Color fg) style.Foreground = ReadableBrush(fg);
                        break;
                }
            }
        }

        // ---- Find ----

        private List<(int Start, TextPointer Pointer)> _renderedRuns = new();

        private string GetRenderedText()
        {
            var text = new StringBuilder();
            _renderedRuns = new();
            var pointer = TxtOutput.Document.ContentStart;
            while (pointer != null)
            {
                if (pointer.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
                {
                    string run = pointer.GetTextInRun(LogicalDirection.Forward);
                    _renderedRuns.Add((text.Length, pointer));
                    text.Append(run);
                }
                pointer = pointer.GetNextContextPosition(LogicalDirection.Forward);
            }
            return text.ToString();
        }

        private TextPointer? PointerAt(int offset)
        {
            for (int i = _renderedRuns.Count - 1; i >= 0; i--)
                if (_renderedRuns[i].Start <= offset)
                    return _renderedRuns[i].Pointer.GetPositionAtOffset(offset - _renderedRuns[i].Start, LogicalDirection.Forward);
            return null;
        }

        private string GetTabSessionKey(int tabId) => tabId == _activeTabId
            ? GetActiveSessionKey()
            : GetSessionKeyForTab(tabId, _tabShells.GetValueOrDefault(tabId, ShellKind.PowerShell), _tabDistros.GetValueOrDefault(tabId, ""));

        private ShellSession? GetTabSession(int tabId) => _sessions.GetValueOrDefault(GetTabSessionKey(tabId));

        private static string GetSearchableText(ShellSession session)
        {
            string text = session.Buffer.ToString();
            int clear = Math.Max(text.LastIndexOf("\x1B[2J", StringComparison.Ordinal), text.LastIndexOf("\x1B[3J", StringComparison.Ordinal));
            return StripEscapes(clear >= 0 ? text[clear..] : text);
        }

        private void SelectOutputFindMatch()
        {
            if (_outputFindIndex < 0 || _outputFindIndex >= _outputFindMatches.Count) return;
            try
            {
                var match = _outputFindMatches[_outputFindIndex];
                TxtOutputFindCount.Text = $"{_outputFindIndex + 1} / {_outputFindMatches.Count}";
                if (match.TabId != _activeTabId)
                {
                    _activeTabId = match.TabId;
                    RestoreActiveTabContext(); RenderTabsBar(); SwitchToActiveSession();
                }
                string query = TxtOutputFind.Text;
                string source = _outputFindSources.GetValueOrDefault(match.TabId, "");
                string rendered = GetRenderedText();
                int at = match.Start;
                if (!string.Equals(source, rendered, StringComparison.Ordinal))
                {
                    // Count from the end: the newest text is present in both copies.
                    int fromEnd = CountOccurrences(source, query, match.Start);
                    var hits = new List<int>();
                    for (int i = rendered.IndexOf(query, StringComparison.OrdinalIgnoreCase); i >= 0 && query.Length > 0;
                         i = rendered.IndexOf(query, i + query.Length, StringComparison.OrdinalIgnoreCase))
                        hits.Add(i);
                    if (hits.Count == 0) return;
                    at = hits[Math.Clamp(hits.Count - fromEnd, 0, hits.Count - 1)];
                }
                TextPointer? start = PointerAt(at);
                TextPointer? end = PointerAt(at + match.Length);
                if (start == null || end == null) return;
                TxtOutput.Selection.Select(start, end);
                TxtOutput.UpdateLayout();
                var rect = start.GetCharacterRect(LogicalDirection.Forward);
                if (!rect.IsEmpty)
                {
                    double y = TxtOutput.TranslatePoint(rect.TopLeft, OutputScroll).Y + OutputScroll.VerticalOffset;
                    OutputScroll.ScrollToVerticalOffset(Math.Max(0, y - OutputScroll.ViewportHeight / 3));
                }
            }
            catch { }
        }

        private static int CountOccurrences(string text, string query, int from)
        {
            int count = 0;
            if (query.Length == 0) return 0;
            for (int i = text.IndexOf(query, Math.Min(from, text.Length), StringComparison.OrdinalIgnoreCase); i >= 0;
                 i = text.IndexOf(query, i + query.Length, StringComparison.OrdinalIgnoreCase))
                count++;
            return count;
        }

        private static string GetTabLabel(Dictionary<int, string> names, int id)
            => names.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name) ? name : $"Tab {id}";

        // ---- Command routing ----

        private static readonly Regex ShellOperatorRegex = new(@"[|;&<>`\n]", RegexOptions.Compiled);

        internal static bool IsInteractiveInvocation(string command, bool wsl)
        {
            var (target, args) = SplitCommandTargetAndArgs(command);
            string name = target.ToLowerInvariant();
            if (name.EndsWith(".exe", StringComparison.Ordinal)) name = name[..^4];
            string[] parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool oneShot = parts.Any(p => p is "--help" or "-h" or "--version" or "-V" or "-version" or "/?");

            if (wsl)
            {
                if (!WslInteractiveTuis.Contains(target)) return false;
                if (oneShot || ShellOperatorRegex.IsMatch(command)) return false;
                if (name == "fdisk" && parts.Any(p => p is "-l" or "--list")) return false;
                if (name == "top" && parts.Any(p => p.StartsWith('-') && !p.StartsWith("--") && p.Contains('b'))) return false;
                if (name == "tmux" && parts.Length > 0 && parts[0] is "ls" or "list-sessions" or "kill-server" or "kill-session" or "has-session" or "send-keys") return false;
                if (name == "tmux" && parts.Contains("-d")) return false;
                if (name == "screen" && parts.Any(p => p is "-ls" or "-list" or "-dmS" or "-dm" or "-X")) return false;
                if (name == "man" && parts.Any(p => p is "-k" or "-f" or "-w")) return false;
                return true;
            }

            if (oneShot || ShellOperatorRegex.IsMatch(command)) return false;
            switch (name)
            {
                case "vim" or "nvim" or "less":
                    return true;
                case "python" or "python3" or "py":
                    if (parts.Contains("-i")) return true;
                    if (parts.Any(p => p is "-c" or "-VV")) return false;
                    int module = Array.IndexOf(parts, "-m");
                    if (module >= 0)
                        return module + 1 < parts.Length && parts[module + 1] is "pdb" or "asyncio" or "IPython" or "code";
                    return true;
                case "node":
                    return !parts.Any(p => p is "-v" or "-e" or "-p" or "--eval" or "--print" or "-c" or "--check" or "--test");
                case "ssh":
                    if (parts.Contains("-G") || parts.Contains("-T")) return false;
                    if (parts.Contains("-t") || parts.Contains("-tt")) return true;
                    // ssh [options] host [remote command]: a remote command prints inline.
                    int positional = 0;
                    for (int i = 0; i < parts.Length; i++)
                    {
                        if (positional == 0 && parts[i].StartsWith('-'))
                        {
                            if (parts[i].Length == 2 && "BbcDEeFIiJLlmOopQRSWw".Contains(parts[i][1])) i++;
                            continue;
                        }
                        positional++;
                    }
                    return positional == 1;
                default:
                    return false;
            }
        }

        /// <summary>True for console executables, whose output belongs in the terminal.</summary>
        internal static bool IsConsoleExecutable(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                using var reader = new BinaryReader(stream);
                if (stream.Length < 0x40 || reader.ReadUInt16() != 0x5A4D) return false;
                stream.Position = 0x3C;
                int pe = reader.ReadInt32();
                if (pe <= 0 || pe + 24 + 70 > stream.Length) return false;
                stream.Position = pe;
                if (reader.ReadUInt32() != 0x4550) return false;
                stream.Position = pe + 24 + 68;
                return reader.ReadUInt16() == 3;
            }
            catch { return false; }
        }

        private string ActiveWorkingDirectory =>
            _tabWorkingDirectories.GetValueOrDefault(_activeTabId, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

        private string ResolveInActiveDirectory(string path)
        {
            try { return Path.IsPathRooted(path) ? path : Path.GetFullPath(path, ActiveWorkingDirectory); }
            catch { return path; }
        }

        private bool IsInteractiveActive => _interactiveMode && _interactiveTabId == _activeTabId && _interactiveSession != null;

        private (double Width, double Height) GetCellSize(Control target)
        {
            var face = new Typeface(target.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var sample = new FormattedText(new string('M', 20), System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, face, target.FontSize, Brushes.White, VisualTreeHelper.GetDpi(target).PixelsPerDip);
            return (Math.Max(1, sample.WidthIncludingTrailingWhitespace / 20), Math.Max(1, sample.Height));
        }

        private (short Columns, short Rows) MeasureInteractiveGrid(int minColumns = 20, int minRows = 8)
        {
            double width = InteractiveOutput.ActualWidth, height = InteractiveOutput.ActualHeight;
            if (InteractiveConsoleBorder.Visibility != Visibility.Visible || width < 50 || height < 50)
            {
                width = ConsoleBorder.ActualWidth - 22;
                height = ConsoleBorder.ActualHeight - 22;
            }
            if (width < 50 || height < 50) { width = 900; height = 360; }
            var cell = GetCellSize(InteractiveOutput);
            // Leave room for the text box padding and a vertical scroll bar.
            return ((short)Math.Clamp((int)((width - 24) / cell.Width), minColumns, 240),
                    (short)Math.Clamp((int)((height - 6) / cell.Height), minRows, 80));
        }

        private (int X, int Y) GetCellAt(Point position, Control target, VirtualTerminalScreen? screen)
        {
            var cell = GetCellSize(target);
            double x = position.X, y = position.Y;
            if (target is TextBox box) { x += box.HorizontalOffset - 2; y += box.VerticalOffset; }
            return (Math.Clamp((int)(x / cell.Width) + 1, 1, screen?.Columns ?? 240),
                    Math.Clamp((int)(y / cell.Height) + 1, 1, screen?.Rows ?? 80));
        }

        private static string NormalizePaste(string text, bool bracketed)
        {
            text = text.Replace("\r\n", "\r").Replace('\n', '\r');
            return bracketed ? "\u001b[200~" + text.Replace("\u001b[201~", "") + "\u001b[201~" : text;
        }

        /// <summary>Alt+letter arrives as a system key and produces no text input.</summary>
        private static string? GetAltKeySequence(KeyEventArgs e)
        {
            var mods = Keyboard.Modifiers;
            if ((mods & ModifierKeys.Alt) == 0 || (mods & ModifierKeys.Control) != 0) return null;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is >= Key.A and <= Key.Z)
            {
                char ch = (char)('a' + (key - Key.A));
                return "\u001b" + ((mods & ModifierKeys.Shift) != 0 ? char.ToUpperInvariant(ch) : ch);
            }
            if (key is >= Key.D0 and <= Key.D9) return "\u001b" + (char)('0' + (key - Key.D0));
            return null;
        }

        // AltGr is reported as Ctrl+Alt and types ordinary characters.
        private static bool IsPlainControl => (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == ModifierKeys.Control;

        private static string? GetControlKeySequence(Key key)
        {
            int virtualKey = KeyInterop.VirtualKeyFromKey(key);
            if (virtualKey is >= 65 and <= 90) return ((char)(virtualKey - 64)).ToString();
            return key switch
            {
                Key.OemOpenBrackets => "\u001b",
                Key.Oem5 or Key.OemBackslash => "\u001c",
                Key.OemCloseBrackets => "\u001d",
                Key.Space => "\0",
                _ => null
            };
        }

        private static string GetNavigationSequence(Key key, bool application)
        {
            var mods = Keyboard.Modifiers;
            int modifier = 1 + ((mods & ModifierKeys.Shift) != 0 ? 1 : 0) + ((mods & ModifierKeys.Alt) != 0 ? 2 : 0) + ((mods & ModifierKeys.Control) != 0 ? 4 : 0);
            char code = key switch { Key.Up => 'A', Key.Down => 'B', Key.Right => 'C', Key.Left => 'D', Key.Home => 'H', _ => 'F' };
            if (modifier > 1) return $"\u001b[1;{modifier}{code}";
            return (application ? "\u001bO" : "\u001b[") + code;
        }

        private static string? GetTerminalKeySequence(Key key, bool application) => key switch
        {
            Key.Enter => "\r",
            Key.Back => (Keyboard.Modifiers & ModifierKeys.Control) != 0 ? "\b" : "\u007f",
            Key.Tab => (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? "\u001b[Z" : "\t",
            Key.Escape => "\u001b",
            Key.Up or Key.Down or Key.Right or Key.Left or Key.Home or Key.End => GetNavigationSequence(key, application),
            Key.Delete => "\u001b[3~", Key.Insert => "\u001b[2~",
            Key.PageUp => "\u001b[5~", Key.PageDown => "\u001b[6~",
            Key.F1 => "\u001bOP", Key.F2 => "\u001bOQ", Key.F3 => "\u001bOR", Key.F4 => "\u001bOS",
            Key.F5 => "\u001b[15~", Key.F6 => "\u001b[17~", Key.F7 => "\u001b[18~", Key.F8 => "\u001b[19~",
            Key.F9 => "\u001b[20~", Key.F10 => "\u001b[21~", Key.F11 => "\u001b[23~", Key.F12 => "\u001b[24~",
            _ => null
        };

        private static string? TranslateTerminalKey(KeyEventArgs e, bool application)
        {
            if (GetAltKeySequence(e) is string alt) return alt;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.F4 && (Keyboard.Modifiers & ModifierKeys.Alt) != 0) return null;
            if (IsPlainControl && GetControlKeySequence(key) is string control) return control;
            return GetTerminalKeySequence(key, application);
        }

        private static bool IsTypedText(string text) => !string.IsNullOrEmpty(text) && text.Any(c => c >= ' ' && c != '\x7f');

        private void KeepInteractiveOutput(VirtualTerminalScreen? screen)
        {
            if (screen == null || _interactiveOwnerKey == null) return;
            string output = screen.RenderWithScrollback();
            if (string.IsNullOrWhiteSpace(output)) return;
            if (_sessions.TryGetValue(_interactiveOwnerKey, out var owner))
                AppendToSession(_interactiveOwnerKey, owner, output);
        }

        private string? _interactiveOwnerKey;
        private DateTime _interactiveInterruptedAt = DateTime.MinValue;

        private static string BuildWslPtyLauncher(string argv, int columns, int rows)
        {
            // python's pty.spawn leaves the terminal at 0x0, which breaks full-screen programs.
            string py = $"import pty,shutil; pty.spawn([\"/bin/sh\",\"-c\",\"stty rows {rows} cols {columns} 2>/dev/null; exec \\\"$@\\\"\",\"sh\"]+{argv})";
            return "exec python3 -c " + QuotePosixArg(py);
        }

        // ---- Session plumbing shared by the main and split panes ----

        private static Encoding GetShellInputEncoding(ShellKind shell)
        {
            if (shell == ShellKind.Wsl) return new UTF8Encoding(false);
            var encoding = GetWindowsConsoleEncoding();
            return encoding.CodePage == 65001 ? new UTF8Encoding(false) : encoding;
        }

        private static void WriteShellLine(ShellSession session, string text)
        {
            if (session.Process == null) return;
            string line = text.Replace("\r\n", "\n");
            session.Process.StandardInput.Write(session.Shell == ShellKind.Wsl ? line + "\n" : line.Replace("\n", "\r\n") + "\r\n");
            session.Process.StandardInput.Flush();
        }

        private void EchoCommand(string key, ShellSession session, string prompt, string shown)
        {
            AppendToSession(key, session, $"{prompt} {shown}");
            session.Filter.ExpectEcho(session.Shell == ShellKind.Cmd ? null : shown);
        }

        private static bool IsAlive(ShellSession? session)
        {
            try { return session?.Process is { HasExited: false }; }
            catch { return false; }
        }

        private ShellSession? TakeSession(ShellSession session)
        {
            foreach (var pair in _sessions)
                if (ReferenceEquals(pair.Value, session)) { _sessions.Remove(pair.Key); return session; }
            return null;
        }

        private void MoveSessionToTab(ShellSession session, int tabId)
        {
            DrainSessionOutput(session.Key, session);
            string key = GetSessionKeyForTab(tabId, session.Shell, session.Distro);
            if (_sessions.Remove(key, out var stale) && !ReferenceEquals(stale, session)) stale.Dispose();
            session.Key = key;
            session.SplitTabId = 0;
            session.OutputPaused = false;
            _sessions[key] = session;
        }

        private void MoveSessionToSplit(ShellSession session, int tabId)
        {
            DrainSessionOutput(session.Key, session);
            TakeSession(session);
            session.Key = $"split:{Guid.NewGuid():N}";
            session.SplitTabId = tabId;
            session.CommandRunning = false;
            session.OutputPaused = false;
            _splitSessions[tabId] = session;
        }

        private void AppendSplitText(ShellSession session, string text)
        {
            AppendChunkToSession(session.Key, session, text);
        }

        // ---- Working directory tracking ----

        private static string? SplitLeadingCd(string command, ShellKind shell)
        {
            // Only the first command of "cd dir && next" is tracked.
            var sb = new StringBuilder();
            char quote = '\0';
            for (int i = 0; i < command.Length; i++)
            {
                char c = command[i];
                if (quote != '\0') { if (c == quote) quote = '\0'; sb.Append(c); continue; }
                if (c == '"' || (c == '\'' && shell != ShellKind.Cmd)) { quote = c; sb.Append(c); continue; }
                if (c is ';' or '&' or '|' or '\n' or '\r') break;
                sb.Append(c);
            }
            return quote == '\0' ? sb.ToString().Trim() : null;
        }

        private static bool TryResolveWorkingDirectoryCommand(string command, ShellKind shell, string currentWin, string currentWsl,
            out string windowsDirectory, out string wslDirectory)
        {
            windowsDirectory = currentWin;
            wslDirectory = currentWsl;
            string? first = SplitLeadingCd(command.Trim(), shell);
            if (string.IsNullOrEmpty(first)) return false;

            if (shell == ShellKind.Cmd && Regex.IsMatch(first, "^[A-Za-z]:$"))
            {
                if (currentWin.StartsWith(first, StringComparison.OrdinalIgnoreCase)) return false;
                windowsDirectory = char.ToUpperInvariant(first[0]) + @":\";
                return Directory.Exists(windowsDirectory);
            }
            if (shell == ShellKind.Wsl && first == "cd") { wslDirectory = "~"; return true; }

            string pattern = shell switch
            {
                ShellKind.Cmd => @"^(?:cd|chdir|pushd)(?:\s+|(?=[.\\/]))(?<path>.+)$",
                ShellKind.Wsl => @"^(?:cd|pushd)\s+(?<path>.+)$",
                _ => @"^(?:cd|chdir|pushd|set-location|sl)(?:\s+|(?=\.\.))(?<path>.+)$"
            };
            Match match = Regex.Match(first, pattern, shell == ShellKind.Wsl ? RegexOptions.None : RegexOptions.IgnoreCase);
            if (!match.Success) return false;
            string target = match.Groups["path"].Value.Trim();
            if (shell == ShellKind.Cmd) target = Regex.Replace(target, @"^/d\s+", "", RegexOptions.IgnoreCase);
            else if (shell == ShellKind.PowerShell) target = Regex.Replace(target, @"^-(?:Literal)?Path\s+", "", RegexOptions.IgnoreCase);
            if (shell != ShellKind.Cmd && target.StartsWith("-- ", StringComparison.Ordinal)) target = target[3..].Trim();

            char quote = '\0';
            if (target.Length >= 2 && ((target[0] == '"' && target[^1] == '"') || (target[0] == '\'' && target[^1] == '\'' && shell != ShellKind.Cmd)))
            {
                quote = target[0];
                target = target[1..^1];
                if (shell == ShellKind.PowerShell && quote == '\'') target = target.Replace("''", "'");
            }
            else if (shell != ShellKind.Cmd && target.IndexOfAny(new[] { ' ', '\t', '"', '\'' }) >= 0) return false;
            if (target.Length == 0 || target.StartsWith('-') || target.IndexOfAny(new[] { '*', '?' }) >= 0) return false;
            if (quote != '\'' && shell != ShellKind.Cmd && target.IndexOfAny(new[] { '$', '`' }) >= 0) return false;

            if (shell == ShellKind.Wsl)
            {
                if (quote != '\0' && target.StartsWith('~')) return false;
                wslDirectory = NormalizeWslWorkingDirectory(currentWsl, target);
                return !string.IsNullOrWhiteSpace(wslDirectory);
            }

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (shell == ShellKind.PowerShell && (target == "~" || target.StartsWith("~/") || target.StartsWith(@"~\")))
                target = home + target[1..];
            try
            {
                if (shell == ShellKind.Cmd) target = Environment.ExpandEnvironmentVariables(target);
                string resolved = Path.GetFullPath(target, currentWin);
                // cmd's plain "cd D:\x" from another drive does not switch drives.
                if (shell == ShellKind.Cmd && !Regex.IsMatch(first, @"^(?:cd|chdir)\s*/d\s|^pushd", RegexOptions.IgnoreCase) &&
                    !string.Equals(Path.GetPathRoot(resolved), Path.GetPathRoot(currentWin), StringComparison.OrdinalIgnoreCase))
                    return false;
                if (!Directory.Exists(resolved)) return false;
                windowsDirectory = resolved;
                return true;
            }
            catch { return false; }
        }

        private static string NormalizeWslWorkingDirectory(string current, string target)
        {
            target = target.Trim();
            if (!target.StartsWith('/') && target != "~" && !target.StartsWith("~/", StringComparison.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(current)) return "";
                target = current.TrimEnd('/') + "/" + target;
            }
            bool fromHome = target == "~" || target.StartsWith("~/", StringComparison.Ordinal);
            if (fromHome) target = target[1..];
            var parts = new List<string>();
            foreach (string part in target.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == ".") continue;
                if (part == "..")
                {
                    if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                    else if (fromHome) return "";
                    continue;
                }
                parts.Add(part);
            }
            if (fromHome) return parts.Count == 0 ? "~" : "~/" + string.Join('/', parts);
            return "/" + string.Join('/', parts);
        }

        private static bool IsRestorableWslDirectory(string? path) =>
            !string.IsNullOrWhiteSpace(path) && (path.StartsWith('/') || path == "~" || path.StartsWith("~/", StringComparison.Ordinal)) &&
            !Regex.IsMatch(path, @"(^|/)\.\.(/|$)");

        private static string QuotePathForShell(string path, ShellKind shell)
        {
            if (shell == ShellKind.Wsl)
                return Regex.IsMatch(path, @"^[A-Za-z0-9_./~:@%+=,-]+$") ? path : QuotePosixArg(path);
            if (shell == ShellKind.Cmd)
                return path.IndexOfAny(" &()^;,=%!".ToCharArray()) >= 0 ? $"\"{path}\"" : path;
            if (path.IndexOfAny("$`".ToCharArray()) >= 0) return "'" + path.Replace("'", "''") + "'";
            return path.IndexOfAny(" &(){};,'#@".ToCharArray()) >= 0 ? $"\"{path}\"" : path;
        }

        private List<string> GetPathCompletions(string token)
        {
            var list = new List<string>();
            try
            {
                string clean = token.Trim('"', '\'');
                if (clean.Length == 0) return list;
                if (_currentShell == ShellKind.Wsl)
                {
                    string typedDir = clean[..(clean.LastIndexOf('/') + 1)];
                    string absolute = clean;
                    if (!clean.StartsWith('/'))
                    {
                        string cwd = _tabWslWorkingDirectories.GetValueOrDefault(_activeTabId, "");
                        if (string.IsNullOrWhiteSpace(cwd)) cwd = WslService.WindowsPathToWsl(ActiveWorkingDirectory).WslPath;
                        if (clean.StartsWith('~') || !cwd.StartsWith('/')) return list;
                        absolute = cwd.TrimEnd('/') + "/" + clean;
                    }
                    string winPath;
                    var mnt = Regex.Match(absolute, "^/mnt/([a-zA-Z])(/.*)?$");
                    if (mnt.Success)
                        winPath = $"{char.ToUpperInvariant(mnt.Groups[1].Value[0])}:" + (mnt.Groups[2].Success ? mnt.Groups[2].Value.Replace('/', '\\') : "\\");
                    else if (!string.IsNullOrWhiteSpace(_selectedWslDistro))
                        winPath = $@"\\wsl.localhost\{_selectedWslDistro}" + absolute.Replace('/', '\\');
                    else return list;
                    if (!typedDir.EndsWith('/') && mnt.Success && !mnt.Groups[2].Success) return list;
                    foreach (var m in EnumerateWindowsPathMatches(winPath))
                    {
                        bool isDir = m.EndsWith('\\');
                        list.Add(typedDir + Path.GetFileName(m.TrimEnd('\\')) + (isDir ? "/" : ""));
                    }
                }
                else
                {
                    char sep = clean.Contains('/') && !clean.Contains('\\') ? '/' : '\\';
                    string normalized = clean.Replace('/', '\\');
                    if (normalized is "." or "..") normalized += "\\";
                    if (normalized.Length == 2 && normalized[1] == ':') normalized += "\\";
                    string typedDir = normalized[..(normalized.LastIndexOf('\\') + 1)];
                    string probe = normalized;
                    if (probe.StartsWith(@"~\")) probe = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + probe[1..];
                    else if (!Path.IsPathRooted(probe)) probe = Path.Combine(ActiveWorkingDirectory, probe);
                    foreach (var m in EnumerateWindowsPathMatches(probe))
                    {
                        bool isDir = m.EndsWith('\\');
                        list.Add((typedDir + Path.GetFileName(m.TrimEnd('\\')) + (isDir ? "\\" : "")).Replace('\\', sep));
                    }
                }
            }
            catch { }
            return list;
        }

        private string _historyDraft = "";

        private bool NavigateHistory(int delta)
        {
            if (_history.Count == 0) return false;
            if (TxtCommand.Text.Contains('\n') && !(_historyIndex >= 0 && _historyIndex < _history.Count && TxtCommand.Text == _history[_historyIndex]))
                return false;
            _historyIndex = Math.Clamp(_historyIndex < 0 ? _history.Count : _historyIndex, 0, _history.Count);
            if (delta > 0 && _historyIndex >= _history.Count) return false;
            if (_historyIndex == _history.Count) _historyDraft = TxtCommand.Text;
            _historyIndex = Math.Clamp(_historyIndex + delta, 0, _history.Count);
            TxtCommand.Text = _historyIndex < _history.Count ? _history[_historyIndex] : _historyDraft;
            TxtCommand.CaretIndex = TxtCommand.Text.Length;
            return true;
        }

        private void TrimHistoryEntries()
        {
            while (_historyEntries.Count > 500)
            {
                int oldest = _historyEntries.FindIndex(entry => !entry.IsPinned);
                _historyEntries.RemoveAt(Math.Max(0, oldest));
            }
        }

        private MessageBoxResult ShowTerminalMessage(string text, string title, MessageBoxButton buttons, MessageBoxImage icon,
            MessageBoxResult fallback = MessageBoxResult.None)
        {
            bool previous = _suppressDeactivateHide;
            _suppressDeactivateHide = true;
            try { return MessageBox.Show(this, text, title, buttons, icon, fallback); }
            finally { _suppressDeactivateHide = previous; }
        }

        private void FocusActiveInput()
        {
            if (_rawInputMode || IsInteractiveActive) InteractiveOutput.Focus();
            else if (TxtPassword.Visibility == Visibility.Visible) TxtPassword.Focus();
            else TxtCommand.Focus();
        }

        private int _lastTabClickId;
        private DateTime _lastTabClickAt;
    }
}
