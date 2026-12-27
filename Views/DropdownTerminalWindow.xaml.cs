using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
        private DateTime _lastDeactivatedUtc = DateTime.MinValue;
        private readonly Dictionary<string, ShellSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _history = new();
        private int _historyIndex = -1;
        private bool _updatingDistros = false;
        private bool _initializingStyle = true;
        private Paragraph _activeParagraph;
        private Brush _cachedTextBrush = Brushes.White;
        private Brush _cachedPromptBrush = Brushes.DeepSkyBlue;
        private Brush _cachedErrorBrush = Brushes.IndianRed;

        public DropdownTerminalWindow()
        {
            InitializeComponent();
            _activeParagraph = new Paragraph();
            TxtOutput.Document.Blocks.Clear();
            TxtOutput.Document.Blocks.Add(_activeParagraph);

            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            Deactivated += (_, _) => { _lastDeactivatedUtc = DateTime.UtcNow; Hide(); };
            Application.Current.Exit += (_, _) => DisposeAllSessions();

            InitStylePickers();
            ApplyTheme();
            UpdateAdminBanner();
            ThemeEngine.ThemeChanged += () => Dispatcher.BeginInvoke(() => { ApplyTheme(); UpdateAdminBanner(); });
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
            TxtAdminIcon.Foreground = ThemeEngine.WarningBrush;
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
                BtnElevateNow.Foreground = Brushes.Black;
                BtnElevateNow.BorderBrush = ThemeEngine.WarningBrush;
            }
        }

        private void DisposeAllSessions()
        {
            foreach (var s in _sessions.Values) s.Dispose();
            _sessions.Clear();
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
                BtnWslService.Content = exists ? $"{svcName}: {statusText}" : "WSL: Not Found";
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
        }

        private ShellSession StartSession(string key)
        {
            var session = new ShellSession();
            if (_currentShell == ShellKind.Wsl)
            {
                WslService.EnsureServiceRunning();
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
                    psi.ArgumentList.Add("if command -v script >/dev/null 2>&1; then exec script -qefc 'if command -v fish >/dev/null 2>&1; then exec fish; else exec bash; fi' /dev/null; elif command -v fish >/dev/null 2>&1; then exec fish; else exec bash; fi");
                }
                else
                {
                    psi.Arguments = args;
                }

                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                proc.Exited += (_, _) =>
                {
                    if (!App.IsShuttingDown)
                        Dispatcher.BeginInvoke(() => AppendChunkToSession(key, session, $"\n--- {key} session exited ---\n"));
                };

                proc.Start();
                session.Process = proc;

                var encoding = _currentShell == ShellKind.Wsl ? Encoding.UTF8 : Encoding.Default;
                _ = Task.Run(() => ReadStreamLoopAsync(key, session, proc.StandardOutput.BaseStream, encoding, isErr: false));
                _ = Task.Run(() => ReadStreamLoopAsync(key, session, proc.StandardError.BaseStream, encoding, isErr: true));
            }
            catch (Exception ex)
            {
                AppendChunkToSession(key, session, $"Failed to start {key}: {ex.Message}\n");
            }

            return session;
        }

        private static readonly Regex TokenRegex = new(@"\x1B(\[[0-9;?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])", RegexOptions.Compiled);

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

            _activeParagraph.Inlines.Add(new Run(segment) { Foreground = brush, FontWeight = weight });
        }

        private static void ApplySgrCodes(string codes, Brush defaultBrush, ref Brush brush, ref FontWeight weight)
        {
            if (string.IsNullOrEmpty(codes))
            {
                brush = defaultBrush;
                weight = FontWeights.Normal;
                return;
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
                    case 22:
                        weight = FontWeights.Normal;
                        break;
                    case 39:
                        brush = defaultBrush;
                        break;
                    // 19.9.0: the 16 ANSI colours come from the active
                    // terminal colour scheme, not hard-coded hexes.
                    case 30: case 31: case 32: case 33:
                    case 34: case 35: case 36: case 37:
                        brush = ThemeEngine.BrushFromHex(TerminalColorSchemes.Current.AnsiColor(c - 30));
                        break;
                    case 90: case 91: case 92: case 93:
                    case 94: case 95: case 96: case 97:
                        brush = ThemeEngine.BrushFromHex(TerminalColorSchemes.Current.AnsiColor(c - 90 + 8));
                        break;
                    case 38:
                        if (i + 4 < parts.Length && parts[i + 1] == "2" &&
                            byte.TryParse(parts[i + 2], out byte r) &&
                            byte.TryParse(parts[i + 3], out byte g) &&
                            byte.TryParse(parts[i + 4], out byte b))
                        {
                            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
                            br.Freeze();
                            brush = br;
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
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            ConsoleBorder.BorderBrush = ThemeEngine.BorderBrush;
            InputBorder.BorderBrush = ThemeEngine.BorderBrush;
            // 19.9.0: backgrounds come from the active colour scheme +
            // opacity setting (see ApplyTerminalBackgrounds).
            ApplyTerminalBackgrounds();

            var fg = ThemeEngine.TextBrush;
            // Font stack with fallbacks: the configured family first, then
            // Cascadia Code, then Consolas — a missing family can never
            // leave the terminal in a proportional font.
            var termFont = new FontFamily($"{ConfigService.Current.TerminalFontFamily}, Cascadia Code, Consolas, Courier New");
            double termSize = ConfigService.Current.TerminalFontSize;
            var textBrush = ThemeEngine.BrushFromHex(ConfigService.Current.TerminalTextColor);
            var promptBrush = ThemeEngine.BrushFromHex(ConfigService.Current.TerminalPromptColor);
            _cachedTextBrush = textBrush;
            _cachedPromptBrush = promptBrush;
            _cachedErrorBrush = ThemeEngine.BrushFromHex(ConfigService.Current.TerminalErrorColor);

            TxtHeader.Foreground = fg;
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
            TxtPrompt.FontFamily = termFont;
            TxtPrompt.FontSize = termSize;
            TxtPrompt.Foreground = promptBrush;

            UpdateColorBtn(BtnTermTextColor, "Text", ConfigService.Current.TerminalTextColor);
            UpdateColorBtn(BtnTermPromptColor, "Prompt", ConfigService.Current.TerminalPromptColor);
            UpdateColorBtn(BtnTermErrorColor, "Error", ConfigService.Current.TerminalErrorColor);

            foreach (var b in new[] { BtnRefreshWsl, BtnWslService, BtnSplitPane, BtnRestartSession, BtnOpenExternal, BtnClear, BtnClose, BtnTermResetStyle, BtnFontDec, BtnFontInc, BtnNewTab, BtnFolderBookmarks })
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
            TxtSplitCommand.Foreground = textBrush;
            TxtSplitCommand.CaretBrush = promptBrush;
            TxtSplitCommand.BorderBrush = ThemeEngine.BorderBrush;
            BtnRun.Background = ThemeEngine.AccentBrush;
            BtnRun.Foreground = ThemeEngine.ContrastOnAccentBrush;

            UpdateShellButtons();

            string key = GetActiveSessionKey();
            if (_sessions.TryGetValue(key, out var session))
                RenderFullBuffer(session.Buffer.ToString());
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
            btn.Background = active ? ThemeEngine.AccentBrush : Brushes.Transparent;
            btn.Foreground = active ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            btn.BorderBrush = Brushes.Transparent;
        }

        private static string? PickColorHex(string initialHex)
        {
            var c = ThemeEngine.ParseColor(initialHex);
            using var dlg = new System.Windows.Forms.ColorDialog
            {
                FullOpen = true,
                Color = System.Drawing.Color.FromArgb(c.R, c.G, c.B)
            };
            return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK
                ? $"#{dlg.Color.R:X2}{dlg.Color.G:X2}{dlg.Color.B:X2}"
                : null;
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
            ConfigService.Current.TerminalFontFamily = "Cascadia Code";
            ConfigService.Current.TerminalFontSize = 12.5;
            ConfigService.Current.TerminalTextColor = "#E2E8F0";
            ConfigService.Current.TerminalPromptColor = "#38BDF8";
            ConfigService.Current.TerminalErrorColor = "#FB7185";
            ConfigService.Current.TerminalSchemeName = "Grouvya Dark";
            ConfigService.Current.TerminalOpacityPercent = 100;
            ConfigService.Save();
            InitStylePickers();
            ApplyTheme();
        }

        private void SendCommandToActiveSession()
        {
            string cmd = TxtCommand.Text;
            if (string.IsNullOrWhiteSpace(cmd)) return;

            TxtCommand.Text = "";
            _history.Add(cmd);
            _historyIndex = _history.Count;

            string key = GetActiveSessionKey();
            if (!_sessions.TryGetValue(key, out var session) || session.Process == null || session.Process.HasExited)
            {
                SwitchToActiveSession();
                session = _sessions[key];
            }

            AppendToSession(key, session, $"{TxtPrompt.Text} {cmd}");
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

        private void TxtCommand_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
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

        private void BtnRefreshWsl_Click(object sender, RoutedEventArgs e)
        {
            LoadWslDistros();
            if (_currentShell == ShellKind.Wsl) SwitchToActiveSession();
        }

        private void BtnWslService_Click(object sender, RoutedEventArgs e)
        {
            bool ok = WslService.EnsureServiceRunning();
            LoadWslDistros();
            if (ok && _currentShell == ShellKind.Wsl) SwitchToActiveSession();
            TxtCommand.Focus();
        }

        private void BtnRestartSession_Click(object sender, RoutedEventArgs e)
        {
            string key = GetActiveSessionKey();
            if (_sessions.TryGetValue(key, out var old))
            {
                old.Dispose();
                _sessions.Remove(key);
            }
            SwitchToActiveSession();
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
                        FileName = "cmd.exe",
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
            void AddJump(string label, string dir)
            {
                var mi = new MenuItem { Header = label };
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
            AddJump("User Profile", user);
            AddJump("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            AddJump("Downloads", Path.Combine(user, "Downloads"));
            AddJump("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            menu.Items.Add(new Separator());
            var miBrowse = new MenuItem { Header = "Browse Folder..." };
            miBrowse.Click += (_, _) =>
            {
                using var dlg = new System.Windows.Forms.FolderBrowserDialog();
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    TxtCommand.Text = $"cd \"{dlg.SelectedPath}\"";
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
                var lbl = new TextBlock
                {
                    Text = $"Tab {id}",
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
                chip.MouseLeftButtonUp += (_, _) =>
                {
                    _activeTabId = tabCopy;
                    RenderTabsBar();
                    SwitchToActiveSession();
                    TxtCommand.Focus();
                };
                TabsBar.Children.Add(chip);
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
                string joined = string.Join(" ", files.Select(f => f.Contains(' ') ? $"\"{f}\"" : f));
                TxtCommand.Text = string.IsNullOrWhiteSpace(TxtCommand.Text) ? joined : $"{TxtCommand.Text} {joined}";
                TxtCommand.CaretIndex = TxtCommand.Text.Length;
                TxtCommand.Focus();
                e.Handled = true;
            }
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Hide();
    }
}
