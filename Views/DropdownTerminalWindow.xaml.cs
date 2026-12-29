using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class DropdownTerminalWindow : Window
    {
        private enum ShellKind { PowerShell, Cmd, Wsl }

        private sealed class ShellSession : IDisposable
        {
            public Process? Process { get; set; }
            public StringBuilder Buffer { get; } = new();

            public void Dispose()
            {
                try
                {
                    if (Process != null && !Process.HasExited)
                        Process.Kill(entireProcessTree: true);
                    Process?.Dispose();
                }
                catch { }
                Process = null;
            }
        }

        private ShellKind _currentShell = ShellKind.PowerShell;
        private string _selectedWslDistro = "";
        private int _activeTabId = 1;
        private int _nextTabId = 2;
        private readonly List<int> _tabIds = new() { 1 };
        private readonly Dictionary<int, string> _tabNames = new();
        private DateTime _lastDeactivatedUtc = DateTime.MinValue;
        private readonly Dictionary<string, ShellSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _history = new();
        private int _historyIndex = -1;
        private bool _updatingDistros = false;
        private bool _initializingStyle = true;
        private bool _suppressDeactivateHide;
        private Paragraph _activeParagraph;
        private Brush _cachedTextBrush = Brushes.White;
        private Brush _cachedPromptBrush = Brushes.DeepSkyBlue;
        private Brush _cachedErrorBrush = Brushes.IndianRed;
        private Window? _transRightsEasterEggWindow;

        public DropdownTerminalWindow()
        {
            InitializeComponent();
            // Run even if TextBox's class handler marks the key handled. Plain
            // Enter is a command submit here; Shift+Enter is inserted below.
            TxtCommand.AddHandler(Keyboard.PreviewKeyDownEvent,
                new KeyEventHandler(TxtCommand_PreviewKeyDown), handledEventsToo: true);
            ContentAwareWindowHelper.Attach(this, preferredWidth: 1100, preferredHeight: 620);
            _activeParagraph = new Paragraph();
            TxtOutput.Document.Blocks.Clear();
            TxtOutput.Document.Blocks.Add(_activeParagraph);

            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            Deactivated += (_, _) => { if (_suppressDeactivateHide) return; _lastDeactivatedUtc = DateTime.UtcNow; Hide(); };
            Application.Current.Exit += (_, _) => DisposeAllSessions();

            InitStylePickers();
            LoadTerminalHistory();
            ApplyTheme();
            UpdateAdminBanner();
            Action themeHandler = () => Dispatcher.BeginInvoke(() => { ApplyTheme(); UpdateAdminBanner(); });
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) => ThemeEngine.ThemeChanged -= themeHandler;
            _ = LoadWslDistrosAsync();
        }

        private void InitStylePickers()
        {
            _initializingStyle = true;
            string[] fonts = { "Cascadia Code", "Consolas", "Courier New", "Lucida Console", "Segoe UI Variable Text" };
            foreach (var f in fonts) CmbFontFamily.Items.Add(f);
            CmbFontFamily.SelectedItem = fonts.FirstOrDefault(f =>
                f.Equals(ConfigService.Current.TerminalFontFamily, StringComparison.OrdinalIgnoreCase)) ?? "Cascadia Code";

            double[] sizes = { 10, 11, 12, 12.5, 13, 14, 16, 18 };
            foreach (var s in sizes) CmbFontSize.Items.Add(s);
            CmbFontSize.SelectedItem = sizes.Contains(ConfigService.Current.TerminalFontSize)
                ? ConfigService.Current.TerminalFontSize
                : 12.5;

            // 19.9.0: scheme picker + opacity slider.
            CmbTermScheme.Items.Clear();
            foreach (var s in TerminalColorSchemes.All) CmbTermScheme.Items.Add(s.Name);
            CmbTermScheme.SelectedItem = TerminalColorSchemes.Current.Name;
            SldTermOpacity.Value = Math.Clamp(ConfigService.Current.TerminalOpacityPercent, 55, 100);

            string[] wslShells = { "Auto", "bash", "zsh", "fish", "tmux" };
            CmbWslShellProfile.Items.Clear();
            foreach (var ws in wslShells) CmbWslShellProfile.Items.Add(ws);
            CmbWslShellProfile.SelectedItem = wslShells.FirstOrDefault(s =>
                s.Equals(ConfigService.Current.WslTerminalShell, StringComparison.OrdinalIgnoreCase)) ?? "Auto";

            _initializingStyle = false;
        }

        private void CmbTermScheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializingStyle || CmbTermScheme.SelectedItem is not string name) return;
            var scheme = TerminalColorSchemes.Get(name);
            ConfigService.Current.TerminalSchemeName = scheme.Name;
            // A scheme carries its own text/prompt/error colours; the
            // per-colour pickers remain as fine-tuning on top.
            ConfigService.Current.TerminalTextColor = scheme.Text;
            ConfigService.Current.TerminalPromptColor = scheme.Prompt;
            ConfigService.Current.TerminalErrorColor = scheme.Error;
            ConfigService.Save();
            ApplyTheme();
        }

        private int _lastSavedTermOpacity = -1;

        private void SldTermOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_initializingStyle) return;
            int pct = (int)Math.Round(e.NewValue);
            ConfigService.Current.TerminalOpacityPercent = Math.Clamp(pct, 55, 100);
            ApplyTerminalBackgrounds();
            if (pct != _lastSavedTermOpacity)
            {
                _lastSavedTermOpacity = pct;
                ConfigService.Save();
            }
        }

        /// <summary>
        /// 19.9.0: the terminal's backgrounds — the active scheme's
        /// background colour on the console/input surfaces, at the
        /// configured opacity; the root panel brush gets the same opacity
        /// factor (a clone — the shared theme brush is never mutated).
        /// Note on "blur": true backdrop blur isn't available to
        /// per-pixel-alpha windows (see CHANGES §9.7), so translucency +
        /// the theme's readability scrim is the honest equivalent.
        /// </summary>
        private void ApplyTerminalBackgrounds()
        {
            try
            {
                var scheme = TerminalColorSchemes.Current;
                double factor = Math.Clamp(ConfigService.Current.TerminalOpacityPercent, 55, 100) / 100.0;
                var consoleBg = ThemeEngine.BrushFromHex(scheme.Background, factor);
                ConsoleBorder.Background = consoleBg;
                InputBorder.Background = consoleBg;
                SplitConsoleBorder.Background = consoleBg;

                var root = ThemeEngine.BlendedBgBrush;
                if (factor < 0.999)
                {
                    var clone = root.Clone();
                    clone.Opacity = factor;
                    RootBorder.Background = clone;
                }
                else
                {
                    RootBorder.Background = root;
                }
            }
            catch { }
        }

        private static bool IsRunningAsAdministrator()
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(id);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private void UpdateAdminBanner()
        {
            bool isAdmin = IsRunningAsAdministrator();
            AdminWarningBanner.Background = ThemeEngine.BrushFromHex(ThemeEngine.GetPalette().Warning, 0.16);
            AdminWarningBanner.BorderBrush = ThemeEngine.WarningBrush;
            TxtAdminWarning.Foreground = ThemeEngine.TextBrush;

            if (isAdmin)
            {
                TxtAdminWarning.Text = "WARNING: Terminal is running as Administrator (Elevated). Commands have full system privileges.";
                BtnElevateNow.Visibility = Visibility.Collapsed;
            }
            else
            {
                TxtAdminWarning.Text = "WARNING: Terminal defaults to Administrator mode for external windows. Elevate session for inline Admin.";
                BtnElevateNow.Visibility = Visibility.Visible;
                BtnElevateNow.Background = ThemeEngine.WarningBrush;
                BtnElevateNow.Foreground = TerminalColorSchemes.GetRelativeLuminance(ThemeEngine.WarningBrush.Color) > 0.179
                    ? Brushes.Black
                    : Brushes.White;
                BtnElevateNow.BorderBrush = ThemeEngine.WarningBrush;
            }
        }

        private void DisposeAllSessions()
        {
            foreach (var s in _sessions.Values) s.Dispose();
            _sessions.Clear();
            if (_splitProc != null)
            {
                try { if (!_splitProc.HasExited) _splitProc.Kill(entireProcessTree: true); } catch { }
                try { _splitProc.Dispose(); } catch { }
                _splitProc = null;
            }
        }

        private string GetActiveSessionKey()
        {
            string shellKey = _currentShell switch
            {
                ShellKind.PowerShell => "PowerShell",
                ShellKind.Cmd => "CMD",
                ShellKind.Wsl => string.IsNullOrEmpty(_selectedWslDistro) ? "WSL:Default" : $"WSL:{_selectedWslDistro}",
                _ => "PowerShell"
            };
            return $"{shellKey}#{_activeTabId}";
        }

        private void LoadWslDistros() => _ = LoadWslDistrosAsync();

        private async Task LoadWslDistrosAsync()
        {
            _updatingDistros = true;
            try
            {
                var (svc, distros) = await Task.Run(() => (WslService.GetServiceStatus(), WslService.GetDistros()));
                var (exists, running, svcName, statusText) = svc;
                TxtWslServiceLabel.Text = exists ? $"{svcName}: {statusText}" : "WSL: Not Found";
                BtnWslService.Foreground = running ? ThemeEngine.SuccessBrush : ThemeEngine.WarningBrush;

                CmbWslDistro.Items.Clear();
                if (distros.Count == 0)
                {
                    CmbWslDistro.Items.Add("(No WSL distros)");
                    CmbWslDistro.SelectedIndex = 0;
                    _selectedWslDistro = "";
                }
                else
                {
                    foreach (var d in distros) CmbWslDistro.Items.Add(d.Name);
                    int idx = string.IsNullOrEmpty(_selectedWslDistro)
                        ? Math.Max(0, distros.FindIndex(d => d.IsDefault))
                        : Math.Max(0, distros.FindIndex(d => d.Name.Equals(_selectedWslDistro, StringComparison.OrdinalIgnoreCase)));
                    CmbWslDistro.SelectedIndex = idx;
                    _selectedWslDistro = distros[idx].Name;
                }
            }
            finally
            {
                _updatingDistros = false;
            }
        }

        private void SwitchToActiveSession()
        {
            UpdateShellButtons();
            string key = GetActiveSessionKey();
            if (!_sessions.TryGetValue(key, out var session) || session.Process == null || session.Process.HasExited)
            {
                session?.Dispose();
                session = StartSession(key);
                _sessions[key] = session;
            }

            RenderFullBuffer(session.Buffer.ToString());
            int tailLen = Math.Min(160, session.Buffer.Length);
            string tail = tailLen > 0 ? TokenRegex.Replace(session.Buffer.ToString(session.Buffer.Length - tailLen, tailLen), "") : "";
            SetPasswordInputMode(PasswordPromptRegex.IsMatch(tail));
        }

        private ShellSession StartSession(string key)
        {
            var session = new ShellSession();
            if (_currentShell == ShellKind.Wsl)
            {
                _ = System.Threading.Tasks.Task.Run(() => WslService.EnsureServiceRunning());
            }
            var (exe, args) = GetInteractiveShellArgs();

            AppendToSession(key, session, $"--- Connected to {key} ({exe}) ---");

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = _currentShell == ShellKind.Wsl ? Encoding.UTF8 : null,
                    StandardErrorEncoding = _currentShell == ShellKind.Wsl ? Encoding.UTF8 : null,
                    StandardInputEncoding = _currentShell == ShellKind.Wsl ? new UTF8Encoding(false) : null
                };

                if (_currentShell == ShellKind.Wsl)
                {
                    psi.Environment["TERM"] = "xterm-256color";
                    psi.Environment["COLORTERM"] = "truecolor";
                    if (!string.IsNullOrWhiteSpace(_selectedWslDistro))
                    {
                        psi.ArgumentList.Add("-d");
                        psi.ArgumentList.Add(_selectedWslDistro);
                    }
                    psi.ArgumentList.Add("--");
                    psi.ArgumentList.Add("/bin/sh");
                    psi.ArgumentList.Add("-c");
                    string preset = (ConfigService.Current.WslTerminalShell ?? "Auto").ToLowerInvariant();
                    string wslLaunchCmd = preset switch
                    {
                        "tmux" => "if command -v python3 >/dev/null 2>&1; then exec python3 -c 'import shutil,pty; pty.spawn([\"tmux\",\"new\",\"-A\",\"-s\",\"smartde\"])' ; else exec tmux new -A -s smartde; fi",
                        "bash" or "zsh" or "fish" => $"if command -v python3 >/dev/null 2>&1; then exec python3 -c 'import shutil,pty; pty.spawn(shutil.which(\"{preset}\") or \"/bin/bash\")'; else exec {preset}; fi",
                        _ => "if command -v python3 >/dev/null 2>&1; then exec python3 -c 'import shutil,pty; pty.spawn(shutil.which(\"fish\") or shutil.which(\"bash\") or \"/bin/sh\")'; elif command -v script >/dev/null 2>&1; then exec script -qefc /bin/bash /dev/null; else exec /bin/bash -i; fi"
                    };
                    psi.ArgumentList.Add(wslLaunchCmd);
                }
                else
                {
                    psi.Arguments = args;
                }

                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                proc.Exited += (_, _) =>
                {
                    if (!App.IsShuttingDown)
                        Dispatcher.BeginInvoke(() =>
                        {
                            AppendChunkToSession(key, session, $"\n--- {key} session exited ---\n");
                            TxtSessionBannerTitle.Text = "The shell session ended.";
                            TxtSessionBannerTitle.Foreground = ThemeEngine.DangerBrush;
                            TxtTermBannerRestart.Text = "Restart";
                            BtnBannerRestart.IsEnabled = true;
                            SessionExitedBanner.Visibility = Visibility.Visible;
                        });
                };

                proc.Start();
                session.Process = proc;
                Dispatcher.BeginInvoke(() => SessionExitedBanner.Visibility = Visibility.Collapsed);

                var encoding = _currentShell == ShellKind.Wsl ? Encoding.UTF8 : GetWindowsConsoleEncoding();
                _ = Task.Run(() => ReadStreamLoopAsync(key, session, proc.StandardOutput.BaseStream, encoding, isErr: false));
                _ = Task.Run(() => ReadStreamLoopAsync(key, session, proc.StandardError.BaseStream, encoding, isErr: true));
            }
            catch (Exception ex)
            {
                AppendChunkToSession(key, session, $"Failed to start {key}: {ex.Message}\n");
            }

            return session;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern uint GetOEMCP();

        private static Encoding GetWindowsConsoleEncoding()
        {
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                int cp = (int)GetOEMCP();
                if (cp > 0) return Encoding.GetEncoding(cp);
            }
            catch { }
            return Encoding.Default;
        }

        private static readonly Regex TokenRegex = new(@"\x1B(\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])", RegexOptions.Compiled);
        private static readonly Regex PasswordPromptRegex = new(@"(?:password|passphrase|enter\s+pin|\[sudo\][^\n]*):\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private void SetPasswordInputMode(bool passwordMode)
        {
            if (passwordMode)
            {
                if (TxtPassword.Visibility != Visibility.Visible)
                {
                    TxtCommand.Visibility = Visibility.Collapsed;
                    TxtPassword.Visibility = Visibility.Visible;
                    TxtPassword.Password = "";
                    InputBorder.BorderBrush = ThemeEngine.AccentBrush;
                    TxtPrompt.Text = "[sudo] password:";
                    TxtPassword.Focus();
                }
            }
            else
            {
                if (TxtPassword.Visibility == Visibility.Visible)
                {
                    TxtPassword.Password = "";
                    TxtPassword.Visibility = Visibility.Collapsed;
                    TxtCommand.Visibility = Visibility.Visible;
                    InputBorder.BorderBrush = ThemeEngine.BorderBrush;
                    TxtPrompt.Text = _currentShell switch
                    {
                        ShellKind.PowerShell => "PS >",
                        ShellKind.Cmd => "CMD >",
                        ShellKind.Wsl => string.IsNullOrEmpty(_selectedWslDistro) ? "WSL $" : $"{_selectedWslDistro} $",
                        _ => ">"
                    };
                    TxtCommand.Focus();
                }
            }
        }

        private async Task ReadStreamLoopAsync(string key, ShellSession session, Stream stream, Encoding encoding, bool isErr)
        {
            byte[] buf = new byte[4096];
            var decoder = encoding.GetDecoder();
            char[] charBuf = new char[4096];
            try
            {
                while (!App.IsShuttingDown)
                {
                    int read = await stream.ReadAsync(buf, 0, buf.Length);
                    if (read <= 0) break;

                    int chars = decoder.GetChars(buf, 0, read, charBuf, 0, flush: false);
                    if (chars > 0)
                    {
                        string text = new string(charBuf, 0, chars).Replace("\r\n", "\n").Replace("\r", "");
                        if (!string.IsNullOrEmpty(text))
                        {
                            _ = Dispatcher.BeginInvoke(() => AppendChunkToSession(key, session, text, isErr));
                        }
                    }
                }
            }
            catch { }
        }

        private void AppendToSession(string key, ShellSession session, string line)
            => AppendChunkToSession(key, session, line + "\n");

        private void AppendChunkToSession(string key, ShellSession session, string chunk, bool isErr = false)
        {
            session.Buffer.Append(chunk);
            if (session.Buffer.Length > 80000)
                session.Buffer.Remove(0, session.Buffer.Length - 60000);

            if (GetActiveSessionKey().Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                AppendAnsiColoredText(chunk, isErr);
                OutputScroll.ScrollToEnd();

                int tailLen = Math.Min(160, session.Buffer.Length);
                string tail = TokenRegex.Replace(session.Buffer.ToString(session.Buffer.Length - tailLen, tailLen), "");
                SetPasswordInputMode(PasswordPromptRegex.IsMatch(tail));
            }
        }

        private void RenderFullBuffer(string fullText)
        {
            _activeParagraph = new Paragraph();
            TxtOutput.Document.Blocks.Clear();
            TxtOutput.Document.Blocks.Add(_activeParagraph);
            AppendAnsiColoredText(fullText, isErr: false);
            OutputScroll.ScrollToEnd();
        }

        private void AppendAnsiColoredText(string text, bool isErr)
        {
            Brush defaultBrush = isErr ? _cachedErrorBrush : _cachedTextBrush;
            Brush currentBrush = defaultBrush;
            FontWeight currentWeight = FontWeights.Normal;

            int lastIdx = 0;
            foreach (Match m in TokenRegex.Matches(text))
            {
                if (m.Index > lastIdx)
                {
                    AddStyledSegment(text.Substring(lastIdx, m.Index - lastIdx), currentBrush, currentWeight, isErr);
                }

                string seq = m.Value;
                if (seq == "\x1B[2J" || seq == "\x1B[3J")
                {
                    _activeParagraph.Inlines.Clear();
                }
                else if (seq.StartsWith("\x1B[") && seq.EndsWith("m"))
                {
                    string codes = seq.Substring(2, seq.Length - 3);
                    ApplySgrCodes(codes, defaultBrush, ref currentBrush, ref currentWeight);
                }
                lastIdx = m.Index + m.Length;
            }

            if (lastIdx < text.Length)
            {
                AddStyledSegment(text.Substring(lastIdx), currentBrush, currentWeight, isErr);
            }

            while (_activeParagraph.Inlines.Count > 1200 && _activeParagraph.Inlines.FirstInline != null)
            {
                _activeParagraph.Inlines.Remove(_activeParagraph.Inlines.FirstInline);
            }
        }

        private void AddStyledSegment(string segment, Brush brush, FontWeight weight, bool isErr)
        {
            if (string.IsNullOrEmpty(segment)) return;

            // Semantic coloring when using default brush
            if (!isErr && ReferenceEquals(brush, _cachedTextBrush))
            {
                string trimmed = segment.TrimStart();
                if (trimmed.StartsWith("PS ") || trimmed.StartsWith("CMD >") || trimmed.Contains(" $ "))
                    brush = _cachedPromptBrush;
                else if (trimmed.StartsWith("--- "))
                    brush = ThemeEngine.SuccessBrush;
                else if (trimmed.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                         trimmed.Contains("exception", StringComparison.OrdinalIgnoreCase) ||
                         trimmed.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                         trimmed.Contains("failed", StringComparison.OrdinalIgnoreCase))
                    brush = _cachedErrorBrush;
            }

            AppColorEmojiService.AppendColoredInlines(_activeParagraph.Inlines, segment, TxtOutput.FontSize, brush, weight);
        }

        private static void ApplySgrCodes(string codes, Brush defaultBrush, ref Brush brush, ref FontWeight weight)
        {
            if (string.IsNullOrEmpty(codes))
            {
                brush = defaultBrush;
                weight = FontWeights.Normal;
                return;
            }

            var scheme = TerminalColorSchemes.Current;
            Color bgCol;
            try { bgCol = (Color)ColorConverter.ConvertFromString(scheme.Background); }
            catch { bgCol = Color.FromRgb(20, 22, 26); }

            static SolidColorBrush ReadableBrush(Color raw, Color bg, double minContrast = 4.2)
            {
                var safe = TerminalColorSchemes.EnsureReadableColor(raw, bg, minContrast);
                var br = new SolidColorBrush(safe);
                br.Freeze();
                return br;
            }

            var parts = codes.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                if (!int.TryParse(parts[i], out int c)) continue;
                switch (c)
                {
                    case 0:
                        brush = defaultBrush;
                        weight = FontWeights.Normal;
                        break;
                    case 1:
                        weight = FontWeights.Bold;
                        break;
                    case 2:
                        // Dim / faint — keep clearly legible at ~72% opacity
                        if (brush is SolidColorBrush dimSrc)
                        {
                            var dim = Color.FromArgb((byte)Math.Round(dimSrc.Color.A * 0.72), dimSrc.Color.R, dimSrc.Color.G, dimSrc.Color.B);
                            var db = new SolidColorBrush(dim);
                            db.Freeze();
                            brush = db;
                        }
                        break;
                    case 22:
                        weight = FontWeights.Normal;
                        break;
                    case 39:
                        brush = defaultBrush;
                        break;
                    // 16 ANSI colours from the active scheme with automatic contrast guard.
                    case 30: case 31: case 32: case 33:
                    case 34: case 35: case 36: case 37:
                        {
                            Color raw;
                            try { raw = (Color)ColorConverter.ConvertFromString(scheme.AnsiColor(c - 30)); }
                            catch { raw = Colors.White; }
                            brush = ReadableBrush(raw, bgCol, c == 30 ? 3.0 : 4.2);
                        }
                        break;
                    case 90: case 91: case 92: case 93:
                    case 94: case 95: case 96: case 97:
                        {
                            Color raw;
                            try { raw = (Color)ColorConverter.ConvertFromString(scheme.AnsiColor(c - 90 + 8)); }
                            catch { raw = Colors.White; }
                            brush = ReadableBrush(raw, bgCol, c == 90 ? 3.4 : 4.5);
                        }
                        break;
                    case 38:
                        if (i + 2 < parts.Length && parts[i + 1] == "5" &&
                            int.TryParse(parts[i + 2], out int idx256))
                        {
                            var raw = TerminalColorSchemes.Ansi256ToColor(idx256, scheme);
                            brush = ReadableBrush(raw, bgCol, 4.2);
                            i += 2;
                        }
                        else if (i + 4 < parts.Length && parts[i + 1] == "2" &&
                            byte.TryParse(parts[i + 2], out byte r) &&
                            byte.TryParse(parts[i + 3], out byte g) &&
                            byte.TryParse(parts[i + 4], out byte b))
                        {
                            brush = ReadableBrush(Color.FromRgb(r, g, b), bgCol, 4.2);
                            i += 4;
                        }
                        break;
                }
            }
        }

        private (string Exe, string Args) GetInteractiveShellArgs()
        {
            string wslExe = WslService.GetWslExePath();
            return _currentShell switch
            {
                ShellKind.PowerShell => ("powershell.exe", "-NoLogo -NoExit -Command \"function prompt { 'PS ' + (Get-Location) + '> ' }\""),
                ShellKind.Cmd => ("cmd.exe", "/Q"),
                ShellKind.Wsl => string.IsNullOrEmpty(_selectedWslDistro)
                    ? (wslExe, "-- /bin/sh -c \"if command -v fish >/dev/null 2>&1; then exec fish; else exec bash; fi\"")
                    : (wslExe, $"-d \"{_selectedWslDistro}\" -- /bin/sh -c \"if command -v fish >/dev/null 2>&1; then exec fish; else exec bash; fi\""),
                _ => ("powershell.exe", "-NoLogo")
            };
        }

        public void ToggleDropdown()
        {
            if (IsVisible || (DateTime.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 250)
            {
                Hide();
                return;
            }

            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            var source = PresentationSource.FromVisual(Application.Current.MainWindow);
            double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

            Left = ((bounds.Width / scaleX) - Width) / 2.0;
            Top = (bounds.Top / scaleY) + 42;
            Show();
            // 19.9.0: spring-eased dropdown entrance; hide stays instant.
            UiAnimationHelper.AnimateSlideDownSpring(this);
            Activate();
            if (_sessions.Count == 0) SwitchToActiveSession();
            TxtCommand.Focus();
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            RootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            RootBorder.CornerRadius = new CornerRadius(classic ? 0 : 16);
            RootBorder.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 5, Opacity = 0.45 };
            ConsoleBorder.BorderBrush = ThemeEngine.BorderBrush;
            ConsoleBorder.BorderThickness = new Thickness(classic ? 1.5 : 1);
            InputBorder.BorderBrush = ThemeEngine.BorderBrush;
            InputBorder.BorderThickness = new Thickness(classic ? 1.5 : 1);
            // 19.9.0: backgrounds come from the active colour scheme +
            // opacity setting (see ApplyTerminalBackgrounds).
            if (classic)
            {
                var bg = ThemeEngine.IsClassicRetroDark ? ThemeEngine.BrushFromHex("#121318") : Brushes.White;
                var sbg = ThemeEngine.IsClassicRetroDark ? ThemeEngine.BrushFromHex("#1C1D26") : Brushes.White;
                RootBorder.Background = bg;
                ConsoleBorder.Background = sbg;
                InputBorder.Background = sbg;
            }
            else
            {
                ApplyTerminalBackgrounds();
            }

            var fg = ThemeEngine.TextBrush;
            // Font stack with fallbacks: the configured family first, then
            // Cascadia Code, then Consolas — a missing family can never
            // leave the terminal in a proportional font.
            var termFont = new FontFamily($"{ConfigService.Current.TerminalFontFamily}, Cascadia Code, Consolas, Courier New");
            double termSize = ConfigService.Current.TerminalFontSize;
            var textBrush = classic ? (ThemeEngine.IsClassicRetroDark ? Brushes.White : Brushes.Black) : ThemeEngine.BrushFromHex(ConfigService.Current.TerminalTextColor);
            var promptBrush = classic ? (ThemeEngine.IsClassicRetroDark ? Brushes.White : Brushes.Black) : ThemeEngine.BrushFromHex(ConfigService.Current.TerminalPromptColor);
            _cachedTextBrush = textBrush;
            _cachedPromptBrush = promptBrush;
            _cachedErrorBrush = ThemeEngine.BrushFromHex(ConfigService.Current.TerminalErrorColor);

            TxtHeader.Foreground = fg;
            IconTermNewTab.Source = EmptyStateCard.GetIcon("fm-plus.png");
            IconTermSplit.Source = EmptyStateCard.GetIcon("fm-split.png");
            IconTermRestart.Source = EmptyStateCard.GetIcon("fm-sync.png");
            IconTermOpen.Source = EmptyStateCard.GetIcon("fm-folder.png");
            IconTermCopy.Source = EmptyStateCard.GetIcon("fm-copy.png");
            IconTermSave.Source = EmptyStateCard.GetIcon("fm-save.png");
            IconTermHistory.Source = EmptyStateCard.GetIcon("fm-clock.png");
            IconTermClear.Source = EmptyStateCard.GetIcon("fm-trash.png");
            IconShellPwsh.Source = EmptyStateCard.GetIcon("fm-terminal.png");
            IconShellCmd.Source = EmptyStateCard.GetIcon("fm-run.png");
            IconShellWsl.Source = EmptyStateCard.GetIcon("fm-wsl.png");
            IconTermJump.Source = EmptyStateCard.GetIcon("fm-bookmark.png");
            IconTermWslSvc.Source = EmptyStateCard.GetIcon("fm-wsl.png");
            IconTermBannerRestart.Source = EmptyStateCard.GetIcon("fm-sync.png");
            LblFont.Foreground = ThemeEngine.TextSecondaryBrush;
            LblTermScheme.Foreground = ThemeEngine.TextSecondaryBrush;
            LblTermOpacity.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtOutput.FontFamily = termFont;
            TxtOutput.FontSize = termSize;
            TxtOutput.Foreground = textBrush;
            TxtCommand.FontFamily = termFont;
            TxtCommand.FontSize = termSize;
            TxtCommand.Foreground = textBrush;
            TxtCommand.CaretBrush = promptBrush;
            TxtPassword.FontFamily = termFont;
            TxtPassword.FontSize = termSize;
            TxtPassword.Foreground = textBrush;
            TxtPassword.CaretBrush = promptBrush;
            TxtPrompt.FontFamily = termFont;
            TxtPrompt.FontSize = termSize;
            TxtPrompt.Foreground = promptBrush;

            UpdateColorBtn(BtnTermTextColor, "Text", ConfigService.Current.TerminalTextColor);
            UpdateColorBtn(BtnTermPromptColor, "Prompt", ConfigService.Current.TerminalPromptColor);
            UpdateColorBtn(BtnTermErrorColor, "Error", ConfigService.Current.TerminalErrorColor);

            foreach (var b in new[] { BtnRefreshWsl, BtnWslService, BtnSplitPane, BtnRestartSession, BtnOpenExternal, BtnCopyOutput, BtnSaveOutput, BtnHistory, BtnClear, BtnClose, BtnTermResetStyle, BtnFontDec, BtnFontInc, BtnNewTab, BtnNewTabMenu, BtnFolderBookmarks, BtnHistoryClear })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = fg;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
            ShellSwitcherBorder.Background = ThemeEngine.SurfaceBrush;
            ShellSwitcherBorder.BorderBrush = ThemeEngine.BorderBrush;
            RenderTabsBar();
            RenderSnippetsBar();
            SplitConsoleBorder.BorderBrush = ThemeEngine.BorderBrush;
            TxtSplitHeader.Foreground = promptBrush;
            TxtSplitOutput.Foreground = textBrush;
            TxtSplitOutput.FontFamily = TxtOutput.FontFamily;
            TxtSplitOutput.FontSize = TxtOutput.FontSize;
            TxtSplitCommand.Foreground = textBrush;
            TxtSplitCommand.FontFamily = TxtOutput.FontFamily;
            TxtSplitCommand.CaretBrush = promptBrush;
            TxtSplitCommand.BorderBrush = ThemeEngine.BorderBrush;
            BtnRun.Background = ThemeEngine.AccentBrush;
            BtnRun.Foreground = ThemeEngine.ContrastOnAccentBrush;
            BtnHistoryRun.Background = ThemeEngine.AccentBrush;
            BtnHistoryRun.Foreground = ThemeEngine.ContrastOnAccentBrush;
            AutocompleteBorder.Background = ThemeEngine.BgBrush;
            AutocompleteBorder.BorderBrush = ThemeEngine.BorderBrush;
            LstAutocomplete.Foreground = ThemeEngine.TextBrush;
            HistoryBorder.Background = ThemeEngine.BgBrush;
            HistoryBorder.BorderBrush = ThemeEngine.BorderBrush;
            TxtHistorySearch.Background = ThemeEngine.SurfaceBrush;
            TxtHistorySearch.Foreground = ThemeEngine.TextBrush;
            TxtHistorySearch.BorderBrush = ThemeEngine.BorderBrush;
            LstHistory.Foreground = ThemeEngine.TextBrush;

            UpdateShellButtons();

            string key = GetActiveSessionKey();
            if (_sessions.TryGetValue(key, out var session))
            {
                RenderFullBuffer(session.Buffer.ToString());
                int tailLen = Math.Min(160, session.Buffer.Length);
                string tail = tailLen > 0 ? TokenRegex.Replace(session.Buffer.ToString(session.Buffer.Length - tailLen, tailLen), "") : "";
                SetPasswordInputMode(PasswordPromptRegex.IsMatch(tail));
            }
        }

        private static void UpdateColorBtn(Button btn, string label, string hex)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new Border
            {
                Width = 11,
                Height = 11,
                CornerRadius = new CornerRadius(5.5),
                Background = ThemeEngine.BrushFromHex(hex),
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 5, 0)
            });
            sp.Children.Add(new TextBlock { Text = label, FontSize = 11 });
            btn.Content = sp;
            btn.Background = ThemeEngine.SurfaceBrush;
            btn.Foreground = ThemeEngine.TextBrush;
            btn.BorderBrush = ThemeEngine.BorderBrush;
        }

        private void UpdateShellButtons()
        {
            StyleShellBtn(BtnShellPwsh, _currentShell == ShellKind.PowerShell);
            StyleShellBtn(BtnShellCmd, _currentShell == ShellKind.Cmd);
            StyleShellBtn(BtnShellWsl, _currentShell == ShellKind.Wsl);

            CmbWslDistro.IsEnabled = _currentShell == ShellKind.Wsl;
            CmbWslDistro.Opacity = _currentShell == ShellKind.Wsl ? 1.0 : 0.55;

            TxtPrompt.Text = _currentShell switch
            {
                ShellKind.PowerShell => "PS >",
                ShellKind.Cmd => "CMD >",
                ShellKind.Wsl => string.IsNullOrEmpty(_selectedWslDistro) ? "WSL $" : $"{_selectedWslDistro} $",
                _ => ">"
            };
        }

        private static void StyleShellBtn(Button btn, bool active)
        {
            btn.Background = active ? ThemeEngine.SurfaceHoverBrush : Brushes.Transparent;
            btn.Foreground = active ? ThemeEngine.TextBrush : ThemeEngine.TextSecondaryBrush;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            btn.BorderBrush = active ? ThemeEngine.AccentBrush : Brushes.Transparent;
            btn.BorderThickness = active ? new Thickness(0, 0, 0, 2) : new Thickness(0);
        }

        private string? PickColorHex(string initialHex)
        {
            // Ember #150: branded borderless hex + swatch color picker replacing WinForms ColorDialog.
            string? picked = null;
            var dlg = new Window
            {
                Title = "Terminal colors",
                Width = 380,
                Height = 252,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Topmost = true
            };
            var card = new Border
            {
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 14),
                Padding = new Thickness(16),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 6, Opacity = 0.45 }
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Terminal color", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(0, 0, 0, 10) });

            var inputRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var swatch = new Border { Width = 34, Height = 32, CornerRadius = new CornerRadius(7), BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 0) };
            var tbHex = new TextBox
            {
                Text = initialHex,
                FontFamily = new FontFamily("IBM Plex Mono, Cascadia Mono, Consolas"),
                FontSize = 13,
                Padding = new Thickness(10, 6, 10, 6),
                Background = ThemeEngine.InputBrush,
                Foreground = ThemeEngine.TextBrush,
                CaretBrush = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush
            };
            void RefreshPreview()
            {
                try { swatch.Background = new SolidColorBrush(ThemeEngine.ParseColor(tbHex.Text.Trim())); } catch { }
            }
            tbHex.TextChanged += (_, _) => RefreshPreview();
            RefreshPreview();
            Grid.SetColumn(tbHex, 1);
            inputRow.Children.Add(swatch);
            inputRow.Children.Add(tbHex);
            stack.Children.Add(inputRow);

            var paletteWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
            foreach (var hex in new[] { "#FAF7EF", "#FFAD75", "#88DDC1", "#FF938F", "#9EC8E1", "#CAB7F4", "#E3C980", "#B6B8B8", "#50392D", "#25282B", "#373B3F", "#191B1E" })
            {
                string h = hex;
                var b = new Button
                {
                    Width = 24,
                    Height = 24,
                    Margin = new Thickness(0, 0, 6, 6),
                    Background = new SolidColorBrush(ThemeEngine.ParseColor(h)),
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = h
                };
                b.Click += (_, _) => tbHex.Text = h;
                paletteWrap.Children.Add(b);
            }
            stack.Children.Add(paletteWrap);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = new Button { Content = "Cancel", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
            var applyBtn = new Button { Content = "Apply", Padding = new Thickness(16, 6, 16, 6), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderThickness = new Thickness(0), FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand };
            cancelBtn.Click += (_, _) => dlg.Close();
            applyBtn.Click += (_, _) =>
            {
                string val = tbHex.Text.Trim();
                if (!val.StartsWith("#")) val = "#" + val;
                if (System.Text.RegularExpressions.Regex.IsMatch(val, "^#[0-9a-fA-F]{6}$"))
                {
                    picked = val.ToUpperInvariant();
                    dlg.Close();
                }
            };
            tbHex.KeyDown += (_, ke) => { if (ke.Key == Key.Enter) applyBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); else if (ke.Key == Key.Escape) dlg.Close(); };
            dlg.KeyDown += (_, ke) => { if (ke.Key == Key.Escape) dlg.Close(); };
            btns.Children.Add(cancelBtn);
            btns.Children.Add(applyBtn);
            stack.Children.Add(btns);
            card.Child = stack;
            dlg.Content = card;
            dlg.Loaded += (_, _) => { tbHex.Focus(); tbHex.SelectAll(); };

            _suppressDeactivateHide = true;
            try { dlg.ShowDialog(); }
            finally { _suppressDeactivateHide = false; }
            return picked;
        }

        private void CmbFontFamily_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializingStyle || CmbFontFamily.SelectedItem is not string f) return;
            ConfigService.Current.TerminalFontFamily = f;
            ConfigService.Save();
            ApplyTheme();
        }

        private void CmbFontSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializingStyle || CmbFontSize.SelectedItem is not double sz) return;
            ConfigService.Current.TerminalFontSize = sz;
            ConfigService.Save();
            ApplyTheme();
        }

        private void BtnFontDec_Click(object sender, RoutedEventArgs e) => AdjustTerminalFontSize(-1);

        private void BtnFontInc_Click(object sender, RoutedEventArgs e) => AdjustTerminalFontSize(1);

        private void AdjustTerminalFontSize(double delta)
        {
            double next = Math.Clamp(ConfigService.Current.TerminalFontSize + delta, 9, 24);
            ConfigService.Current.TerminalFontSize = next;
            ConfigService.Save();
            _initializingStyle = true;
            if (!CmbFontSize.Items.Contains(next)) CmbFontSize.Items.Add(next);
            CmbFontSize.SelectedItem = next;
            _initializingStyle = false;
            ApplyTheme();
        }

        private void BtnTermTextColor_Click(object sender, RoutedEventArgs e)
        {
            string? hex = PickColorHex(ConfigService.Current.TerminalTextColor);
            if (hex == null) return;
            ConfigService.Current.TerminalTextColor = hex;
            ConfigService.Save();
            ApplyTheme();
        }

        private void BtnTermPromptColor_Click(object sender, RoutedEventArgs e)
        {
            string? hex = PickColorHex(ConfigService.Current.TerminalPromptColor);
            if (hex == null) return;
            ConfigService.Current.TerminalPromptColor = hex;
            ConfigService.Save();
            ApplyTheme();
        }

        private void BtnTermErrorColor_Click(object sender, RoutedEventArgs e)
        {
            string? hex = PickColorHex(ConfigService.Current.TerminalErrorColor);
            if (hex == null) return;
            ConfigService.Current.TerminalErrorColor = hex;
            ConfigService.Save();
            ApplyTheme();
        }

        private void BtnTermResetStyle_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.TerminalFontFamily = "IBM Plex Mono";
            ConfigService.Current.TerminalFontSize = 15;
            ConfigService.Current.TerminalTextColor = "#FAF7EF";
            ConfigService.Current.TerminalPromptColor = "#FFAD75";
            ConfigService.Current.TerminalErrorColor = "#FF938F";
            ConfigService.Current.TerminalSchemeName = "Grouvya Dark";
            ConfigService.Current.TerminalOpacityPercent = 100;
            ConfigService.Save();
            InitStylePickers();
            LoadTerminalHistory();
            ApplyTheme();
        }

        private void SendCommandToActiveSession()
        {
            bool isPassword = TxtPassword.Visibility == Visibility.Visible;
            string cmd = isPassword ? TxtPassword.Password : TxtCommand.Text;
            if (!isPassword && string.IsNullOrWhiteSpace(cmd)) return;

            if (isPassword)
            {
                SetPasswordInputMode(false);
            }
            else
            {
                TxtCommand.Text = "";
                RecordHistoryCommand(cmd);
            }

            string key = GetActiveSessionKey();
            if (!_sessions.TryGetValue(key, out var session) || session.Process == null || session.Process.HasExited)
            {
                if (isPassword)
                {
                    if (session != null) AppendToSession(key, session, "--- Session exited before password could be sent ---");
                    return;
                }
                SwitchToActiveSession();
                session = _sessions[key];
            }

            if (!isPassword)
            {
                string trigger = cmd.Trim();
                bool showTransRights = trigger.Equals("Trans Rights!", StringComparison.OrdinalIgnoreCase) ||
                                       trigger.Equals("Trans Rights Are Human Rights", StringComparison.OrdinalIgnoreCase);
                bool standaloneKill = trigger.Equals("kill", StringComparison.OrdinalIgnoreCase);
                if (showTransRights || standaloneKill)
                {
                    AppendToSession(key, session, $"{TxtPrompt.Text} {cmd}");
                    if (standaloneKill)
                        AppendToSession(key, session, "Violence is never the answer hehe <3");
                    if (showTransRights)
                        ShowTransRightsEasterEggWindow();
                    return;
                }
            }

            AppendToSession(key, session, isPassword ? $"{TxtPrompt.Text} ********" : $"{TxtPrompt.Text} {cmd}");
            try
            {
                if (_currentShell == ShellKind.Wsl)
                    session.Process?.StandardInput.Write(cmd + "\n");
                else
                    session.Process?.StandardInput.WriteLine(cmd);
                session.Process?.StandardInput.Flush();
            }
            catch (Exception ex)
            {
                AppendToSession(key, session, $"Write error: {ex.Message}");
            }
        }

        private void ShowTransRightsEasterEggWindow()
        {
            if (_transRightsEasterEggWindow?.IsVisible == true) return;

            var flag = new Grid
            {
                Width = 520,
                Height = 280,
                ClipToBounds = true
            };
            Color[] colors =
            {
                Color.FromRgb(91, 206, 250), Color.FromRgb(245, 169, 184), Colors.White,
                Color.FromRgb(245, 169, 184), Color.FromRgb(91, 206, 250)
            };
            for (int i = 0; i < colors.Length; i++)
            {
                flag.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                var stripe = new Border { Background = new SolidColorBrush(colors[i]) };
                flag.Children.Add(stripe);
                Grid.SetRow(stripe, i);
            }

            var message = new TextBlock
            {
                Text = "SLAAAAAY!!!!!! <3",
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                FontSize = 36,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(Color.FromRgb(35, 27, 53)),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            var messageCard = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(205, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(225, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(20),
                Padding = new Thickness(22, 17, 22, 17),
                Margin = new Thickness(28),
                Child = message,
                VerticalAlignment = VerticalAlignment.Center
            };
            flag.Children.Add(messageCard);
            Grid.SetRowSpan(messageCard, colors.Length);

            var close = new Button
            {
                Content = EmptyStateCard.MakeIcon("fm-close.png", 13),
                Width = 32,
                Height = 32,
                Background = new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)),
                Foreground = new SolidColorBrush(Color.FromRgb(35, 27, 53)),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "Close",
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 10, 10, 0)
            };
            close.Click += (_, _) => _transRightsEasterEggWindow?.Close();
            flag.Children.Add(close);
            Grid.SetRowSpan(close, colors.Length);

            var eggWindow = new Window
            {
                Title = "Trans Rights Are Human Rights",
                Width = 520,
                Height = 280,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Content = new Border
                {
                    Child = flag,
                    CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 18),
                    BorderThickness = new Thickness(2),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)),
                    ClipToBounds = true
                }
            };
            _transRightsEasterEggWindow = eggWindow;
            eggWindow.Closed += (_, _) =>
            {
                if (ReferenceEquals(_transRightsEasterEggWindow, eggWindow))
                    _transRightsEasterEggWindow = null;
            };
            eggWindow.Show();
            UiAnimationHelper.AnimatePopIn(eggWindow, 180);
        }

        private void TxtPassword_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                SendCommandToActiveSession();
            }
            else if (e.Key == Key.Escape)
            {
                SetPasswordInputMode(false);
                Hide();
            }
        }

        private static string HistoryFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GrouvyaDesktop", "terminal_history.json");

        private void LoadTerminalHistory()
        {
            try
            {
                if (!File.Exists(HistoryFilePath)) return;
                var items = System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(HistoryFilePath));
                if (items != null)
                {
                    _history.Clear();
                    _history.AddRange(items.Where(s => !string.IsNullOrWhiteSpace(s)).TakeLast(500));
                    _historyIndex = _history.Count;
                }
            }
            catch { }
        }

        private void SaveTerminalHistory()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(HistoryFilePath)!);
                File.WriteAllText(HistoryFilePath, System.Text.Json.JsonSerializer.Serialize(_history.TakeLast(500)));
            }
            catch { }
        }

        private void RecordHistoryCommand(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return;
            _history.RemoveAll(h => string.Equals(h, cmd, StringComparison.Ordinal));
            _history.Add(cmd);
            if (_history.Count > 500) _history.RemoveRange(0, _history.Count - 500);
            _historyIndex = _history.Count;
            SaveTerminalHistory();
        }

        private static readonly string[] CommonPwshCommands =
        {
            "Get-Process", "Get-Service", "Get-ChildItem", "Set-Location", "Get-Content",
            "Select-String", "Invoke-WebRequest", "Restart-Service", "Stop-Process",
            "winget", "dotnet", "git", "python", "node", "npm", "wsl", "code", "cls", "exit"
        };

        private static readonly string[] CommonCmdCommands =
        {
            "dir", "cd", "copy", "move", "del", "mkdir", "rmdir", "type", "findstr",
            "ipconfig", "ping", "tracert", "netstat", "tasklist", "taskkill",
            "where", "whoami", "systeminfo", "wsl", "dotnet", "git", "cls", "exit"
        };

        private static readonly string[] CommonWslCommands =
        {
            "ls", "cd", "pwd", "cat", "grep", "find", "mkdir", "rm", "cp", "mv",
            "chmod", "chown", "sudo", "apt", "dnf", "pacman", "systemctl", "journalctl",
            "ps", "top", "htop", "df", "du", "free", "ip", "curl", "wget", "git",
            "python3", "code", "smartde-wsl-connector", "clear", "exit"
        };

        // Common subcommands and parameters make Tab useful after the first
        // word too. Full command lines recorded in history stay the most
        // valuable suggestions, since they can restore a complete pipeline
        // or a command with all of its arguments in one selection.
        private static readonly Dictionary<string, string[]> CommonCommandParts = new(StringComparer.OrdinalIgnoreCase)
        {
            ["git"] = new[] { "status", "log", "diff", "add", "commit", "switch", "checkout", "branch", "fetch", "pull", "push", "rebase", "stash", "restore", "show", "grep" },
            ["dotnet"] = new[] { "build", "test", "run", "publish", "restore", "clean", "format", "tool", "new", "list" },
            ["npm"] = new[] { "install", "ci", "run", "test", "start", "update", "uninstall", "list", "init" },
            ["wsl"] = new[] { "--list", "--status", "--shutdown", "--update", "--install", "--distribution", "--terminate" },
            ["Get-ChildItem"] = new[] { "-Path", "-Recurse", "-Force", "-Filter", "-File", "-Directory", "-Name" },
            ["Get-Content"] = new[] { "-Path", "-Raw", "-TotalCount", "-Tail", "-Wait", "-Encoding" },
            ["Get-Process"] = new[] { "-Name", "-Id", "-IncludeUserName", "-Module" },
            ["Get-Service"] = new[] { "-Name", "-DisplayName", "-DependentServices", "-RequiredServices" },
            ["Set-Location"] = new[] { "-Path", "-LiteralPath", "-PassThru" },
            ["Stop-Process"] = new[] { "-Name", "-Id", "-Force", "-PassThru", "-WhatIf" },
            ["Invoke-WebRequest"] = new[] { "-Uri", "-OutFile", "-Method", "-Headers", "-Body", "-UseBasicParsing" }
        };

        private List<string> GetAutocompleteSuggestions(string input)
        {
            var results = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string typed = input.TrimStart();
            int lastSpace = typed.LastIndexOf(' ');
            string prefix = lastSpace >= 0 ? typed.Substring(0, lastSpace + 1) : "";
            string token = lastSpace >= 0 ? typed.Substring(lastSpace + 1) : typed;

            // Put complete, previously used command lines first. This lets
            // Tab recover long commands and pipelines instead of burying
            // them under unrelated path matches for ordinary arguments.
            foreach (var h in _history.AsEnumerable().Reverse())
            {
                string candidate = h.Trim();
                if (candidate.Length == 0 || typed.Length == 0 ||
                    !candidate.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) continue;
                if (seen.Add(candidate)) results.Add(candidate);
                if (results.Count >= 10) return results;
            }

            // Complete a command's common subcommands/parameters, preserving
            // the whole line typed so far (for example: `git che` ->
            // `git checkout`).
            if (lastSpace >= 0)
            {
                string[] words = typed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                bool hasRootCommand = words.Length > 0 &&
                    (words[0].Equals("git", StringComparison.OrdinalIgnoreCase) ||
                     words[0].Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
                     words[0].Equals("npm", StringComparison.OrdinalIgnoreCase) ||
                     words[0].Equals("wsl", StringComparison.OrdinalIgnoreCase));
                bool completingRootPart = hasRootCommand && words.Length <= 2;
                bool completingPowerShellParameter = words.Length > 0 && token.StartsWith("-", StringComparison.Ordinal) &&
                    CommonCommandParts.ContainsKey(words[0]);
                if ((completingRootPart || completingPowerShellParameter) &&
                    CommonCommandParts.TryGetValue(words[0], out var parts))
                {
                    foreach (string part in parts)
                    {
                        if (!part.StartsWith(token, StringComparison.OrdinalIgnoreCase)) continue;
                        string candidate = prefix + part;
                        if (seen.Add(candidate)) results.Add(candidate);
                    }
                }
            }

            // Complete paths only when the current token actually resembles
            // a path. Previously every argument (including `git che`) was
            // treated as a path and could crowd out whole-command history.
            if (LooksLikePathToken(token))
            {
                foreach (var p in GetPathCompletions(token))
                {
                    string candidate = prefix + (p.Contains(' ') ? $"\"{p}\"" : p);
                    if (seen.Add(candidate)) results.Add(candidate);
                    if (results.Count >= 14) return results;
                }
            }

            // Command names on the first token.
            if (lastSpace < 0)
            {
                string[] cmds = _currentShell switch
                {
                    ShellKind.PowerShell => CommonPwshCommands,
                    ShellKind.Cmd => CommonCmdCommands,
                    ShellKind.Wsl => CommonWslCommands,
                    _ => CommonPwshCommands
                };
                foreach (var c in cmds)
                {
                    if (string.IsNullOrEmpty(token) || c.StartsWith(token, StringComparison.OrdinalIgnoreCase))
                    {
                        if (seen.Add(c)) results.Add(c);
                    }
                }
            }

            return results.Take(14).ToList();
        }

        private bool LooksLikePathToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return false;
            string value = token.Trim('"', '\'');
            if (value.StartsWith(".", StringComparison.Ordinal) || value.StartsWith("~", StringComparison.Ordinal)) return true;
            if (_currentShell == ShellKind.Wsl && value.StartsWith("/", StringComparison.Ordinal)) return true;
            if (value.Contains('\\') || value.Contains('/')) return true;
            return value.Length >= 2 && char.IsLetter(value[0]) && value[1] == ':';
        }

        private List<string> GetPathCompletions(string token)
        {
            var list = new List<string>();
            try
            {
                string clean = token.Trim('"');
                if (_currentShell == ShellKind.Wsl)
                {
                    if (clean.StartsWith("/mnt/", StringComparison.OrdinalIgnoreCase) && clean.Length >= 6)
                    {
                        char drv = char.ToUpperInvariant(clean[5]);
                        string winRel = clean.Length > 6 ? clean.Substring(6).Replace('/', '\\') : "\\";
                        string winPath = $"{drv}:{winRel}";
                        foreach (var m in EnumerateWindowsPathMatches(winPath))
                            list.Add($"/mnt/{char.ToLowerInvariant(drv)}{m.Substring(2).Replace('\\', '/')}");
                    }
                    else if (clean.StartsWith("/") && !string.IsNullOrWhiteSpace(_selectedWslDistro))
                    {
                        string unc = $@"\\wsl.localhost\{_selectedWslDistro}" + clean.Replace('/', '\\');
                        int prefixLen = $@"\\wsl.localhost\{_selectedWslDistro}".Length;
                        foreach (var m in EnumerateWindowsPathMatches(unc))
                            list.Add(m.Substring(prefixLen).Replace('\\', '/'));
                    }
                }
                else
                {
                    string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    string probe = Path.IsPathRooted(clean) ? clean : Path.Combine(baseDir, clean);
                    foreach (var m in EnumerateWindowsPathMatches(probe))
                        list.Add(Path.IsPathRooted(clean) ? m : Path.GetRelativePath(baseDir, m));
                }
            }
            catch { }
            return list;
        }

        private static IEnumerable<string> EnumerateWindowsPathMatches(string probe)
        {
            var matches = new List<string>();
            try
            {
                string? dir = probe.EndsWith("\\") ? probe : Path.GetDirectoryName(probe);
                string partial = probe.EndsWith("\\") ? "" : Path.GetFileName(probe);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return matches;

                foreach (var d in Directory.EnumerateDirectories(dir))
                {
                    string name = Path.GetFileName(d);
                    if (string.IsNullOrEmpty(partial) || name.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                        matches.Add(d + (d.EndsWith("\\") ? "" : "\\"));
                    if (matches.Count >= 8) break;
                }
                foreach (var f in Directory.EnumerateFiles(dir))
                {
                    string name = Path.GetFileName(f);
                    if (string.IsNullOrEmpty(partial) || name.StartsWith(partial, StringComparison.OrdinalIgnoreCase))
                        matches.Add(f);
                    if (matches.Count >= 12) break;
                }
            }
            catch { }
            return matches;
        }

        private void ApplyAutocompleteSelection(bool executeCommand = false)
        {
            if (LstAutocomplete.SelectedItem is string s)
            {
                TxtCommand.Text = s;
                TxtCommand.CaretIndex = s.Length;
            }
            AutocompletePopup.IsOpen = false;
            TxtCommand.Focus();
            if (executeCommand && !string.IsNullOrWhiteSpace(TxtCommand.Text))
                SendCommandToActiveSession();
        }

        private void TxtCommand_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    int start = TxtCommand.SelectionStart;
                    TxtCommand.SelectedText = Environment.NewLine;
                    TxtCommand.CaretIndex = start + Environment.NewLine.Length;
                }
                else if (AutocompletePopup.IsOpen)
                    ApplyAutocompleteSelection(executeCommand: true);
                else
                    SendCommandToActiveSession();
                return;
            }

            if (e.Key == Key.Tab)
            {
                e.Handled = true;
                if (AutocompletePopup.IsOpen && LstAutocomplete.Items.Count > 0)
                {
                    LstAutocomplete.SelectedIndex = (LstAutocomplete.SelectedIndex + 1) % LstAutocomplete.Items.Count;
                    LstAutocomplete.ScrollIntoView(LstAutocomplete.SelectedItem);
                    return;
                }

                var items = GetAutocompleteSuggestions(TxtCommand.Text);
                if (items.Count == 1)
                {
                    TxtCommand.Text = items[0];
                    TxtCommand.CaretIndex = TxtCommand.Text.Length;
                }
                else if (items.Count > 1)
                {
                    LstAutocomplete.ItemsSource = items;
                    LstAutocomplete.SelectedIndex = 0;
                    AutocompletePopup.IsOpen = true;
                }
                return;
            }

            if (e.Key == Key.V &&
                (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                e.Handled = true;
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        string clip = Clipboard.GetText().Trim();
                        if (_currentShell == ShellKind.Wsl && clip.Length >= 2 && char.IsLetter(clip[0]) && clip[1] == ':')
                        {
                            var (_, wslPath) = WslService.WindowsPathToWsl(clip);
                            clip = wslPath.Contains(' ') ? $"\"{wslPath}\"" : wslPath;
                        }
                        TxtCommand.Text = string.IsNullOrWhiteSpace(TxtCommand.Text) ? clip : $"{TxtCommand.Text} {clip}";
                        TxtCommand.CaretIndex = TxtCommand.Text.Length;
                    }
                }
                catch { }
                return;
            }

            if (e.Key == Key.R && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                e.Handled = true;
                OpenHistoryPopup();
                return;
            }

            if (AutocompletePopup.IsOpen)
            {
                if (e.Key == Key.Down)
                {
                    e.Handled = true;
                    if (LstAutocomplete.Items.Count > 0)
                        LstAutocomplete.SelectedIndex = Math.Min(LstAutocomplete.Items.Count - 1, LstAutocomplete.SelectedIndex + 1);
                }
                else if (e.Key == Key.Up)
                {
                    e.Handled = true;
                    if (LstAutocomplete.Items.Count > 0)
                        LstAutocomplete.SelectedIndex = Math.Max(0, LstAutocomplete.SelectedIndex - 1);
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    AutocompletePopup.IsOpen = false;
                }
            }
        }

        private void LstAutocomplete_MouseDoubleClick(object sender, MouseButtonEventArgs e) => ApplyAutocompleteSelection();

        private void LstAutocomplete_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) != ModifierKeys.Shift)
            { e.Handled = true; ApplyAutocompleteSelection(executeCommand: true); }
            else if (e.Key == Key.Escape) { e.Handled = true; AutocompletePopup.IsOpen = false; TxtCommand.Focus(); }
        }

        private void OpenHistoryPopup()
        {
            TxtHistorySearch.Text = "";
            RefreshHistoryList("");
            HistoryPopup.IsOpen = true;
            TxtHistorySearch.Focus();
        }

        private void RefreshHistoryList(string filter)
        {
            var items = _history
                .AsEnumerable()
                .Reverse()
                .Where(h => string.IsNullOrWhiteSpace(filter) || h.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .Take(100)
                .ToList();
            LstHistory.ItemsSource = items;
            if (items.Count > 0) LstHistory.SelectedIndex = 0;
        }

        private void BtnHistory_Click(object sender, RoutedEventArgs e) => OpenHistoryPopup();

        private void BtnAiCommand_Click(object sender, RoutedEventArgs e)
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            var dialog = new Window
            {
                Title = "Describe a terminal task",
                Owner = this,
                Width = 680,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false
            };

            var card = new Border
            {
                Background = ThemeEngine.PanelBgBrush,
                BorderBrush = classic ? ThemeEngine.TextBrush : ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(classic ? 2 : 1),
                CornerRadius = new CornerRadius(classic ? 0 : 14),
                Padding = new Thickness(24, 20, 24, 20),
                Margin = new Thickness(14),
                Effect = classic ? ThemeEngine.CreateClassicShadowEffect() : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 26, ShadowDepth = 8, Opacity = 0.42 }
            };
            var content = new StackPanel();
            var hdr = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            hdr.Children.Add(new TextBlock
            {
                Text = "Describe a terminal task",
                FontSize = 19,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush
            });
            hdr.Children.Add(new TextBlock
            {
                Text = "Local Ollama",
                FontSize = 12,
                Foreground = ThemeEngine.TextSecondaryBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            });
            content.Children.Add(hdr);
            content.Children.Add(new TextBlock
            {
                Text = "A local Ollama model drafts a command for the active shell. Review or edit it before using it; nothing runs automatically.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeEngine.TextSecondaryBrush,
                FontSize = 12.5,
                Margin = new Thickness(0, 0, 0, 12)
            });

            var requestBox = new TextBox
            {
                MinHeight = 64,
                MaxHeight = 105,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(10, 8, 10, 8),
                Background = ThemeEngine.InputBrush,
                Foreground = ThemeEngine.TextBrush,
                CaretBrush = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                ToolTip = "Example: Find the 10 largest files under my Downloads folder"
            };
            content.Children.Add(requestBox);

            var modelRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            modelRow.Children.Add(new TextBlock { Text = "Model", Foreground = ThemeEngine.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            var modelBox = new TextBox
            {
                Text = "qwen2.5-coder:3b",
                MinWidth = 220,
                Padding = new Thickness(8, 5, 8, 5),
                Background = ThemeEngine.InputBrush,
                Foreground = ThemeEngine.TextBrush,
                CaretBrush = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush
            };
            modelRow.Children.Add(modelBox);
            modelRow.Children.Add(new TextBlock { Text = "Ollama must be running locally", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) });
            content.Children.Add(modelRow);

            var progress = new ProgressBar
            {
                Height = 4,
                IsIndeterminate = true,
                Margin = new Thickness(0, 10, 0, 0),
                Background = ThemeEngine.BorderBrush,
                Foreground = ThemeEngine.AccentBrush,
                Visibility = Visibility.Collapsed
            };
            content.Children.Add(progress);

            var monoFont = TryFindResource("MonoFont") as System.Windows.Media.FontFamily ?? new System.Windows.Media.FontFamily("IBM Plex Mono, Cascadia Mono, Consolas");
            var resultBox = new TextBox
            {
                Margin = new Thickness(0, 10, 0, 0),
                MinHeight = 140,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(10, 8, 10, 8),
                Background = ThemeEngine.InputBrush,
                Foreground = ThemeEngine.AccentBrush,
                CaretBrush = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                FontFamily = monoFont,
                FontSize = 13.5
            };
            content.Children.Add(resultBox);

            var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
            var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 310, Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 12 };
            DockPanel.SetDock(status, Dock.Left);
            footer.Children.Add(status);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelButton = new Button { Content = "Cancel", Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, IsCancel = true };
            var generateButton = new Button { Content = "Generate", Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, IsDefault = true };
            var useButton = new Button { Content = "Use in terminal", Padding = new Thickness(14, 7, 14, 7), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderBrush = ThemeEngine.AccentBrush, BorderThickness = new Thickness(1), FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand, IsEnabled = false };
            actions.Children.Add(cancelButton);
            actions.Children.Add(generateButton);
            actions.Children.Add(useButton);
            DockPanel.SetDock(actions, Dock.Right);
            footer.Children.Add(actions);
            content.Children.Add(footer);
            card.Child = content;
            dialog.Content = card;
            dialog.MouseLeftButtonDown += (_, ev) => { if (ev.ButtonState == MouseButtonState.Pressed) try { dialog.DragMove(); } catch { } };

            CancellationTokenSource? genCts = null;
            cancelButton.Click += (_, _) =>
            {
                try { genCts?.Cancel(); } catch { }
                dialog.Close();
            };
            generateButton.Click += async (_, _) =>
            {
                genCts?.Cancel();
                genCts = new CancellationTokenSource();
                var token = genCts.Token;
                generateButton.IsEnabled = false;
                useButton.IsEnabled = false;
                progress.Visibility = Visibility.Visible;
                status.Text = "Generating a command…";
                status.Foreground = ThemeEngine.TextSecondaryBrush;
                resultBox.Clear();
                try
                {
                    string shell = _currentShell switch { ShellKind.Cmd => "CMD", ShellKind.Wsl => "WSL", _ => "PowerShell" };
                    string draft = await AiTerminalCommandService.DraftCommandAsync(requestBox.Text, shell, modelBox.Text);
                    if (token.IsCancellationRequested) return;
                    resultBox.Text = draft;
                    useButton.IsEnabled = !string.IsNullOrWhiteSpace(resultBox.Text);
                    status.Text = "Review the command before using it.";
                    status.Foreground = ThemeEngine.SuccessBrush;
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) return;
                    status.Text = ex.Message.Contains("connection", StringComparison.OrdinalIgnoreCase) || ex is HttpRequestException
                        ? "Could not connect to Ollama. Start it, then try again."
                        : ex.Message;
                    status.Foreground = ThemeEngine.DangerBrush;
                }
                finally
                {
                    progress.Visibility = Visibility.Collapsed;
                    generateButton.IsEnabled = true;
                }
            };
            useButton.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(resultBox.Text)) return;
                TxtCommand.Text = resultBox.Text.Trim();
                TxtCommand.CaretIndex = TxtCommand.Text.Length;
                AutocompletePopup.IsOpen = false;
                dialog.Close();
                TxtCommand.Focus();
            };
            _suppressDeactivateHide = true;
            try { dialog.ShowDialog(); }
            finally { _suppressDeactivateHide = false; genCts?.Dispose(); }
        }

        private void TxtHistorySearch_TextChanged(object sender, TextChangedEventArgs e)
            => RefreshHistoryList(TxtHistorySearch.Text);

        private void TxtHistorySearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; BtnHistoryRun_Click(sender, e); }
            else if (e.Key == Key.Escape) { e.Handled = true; HistoryPopup.IsOpen = false; TxtCommand.Focus(); }
        }

        private void LstHistory_MouseDoubleClick(object sender, MouseButtonEventArgs e) => BtnHistoryRun_Click(sender, e);

        private void BtnHistoryRun_Click(object sender, RoutedEventArgs e)
        {
            if (LstHistory.SelectedItem is string cmd)
            {
                HistoryPopup.IsOpen = false;
                TxtCommand.Text = cmd;
                TxtCommand.CaretIndex = cmd.Length;
                TxtCommand.Focus();
                SendCommandToActiveSession();
            }
        }

        private void BtnHistoryClear_Click(object sender, RoutedEventArgs e)
        {
            _history.Clear();
            _historyIndex = 0;
            SaveTerminalHistory();
            RefreshHistoryList(TxtHistorySearch.Text);
        }

        private void TxtCommand_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift) return;
                e.Handled = true;
                SendCommandToActiveSession();
            }
            else if (e.Key == Key.Up && _history.Count > 0)
            {
                _historyIndex = Math.Max(0, _historyIndex - 1);
                TxtCommand.Text = _history[_historyIndex];
                TxtCommand.CaretIndex = TxtCommand.Text.Length;
            }
            else if (e.Key == Key.Down && _history.Count > 0)
            {
                _historyIndex = Math.Min(_history.Count, _historyIndex + 1);
                TxtCommand.Text = _historyIndex < _history.Count ? _history[_historyIndex] : "";
                TxtCommand.CaretIndex = TxtCommand.Text.Length;
            }
            else if (e.Key == Key.Escape)
            {
                Hide();
            }
        }

        private void BtnRun_Click(object sender, RoutedEventArgs e) => SendCommandToActiveSession();

        private void BtnShellPwsh_Click(object sender, RoutedEventArgs e)
        {
            _currentShell = ShellKind.PowerShell;
            SwitchToActiveSession();
            TxtCommand.Focus();
        }

        private void BtnShellCmd_Click(object sender, RoutedEventArgs e)
        {
            _currentShell = ShellKind.Cmd;
            SwitchToActiveSession();
            TxtCommand.Focus();
        }

        private void BtnShellWsl_Click(object sender, RoutedEventArgs e)
        {
            _currentShell = ShellKind.Wsl;
            SwitchToActiveSession();
            TxtCommand.Focus();
        }

        private void CmbWslDistro_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingDistros) return;
            if (CmbWslDistro.SelectedItem is string s && !s.StartsWith("("))
            {
                _selectedWslDistro = s;
                _currentShell = ShellKind.Wsl;
                SwitchToActiveSession();
                TxtCommand.Focus();
            }
        }

        private void CmbWslShellProfile_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializingStyle || CmbWslShellProfile.SelectedItem is not string preset) return;
            ConfigService.Current.WslTerminalShell = preset;
            ConfigService.Save();
            if (_currentShell == ShellKind.Wsl)
                BtnRestartSession_Click(sender, e);
        }

        private void BtnRefreshWsl_Click(object sender, RoutedEventArgs e)
        {
            LoadWslDistros();
            if (_currentShell == ShellKind.Wsl) SwitchToActiveSession();
        }

        private async void BtnWslService_Click(object sender, RoutedEventArgs e)
        {
            BtnWslService.IsEnabled = false;
            try
            {
                bool ok = await Task.Run(() => WslService.EnsureServiceRunning());
                LoadWslDistros();
                if (ok && _currentShell == ShellKind.Wsl) SwitchToActiveSession();
            }
            catch { }
            finally
            {
                BtnWslService.IsEnabled = true;
                TxtCommand.Focus();
            }
        }

        private void BtnRestartSession_Click(object sender, RoutedEventArgs e)
        {
            TxtSessionBannerTitle.Text = "Starting a new shell session…";
            TxtSessionBannerTitle.Foreground = ThemeEngine.AccentBrush;
            TxtTermBannerRestart.Text = "Starting…";
            BtnBannerRestart.IsEnabled = false;
            string key = GetActiveSessionKey();
            if (_sessions.TryGetValue(key, out var old))
            {
                old.Dispose();
                _sessions.Remove(key);
            }
            SwitchToActiveSession();
            SessionExitedBanner.Visibility = Visibility.Collapsed;
            TxtTermBannerRestart.Text = "Restart";
            BtnBannerRestart.IsEnabled = true;
            TxtCommand.Focus();
        }

        private (string Exe, string Args) GetExternalLaunchArgs()
        {
            string wslExe = WslService.GetWslExePath();
            return _currentShell switch
            {
                ShellKind.PowerShell => ("powershell.exe", ""),
                ShellKind.Cmd => ("cmd.exe", ""),
                ShellKind.Wsl => string.IsNullOrEmpty(_selectedWslDistro)
                    ? (wslExe, "-- /bin/sh -c \"if command -v fish >/dev/null 2>&1; then exec fish -l; else exec bash -l; fi\"")
                    : (wslExe, $"-d {_selectedWslDistro} -- /bin/sh -c \"if command -v fish >/dev/null 2>&1; then exec fish -l; else exec bash -l; fi\""),
                _ => ("powershell.exe", "")
            };
        }

        private void BtnOpenExternal_Click(object sender, RoutedEventArgs e)
        {
            var (exe, args) = GetExternalLaunchArgs();
            Win32ShellService.Launch(exe, args, asAdmin: true);
        }

        private void BtnElevateNow_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    Win32ShellService.Launch(exePath, "--replace --open-terminal", asAdmin: true);
                }
            }
            catch { }
        }

        private void BtnCopyOutput_Click(object sender, RoutedEventArgs e)
        {
            string key = GetActiveSessionKey();
            string txt = _sessions.TryGetValue(key, out var sess) && sess.Buffer.Length > 0
                ? TokenRegex.Replace(sess.Buffer.ToString(), "")
                : new TextRange(TxtOutput.Document.ContentStart, TxtOutput.Document.ContentEnd).Text;
            if (string.IsNullOrWhiteSpace(txt)) return;
            ClipboardService.CopyToClipboard(txt.TrimEnd());
            NotificationService.AddToast("Terminal", "Output Copied", "Terminal buffer copied to clipboard.");
        }

        private void BtnSaveOutput_Click(object sender, RoutedEventArgs e)
        {
            string key = GetActiveSessionKey();
            string txt = _sessions.TryGetValue(key, out var sess) && sess.Buffer.Length > 0
                ? TokenRegex.Replace(sess.Buffer.ToString(), "")
                : new TextRange(TxtOutput.Document.ContentStart, TxtOutput.Document.ContentEnd).Text;
            if (string.IsNullOrWhiteSpace(txt)) return;
            try
            {
                string dest = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"Terminal-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
                File.WriteAllText(dest, txt.TrimEnd());
                NotificationService.AddToast("Terminal", "Log Saved", Path.GetFileName(dest));
            }
            catch { }
        }

        private void BtnClear_Click(object sender, RoutedEventArgs e)
        {
            string key = GetActiveSessionKey();
            if (_sessions.TryGetValue(key, out var session))
                session.Buffer.Clear();
            RenderFullBuffer("");
        }

        private Process? _splitProc;

        private void BtnSplitPane_Click(object sender, RoutedEventArgs e)
        {
            if (SplitConsoleBorder.Visibility == Visibility.Visible)
            {
                SplitConsoleBorder.Visibility = Visibility.Collapsed;
                ColSplit.Width = new GridLength(0);
                return;
            }

            SplitConsoleBorder.Visibility = Visibility.Visible;
            ColSplit.Width = new GridLength(1, GridUnitType.Star);
            if (_splitProc == null || _splitProc.HasExited)
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
                        Arguments = "/Q",
                        WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    _splitProc = new Process { StartInfo = psi };
                    _splitProc.OutputDataReceived += (_, args) =>
                    {
                        if (args.Data != null && !App.IsShuttingDown)
                            Dispatcher.BeginInvoke(() => { TxtSplitOutput.AppendText(args.Data + "\n"); SplitOutputScroll.ScrollToEnd(); });
                    };
                    _splitProc.ErrorDataReceived += (_, args) =>
                    {
                        if (args.Data != null && !App.IsShuttingDown)
                            Dispatcher.BeginInvoke(() => { TxtSplitOutput.AppendText(args.Data + "\n"); SplitOutputScroll.ScrollToEnd(); });
                    };
                    _splitProc.Start();
                    _splitProc.BeginOutputReadLine();
                    _splitProc.BeginErrorReadLine();
                    TxtSplitOutput.AppendText("--- Split CMD Ready ---\n");
                }
                catch { }
            }
            TxtSplitCommand.Focus();
        }

        private void TxtSplitCommand_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                string cmd = TxtSplitCommand.Text;
                if (string.IsNullOrWhiteSpace(cmd)) return;
                TxtSplitCommand.Text = "";
                TxtSplitOutput.AppendText($"> {cmd}\n");
                try { _splitProc?.StandardInput.WriteLine(cmd); _splitProc?.StandardInput.Flush(); } catch { }
            }
        }

        private void BtnFolderBookmarks_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu();
            void AddJump(string label, string dir, string iconFile)
            {
                var mi = new MenuItem { Header = label, Icon = EmptyStateCard.MakeIcon(iconFile) };
                mi.Click += (_, _) =>
                {
                    if (_currentShell == ShellKind.Wsl && dir.Length >= 2 && dir[1] == ':')
                    {
                        string wslPath = $"/mnt/{char.ToLowerInvariant(dir[0])}{dir.Substring(2).Replace('\\', '/')}";
                        TxtCommand.Text = $"cd \"{wslPath}\"";
                    }
                    else
                    {
                        TxtCommand.Text = $"cd \"{dir}\"";
                    }
                    SendCommandToActiveSession();
                    TxtCommand.Focus();
                };
                menu.Items.Add(mi);
            }
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            AddJump("User Profile", user, "fm-home.png");
            AddJump("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "fm-desktop.png");
            AddJump("Downloads", Path.Combine(user, "Downloads"), "fm-downloads.png");
            AddJump("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "fm-documents.png");
            menu.Items.Add(new Separator());
            var miBrowse = new MenuItem { Header = "Browse Folder...", Icon = EmptyStateCard.MakeIcon("fm-folder.png") };
            miBrowse.Click += (_, _) =>
            {
                using var dlg = new System.Windows.Forms.FolderBrowserDialog();
                System.Windows.Forms.DialogResult res;
                _suppressDeactivateHide = true;
                try { res = dlg.ShowDialog(); }
                finally { _suppressDeactivateHide = false; }
                if (res == System.Windows.Forms.DialogResult.OK)
                {
                    string picked = dlg.SelectedPath;
                    if (_currentShell == ShellKind.Wsl && picked.Length >= 2 && picked[1] == ':')
                    {
                        string wslPath = $"/mnt/{char.ToLowerInvariant(picked[0])}{picked.Substring(2).Replace('\\', '/')}";
                        TxtCommand.Text = $"cd \"{wslPath}\"";
                    }
                    else
                    {
                        TxtCommand.Text = $"cd \"{picked}\"";
                    }
                    SendCommandToActiveSession();
                    TxtCommand.Focus();
                }
            };
            menu.Items.Add(miBrowse);
            BtnFolderBookmarks.ContextMenu = menu;
            menu.IsOpen = true;
        }

        private void BtnNewTab_Click(object sender, RoutedEventArgs e)
        {
            CreateNewTab(_currentShell, _selectedWslDistro);
        }

        private void BtnNewTabMenu_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu
            {
                Background = ThemeEngine.BgBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4)
            };

            AddNewTabMenuItem(menu, "PowerShell", "Windows  •  ps", "fm-terminal.png", ShellKind.PowerShell, "", _currentShell == ShellKind.PowerShell);
            AddNewTabMenuItem(menu, "Command Prompt", "Windows  •  cmd", "fm-run.png", ShellKind.Cmd, "", _currentShell == ShellKind.Cmd);

            var wslHeader = new MenuItem
            {
                Header = "WSL distributions",
                IsEnabled = false,
                Foreground = ThemeEngine.TextSecondaryBrush,
                FontSize = 10,
                Padding = new Thickness(10, 5, 10, 5)
            };
            menu.Items.Add(new Separator { Background = ThemeEngine.BorderBrush });
            menu.Items.Add(wslHeader);

            var distros = CmbWslDistro.Items.Cast<object>()
                .OfType<string>()
                .Where(name => !string.IsNullOrWhiteSpace(name) && !name.StartsWith("(", StringComparison.Ordinal))
                .ToList();
            if (distros.Count == 0)
            {
                menu.Items.Add(new MenuItem
                {
                    Header = "No WSL distributions found",
                    IsEnabled = false,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    Padding = new Thickness(10, 5, 10, 5)
                });
            }
            else
            {
                foreach (string distro in distros)
                    AddNewTabMenuItem(menu, distro, "WSL 2  •  Linux shell", "fm-wsl.png", ShellKind.Wsl, distro,
                        _currentShell == ShellKind.Wsl && string.Equals(_selectedWslDistro, distro, StringComparison.OrdinalIgnoreCase));
            }

            BtnNewTabMenu.ContextMenu = menu;
            menu.PlacementTarget = BtnNewTabMenu;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private void AddNewTabMenuItem(ContextMenu menu, string label, string subtitle, string iconFile, ShellKind shell, string distro, bool isCurrent)
        {
            var row = new Grid { MinWidth = 220 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var iconTile = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 7),
                Background = isCurrent ? ThemeEngine.SuccessTintBrush : ThemeEngine.SurfaceBrush,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var img = EmptyStateCard.MakeIcon(iconFile, 15);
            img.HorizontalAlignment = HorizontalAlignment.Center;
            img.VerticalAlignment = VerticalAlignment.Center;
            iconTile.Child = img;
            row.Children.Add(iconTile);

            var txtStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            txtStack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush
            });
            txtStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 10.5,
                Foreground = ThemeEngine.TextSecondaryBrush
            });
            Grid.SetColumn(txtStack, 1);
            row.Children.Add(txtStack);

            var arrow = new TextBlock
            {
                Text = isCurrent ? "Active" : "Open →",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = isCurrent ? ThemeEngine.SuccessBrush : ThemeEngine.AccentBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
            Grid.SetColumn(arrow, 2);
            row.Children.Add(arrow);

            var item = new MenuItem
            {
                Header = row,
                Foreground = ThemeEngine.TextBrush,
                Padding = new Thickness(8, 6, 10, 6)
            };
            item.Click += (_, _) => CreateNewTab(shell, distro);
            menu.Items.Add(item);
        }

        private void CreateNewTab(ShellKind shell, string distro)
        {
            _currentShell = shell;
            if (shell == ShellKind.Wsl && !string.IsNullOrWhiteSpace(distro))
            {
                _selectedWslDistro = distro;
                _updatingDistros = true;
                try { CmbWslDistro.SelectedItem = distro; }
                finally { _updatingDistros = false; }
            }
            int id = _nextTabId++;
            _tabIds.Add(id);
            _activeTabId = id;
            RenderTabsBar();
            SwitchToActiveSession();
            TxtCommand.Focus();
        }

        private void RenderTabsBar()
        {
            TabsBar.Children.Clear();
            foreach (int id in _tabIds)
            {
                bool active = id == _activeTabId;
                var chip = new Border
                {
                    // 19.9.0: pill-shaped tabs (radius clamps to half height).
                    CornerRadius = new CornerRadius(999),
                    Background = active ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush,
                    BorderBrush = active ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 3, 8, 3),
                    Margin = new Thickness(0, 0, 4, 0),
                    Cursor = Cursors.Hand
                };
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                string tabTitle = _tabNames.TryGetValue(id, out var customName) && !string.IsNullOrWhiteSpace(customName)
                    ? customName
                    : $"Tab {id}";
                var lbl = new TextBlock
                {
                    Text = tabTitle,
                    FontSize = 11,
                    FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold,
                    Foreground = active ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
                    VerticalAlignment = VerticalAlignment.Center
                };
                sp.Children.Add(lbl);

                if (_tabIds.Count > 1)
                {
                    int capturedId = id;
                    var closeBtn = new TextBlock
                    {
                        Text = " ×",
                        FontSize = 11.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = active ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextSecondaryBrush,
                        Margin = new Thickness(4, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    closeBtn.MouseLeftButtonUp += (_, ev) =>
                    {
                        ev.Handled = true;
                        CloseTab(capturedId);
                    };
                    sp.Children.Add(closeBtn);
                }

                int tabCopy = id;
                chip.Child = sp;
                chip.ToolTip = "Click to switch • Double-click or Right-click to rename";
                chip.MouseLeftButtonUp += (_, ev) =>
                {
                    if (ev.ClickCount == 2)
                    {
                        PromptRenameTab(tabCopy);
                        return;
                    }
                    _activeTabId = tabCopy;
                    RenderTabsBar();
                    SwitchToActiveSession();
                    TxtCommand.Focus();
                };
                chip.MouseRightButtonUp += (_, ev) =>
                {
                    ev.Handled = true;
                    PromptRenameTab(tabCopy);
                };
                TabsBar.Children.Add(chip);
            }
        }

        private void PromptRenameTab(int tabId)
        {
            string cur = _tabNames.TryGetValue(tabId, out var n) ? n : $"Tab {tabId}";
            bool classic = ThemeEngine.IsClassicRetroMode;
            var dlg = new Window
            {
                Title = "Rename Terminal Tab",
                Width = 380,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false
            };
            var card = new Border
            {
                Background = ThemeEngine.PanelBgBrush,
                BorderBrush = classic ? ThemeEngine.TextBrush : ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(classic ? 2 : 1),
                CornerRadius = new CornerRadius(classic ? 0 : 14),
                Padding = new Thickness(22),
                Margin = new Thickness(14),
                Effect = classic ? ThemeEngine.CreateClassicShadowEffect() : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 8, Opacity = 0.42 }
            };
            var st = new StackPanel();
            st.Children.Add(new TextBlock { Text = "Rename tab", FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(0, 0, 0, 4) });
            st.Children.Add(new TextBlock { Text = "Choose a label for this session.", FontSize = 12, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(0, 0, 0, 12) });
            var tb = new TextBox { Text = cur, Background = ThemeEngine.InputBrush, Foreground = ThemeEngine.TextBrush, CaretBrush = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 16) };
            tb.KeyDown += (_, ke) =>
            {
                if (ke.Key == Key.Enter) dlg.DialogResult = true;
                else if (ke.Key == Key.Escape) dlg.DialogResult = false;
            };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = "Cancel", MinWidth = 90, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, IsCancel = true };
            cancel.Click += (_, _) => dlg.DialogResult = false;
            var ok = new Button { Content = "Rename", MinWidth = 90, Padding = new Thickness(14, 7, 14, 7), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderBrush = ThemeEngine.AccentBrush, BorderThickness = new Thickness(1), FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand, IsDefault = true };
            ok.Click += (_, _) => dlg.DialogResult = true;
            btns.Children.Add(cancel);
            btns.Children.Add(ok);
            st.Children.Add(tb);
            st.Children.Add(btns);
            card.Child = st;
            dlg.Content = card;
            dlg.MouseLeftButtonDown += (_, ev) => { if (ev.ButtonState == MouseButtonState.Pressed) try { dlg.DragMove(); } catch { } };
            dlg.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };
            bool? renamed;
            _suppressDeactivateHide = true;
            try { renamed = dlg.ShowDialog(); }
            finally { _suppressDeactivateHide = false; }
            if (renamed == true && !string.IsNullOrWhiteSpace(tb.Text))
            {
                _tabNames[tabId] = tb.Text.Trim();
                RenderTabsBar();
            }
        }

        private void CloseTab(int tabId)
        {
            if (_tabIds.Count <= 1) return;
            string suffix = $"#{tabId}";
            foreach (var k in _sessions.Keys.Where(k => k.EndsWith(suffix, StringComparison.Ordinal)).ToList())
            {
                _sessions[k].Dispose();
                _sessions.Remove(k);
            }
            _tabIds.Remove(tabId);
            if (_activeTabId == tabId) _activeTabId = _tabIds[0];
            RenderTabsBar();
            SwitchToActiveSession();
        }

        private void RenderSnippetsBar()
        {
            SnippetsBar.Children.Clear();
            foreach (var snip in ConfigService.Current.TerminalSnippets.Take(8).ToList())
            {
                string captured = snip;
                var btn = new Button
                {
                    Content = captured.Length > 26 ? captured[..24] + "…" : captured,
                    FontSize = 10.5,
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(0, 0, 4, 2),
                    Background = ThemeEngine.SurfaceBrush,
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = $"Click to run: {captured}\nRight-click to remove"
                };
                btn.Click += (_, _) =>
                {
                    TxtCommand.Text = captured;
                    SendCommandToActiveSession();
                    TxtCommand.Focus();
                };
                btn.MouseRightButtonUp += (_, _) =>
                {
                    ConfigService.Current.TerminalSnippets.Remove(captured);
                    ConfigService.Save();
                    RenderSnippetsBar();
                };
                SnippetsBar.Children.Add(btn);
            }

            var pinBtn = new Button
            {
                Content = "+ Pin Cmd",
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(2, 0, 0, 2),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.AccentBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = "Pin current command box text as a quick snippet"
            };
            pinBtn.Click += (_, _) =>
            {
                string cmd = TxtCommand.Text.Trim();
                if (string.IsNullOrEmpty(cmd)) return;
                if (!ConfigService.Current.TerminalSnippets.Contains(cmd, StringComparer.OrdinalIgnoreCase))
                {
                    ConfigService.Current.TerminalSnippets.Add(cmd);
                    ConfigService.Save();
                    RenderSnippetsBar();
                }
            };
            SnippetsBar.Children.Add(pinBtn);
        }

        private void Terminal_PreviewDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private void Terminal_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                var formatted = files.Select(f =>
                {
                    string val = f;
                    if (_currentShell == ShellKind.Wsl)
                    {
                        var (_, wslPath) = WslService.WindowsPathToWsl(f);
                        val = wslPath;
                    }
                    return val.Contains(' ') ? $"\"{val}\"" : val;
                });
                string joined = string.Join(" ", formatted);
                TxtCommand.Text = string.IsNullOrWhiteSpace(TxtCommand.Text) ? joined : $"{TxtCommand.Text} {joined}";
                TxtCommand.CaretIndex = TxtCommand.Text.Length;
                TxtCommand.Focus();
                e.Handled = true;
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Hide();
    }
}
