using System.Text;
using System.Text.RegularExpressions;

namespace GrouvyaDesktop.Views;

/// <summary>
/// Turns a raw shell stream into scrollback text: complete escape sequences,
/// carriage-return overwrites, backspaces, and no alternate-screen drawing.
/// </summary>
internal sealed class TerminalLineFilter
{
    internal const string ErrorStart = "\x1b[?9001m";
    internal const string ErrorEnd = "\x1b[?9002m";

    internal static readonly Regex EscapeRegex = new(
        @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[PX^_][^\x1B]*\x1B\\|[ -/]+[0-~]|[0-Z\\-_a-~])",
        RegexOptions.Compiled);

    private static readonly Regex AltScreenRegex = new(@"^\x1B\[\?(?:[0-9]+;)*(?:47|1047|1049)(?:;[0-9]+)*([hl])$", RegexOptions.Compiled);

    private string _held = "";
    private bool _pendingReturn;
    private string? _expectedEcho;
    private StringBuilder? _echoBuffer;

    public bool InAlternateScreen { get; private set; }
    public bool DropAlternateScreen { get; set; }

    /// <summary>Drops the shell's own echo of a command that was already printed.</summary>
    public void ExpectEcho(string? command)
    {
        _expectedEcho = string.IsNullOrWhiteSpace(command) || command.Contains('\n') ? null : command.Trim();
        _echoBuffer = _expectedEcho == null ? null : new StringBuilder();
    }

    public void ResetLine()
    {
        _pendingReturn = false;
    }

    public static string Strip(string text) => text.Contains('\x1b') ? EscapeRegex.Replace(text, "") : text;

    /// <summary>
    /// Applies <paramref name="input"/> to <paramref name="buffer"/>.
    /// Returns the buffer index from which content changed.
    /// </summary>
    public int Apply(StringBuilder buffer, string input, bool isError, out bool? screenChange)
    {
        screenChange = null;
        int changedFrom = buffer.Length;
        string text = _held.Length > 0 ? _held + input : input;
        _held = "";
        int hold = FindIncompleteEscape(text);
        if (hold >= 0)
        {
            _held = text[hold..];
            text = text[..hold];
        }

        if (_echoBuffer != null)
        {
            _echoBuffer.Append(text);
            string collected = _echoBuffer.ToString();
            string plain = Strip(collected).Replace("\r", "");
            int newline = plain.IndexOf('\n');
            string first = (newline < 0 ? plain : plain[..newline]).TrimStart();
            if (newline < 0 && collected.Length < 4096 &&
                (_expectedEcho!.StartsWith(first, StringComparison.Ordinal) || first.TrimEnd() == _expectedEcho))
                return changedFrom;
            bool echoed = newline >= 0 && (first.TrimEnd() == _expectedEcho ||
                (DropAlternateScreen && first.TrimEnd().EndsWith(_expectedEcho!, StringComparison.Ordinal) &&
                 Regex.IsMatch(first.TrimEnd()[..^_expectedEcho!.Length], @"[$#%>❯➜λ»]\s*$")));
            _expectedEcho = null;
            _echoBuffer = null;
            text = echoed ? collected[(collected.IndexOf('\n') + 1)..] : collected;
        }

        bool errorOpen = false;
        void Emit(string s)
        {
            if (isError && !errorOpen) { buffer.Append(ErrorStart); errorOpen = true; }
            buffer.Append(s);
        }
        void ClearLine()
        {
            int start = LineStart(buffer);
            buffer.Length = start;
            changedFrom = Math.Min(changedFrom, start);
            errorOpen = false;
        }

        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\x1b')
            {
                var m = EscapeRegex.Match(text, i);
                if (!m.Success || m.Index != i) { i++; continue; }
                string seq = m.Value;
                i += seq.Length;
                if (seq.StartsWith("\x1b[?", StringComparison.Ordinal))
                {
                    var alt = AltScreenRegex.Match(seq);
                    if (alt.Success)
                    {
                        InAlternateScreen = alt.Groups[1].Value == "h";
                        screenChange = InAlternateScreen;
                        if (DropAlternateScreen) { ResetLine(); continue; }
                    }
                }
                if (InAlternateScreen && DropAlternateScreen) continue;
                // Only color and clear codes matter for scrollback.
                if (seq[1] != '[' || seq[^1] is not ('m' or 'J' or 'K' or 'G')) continue;
                if (seq is "\x1b[K" or "\x1b[0K" or "\x1b[2K")
                {
                    if (_pendingReturn || seq == "\x1b[2K") { ClearLine(); ResetLine(); }
                    continue;
                }
                if (seq is "\x1b[G" or "\x1b[1G") { _pendingReturn = true; continue; }
                if (seq[^1] is 'K' or 'G') continue;
                Emit(seq);
                continue;
            }
            i++;
            if (InAlternateScreen && DropAlternateScreen) continue;
            switch (c)
            {
                case '\r':
                    _pendingReturn = true;
                    continue;
                case '\n':
                    ResetLine();
                    Emit("\n");
                    continue;
                case '\b':
                    if (_pendingReturn) continue;
                    RemoveLastVisible(buffer, ref changedFrom);
                                continue;
            }
            if (c < ' ' && c != '\t') continue;
            if (_pendingReturn) { ClearLine(); ResetLine(); }
                int run = i - 1;
            while (i < text.Length && (text[i] >= ' ' || text[i] == '\t')) i++;
            Emit(text[run..i]);
        }
        if (errorOpen) buffer.Append(ErrorEnd);
        return changedFrom;
    }

    internal static int LineStart(StringBuilder buffer)
    {
        int at = buffer.Length - 1;
        while (at >= 0 && buffer[at] != '\n') at--;
        return at + 1;
    }

    private static void RemoveLastVisible(StringBuilder buffer, ref int changedFrom)
    {
        int start = LineStart(buffer);
        if (start == buffer.Length) return;
        string line = buffer.ToString(start, buffer.Length - start);
        int last = -1, cursor = 0;
        foreach (Match m in EscapeRegex.Matches(line))
        {
            if (m.Index > cursor) last = m.Index - 1;
            cursor = m.Index + m.Length;
        }
        if (cursor < line.Length) last = line.Length - 1;
        if (last < 0) return;
        int count = last > 0 && char.IsLowSurrogate(line[last]) && char.IsHighSurrogate(line[last - 1]) ? 2 : 1;
        int at = start + last - (count - 1);
        buffer.Remove(at, count);
        changedFrom = Math.Min(changedFrom, at);
    }

    private static int FindIncompleteEscape(string text)
    {
        int at = text.LastIndexOf('\x1b');
        if (at < 0) return -1;
        // An ESC that opens the terminator of an OSC/DCS string belongs to the earlier ESC.
        if (at == text.Length - 1 && at > 0)
        {
            int prev = text.LastIndexOf('\x1b', at - 1);
            if (prev >= 0 && prev + 1 < at && "]PX^_".Contains(text[prev + 1]) && text.IndexOf('\x07', prev) < 0)
                at = prev;
        }
        if (text.Length - at > 2048) return -1;
        if (at == text.Length - 1) return at;
        var m = EscapeRegex.Match(text, at);
        if (m.Success && m.Index == at) return -1;
        char kind = text[at + 1];
        if (kind is ']' or 'P' or 'X' or '^' or '_') return at;
        if (kind == '[')
        {
            for (int k = at + 2; k < text.Length; k++)
                if (text[k] < ' ' || text[k] > '?') return -1;
            return at;
        }
        for (int k = at + 1; k < text.Length; k++)
            if (text[k] < ' ' || text[k] > '/') return -1;
        return at;
    }
}
