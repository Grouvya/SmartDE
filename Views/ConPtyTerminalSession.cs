using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace GrouvyaDesktop.Views;

/// <summary>Small ConPTY process wrapper used for embedded full-screen programs.</summary>
internal sealed class ConPtyTerminalSession : IDisposable
{
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const nuint ProcThreadAttributePseudoConsole = 0x00020016;
    private const uint WaitTimeout = 0x00000102;
    private readonly SafeFileHandle _input;
    private readonly SafeFileHandle _output;
    private readonly SafeFileHandle _process;
    private readonly object _consoleLock = new();
    private IntPtr _pseudoConsole;
    private readonly FileStream _inputStream;
    private readonly FileStream _outputStream;
    private int _disposed;

    public bool HasExited => WaitForSingleObject(_process, 0) != WaitTimeout;
    public Stream Output => _outputStream;

    private ConPtyTerminalSession(SafeFileHandle input, SafeFileHandle output, SafeFileHandle process, IntPtr pseudoConsole)
    {
        _input = input;
        _output = output;
        _process = process;
        _pseudoConsole = pseudoConsole;
        _inputStream = new FileStream(input, FileAccess.Write, 4096, isAsync: false);
        _outputStream = new FileStream(output, FileAccess.Read, 4096, isAsync: false);
    }

    public static ConPtyTerminalSession Start(string executable, string arguments, string workingDirectory, short columns = 100, short rows = 28)
    {
        SafeFileHandle inputRead = null!, inputWrite = null!, outputRead = null!, outputWrite = null!;
        IntPtr pseudoConsole = IntPtr.Zero;
        IntPtr attributeList = IntPtr.Zero;
        bool attributesInitialized = false;
        SafeFileHandle? processHandle = null;
        try
        {
            if (!CreatePipe(out inputRead, out inputWrite, IntPtr.Zero, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!CreatePipe(out outputRead, out outputWrite, IntPtr.Zero, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());

            int hr = CreatePseudoConsole(new Coord(columns, rows), inputRead, outputWrite, 0, out pseudoConsole);
            inputRead.Dispose();
            outputWrite.Dispose();
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);

            IntPtr attributeBytes = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attributeBytes);
            if (attributeBytes == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            attributeList = Marshal.AllocHGlobal(attributeBytes);
            if (!InitializeProcThreadAttributeList(attributeList, 1, 0, ref attributeBytes)) throw new Win32Exception(Marshal.GetLastWin32Error());

            attributesInitialized = true;
            // PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE takes the HPCON itself.
            if (!UpdateProcThreadAttribute(attributeList, 0, (IntPtr)ProcThreadAttributePseudoConsole, pseudoConsole,
                    (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            // STARTF_USESTDHANDLES with empty handles keeps the child from inheriting
            // this process's own redirected input and output.
            var startup = new StartupInfoEx { StartupInfo = new StartupInfo { Cb = Marshal.SizeOf<StartupInfoEx>(), Flags = 0x100 }, AttributeList = attributeList };
            var commandLine = new StringBuilder(QuoteArg(executable) + (string.IsNullOrWhiteSpace(arguments) ? "" : " " + arguments));
            if (!CreateProcess(executable, commandLine, IntPtr.Zero, IntPtr.Zero, false, ExtendedStartupInfoPresent,
                    IntPtr.Zero, string.IsNullOrWhiteSpace(workingDirectory) ? null : workingDirectory,
                    ref startup, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            CloseHandle(info.Thread);
            processHandle = new SafeFileHandle(info.Process, ownsHandle: true);
            var result = new ConPtyTerminalSession(inputWrite, outputRead, processHandle, pseudoConsole);
            inputWrite = null!;
            outputRead = null!;
            processHandle = null;
            pseudoConsole = IntPtr.Zero;
            _ = result.CloseAfterProcessExitAsync();
            return result;
        }
        catch
        {
            inputRead?.Dispose(); inputWrite?.Dispose(); outputRead?.Dispose(); outputWrite?.Dispose(); processHandle?.Dispose();
            if (pseudoConsole != IntPtr.Zero) ClosePseudoConsole(pseudoConsole);
            throw;
        }
        finally
        {
            if (attributeList != IntPtr.Zero)
            {
                if (attributesInitialized) DeleteProcThreadAttributeList(attributeList);
                Marshal.FreeHGlobal(attributeList);
            }
        }
    }

    // ConPTY holds the output pipe open even after its client exits.
    // Close it off the dispatcher while the reader drains the final frame.
    private async Task CloseAfterProcessExitAsync()
    {
        try
        {
            while (Volatile.Read(ref _disposed) == 0)
            {
                await Task.Delay(100).ConfigureAwait(false);
                if (!HasExited) continue;
                CloseConsoleOnce();
                return;
            }
        }
        catch (ObjectDisposedException) { }
    }

    private void CloseConsoleOnce()
    {
        IntPtr handle;
        lock (_consoleLock)
        {
            handle = _pseudoConsole;
            _pseudoConsole = IntPtr.Zero;
        }
        if (handle != IntPtr.Zero) ClosePseudoConsole(handle);
    }

    public void Write(string text)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        _inputStream.Write(bytes, 0, bytes.Length);
        _inputStream.Flush();
    }

    public void Resize(short columns, short rows)
    {
        lock (_consoleLock)
        {
            if (Volatile.Read(ref _disposed) != 0 || _pseudoConsole == IntPtr.Zero) return;
            int hr = ResizePseudoConsole(_pseudoConsole, new Coord((short)Math.Clamp((int)columns, 20, 240), (short)Math.Clamp((int)rows, 8, 80)));
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _inputStream.Dispose(); } catch { }
        try { if (!HasExited) TerminateProcess(_process, 1); } catch { }
        try { _outputStream.Dispose(); } catch { }
        try { CloseConsoleOnce(); } catch { }
        try { _process.Dispose(); } catch { }
    }

    private static string QuoteArg(string value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        if (!value.Any(char.IsWhiteSpace) && !value.Contains('"')) return value;
        var result = new StringBuilder("\"");
        int slashes = 0;
        foreach (char c in value)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') result.Append('\\', slashes * 2 + 1);
            else result.Append('\\', slashes);
            result.Append(c);
            slashes = 0;
        }
        result.Append('\\', slashes * 2).Append('"');
        return result.ToString();
    }

    [StructLayout(LayoutKind.Sequential)] private readonly struct Coord(short x, short y) { public readonly short X = x; public readonly short Y = y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Cb; public string? Reserved; public string? Desktop; public string? Title;
        public int X; public int Y; public int XSize; public int YSize; public int XCountChars; public int YCountChars;
        public int FillAttribute; public int Flags; public short ShowWindow; public short Reserved2Size;
        public IntPtr Reserved2; public IntPtr StdInput; public IntPtr StdOutput; public IntPtr StdError;
    }
    [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx { public StartupInfo StartupInfo; public IntPtr AttributeList; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public IntPtr Process; public IntPtr Thread; public uint ProcessId; public uint ThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr pseudoConsole);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern int ResizePseudoConsole(IntPtr pseudoConsole, Coord size);
    [DllImport("kernel32.dll")] private static extern void ClosePseudoConsole(IntPtr pseudoConsole);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returnSize);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateProcessW")]
    private static extern bool CreateProcess(string applicationName, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string? currentDirectory, ref StartupInfoEx startupInfo, out ProcessInfo processInfo);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateProcess(SafeFileHandle process, uint exitCode);
}

/// <summary>Basic VT screen buffer for ConPTY output, including cursor motion and alternate-screen mode.</summary>
internal sealed class VirtualTerminalScreen
{
    private char[,] _cells;
    private char[,]? _primary;
    private int _columns;
    private int _rows;
    private int _x, _y, _savedX, _savedY;
    private bool _pendingWrap, _autoWrap = true;
    private int _primaryX, _primaryY, _primarySavedX, _primarySavedY;
    private int _scrollTop, _scrollBottom;
    private bool _escape, _csi, _osc, _oscEscape, _dcs, _dcsEscape, _charsetSelect, _privateMode, _bracketedPaste;
    private bool _decGraphics, _mouseTracking, _sgrMouse, _applicationCursorKeys;
    private bool _g0Graphics, _g1Graphics, _shiftOut;
    private char _charsetTarget, _csiPrefix, _lastPrinted;
    private readonly Queue<string> _scrollback = new();
    private readonly StringBuilder _control = new();
    private readonly object _sync = new();

    public bool MouseTracking { get { lock (_sync) return _mouseTracking; } }
    public bool SgrMouse { get { lock (_sync) return _sgrMouse; } }
    public bool BracketedPaste { get { lock (_sync) return _bracketedPaste; } }
    public bool ApplicationCursorKeys { get { lock (_sync) return _applicationCursorKeys; } }
    public bool InAlternateScreen { get { lock (_sync) return _primary != null; } }
    public int Columns { get { lock (_sync) return _columns; } }
    public int Rows { get { lock (_sync) return _rows; } }
    public int CursorColumn { get { lock (_sync) return _x; } }
    public int CursorRow { get { lock (_sync) return _y; } }

    public VirtualTerminalScreen(int columns = 100, int rows = 28)
    {
        _columns = Math.Clamp(columns, 20, 240);
        _rows = Math.Clamp(rows, 8, 80);
        _scrollTop = 0;
        _scrollBottom = _rows - 1;
        _cells = NewBuffer();
    }

    private char[,] NewBuffer()
    {
        var buffer = new char[_rows, _columns];
        for (int y = 0; y < _rows; y++) for (int x = 0; x < _columns; x++) buffer[y, x] = ' ';
        return buffer;
    }

    private static char MapDecGraphics(char c) => c switch
    {
        '`' => '◆', 'a' => '▒', 'f' => '°', 'g' => '±', 'j' => '┘', 'k' => '┐',
        'l' => '┌', 'm' => '└', 'n' => '┼', 'o' => '⎺', 'p' => '⎻', 'q' => '─',
        'r' => '⎼', 's' => '⎽', 't' => '├', 'u' => '┤', 'v' => '┴', 'w' => '┬',
        'x' => '│', 'y' => '≤', 'z' => '≥', '{' => 'π', '|' => '≠', '}' => '£',
        '~' => '·', _ => c
    };

    public void Feed(string input)
    {
        lock (_sync)
        {
            foreach (char c in input)
            {
                if (_osc)
                {
                    if (c == '\x07' || (_oscEscape && c == '\\')) { _osc = false; _oscEscape = false; }
                    else _oscEscape = c == '\x1b';
                    continue;
                }
                if (_dcs)
                {
                    if (_dcsEscape && c == '\\') { _dcs = false; _dcsEscape = false; }
                    else _dcsEscape = c == '\x1b';
                    continue;
                }
                if (_charsetSelect)
                {
                    _charsetSelect = false;
                    if (_charsetTarget == '(') _g0Graphics = c == '0';
                    else if (_charsetTarget == ')') _g1Graphics = c == '0';
                    else if (_charsetTarget == '#' && c == '8')
                    {
                        for (int y = 0; y < _rows; y++) for (int x = 0; x < _columns; x++) _cells[y, x] = 'E';
                        _scrollTop = 0; _scrollBottom = _rows - 1; _x = _y = 0; _pendingWrap = false;
                    }
                    _decGraphics = _shiftOut ? _g1Graphics : _g0Graphics;
                    continue;
                }
                if (_escape)
                {
                    if (!_csi && c == '[') { _csi = true; _privateMode = false; _csiPrefix = '\0'; _control.Clear(); continue; }
                    if (!_csi && c == ']') { _escape = false; _osc = true; _oscEscape = false; continue; }
                    if (!_csi && c is 'P' or 'X' or '^' or '_') { _escape = false; _dcs = true; _dcsEscape = false; continue; }
                    if (!_csi && c is >= ' ' and <= '/') { _escape = false; _charsetSelect = true; _charsetTarget = c; continue; }
                    if (!_csi)
                    {
                        _escape = false;
                        if (c is '8' or 'D' or 'M' or 'E') _pendingWrap = false;
                        if (c == '7') { _savedX = _x; _savedY = _y; }
                        else if (c == '8') { _x = _savedX; _y = _savedY; }
                        else if (c == 'D') Index();
                        else if (c == 'M') ReverseIndex();
                        else if (c == 'E') { _x = 0; Index(); }
                        else if (c == 'c') Reset();
                        // '=', '>' (keypad modes) and unknown single-char ESC sequences are consumed.
                        continue;
                    }
                    if (_control.Length == 0 && _csiPrefix == '\0' && c is '?' or '>' or '=' or '<') { _privateMode = c == '?'; _csiPrefix = c; continue; }
                    if (c is >= '@' and <= '~') { ApplyCsi(c); _escape = false; _csi = false; _control.Clear(); }
                    else if (_control.Length < 80) _control.Append(c);
                    continue;
                }
                if (c == '\x1b') { _escape = true; continue; }
                if (c is '\x0e' or '\x0f') { _shiftOut = c == '\x0e'; _decGraphics = _shiftOut ? _g1Graphics : _g0Graphics; continue; }
                if (c is '\r' or '\n' or '\b' or '\t') _pendingWrap = false;
                if (c == '\r') { _x = 0; continue; }
                if (c == '\n') { Index(); continue; }
                if (c == '\b') { _x = Math.Max(0, _x - 1); continue; }
                if (c == '\t') { _x = Math.Min(_columns - 1, (_x / 8 + 1) * 8); continue; }
                if (c < ' ' || c == '\x7f') continue;
                Print(_decGraphics ? MapDecGraphics(c) : c);
            }
        }
    }

    private void Print(char c)
    {
        // The last cell belongs to this row until another printable
        // character arrives. Drawing a bottom border must not scroll.
        if (_pendingWrap) { _pendingWrap = false; _x = 0; Index(); }
        _cells[_y, _x] = _lastPrinted = c;
        if (_x < _columns - 1) _x++;
        else _pendingWrap = _autoWrap;
    }

    /// <summary>Text that scrolled off the primary screen followed by what is still visible.</summary>
    public string RenderWithScrollback()
    {
        lock (_sync)
        {
            var output = new StringBuilder();
            foreach (string line in _scrollback) output.Append(line).Append('\n');
            var cells = _primary ?? _cells;
            for (int y = 0; y < _rows; y++) output.Append(RowText(cells, y)).Append('\n');
            return output.ToString().Trim('\n');
        }
    }

    private string RowText(char[,] cells, int y)
    {
        int last = _columns - 1;
        while (last >= 0 && cells[y, last] == ' ') last--;
        var row = new char[last + 1];
        for (int x = 0; x <= last; x++) row[x] = cells[y, x];
        return new string(row);
    }

    public void Resize(int columns, int rows)
    {
        lock (_sync)
        {
            columns = Math.Clamp(columns, 20, 240);
            rows = Math.Clamp(rows, 8, 80);
            if (columns == _columns && rows == _rows) return;
            _pendingWrap = false;
            char[,] ResizeBuffer(char[,] source)
            {
                var resized = new char[rows, columns];
                for (int y = 0; y < rows; y++)
                    for (int x = 0; x < columns; x++)
                        resized[y, x] = y < _rows && x < _columns ? source[y, x] : ' ';
                return resized;
            }
            _cells = ResizeBuffer(_cells);
            if (_primary != null) _primary = ResizeBuffer(_primary);
            _savedX = Math.Min(_savedX, columns - 1);
            _savedY = Math.Min(_savedY, rows - 1);
            _primaryX = Math.Min(_primaryX, columns - 1);
            _primaryY = Math.Min(_primaryY, rows - 1);
            _primarySavedX = Math.Min(_primarySavedX, columns - 1);
            _primarySavedY = Math.Min(_primarySavedY, rows - 1);
            _columns = columns;
            _rows = rows;
            _scrollTop = 0;
            _scrollBottom = _rows - 1;
            _x = Math.Min(_x, columns - 1);
            _y = Math.Min(_y, rows - 1);
        }
    }

    public string Render() => Render(showCursor: false);

    public string Render(bool showCursor)
    {
        lock (_sync)
        {
            var output = new StringBuilder((_columns + 1) * _rows);
            for (int y = 0; y < _rows; y++)
            {
                int last = _columns - 1;
                while (last >= 0 && _cells[y, last] == ' ') last--;
                if (showCursor && y == _y && _x > last)
                    last = _x;
                for (int x = 0; x <= last; x++)
                {
                    if (showCursor && y == _y && x == _x)
                        output.Append('█');
                    else
                        output.Append(_cells[y, x]);
                }
                if (y < _rows - 1) output.Append('\n');
            }
            return output.ToString();
        }
    }

    public int GetCursorCharOffset(bool showCursor = true)
    {
        lock (_sync)
        {
            int offset = 0;
            for (int y = 0; y < _y && y < _rows; y++)
            {
                int last = _columns - 1;
                while (last >= 0 && _cells[y, last] == ' ') last--;
                offset += (last + 1) + 1;
            }
            return offset + Math.Clamp(_x, 0, _columns - 1);
        }
    }

    private void ApplyCsi(char final)
    {
        string raw = _control.ToString();
        // Keyboard-protocol and device queries (CSI > u, CSI ? u, CSI $ p ...) reuse
        // ordinary final bytes and must not move the cursor.
        if (_csiPrefix is '>' or '<' or '=') return;
        if (raw.Any(ch => ch is >= ' ' and <= '/')) return;
        if (_privateMode && final is not ('h' or 'l' or 'J' or 'K')) return;
        if (final is not ('m' or 'h' or 'l' or 's' or 'b' or 'c' or 'n' or 't')) _pendingWrap = false;
        int[] p = raw.Split(';').Select(s => int.TryParse(s, out int value) ? value : 0).ToArray();
        // Movement and edit counts beyond the screen cannot change the result.
        int n = Math.Clamp(p[0], 1, final is 'L' or 'M' or 'S' or 'T' ? _rows : Math.Max(_columns, _rows));
        switch (final)
        {
            case 'A': _y = Math.Max(0, _y - n); break;
            case 'B': case 'e': _y = Math.Min(_rows - 1, _y + n); break;
            case 'C': case 'a': _x = Math.Min(_columns - 1, _x + n); break;
            case 'b':
                if (_lastPrinted != '\0')
                    for (int i = 0; i < Math.Min(Math.Max(1, p[0]), _columns * _rows); i++) Print(_lastPrinted);
                break;
            case 'I': for (int i = 0; i < n; i++) _x = Math.Min(_columns - 1, (_x / 8 + 1) * 8); break;
            case 'Z': for (int i = 0; i < n; i++) _x = Math.Max(0, (_x - 1) / 8 * 8); break;
            case 'D': _x = Math.Max(0, _x - n); break;
            case 'E': _y = Math.Min(_rows - 1, _y + n); _x = 0; break;
            case 'F': _y = Math.Max(0, _y - n); _x = 0; break;
            case 'G': case '`': _x = Math.Clamp(n - 1, 0, _columns - 1); break;
            case 'd': _y = Math.Clamp(n - 1, 0, _rows - 1); break;
            case 'H': case 'f': _y = Math.Clamp((p.Length > 0 ? Math.Max(1, p[0]) : 1) - 1, 0, _rows - 1); _x = Math.Clamp((p.Length > 1 ? Math.Max(1, p[1]) : 1) - 1, 0, _columns - 1); break;
            case 'J': EraseDisplay(p.Length > 0 ? p[0] : 0); break;
            case 'K': EraseLine(p.Length > 0 ? p[0] : 0); break;
            case 'L': InsertLines(n); break;
            case 'M': DeleteLines(n); break;
            case 'r':
                int top = p.Length > 0 && p[0] > 0 ? p[0] - 1 : 0;
                int bot = p.Length > 1 && p[1] > 0 ? p[1] - 1 : _rows - 1;
                if (top < bot && bot < _rows) { _scrollTop = top; _scrollBottom = bot; }
                else { _scrollTop = 0; _scrollBottom = _rows - 1; }
                _x = 0; _y = 0;
                break;
            case 's': _savedX = _x; _savedY = _y; break;
            case 'u': _x = _savedX; _y = _savedY; break;
            case 'S': for (int i = 0; i < n; i++) ScrollUp(); break;
            case 'T': for (int i = 0; i < n; i++) ScrollDown(); break;
            case '@': InsertChars(n); break;
            case 'P': DeleteChars(n); break;
            case 'X': for (int i = 0; i < n && _x + i < _columns; i++) _cells[_y, _x + i] = ' '; break;
            case 'h': case 'l': if (_privateMode) ApplyPrivateMode(final == 'h', p); break;
        }
    }

    private void ApplyPrivateMode(bool enabled, IEnumerable<int> modes)
    {
        foreach (int mode in modes)
        {
            if (mode == 1) _applicationCursorKeys = enabled;
            else if (mode == 7) { _autoWrap = enabled; _pendingWrap = false; }
            else if (mode is 47 or 1047 or 1049)
            {
                if (enabled == (_primary != null)) continue;
                _pendingWrap = false;
                if (enabled)
                {
                    _primary = _cells;
                    (_primaryX, _primaryY, _primarySavedX, _primarySavedY) = (_x, _y, _savedX, _savedY);
                    _cells = NewBuffer();
                    _x = _y = _savedX = _savedY = 0;
                }
                else
                {
                    _cells = _primary!;
                    _primary = null;
                    (_x, _y, _savedX, _savedY) = (_primaryX, _primaryY, _primarySavedX, _primarySavedY);
                }
                _scrollTop = 0;
                _scrollBottom = _rows - 1;
            }
            else if (mode is 1000 or 1002 or 1003) _mouseTracking = enabled;
            else if (mode == 1006) _sgrMouse = enabled;
            else if (mode == 2004) _bracketedPaste = enabled;
        }
    }

    private void EraseDisplay(int mode)
    {
        if (mode == 2) { _cells = NewBuffer(); return; }
        if (mode == 0)
        {
            EraseLine(0);
            for (int y = _y + 1; y < _rows; y++) for (int x = 0; x < _columns; x++) _cells[y, x] = ' ';
        }
        else if (mode == 1)
        {
            for (int y = 0; y < _y; y++) for (int x = 0; x < _columns; x++) _cells[y, x] = ' ';
            EraseLine(1);
        }
    }

    private void EraseLine(int mode)
    {
        int start = mode is 1 or 2 ? 0 : _x;
        int end = mode == 1 ? Math.Min(_columns, _x + 1) : _columns;
        for (int x = start; x < end; x++) _cells[_y, x] = ' ';
    }

    private void InsertChars(int count)
    {
        for (int x = _columns - 1; x >= _x + count; x--) _cells[_y, x] = _cells[_y, x - count];
        for (int x = _x; x < Math.Min(_columns, _x + count); x++) _cells[_y, x] = ' ';
    }

    private void DeleteChars(int count)
    {
        for (int x = _x; x < _columns - count; x++) _cells[_y, x] = _cells[_y, x + count];
        for (int x = Math.Max(_x, _columns - count); x < _columns; x++) _cells[_y, x] = ' ';
    }

    private void InsertLines(int count)
    {
        if (_y < _scrollTop || _y > _scrollBottom) return;
        for (int i = 0; i < count; i++)
        {
            for (int y = _scrollBottom; y > _y; y--)
                for (int x = 0; x < _columns; x++) _cells[y, x] = _cells[y - 1, x];
            for (int x = 0; x < _columns; x++) _cells[_y, x] = ' ';
        }
    }

    private void DeleteLines(int count)
    {
        if (_y < _scrollTop || _y > _scrollBottom) return;
        for (int i = 0; i < count; i++)
        {
            for (int y = _y; y < _scrollBottom; y++)
                for (int x = 0; x < _columns; x++) _cells[y, x] = _cells[y + 1, x];
            for (int x = 0; x < _columns; x++) _cells[_scrollBottom, x] = ' ';
        }
    }

    private void Index()
    {
        if (_y == _scrollBottom) ScrollUp();
        else if (_y < _rows - 1) _y++;
    }
    private void ReverseIndex()
    {
        if (_y == _scrollTop) ScrollDown();
        else if (_y > 0) _y--;
    }
    private void ScrollUp()
    {
        if (_primary == null && _scrollTop == 0)
        {
            _scrollback.Enqueue(RowText(_cells, 0));
            if (_scrollback.Count > 1000) _scrollback.Dequeue();
        }
        for (int y = _scrollTop; y < _scrollBottom; y++) for (int x = 0; x < _columns; x++) _cells[y, x] = _cells[y + 1, x];
        for (int x = 0; x < _columns; x++) _cells[_scrollBottom, x] = ' ';
    }
    private void ScrollDown()
    {
        for (int y = _scrollBottom; y > _scrollTop; y--) for (int x = 0; x < _columns; x++) _cells[y, x] = _cells[y - 1, x];
        for (int x = 0; x < _columns; x++) _cells[_scrollTop, x] = ' ';
    }
    private void Reset()
    {
        _autoWrap = true;
        _pendingWrap = false;
        _cells = NewBuffer(); _primary = null; _x = _y = _savedX = _savedY = 0;
        _scrollTop = 0; _scrollBottom = _rows - 1;
        _decGraphics = _mouseTracking = _sgrMouse = _bracketedPaste = _applicationCursorKeys = false;
        _g0Graphics = _g1Graphics = _shiftOut = false;
        _lastPrinted = '\0';
    }
}
