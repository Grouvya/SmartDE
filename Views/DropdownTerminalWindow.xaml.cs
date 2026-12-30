using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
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
        private const double ReadabilityFontScale = 1.25;
        private enum ShellKind { PowerShell, Cmd, Wsl }

        private sealed class PendingShellOutput(bool isError, string text)
        {
            public bool IsError { get; } = isError;
            public StringBuilder Text { get; } = new(text);
        }

        private sealed class ShellSession : IDisposable
        {
            public Process? Process { get; set; }
            public StringBuilder Buffer { get; } = new();
            public bool OutputPaused { get; set; }
            public bool CommandRunning { get; set; }
            public bool IsBeingCancelled { get; set; }
            public bool CommandHadErrorOutput { get; set; }
            public DateTime CommandStartedAt { get; set; }
            public TimeSpan LastCommandDuration { get; set; }
            public DateTime LastCommandFinishedAt { get; set; }
            public object PendingOutputSync { get; } = new();
            public List<PendingShellOutput> PendingOutput { get; } = new();
            public int PendingOutputLength { get; set; }
            public bool OutputDispatchQueued { get; set; }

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

        private sealed class SplitShellSession : IDisposable
        {
            public Process? Process { get; set; }
            public StringBuilder Buffer { get; } = new();
            public object PendingOutputSync { get; } = new();
            public StringBuilder PendingOutput { get; } = new();
            public bool OutputDispatchQueued { get; set; }
            public ShellKind Shell { get; init; }
            public string Distro { get; init; } = "";
            public void Dispose()
            {
                try { if (Process != null && !Process.HasExited) Process.Kill(entireProcessTree: true); } catch { }
                try { Process?.Dispose(); } catch { }
                Process = null;
            }
        }

        private sealed record ClosedTerminalTab(ShellKind Shell, string Distro, string Name, string WorkingDirectory,
            string WslWorkingDirectory, bool SplitEnabled, ShellKind SplitShell, string SplitDistro, double SplitRatio,
            double SplitFontSize, string SplitWorkingDirectory, string SplitWslWorkingDirectory);
        private sealed record OutputFindResult(int Index, int TabId, string Preview);
        private sealed class TerminalHistoryEntry
        {
            public string Command { get; set; } = "";
            public ShellKind Shell { get; set; }
            public string Distro { get; set; } = "";
            public int TabId { get; set; }
            public DateTime UsedAt { get; set; }
            public bool IsPinned { get; set; }
        }
        private sealed record TerminalHistoryListItem(string Command, string Display, bool IsPinned);
        private sealed class TerminalProfileSnapshot
        {
            public string Name { get; set; } = "";
            public ShellKind Shell { get; set; }
            public string Distro { get; set; } = "";
            public string WorkingDirectory { get; set; } = "";
            public string WslWorkingDirectory { get; set; } = "";
            public bool SplitEnabled { get; set; }
            public ShellKind SplitShell { get; set; }
            public string SplitDistro { get; set; } = "";
            public string SplitWorkingDirectory { get; set; } = "";
            public string SplitWslWorkingDirectory { get; set; } = "";
            public double SplitRatio { get; set; } = 0.5;
            public double SplitFontSize { get; set; } = 12;
        }

        private ConPtyTerminalSession? _interactiveSession;
        private int _interactiveTabId;
        private int _interactiveRenderQueued;
        private VirtualTerminalScreen? _interactiveScreen;
        private CancellationTokenSource? _interactiveReadCts;
        private bool _interactiveMode;
        private bool _rawInputMode;
        private bool _autoEnteredRawInput;
        private bool _suppressAutoRawInputForRun;
        private VirtualTerminalScreen? _rawInputScreen;
        private string _rawSavedCommand = "";
        private string _rawSavedPrompt = "";
        private bool _rawWasPasswordInput;
        private readonly System.Windows.Threading.DispatcherTimer _commandClock = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly System.Windows.Threading.DispatcherTimer _cursorBlinkTimer = new() { Interval = TimeSpan.FromMilliseconds(530) };
        private bool _cursorBlinkOn = true;

        private sealed class TerminalWorkspaceSnapshot
        {
            public bool RestoreOnStartup { get; set; } = true;
            public bool WasRunning { get; set; }
            // Migration compatibility for the combined 19.9.191 setting.
            public bool PersistTerminalText { get; set; }
            public bool PersistScrollback { get; set; }
            public bool PersistDraftCommand { get; set; }
            public string StagedCommand { get; set; } = "";
            public int ActiveTabId { get; set; } = 1;
            public int NextTabId { get; set; } = 2;
            public List<TerminalTabSnapshot> Tabs { get; set; } = new();
        }

        private sealed class TerminalTabSnapshot
        {
            public int Id { get; set; }
            public string Name { get; set; } = "";
            public ShellKind Shell { get; set; }
            public string Distro { get; set; } = "";
            public string WorkingDirectory { get; set; } = "";
            public string WslWorkingDirectory { get; set; } = "";
            public bool SplitEnabled { get; set; }
            public ShellKind SplitShell { get; set; } = ShellKind.Cmd;
            public string SplitDistro { get; set; } = "";
            public double SplitRatio { get; set; } = 0.5;
            public string Scrollback { get; set; } = "";
            public double SplitFontSize { get; set; } = 12;
            public string SplitWorkingDirectory { get; set; } = "";
            public string SplitWslWorkingDirectory { get; set; } = "";
        }

        private ShellKind _currentShell = ShellKind.PowerShell;
        private string _selectedWslDistro = "";
        private int _activeTabId = 1;
        private int _nextTabId = 2;
        private readonly List<int> _tabIds = new() { 1 };
        private readonly Dictionary<int, string> _tabNames = new();
        private readonly Dictionary<int, ShellKind> _tabShells = new() { [1] = ShellKind.PowerShell };
        private readonly Dictionary<int, string> _tabDistros = new() { [1] = "" };
        private readonly Dictionary<int, string> _tabWorkingDirectories = new() { [1] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        private readonly Dictionary<int, string> _tabWslWorkingDirectories = new();
        private readonly HashSet<int> _splitEnabledTabs = new();
        private readonly Dictionary<int, ShellKind> _splitShells = new();
        private readonly Dictionary<int, string> _splitDistros = new();
        private readonly Dictionary<int, double> _splitRatios = new();
        private readonly Dictionary<int, double> _splitFontSizes = new();
        private readonly Dictionary<int, string> _splitWorkingDirectories = new();
        private readonly Dictionary<int, string> _splitWslWorkingDirectories = new();
        private readonly Stack<ClosedTerminalTab> _closedTabs = new();
        private readonly List<(int TabId, int Start, int Length)> _outputFindMatches = new();
        private readonly Dictionary<int, string> _outputFindSources = new();
        private int _outputFindIndex = -1;
        private bool _copySelectionAutomatically;
        private bool _restoreLastSession = true;
        private bool _persistScrollback;
        private bool _persistDraftCommand;
        private TerminalWorkspaceSnapshot? _pendingRecoverySnapshot;
        private readonly Dictionary<int, string> _restoredScrollback = new();
        private bool _updatingSplitPickers;
        private DateTime _lastDeactivatedUtc = DateTime.MinValue;
        private readonly Dictionary<string, ShellSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, SplitShellSession> _splitSessions = new();
        private readonly List<string> _history = new();
        private readonly List<TerminalHistoryEntry> _historyEntries = new();
        private readonly List<TerminalProfileSnapshot> _terminalProfiles = new();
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
            Loaded += (_, _) => HandlePendingRecovery();
            _activeParagraph = new Paragraph();
            TxtOutput.Document.Blocks.Clear();
            TxtOutput.Document.Blocks.Add(_activeParagraph);

            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            Deactivated += (_, _) => { if (_suppressDeactivateHide) return; _lastDeactivatedUtc = DateTime.UtcNow; Hide(); };
            Application.Current.Exit += (_, _) => { SaveTerminalWorkspace(cleanExit: true); DisposeAllSessions(); };
            _commandClock.Tick += (_, _) => UpdateSessionStatus();
            _cursorBlinkTimer.Tick += (_, _) =>
            {
                _cursorBlinkOn = !_cursorBlinkOn;
                if (_rawInputMode && InteractiveOutput.SelectionLength == 0)
                    RenderRawInputScreen();
            };
            var workspaceRecoveryTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            workspaceRecoveryTimer.Tick += (_, _) => SaveTerminalWorkspace();
            workspaceRecoveryTimer.Start();

            InitStylePickers();
            InitSplitShellPicker();
            LoadTerminalHistory();
            LoadTerminalWorkspace();
            LoadTerminalProfiles();
            ApplyTheme();
            UpdateAdminBanner();
            Action themeHandler = ThemeEngine.QueueRefresh(this, () => { ApplyTheme(); UpdateAdminBanner(); });
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) =>
            {
                ThemeEngine.ThemeChanged -= themeHandler;
                _commandClock.Stop();
                _cursorBlinkTimer.Stop();
                workspaceRecoveryTimer.Stop();
            };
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

            // Opacity slider.
            SldTermOpacity.Value = Math.Clamp(ConfigService.Current.TerminalOpacityPercent, 55, 100);

            string[] wslShells = { "Auto", "bash", "zsh", "fish", "tmux" };
            CmbWslShellProfile.Items.Clear();
            foreach (var ws in wslShells) CmbWslShellProfile.Items.Add(ws);
            CmbWslShellProfile.SelectedItem = wslShells.FirstOrDefault(s =>
                s.Equals(ConfigService.Current.WslTerminalShell, StringComparison.OrdinalIgnoreCase)) ?? "Auto";

            _initializingStyle = false;
        }

        private void InitSplitShellPicker()
        {
            _updatingSplitPickers = true;
            try
            {
                CmbSplitShell.ItemsSource = new[] { "Command Prompt", "PowerShell", "WSL" };
                CmbSplitShell.SelectedItem = "Command Prompt";
                CmbSplitDistro.Items.Add("(No WSL distros)");
                CmbSplitDistro.SelectedIndex = 0;
            }
            finally { _updatingSplitPickers = false; }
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
                double factor = Math.Clamp(ConfigService.Current.TerminalOpacityPercent, 55, 100) / 100.0;
                var baseBg = ThemeEngine.GetEffectiveBackgroundColor();
                var consoleBg = new SolidColorBrush(Color.FromArgb(
                    (byte)Math.Clamp((int)Math.Round(255 * factor), 0, 255),
                    baseBg.R, baseBg.G, baseBg.B));
                consoleBg.Freeze();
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
                TxtAdminWarning.Text = "Administrator commands run in a separate window. Your current session stays open.";
                BtnElevateNow.Visibility = Visibility.Visible;
                BtnElevateNow.Background = ThemeEngine.WarningBrush;
                BtnElevateNow.Foreground = ThemeEngine.RelativeLuminance(ThemeEngine.WarningBrush.Color) > 0.179
                    ? Brushes.Black
                    : Brushes.White;
                BtnElevateNow.BorderBrush = ThemeEngine.WarningBrush;
            }
        }

        private void DisposeAllSessions()
        {
            _interactiveReadCts?.Cancel();
            _interactiveSession?.Dispose();
            _interactiveSession = null;
            foreach (var s in _sessions.Values) s.Dispose();
            _sessions.Clear();
            foreach (var s in _splitSessions.Values) s.Dispose();
            _splitSessions.Clear();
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

        private void RestoreActiveTabContext()
        {
            if (_tabShells.TryGetValue(_activeTabId, out var shell))
                _currentShell = shell;
            else
                _tabShells[_activeTabId] = _currentShell;

            if (_tabDistros.TryGetValue(_activeTabId, out var distro))
                _selectedWslDistro = distro;
            else
                _tabDistros[_activeTabId] = _selectedWslDistro;

            _updatingDistros = true;
            try
            {
                if (!string.IsNullOrWhiteSpace(_selectedWslDistro) && CmbWslDistro.Items.Contains(_selectedWslDistro))
                    CmbWslDistro.SelectedItem = _selectedWslDistro;
            }
            finally { _updatingDistros = false; }
        }

        private void LoadWslDistros() => _ = LoadWslDistrosAsync();

        private async Task LoadWslDistrosAsync()
        {
            var (svc, distros) = await Task.Run(() => (WslService.GetServiceStatus(), WslService.GetDistros()));
            _updatingDistros = true;
            try
            {
                var (exists, running, svcName, statusText) = svc;
                TxtWslServiceLabel.Text = exists ? $"{svcName}: {statusText}" : "WSL: Not Found";
                BtnWslService.Foreground = running ? ThemeEngine.SuccessBrush : ThemeEngine.WarningBrush;

                string preferredDistro = _tabShells.GetValueOrDefault(_activeTabId) == ShellKind.Wsl
                    ? _tabDistros.GetValueOrDefault(_activeTabId, _selectedWslDistro)
                    : _selectedWslDistro;
                CmbWslDistro.Items.Clear();
                if (distros.Count == 0)
                {
                    CmbWslDistro.Items.Add("(No WSL distros)");
                    CmbWslDistro.SelectedIndex = 0;
                    if (_tabShells.GetValueOrDefault(_activeTabId) == ShellKind.Wsl)
                    {
                        _selectedWslDistro = "";
                        _tabDistros[_activeTabId] = "";
                    }
                }
                else
                {
                    foreach (var d in distros) CmbWslDistro.Items.Add(d.Name);
                    int idx = string.IsNullOrEmpty(preferredDistro)
                        ? Math.Max(0, distros.FindIndex(d => d.IsDefault))
                        : Math.Max(0, distros.FindIndex(d => d.Name.Equals(preferredDistro, StringComparison.OrdinalIgnoreCase)));
                    CmbWslDistro.SelectedIndex = idx;
                    if (_tabShells.GetValueOrDefault(_activeTabId) == ShellKind.Wsl)
                    {
                        _selectedWslDistro = distros[idx].Name;
                        _tabDistros[_activeTabId] = _selectedWslDistro;
                    }
                }

                _updatingSplitPickers = true;
                try
                {
                    CmbSplitDistro.Items.Clear();
                    if (distros.Count == 0)
                    {
                        CmbSplitDistro.Items.Add("(No WSL distros)");
                        CmbSplitDistro.SelectedIndex = 0;
                    }
                    else
                    {
                        foreach (var distro in distros) CmbSplitDistro.Items.Add(distro.Name);
                        string preferredSplitDistro = _splitDistros.GetValueOrDefault(_activeTabId, _selectedWslDistro);
                        int splitIndex = distros.FindIndex(d => d.Name.Equals(preferredSplitDistro, StringComparison.OrdinalIgnoreCase));
                        if (splitIndex < 0) splitIndex = Math.Max(0, distros.FindIndex(d => d.IsDefault));
                        CmbSplitDistro.SelectedIndex = splitIndex;
                        _splitDistros[_activeTabId] = distros[splitIndex].Name;
                    }
                }
                finally { _updatingSplitPickers = false; }
            }
            finally
            {
                _updatingDistros = false;
            }
        }

        private void SwitchToActiveSession()
        {
            if (_rawInputMode) ExitRawInputMode();
            RestoreActiveTabContext();
            UpdateShellButtons();
            bool showInteractiveConsole = _interactiveMode && _interactiveTabId == _activeTabId;
            InteractiveConsoleBorder.Visibility = showInteractiveConsole ? Visibility.Visible : Visibility.Collapsed;
            ConsoleBorder.Visibility = showInteractiveConsole ? Visibility.Collapsed : Visibility.Visible;
            string key = GetActiveSessionKey();
            if (!_sessions.TryGetValue(key, out var session) || session.Process == null || session.Process.HasExited)
            {
                session?.Dispose();
                session = StartSession(key);
                _sessions[key] = session;
                if (_persistScrollback && _restoredScrollback.Remove(_activeTabId, out var restoredText) && !string.IsNullOrWhiteSpace(restoredText))
                    session.Buffer.Insert(0, restoredText + "\n--- Restored scrollback; shell process started fresh ---\n");
            }

            RenderFullBuffer(session.Buffer.ToString());
            UpdatePauseOutputButton();
            int tailLen = Math.Min(160, session.Buffer.Length);
            string tail = tailLen > 0 ? TokenRegex.Replace(session.Buffer.ToString(session.Buffer.Length - tailLen, tailLen), "") : "";
            SetPasswordInputMode(PasswordPromptRegex.IsMatch(tail));
            UpdateSplitPaneForActiveTab();
            UpdateSessionStatus();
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
                    WorkingDirectory = _tabWorkingDirectories.TryGetValue(_activeTabId, out var tabDirectory) && IsUsableLocalWorkingDirectory(tabDirectory)
                        ? tabDirectory
                        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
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
                    string guiEnv = "export DISPLAY=\"${DISPLAY:-:0}\"; export WAYLAND_DISPLAY=\"${WAYLAND_DISPLAY:-wayland-0}\"; [ -d /mnt/wslg/runtime-dir ] && export XDG_RUNTIME_DIR=\"${XDG_RUNTIME_DIR:-/mnt/wslg/runtime-dir}\"; ";
                    string distroLaunchDirectory = "";
                    string wslWorkingDirectory = _tabWslWorkingDirectories.GetValueOrDefault(_activeTabId, "");
                    if (string.IsNullOrWhiteSpace(wslWorkingDirectory) && _tabWorkingDirectories.TryGetValue(_activeTabId, out var windowsDirectory) && IsUsableLocalWorkingDirectory(windowsDirectory))
                    {
                        var (_, convertedDirectory) = WslService.WindowsPathToWsl(windowsDirectory);
                        wslWorkingDirectory = convertedDirectory;
                    }
                    if (!string.IsNullOrWhiteSpace(wslWorkingDirectory))
                        distroLaunchDirectory = WslCdCommand(wslWorkingDirectory) + " 2>/dev/null || true; ";
                    string wslLaunchCmd = distroLaunchDirectory + (preset switch
                    {
                        "tmux" => guiEnv + "if command -v python3 >/dev/null 2>&1; then exec python3 -c 'import shutil,pty; pty.spawn([\"tmux\",\"new\",\"-A\",\"-s\",\"smartde\"])' ; else exec tmux new -A -s smartde; fi",
                        "bash" or "zsh" or "fish" => guiEnv + $"if command -v python3 >/dev/null 2>&1; then exec python3 -c 'import shutil,pty; pty.spawn(shutil.which(\"{preset}\") or \"/bin/bash\")'; else exec {preset}; fi",
                        _ => guiEnv + "if command -v python3 >/dev/null 2>&1; then exec python3 -c 'import shutil,pty; pty.spawn(shutil.which(\"fish\") or shutil.which(\"bash\") or \"/bin/sh\")'; elif command -v script >/dev/null 2>&1; then exec script -qefc /bin/bash /dev/null; else exec /bin/bash -i; fi"
                    });
                    psi.ArgumentList.Add(wslLaunchCmd);
                }
                else
                {
                    psi.Arguments = args;
                }

                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                proc.Exited += (_, _) =>
                {
                    if (!App.IsShuttingDown && !session.IsBeingCancelled)
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (session.CommandRunning)
                            {
                                session.LastCommandDuration = session.CommandStartedAt == DateTime.MinValue
                                    ? TimeSpan.Zero
                                    : DateTime.UtcNow - session.CommandStartedAt;
                                session.LastCommandFinishedAt = DateTime.UtcNow;
                                session.CommandStartedAt = DateTime.MinValue;
                            }
                            session.CommandRunning = false;
                            if (_rawInputMode) ExitRawInputMode();
                            AppendChunkToSession(key, session, $"\n--- {key} session exited ---\n");
                            if (GetActiveSessionKey().Equals(key, StringComparison.OrdinalIgnoreCase))
                            {
                                TxtSessionBannerTitle.Text = "The shell session ended.";
                                TxtSessionBannerTitle.Foreground = ThemeEngine.DangerBrush;
                                SessionExitedBanner.Visibility = Visibility.Visible;
                                UpdateSessionStatus();
                            }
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
        private static readonly Regex OutputLinkRegex = new(@"(?<quoted>[""'](?:[A-Za-z]:\\|\\\\)[^""'\r\n]{1,255}[""'])|(?<url>https?://[^\s<>""']+)|(?<pathline>(?:[A-Za-z]:\\|\\\\)[^\r\n<>""']+?:(?:line\s*)?\d+(?::\d+)?(?=\s|$))|(?<wslpath>(?<![\w/])/(?:home|mnt|tmp|var|etc|opt|usr|root|workspaces)/[^\s<>""']+)|(?<path>(?:[A-Za-z]:\\|\\\\)[^\s<>""']+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex PasswordPromptRegex = new(@"(?:password|passphrase|enter\s+pin|\[sudo\][^\n]*):\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex PromptEndRegex = new(@"(?:^|[\r\n])(?:PS .+>|[A-Za-z]:\\[^>\r\n]*>|[^\s\r\n]+[$#]|[^@\s\r\n]+@[^\s\r\n]+\s+[^\r\n>]+>|❯)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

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
                            QueueSessionOutput(key, session, text, isErr);
                        }
                    }
                }
            }
            catch { }
        }

        private void QueueSessionOutput(string key, ShellSession session, string text, bool isErr)
        {
            bool queueDispatch = false;
            lock (session.PendingOutputSync)
            {
                if (session.PendingOutput.Count > 0 && session.PendingOutput[^1].IsError == isErr)
                    session.PendingOutput[^1].Text.Append(text);
                else
                    session.PendingOutput.Add(new PendingShellOutput(isErr, text));
                session.PendingOutputLength += text.Length;
                while (session.PendingOutputLength > 80000 && session.PendingOutput.Count > 0)
                {
                    var oldest = session.PendingOutput[0];
                    int remove = Math.Min(oldest.Text.Length, session.PendingOutputLength - 60000);
                    oldest.Text.Remove(0, remove);
                    session.PendingOutputLength -= remove;
                    if (oldest.Text.Length == 0) session.PendingOutput.RemoveAt(0);
                }
                if (!session.OutputDispatchQueued)
                {
                    session.OutputDispatchQueued = true;
                    queueDispatch = true;
                }
            }
            if (!queueDispatch) return;
            try { Dispatcher.BeginInvoke(() => DrainSessionOutput(key, session), System.Windows.Threading.DispatcherPriority.Background); }
            catch { lock (session.PendingOutputSync) { session.OutputDispatchQueued = false; } }
        }

        private void DrainSessionOutput(string key, ShellSession session)
        {
            PendingShellOutput[] chunks;
            lock (session.PendingOutputSync)
            {
                chunks = session.PendingOutput.ToArray();
                session.PendingOutput.Clear();
                session.PendingOutputLength = 0;
                session.OutputDispatchQueued = false;
            }
            foreach (var chunk in chunks)
                AppendChunkToSession(key, session, chunk.Text.ToString(), chunk.IsError);
        }

        private void AppendToSession(string key, ShellSession session, string line)
            => AppendChunkToSession(key, session, line + "\n");

        internal static bool? AlternateScreenChange(StringBuilder buffer, int chunkLength)
        {
            // A control sequence may span two reads. Only consider sequences ending in this read.
            int boundary = Math.Max(0, buffer.Length - chunkLength);
            int start = Math.Max(0, boundary - 7);
            string recent = buffer.ToString(start, buffer.Length - start);
            int last = -1;
            bool? result = null;
            foreach (string marker in AlternateScreenMarkers)
            {
                int at = recent.LastIndexOf(marker, StringComparison.Ordinal);
                if (at <= last || start + at + marker.Length <= boundary) continue;
                last = at;
                result = marker[^1] == 'h';
            }
            return result;
        }

        private static readonly string[] AlternateScreenMarkers =
            { "\x1b[?1049h", "\x1b[?1047h", "\x1b[?47h", "\x1b[?1049l", "\x1b[?1047l", "\x1b[?47l" };

        private static bool ContainsTuiScreenSequence(string tail)
        {
            return tail.Contains("Package configuration", StringComparison.OrdinalIgnoreCase)
                || (tail.Contains("<Ok>", StringComparison.OrdinalIgnoreCase) && tail.Contains("<Cancel>", StringComparison.OrdinalIgnoreCase))
                || (tail.Contains("<Yes>", StringComparison.OrdinalIgnoreCase) && tail.Contains("<No>", StringComparison.OrdinalIgnoreCase))
                || (tail.Contains('┌') && tail.Contains('┘'));
        }

        private void AppendChunkToSession(string key, ShellSession session, string chunk, bool isErr = false)
        {
            if (session.IsBeingCancelled) return;
            session.Buffer.Append(chunk);
            if (session.Buffer.Length > 80000)
                session.Buffer.Remove(0, session.Buffer.Length - 60000);

            bool isActiveSession = GetActiveSessionKey().Equals(key, StringComparison.OrdinalIgnoreCase);
            bool wasRawInputMode = isActiveSession && _rawInputMode;
            int tailLen = Math.Min(160, session.Buffer.Length);
            string tail = TokenRegex.Replace(session.Buffer.ToString(session.Buffer.Length - tailLen, tailLen), "");
            if (session.CommandRunning && isErr) session.CommandHadErrorOutput = true;
            bool? screenChange = isActiveSession && _currentShell == ShellKind.Wsl
                ? AlternateScreenChange(session.Buffer, chunk.Length) : null;
            bool inTui = screenChange ?? (isActiveSession && _rawInputScreen?.InAlternateScreen == true);
            if (session.CommandRunning && !inTui && PromptEndRegex.IsMatch(tail))
            {
                session.CommandRunning = false;
                session.LastCommandDuration = session.CommandStartedAt == DateTime.MinValue
                    ? TimeSpan.Zero
                    : DateTime.UtcNow - session.CommandStartedAt;
                session.LastCommandFinishedAt = DateTime.UtcNow;
                session.CommandStartedAt = DateTime.MinValue;
                if (isActiveSession) _suppressAutoRawInputForRun = false;
                if (isActiveSession && _rawInputMode) ExitRawInputMode();
                if (isActiveSession) UpdateSessionStatus();
            }
            if (!isActiveSession) return;
            if (wasRawInputMode && !_rawInputMode) return;
            if (_rawInputMode)
            {
                _rawInputScreen?.Feed(chunk);
                if (_autoEnteredRawInput && screenChange == false)
                {
                    ExitRawInputMode();
                    return;
                }
                RenderRawInputScreen();
                return;
            }
            if (_currentShell == ShellKind.Wsl && session.CommandRunning && !_suppressAutoRawInputForRun &&
                (screenChange ?? ContainsTuiScreenSequence(tail)))
            {
                _autoEnteredRawInput = true;
                ToggleRawInputMode(true);
                return;
            }
            SetPasswordInputMode(PasswordPromptRegex.IsMatch(tail));
            if (session.OutputPaused) return;

            AppendAnsiColoredText(chunk, isErr);
            OutputScroll.ScrollToEnd();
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

            int cursor = 0;
            foreach (Match match in OutputLinkRegex.Matches(segment))
            {
                if (match.Index > cursor)
                    AppColorEmojiService.AppendColoredInlines(_activeParagraph.Inlines, segment[cursor..match.Index], TxtOutput.FontSize, brush, weight);

                string display = match.Value;
                int matchedLength = match.Length;
                bool isUrl = match.Groups["url"].Success;
                bool isLinePath = match.Groups["pathline"].Success;
                bool isQuotedPath = match.Groups["quoted"].Success;
                if (!isUrl && !isLinePath && !isQuotedPath && match.Groups["path"].Success &&
                    FindLongestExistingPathAt(segment, match.Index) is (string existingPath, int existingLength) && existingLength > display.Length)
                {
                    display = existingPath;
                    matchedLength = existingLength;
                }
                string target = match.Groups["quoted"].Success ? display.Trim('"', '\'') : display;
                if (isLinePath)
                    target = Regex.Replace(target, @":(?:line\s*)?\d+(?::\d+)?$", "", RegexOptions.IgnoreCase);
                if (isUrl)
                    target = target.TrimEnd(')', ']', '}', ',', '.', ';', '!');

                if (isUrl && Uri.TryCreate(target, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    var link = new Hyperlink(new Run(target))
                    {
                        NavigateUri = uri,
                        Foreground = ThemeEngine.AccentBrush,
                        ToolTip = "Open link in browser"
                    };
                    link.RequestNavigate += OutputHyperlink_RequestNavigate;
                    _activeParagraph.Inlines.Add(link);
                    if (target.Length < display.Length)
                        AppColorEmojiService.AppendColoredInlines(_activeParagraph.Inlines, display[target.Length..], TxtOutput.FontSize, brush, weight);
                }
                else if (!isUrl)
                {
                    var link = new Hyperlink(new Run(display))
                    {
                        Foreground = ThemeEngine.AccentBrush,
                        ToolTip = isLinePath ? $"Open {target} at the reported line" : $"Open {target}"
                    };
                    link.Tag = isLinePath ? display : target;
                    link.Click += OutputPathHyperlink_Click;
                    _activeParagraph.Inlines.Add(link);
                }
                else
                    AppColorEmojiService.AppendColoredInlines(_activeParagraph.Inlines, display, TxtOutput.FontSize, brush, weight);

                cursor = match.Index + matchedLength;
            }
            if (cursor < segment.Length)
                AppColorEmojiService.AppendColoredInlines(_activeParagraph.Inlines, segment[cursor..], TxtOutput.FontSize, brush, weight);
        }

        private static (string Path, int Length)? FindLongestExistingPathAt(string text, int start)
        {
            int end = text.IndexOfAny(new[] { '\r', '\n', '<', '>', '"', '\'' }, start);
            if (end < 0) end = Math.Min(text.Length, start + 260);
            else end = Math.Min(end, start + 260);
            while (end > start)
            {
                string candidate = text[start..end].TrimEnd(',', ';', ')', ']', '}');
                string expanded = Environment.ExpandEnvironmentVariables(candidate);
                if (File.Exists(expanded) || Directory.Exists(expanded))
                    return (candidate, candidate.Length);
                int boundary = text.LastIndexOfAny(new[] { ' ', '\t' }, Math.Max(start, end - 1), end - start);
                if (boundary <= start) break;
                end = boundary;
            }
            return null;
        }

        private void OutputHyperlink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            if (e.Uri.Scheme is "http" or "https")
            {
                try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
                catch (Exception ex) { NotificationService.AddToast("Terminal", "Could not open link", ex.Message); }
            }
            e.Handled = true;
        }

        private void OutputPathHyperlink_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Hyperlink { Tag: string path }) return;
            Match lineLocation = Regex.Match(path, @"^(?<file>.+?):(?:line\s*)?(?<line>\d+)(?::(?<column>\d+))?$", RegexOptions.IgnoreCase);
            string? lineTarget = lineLocation.Success ? lineLocation.Groups["file"].Value : null;
            string? lineNumber = lineLocation.Success ? lineLocation.Groups["line"].Value : null;
            if (lineLocation.Success) path = lineTarget!;
            if (_currentShell == ShellKind.Wsl && path.StartsWith('/', StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(_selectedWslDistro))
                path = $@"\\wsl.localhost\{_selectedWslDistro}" + path.Replace('/', '\\');
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                NotificationService.AddToast("Terminal", "Path not found", path);
                return;
            }
            if (lineNumber != null && File.Exists(path) && ResolveExecutableOnPath("code") is string codePath)
            {
                try
                {
                    var psi = new ProcessStartInfo { FileName = codePath, UseShellExecute = false };
                    psi.ArgumentList.Add("--goto");
                    psi.ArgumentList.Add($"{path}:{lineNumber}");
                    Process.Start(psi);
                    return;
                }
                catch { }
            }
            try { Win32ShellService.Launch(path, displayName: path); }
            catch (Exception ex) { NotificationService.AddToast("Terminal", "Could not open path", ex.Message); }
        }

        private static void ApplySgrCodes(string codes, Brush defaultBrush, ref Brush brush, ref FontWeight weight)
        {
            if (string.IsNullOrEmpty(codes))
            {
                brush = defaultBrush;
                weight = FontWeights.Normal;
                return;
            }

            Color bgCol = ThemeEngine.GetEffectiveBackgroundColor();

            static Color GetDefaultAnsiColor(int index) => index switch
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

            static Color Ansi256ToColor(int index)
            {
                index = Math.Clamp(index, 0, 255);
                if (index < 16) return GetDefaultAnsiColor(index);
                if (index < 232)
                {
                    int n = index - 16;
                    byte[] steps = { 0, 95, 135, 175, 215, 255 };
                    return Color.FromRgb(steps[n / 36], steps[(n / 6) % 6], steps[n % 6]);
                }
                byte g = (byte)(8 + (index - 232) * 10);
                return Color.FromRgb(g, g, g);
            }

            static SolidColorBrush ReadableBrush(Color raw, Color bg, double minContrast = 4.2)
            {
                var safe = ThemeEngine.ContrastRatio(bg, raw) >= minContrast
                    ? raw
                    : ThemeEngine.SubtractFromBackground(bg, minContrast);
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
                    // Standard 16 ANSI colours with automatic contrast guard against the active background.
                    case 30: case 31: case 32: case 33:
                    case 34: case 35: case 36: case 37:
                        brush = ReadableBrush(GetDefaultAnsiColor(c - 30), bgCol, c == 30 ? 3.0 : 4.2);
                        break;
                    case 90: case 91: case 92: case 93:
                    case 94: case 95: case 96: case 97:
                        brush = ReadableBrush(GetDefaultAnsiColor(c - 90 + 8), bgCol, c == 90 ? 3.4 : 4.5);
                        break;
                    case 38:
                        if (i + 2 < parts.Length && parts[i + 1] == "5" &&
                            int.TryParse(parts[i + 2], out int idx256))
                        {
                            brush = ReadableBrush(Ansi256ToColor(idx256), bgCol, 4.2);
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
            if (ConfigService.IsTemporaryTest && _currentShell != ShellKind.Wsl)
                return _currentShell == ShellKind.Cmd
                    ? (Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/D /Q")
                    : (Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), "-NoLogo -NoProfile -NoExit");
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
            var localConsoleBg = AdaptiveTextService.GetEffectiveLocalBackground(ConsoleBorder);
            if (textBrush is SolidColorBrush tScb && ThemeEngine.ContrastRatio(localConsoleBg, tScb.Color) < 4.5)
            {
                var adapted = new SolidColorBrush(AdaptiveTextService.GetComplementaryTextColor(localConsoleBg));
                adapted.Freeze();
                textBrush = adapted;
            }
            if (promptBrush is SolidColorBrush pScb && ThemeEngine.ContrastRatio(localConsoleBg, pScb.Color) < 3.5)
            {
                var adapted = new SolidColorBrush(AdaptiveTextService.GetComplementaryTextColor(localConsoleBg));
                adapted.Freeze();
                promptBrush = adapted;
            }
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
            LblFont.Foreground = ThemeEngine.TextSecondaryBrush;
            LblTermOpacity.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtOutput.FontFamily = termFont;
            TxtOutput.FontSize = termSize * ReadabilityFontScale;
            TxtOutput.Foreground = textBrush;
            TxtCommand.FontFamily = termFont;
            TxtCommand.FontSize = termSize * ReadabilityFontScale;
            TxtCommand.Foreground = textBrush;
            TxtCommand.CaretBrush = promptBrush;
            TxtPassword.FontFamily = termFont;
            TxtPassword.FontSize = termSize * ReadabilityFontScale;
            TxtPassword.Foreground = textBrush;
            TxtPassword.CaretBrush = promptBrush;
            TxtPrompt.FontFamily = termFont;
            TxtPrompt.FontSize = termSize * ReadabilityFontScale;
            TxtPrompt.Foreground = promptBrush;

            UpdateColorBtn(BtnTermTextColor, "Text", ConfigService.Current.TerminalTextColor);
            UpdateColorBtn(BtnTermPromptColor, "Prompt", ConfigService.Current.TerminalPromptColor);
            UpdateColorBtn(BtnTermErrorColor, "Error", ConfigService.Current.TerminalErrorColor);

            IconPauseOutput.Source = EmptyStateCard.GetIcon(_sessions.TryGetValue(GetActiveSessionKey(), out var activeSession) && activeSession.OutputPaused ? "fm-play.png" : "fm-pause.png");
            foreach (var b in new[] { BtnRefreshWsl, BtnWslService, BtnSplitPane, BtnRestartSession, BtnCancelCommand, BtnRawInput, BtnCopyCommand, BtnOpenExternal, BtnCopyOutput, BtnSaveOutput, BtnHistory, BtnFindOutput, BtnPauseOutput, BtnClear, BtnClose, BtnTermResetStyle, BtnFontDec, BtnFontInc, BtnNewTab, BtnNewTabMenu, BtnFolderBookmarks, BtnSetWorkingDirectory, BtnHistoryClear })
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
            CmbSplitShell.Background = ThemeEngine.SurfaceBrush;
            CmbSplitShell.Foreground = ThemeEngine.TextBrush;
            CmbSplitShell.BorderBrush = ThemeEngine.BorderBrush;
            CmbSplitDistro.Background = ThemeEngine.SurfaceBrush;
            CmbSplitDistro.Foreground = ThemeEngine.TextBrush;
            CmbSplitDistro.BorderBrush = ThemeEngine.BorderBrush;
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
            OutputFindBorder.Background = ThemeEngine.BgBrush;
            OutputFindBorder.BorderBrush = ThemeEngine.BorderBrush;
            TxtOutputFind.Background = ThemeEngine.SurfaceBrush;
            TxtOutputFind.Foreground = ThemeEngine.TextBrush;
            TxtOutputFind.CaretBrush = ThemeEngine.AccentBrush;
            TxtOutputFind.BorderBrush = ThemeEngine.BorderBrush;
            foreach (var button in OutputFindBorder.Child is Grid findGrid ? findGrid.Children.OfType<Button>() : Enumerable.Empty<Button>())
            {
                button.Background = ThemeEngine.SurfaceBrush;
                button.Foreground = ThemeEngine.TextBrush;
                button.BorderBrush = ThemeEngine.BorderBrush;
            }
            TxtHistorySearch.Background = ThemeEngine.SurfaceBrush;
            TxtHistorySearch.Foreground = ThemeEngine.TextBrush;
            TxtHistorySearch.BorderBrush = ThemeEngine.BorderBrush;
            LstHistory.Foreground = ThemeEngine.TextBrush;

            UpdateShellButtons();
            UpdatePauseOutputButton();
            UpdateSessionStatus();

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
            sp.Children.Add(new TextBlock { Text = label, FontSize = 13.75 });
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
            BtnSetWorkingDirectory.ToolTip = $"Choose or change this tab's working folder\nCurrent: {_tabWorkingDirectories.GetValueOrDefault(_activeTabId, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))}";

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
            stack.Children.Add(new TextBlock { Text = "Terminal color", FontSize = 18.75, FontWeight = FontWeights.Bold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(0, 0, 0, 10) });

            var inputRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var swatch = new Border { Width = 34, Height = 32, CornerRadius = new CornerRadius(7), BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 0) };
            var tbHex = new TextBox
            {
                Text = initialHex,
                FontFamily = new FontFamily("IBM Plex Mono, Cascadia Mono, Consolas"),
                FontSize = 16.25,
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
            var cancelBtn = new Button { Content = MakeTermBtnContent("Cancel", "fm-close.png", 11), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
            var applyBtn = new Button { Content = MakeTermBtnContent("Apply", "fm-check.png", 11), Padding = new Thickness(16, 6, 16, 6), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderThickness = new Thickness(0), FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand };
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

            if (isPassword) SetPasswordInputMode(false);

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
                    TxtCommand.Text = "";
                    RecordHistoryCommand(cmd);
                    AppendToSession(key, session, $"{TxtPrompt.Text} {cmd}");
                    if (standaloneKill)
                        AppendToSession(key, session, "Violence is never the answer hehe <3");
                    if (showTransRights)
                        ShowTransRightsEasterEggWindow();
                    return;
                }
            }

            AppendToSession(key, session, isPassword ? $"{TxtPrompt.Text} ********" : $"{TxtPrompt.Text} {cmd}");

            string? commandRisk = !isPassword ? GetPotentialCommandRisk(cmd, _currentShell) : null;
            if (commandRisk != null && !ConfirmDestructiveCommand(cmd, commandRisk))
            {
                AppendToSession(key, session, "Command cancelled by user.");
                TxtCommand.Focus();
                return;
            }

            if (!isPassword)
            {
                TxtCommand.Text = "";
                RecordHistoryCommand(cmd);
                UpdateTabWorkingDirectoryFromCommand(cmd);
            }

            if (!isPassword && TryStartInteractiveCommand(cmd, key, session)) return;

            if (!isPassword && _currentShell != ShellKind.Wsl && TryLaunchProgramFromTerminal(key, session, cmd))
            {
                session.CommandRunning = false;
                UpdateSessionStatus();
                return;
            }
            if (!isPassword && _currentShell == ShellKind.Wsl && TryLaunchWslProgramFromTerminal(key, session, cmd))
            {
                session.CommandRunning = false;
                UpdateSessionStatus();
                return;
            }

            try
            {
                if (!isPassword)
                {
                    session.CommandRunning = true;
                    session.CommandHadErrorOutput = false;
                    session.CommandStartedAt = DateTime.UtcNow;
                    _commandClock.Start();
                    UpdateSessionStatus();
                }
                if (_currentShell == ShellKind.Wsl)
                    session.Process?.StandardInput.Write(cmd + "\n");
                else
                    session.Process?.StandardInput.WriteLine(cmd);
                session.Process?.StandardInput.Flush();
            }
            catch (Exception ex)
            {
                session.CommandRunning = false;
                session.CommandStartedAt = DateTime.MinValue;
                if (!isPassword && string.IsNullOrWhiteSpace(TxtCommand.Text)) TxtCommand.Text = cmd;
                UpdateSessionStatus();
                AppendToSession(key, session, $"Write error: {ex.Message}");
            }
        }

        private static string? GetPotentialCommandRisk(string command, ShellKind shell)
        {
            string s = command.Trim();
            bool help = Regex.IsMatch(s, @"(?i)\s(?:--help|-h|--version|-V|/\?)\b");
            if (help) return null;
            var risks = new List<string>();
            if (shell == ShellKind.Wsl)
            {
                if (Regex.IsMatch(s, @"(?i)(?:^|[;&|]\s*)(?:sudo\s+)?(?:rm|shred|wipefs)\b")) risks.Add("deletes or overwrites files");
                if (Regex.IsMatch(s, @"(?i)(?:^|[;&|]\s*)(?:sudo\s+)?(?:mkfs(?:\.\w+)?|dd|fdisk|parted)\b")) risks.Add("writes to or repartitions storage devices");
                if (Regex.IsMatch(s, @"(?i)(?:^|[;&|]\s*)(?:sudo\s+)?(?:shutdown|reboot)\b")) risks.Add("shuts down or restarts the system");
            }
            else
            {
                if (Regex.IsMatch(s, @"(?i)(?:^|[;&|]\s*)(?:Remove-Item|Clear-Content|del(?:ete)?|rmdir|rd)\b")) risks.Add("deletes or clears files");
                if (Regex.IsMatch(s, @"(?i)(?:^|[;&|]\s*)(?:Format-Volume|format|diskpart)\b")) risks.Add("formats or repartitions storage");
                if (Regex.IsMatch(s, @"(?i)(?:^|[;&|]\s*)(?:Stop-Computer|Restart-Computer)\b")) risks.Add("shuts down or restarts Windows");
                if (Regex.IsMatch(s, @"(?i)(?:^|[;&|]\s*)(?:Stop-Process|taskkill)\b")) risks.Add("terminates processes");
                if (Regex.IsMatch(s, @"(?i)(?:Set-ExecutionPolicy|reg\s+delete|Remove-Item\s+.*(?:HKLM|HKCU):)")) risks.Add("changes security or registry settings");
            }
            return risks.Count == 0 ? null : string.Join("; ", risks.Distinct(StringComparer.OrdinalIgnoreCase));
        }

        private bool ConfirmDestructiveCommand(string command, string risk)
        {
            var result = MessageBox.Show(this,
                $"This command may {risk}. Review the exact command before continuing:\n\n{command}",
                "Review command risk", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            return result == MessageBoxResult.Yes;
        }

        private bool TryStartInteractiveCommand(string rawCommand, string key, ShellSession shellSession)
        {
            string command = rawCommand.Trim();
            bool explicitInteractive = command.StartsWith("interactive ", StringComparison.OrdinalIgnoreCase);
            if (explicitInteractive) command = command[12..].Trim();
            if (string.IsNullOrWhiteSpace(command)) return false;
            var (target, _) = SplitCommandTargetAndArgs(command);
            bool knownTui = _currentShell == ShellKind.Wsl
                ? WslInteractiveTuis.Contains(target)
                : new[] { "python", "python.exe", "node", "node.exe", "ssh", "ssh.exe", "vim", "nvim", "less", "more" }.Contains(target, StringComparer.OrdinalIgnoreCase);
            if (!explicitInteractive && !knownTui) return false;

            try
            {
                string exe, args, directory = _tabWorkingDirectories.GetValueOrDefault(_activeTabId, Environment.CurrentDirectory);
                if (_currentShell == ShellKind.Wsl)
                {
                    exe = WslService.GetWslExePath();
                    string distro = string.IsNullOrWhiteSpace(_selectedWslDistro) ? "" : " -d " + QuoteWindowsArgument(_selectedWslDistro);
                    string cwd = _tabWslWorkingDirectories.GetValueOrDefault(_activeTabId, "");
                    string script = "export TERM=xterm-256color; " + (string.IsNullOrWhiteSpace(cwd) ? "" : WslCdCommand(cwd) + "; ") + "exec " + command;
                    args = distro + " -- /bin/sh -lc " + QuotePosixArg(script);
                }
                else
                {
                    exe = ResolveExecutableOnPath("pwsh.exe") ?? ResolveExecutableOnPath("powershell.exe") ?? "powershell.exe";
                    args = "-NoLogo -NoProfile -Command " + QuoteWindowsArgument(command);
                }
                int columns = Math.Clamp((int)(InteractiveOutput.ActualWidth / Math.Max(1, InteractiveOutput.FontSize * 0.62)), 20, 240);
                int rows = Math.Clamp((int)(InteractiveOutput.ActualHeight / Math.Max(1, InteractiveOutput.FontSize * 1.45)), 8, 80);
                _interactiveScreen = new VirtualTerminalScreen(columns, rows);
                _interactiveSession = ConPtyTerminalSession.Start(exe, args, directory, (short)columns, (short)rows);
                _interactiveReadCts?.Cancel();
                _interactiveReadCts = new CancellationTokenSource();
                _interactiveMode = true;
                _interactiveTabId = _activeTabId;
                Interlocked.Exchange(ref _interactiveRenderQueued, 0);
                ConsoleBorder.Visibility = Visibility.Collapsed;
                InteractiveConsoleBorder.Visibility = Visibility.Visible;
                InteractiveOutput.Text = "";
                TxtSessionStatus.Text = "Interactive console";
                BtnCancelCommand.IsEnabled = true;
                _ = ReadInteractiveOutputAsync(_interactiveSession, _interactiveScreen, _interactiveReadCts.Token);
                Dispatcher.BeginInvoke(() => InteractiveOutput.Focus());
                return true;
            }
            catch (Exception ex)
            {
                AppendToSession(key, shellSession, "Interactive console unavailable: " + ex.Message);
                NotificationService.AddToast("Terminal", "Interactive console unavailable", ex.Message);
                return true;
            }
        }

        private static string QuoteWindowsArgument(string value)
        {
            var b = new StringBuilder("\""); int slashes = 0;
            foreach (char ch in value)
            {
                if (ch == '\\') { slashes++; continue; }
                if (ch == '"') b.Append('\\', slashes * 2 + 1); else b.Append('\\', slashes);
                b.Append(ch); slashes = 0;
            }
            b.Append('\\', slashes * 2).Append('"'); return b.ToString();
        }

        private async Task ReadInteractiveOutputAsync(ConPtyTerminalSession session, VirtualTerminalScreen screen, CancellationToken token)
        {
            byte[] bytes = new byte[8192]; var decoder = Encoding.UTF8.GetDecoder(); var chars = new char[8192];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    int count = await session.Output.ReadAsync(bytes.AsMemory(0, bytes.Length), token);
                    if (count == 0) break;
                    int charCount = decoder.GetChars(bytes, 0, count, chars, 0, flush: false);
                    screen.Feed(new string(chars, 0, charCount));
                    if (Interlocked.CompareExchange(ref _interactiveRenderQueued, 1, 0) == 0)
                    {
                        try
                        {
                            _ = Dispatcher.BeginInvoke(() =>
                            {
                                Interlocked.Exchange(ref _interactiveRenderQueued, 0);
                                if (_interactiveMode && ReferenceEquals(_interactiveSession, session))
                                {
                                    InteractiveOutput.Text = screen.Render();
                                    InteractiveOutput.CaretIndex = InteractiveOutput.Text.Length;
                                    InteractiveOutput.ScrollToEnd();
                                }
                            }, System.Windows.Threading.DispatcherPriority.Background);
                        }
                        catch { Interlocked.Exchange(ref _interactiveRenderQueued, 0); }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { await Dispatcher.InvokeAsync(() => NotificationService.AddToast("Terminal", "Interactive console ended", ex.Message)); }
            finally
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(_interactiveSession, session)) return;
                    _interactiveMode = false; _interactiveSession?.Dispose(); _interactiveSession = null;
                    _interactiveTabId = 0;
                    InteractiveConsoleBorder.Visibility = Visibility.Collapsed; ConsoleBorder.Visibility = Visibility.Visible;
                    TxtSessionStatus.Text = "Ready"; BtnCancelCommand.IsEnabled = false; TxtCommand.Focus();
                });
            }
        }

        private void InteractiveOutput_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (!_interactiveMode || _interactiveScreen == null || _interactiveSession == null) return;
            _interactiveSession.Write(e.Text); e.Handled = true;
        }

        private void InteractiveOutput_KeyDown(object sender, KeyEventArgs e)
        {
            if (!_interactiveMode || _interactiveSession == null) return;
            string? input = e.Key switch
            {
                Key.Enter => "\r", Key.Back => "\u007f", Key.Tab => "\t", Key.Escape => "\u001b",
                Key.Up or Key.Down or Key.Right or Key.Left => GetTerminalArrowSequence(e.Key, _interactiveScreen?.ApplicationCursorKeys == true),
                Key.Home => "\u001b[H", Key.End => "\u001b[F", Key.Delete => "\u001b[3~", Key.Insert => "\u001b[2~",
                Key.PageUp => "\u001b[5~", Key.PageDown => "\u001b[6~",
                Key.F1 => "\u001bOP", Key.F2 => "\u001bOQ", Key.F3 => "\u001bOR", Key.F4 => "\u001bOS",
                Key.F5 => "\u001b[15~", Key.F6 => "\u001b[17~", Key.F7 => "\u001b[18~", Key.F8 => "\u001b[19~",
                Key.F9 => "\u001b[20~", Key.F10 => "\u001b[21~", Key.F11 => "\u001b[23~", Key.F12 => "\u001b[24~", _ => null
            };
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                int virtualKey = KeyInterop.VirtualKeyFromKey(e.Key);
                if (e.Key == Key.C) input = "\u0003";
                else if (e.Key == Key.D) input = "\u0004";
                else if (virtualKey is >= 65 and <= 90) input = ((char)(virtualKey - 64)).ToString();
                else if (e.Key == Key.OemOpenBrackets) input = "\u001b";
            }
            else if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0 && e.Key is >= Key.A and <= Key.Z)
                _interactiveSession.Write("\u001b");
            if (input != null) { _interactiveSession.Write(input); e.Handled = true; }
        }

        private void InteractiveOutput_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_rawInputMode) SendRawTerminalMouse(e, false, InteractiveOutput);
            else SendInteractiveMouse(e, false);
        }
        private void InteractiveOutput_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_rawInputMode) SendRawTerminalMouse(e, true, InteractiveOutput);
            else SendInteractiveMouse(e, true);
        }
        private void InteractiveOutput_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_rawInputMode && _rawInputScreen?.MouseTracking == true)
            {
                SendRawTerminalMouseCode(e.Delta > 0 ? 64 : 65, e.GetPosition(InteractiveOutput), InteractiveOutput, true);
                e.Handled = true;
                return;
            }
            if (_interactiveScreen?.MouseTracking != true) return;
            SendInteractiveMouseCode(e.Delta > 0 ? 64 : 65, e.GetPosition(InteractiveOutput), true);
            e.Handled = true;
        }

        private void SendInteractiveMouse(MouseButtonEventArgs e, bool release)
        {
            if (_interactiveScreen?.MouseTracking != true) return;
            int button = e.ChangedButton switch { MouseButton.Right => 2, MouseButton.Middle => 1, _ => 0 };
            if (release) button = 3;
            SendInteractiveMouseCode(button, e.GetPosition(InteractiveOutput), release);
            e.Handled = true;
        }

        private void SendInteractiveMouseCode(int button, Point position, bool release)
        {
            if (_interactiveScreen == null || _interactiveSession == null) return;
            int x = Math.Clamp((int)(position.X / Math.Max(1, InteractiveOutput.FontSize * 0.62)) + 1, 1, 240);
            int y = Math.Clamp((int)(position.Y / Math.Max(1, InteractiveOutput.FontSize * 1.45)) + 1, 1, 80);
            if (_interactiveScreen.SgrMouse)
                _interactiveSession.Write($"\u001b[<{button};{x};{y}{(release ? 'm' : 'M')}");
            else
                _interactiveSession.Write("\u001b[M" + new string(new[] { (char)(32 + button), (char)(32 + x), (char)(32 + y) }));
        }

        private void InteractiveOutput_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_rawInputMode && _rawInputScreen != null)
            {
                short rawCols = (short)Math.Clamp((int)(InteractiveOutput.ActualWidth / Math.Max(1, InteractiveOutput.FontSize * 0.62)), 20, 240);
                short rawRows = (short)Math.Clamp(Math.Max(24, (int)(InteractiveOutput.ActualHeight / Math.Max(1, InteractiveOutput.FontSize * 1.45))), 24, 80);
                _rawInputScreen.Resize(rawCols, rawRows);
                RenderRawInputScreen();
            }
            if (_interactiveSession == null) return;
            short cols = (short)Math.Clamp((int)(InteractiveOutput.ActualWidth / Math.Max(1, InteractiveOutput.FontSize * 0.62)), 20, 240);
            short rows = (short)Math.Clamp((int)(InteractiveOutput.ActualHeight / Math.Max(1, InteractiveOutput.FontSize * 1.45)), 8, 80);
            try { _interactiveSession.Resize(cols, rows); _interactiveScreen?.Resize(cols, rows); } catch { }
        }

        private void BtnRawInput_Click(object sender, RoutedEventArgs e)
        {
            bool enable = !_rawInputMode;
            _suppressAutoRawInputForRun = !enable;
            _autoEnteredRawInput = false;
            ToggleRawInputMode(enable);
        }

        private void ToggleRawInputMode(bool enabled)
        {
            if (enabled)
            {
                if (_currentShell != ShellKind.Wsl || !_sessions.TryGetValue(GetActiveSessionKey(), out var session) ||
                    session.Process == null || session.Process.HasExited || !session.CommandRunning)
                {
                    NotificationService.AddToast("Terminal", "No interactive WSL process", "Start a WSL command that is waiting for terminal input, then choose Interact.");
                    return;
                }
                _rawInputMode = true;
                _rawSavedCommand = TxtCommand.Text;
                _rawSavedPrompt = TxtPrompt.Text;
                _rawWasPasswordInput = TxtPassword.Visibility == Visibility.Visible;
                if (_rawWasPasswordInput)
                {
                    TxtPassword.Visibility = Visibility.Collapsed;
                    TxtCommand.Visibility = Visibility.Visible;
                }
                TxtCommand.IsReadOnly = true;
                TxtPrompt.Text = "TUI ↵";
                ConsoleBorder.Visibility = Visibility.Collapsed;
                InteractiveConsoleBorder.Visibility = Visibility.Visible;
                InteractiveOutput.UpdateLayout();
                double widthBasis = InteractiveOutput.ActualWidth > 50 ? InteractiveOutput.ActualWidth : ConsoleBorder.ActualWidth;
                double heightBasis = InteractiveOutput.ActualHeight > 50 ? InteractiveOutput.ActualHeight : ConsoleBorder.ActualHeight;
                int columns = Math.Clamp((int)(widthBasis / Math.Max(1, InteractiveOutput.FontSize * 0.62)), 80, 240);
                int rows = Math.Clamp(Math.Max(24, (int)(heightBasis / Math.Max(1, InteractiveOutput.FontSize * 1.45))), 24, 80);
                _rawInputScreen = new VirtualTerminalScreen(columns, rows);
                _rawInputScreen.Feed(session.Buffer.ToString());
                _cursorBlinkOn = true;
                _cursorBlinkTimer.Start();
                InteractiveOutput.CaretBrush = ThemeEngine.AccentBrush;
                RenderRawInputScreen();
                BtnRawInput.Background = ThemeEngine.AccentBrush;
                BtnRawInput.Foreground = ThemeEngine.ContrastOnAccentBrush;
                TxtRawInputLabel.Text = "Typing to screen · F7 done";
                InteractiveOutput.Focus();
            }
            else ExitRawInputMode();
            UpdateSessionStatus();
        }

        private void ExitRawInputMode()
        {
            if (!_rawInputMode) return;
            _rawInputMode = false;
            _autoEnteredRawInput = false;
            _cursorBlinkTimer.Stop();
            _cursorBlinkOn = false;
            _rawInputScreen = null;
            InteractiveConsoleBorder.Visibility = Visibility.Collapsed;
            ConsoleBorder.Visibility = Visibility.Visible;
            if (_sessions.TryGetValue(GetActiveSessionKey(), out var activeSession))
                RenderFullBuffer(activeSession.Buffer.ToString());
            TxtCommand.IsReadOnly = false;
            TxtCommand.Text = _rawSavedCommand;
            TxtPrompt.Text = _rawSavedPrompt;
            _rawSavedCommand = _rawSavedPrompt = "";
            TxtRawInputLabel.Text = "Interact";
            BtnRawInput.ClearValue(BackgroundProperty);
            BtnRawInput.ClearValue(ForegroundProperty);
            if (_rawWasPasswordInput)
            {
                TxtCommand.Visibility = Visibility.Collapsed;
                TxtPassword.Visibility = Visibility.Visible;
                _rawWasPasswordInput = false;
                if (IsLoaded) TxtPassword.Focus();
            }
            else if (IsLoaded) TxtCommand.Focus();
        }

        private void RenderRawInputScreen()
        {
            if (!_rawInputMode || _rawInputScreen == null) return;
            string rendered = _rawInputScreen.Render(showCursor: _cursorBlinkOn);
            InteractiveOutput.Text = rendered;
            int caretOffset = Math.Clamp(_rawInputScreen.GetCursorCharOffset(_cursorBlinkOn), 0, rendered.Length);
            InteractiveOutput.CaretIndex = caretOffset;
            try { InteractiveOutput.ScrollToLine(_rawInputScreen.CursorRow); } catch { }
        }

        private void SendRawTerminalInput(string text)
        {
            if (!_rawInputMode || _currentShell != ShellKind.Wsl ||
                !_sessions.TryGetValue(GetActiveSessionKey(), out var session) || session.Process == null || session.Process.HasExited) return;
            try
            {
                session.Process.StandardInput.Write(text);
                session.Process.StandardInput.Flush();
            }
            catch (Exception ex) { NotificationService.AddToast("Terminal", "Could not send terminal input", ex.Message); ExitRawInputMode(); }
        }

        private void SendRawTerminalPaste(string text)
        {
            if (_rawInputScreen?.BracketedPaste == true)
                text = "\u001b[200~" + text + "\u001b[201~";
            SendRawTerminalInput(text);
        }

        private void TerminalWindow_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (!_rawInputMode) return;
            SendRawTerminalInput(e.Text);
            e.Handled = true;
        }

        private void TxtOutput_RawMouseDown(object sender, MouseButtonEventArgs e) => SendRawTerminalMouse(e, false);
        private void TxtOutput_RawMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_rawInputMode) SendRawTerminalMouse(e, true);
            else TxtOutput_SelectionCommitted(sender, e);
        }
        private void TxtOutput_RawMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!_rawInputMode || _rawInputScreen?.MouseTracking != true) return;
            SendRawTerminalMouseCode(e.Delta > 0 ? 64 : 65, e.GetPosition(TxtOutput), TxtOutput, true);
            e.Handled = true;
        }
        private void SendRawTerminalMouse(MouseButtonEventArgs e, bool release, Control? target = null)
        {
            if (!_rawInputMode || _rawInputScreen?.MouseTracking != true) return;
            int button = e.ChangedButton switch { MouseButton.Right => 2, MouseButton.Middle => 1, _ => 0 };
            if (release) button = 3;
            target ??= TxtOutput;
            SendRawTerminalMouseCode(button, e.GetPosition(target), target, release);
            e.Handled = true;
        }
        private void SendRawTerminalMouseCode(int button, Point position, Control target, bool release)
        {
            int x = Math.Clamp((int)(position.X / Math.Max(1, target.FontSize * 0.62)) + 1, 1, 240);
            int y = Math.Clamp((int)(position.Y / Math.Max(1, target.FontSize * 1.45)) + 1, 1, 80);
            if (_rawInputScreen?.SgrMouse == true) SendRawTerminalInput($"\u001b[<{button};{x};{y}{(release ? 'm' : 'M')}");
            else SendRawTerminalInput("\u001b[M" + new string(new[] { (char)(32 + button), (char)(32 + x), (char)(32 + y) }));
        }

        private string? GetRawTerminalKeySequence(KeyEventArgs e)
        {
            if (IsTerminalKeyBinding(e, "ToggleRawInput")) return "__toggle__";
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && e.Key == Key.Tab) return "\u001b[Z";
            int virtualKey = KeyInterop.VirtualKeyFromKey(e.Key);
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && virtualKey is >= 65 and <= 90)
                return ((char)(virtualKey - 64)).ToString();
            if (e.Key is Key.Up or Key.Down or Key.Right or Key.Left)
                return GetTerminalArrowSequence(e.Key, _rawInputScreen?.ApplicationCursorKeys == true);
            return e.Key switch
            {
                Key.Enter => "\r", Key.Back => "\u007f", Key.Tab => "\t", Key.Escape => "\u001b",
                Key.Home => "\u001b[H", Key.End => "\u001b[F", Key.Delete => "\u001b[3~", Key.Insert => "\u001b[2~",
                Key.PageUp => "\u001b[5~", Key.PageDown => "\u001b[6~", Key.F1 => "\u001bOP", Key.F2 => "\u001bOQ",
                Key.F3 => "\u001bOR", Key.F4 => "\u001bOS", Key.F5 => "\u001b[15~", Key.F6 => "\u001b[17~",
                Key.F8 => "\u001b[19~", Key.F9 => "\u001b[20~", Key.F10 => "\u001b[21~", Key.F11 => "\u001b[23~", Key.F12 => "\u001b[24~",
                _ => null
            };
        }

        private static string GetTerminalArrowSequence(Key key, bool applicationCursorKeys) => key switch
        {
            Key.Up => applicationCursorKeys ? "\u001bOA" : "\u001b[A",
            Key.Down => applicationCursorKeys ? "\u001bOB" : "\u001b[B",
            Key.Right => applicationCursorKeys ? "\u001bOC" : "\u001b[C",
            Key.Left => applicationCursorKeys ? "\u001bOD" : "\u001b[D",
            _ => ""
        };

        private static readonly HashSet<string> WslInteractiveTuis = new(StringComparer.OrdinalIgnoreCase)
        {
            "vim", "nvim", "vi", "nano", "emacs", "htop", "btop", "top", "atop",
            "less", "more", "man", "mc", "ranger", "yazi", "nnn", "lf",
            "tmux", "screen", "nvtop", "ncdu", "alsamixer", "cfdisk", "fdisk", "tig", "lazygit"
        };

        private static string QuotePosixArg(string s) => "'" + (s ?? "").Replace("'", "'\"'\"'") + "'";

        private static string WslCdCommand(string path)
        {
            if (path == "~") return "cd -- \"$HOME\"";
            if (path.StartsWith("~/", StringComparison.Ordinal))
                return "cd -- \"$HOME\"/" + QuotePosixArg(path[2..]);
            return "cd -- " + QuotePosixArg(path);
        }

        private bool TryLaunchWslProgramFromTerminal(string key, ShellSession session, string rawCmd)
        {
            string trimmed = rawCmd.Trim();
            if (string.IsNullOrEmpty(trimmed)) return false;

            // Let shell handle pipelines, redirects, substitutions, and chained commands natively.
            if (trimmed.Contains('|') || trimmed.Contains('>') || trimmed.Contains('<') ||
                trimmed.Contains(';') || trimmed.Contains("&&") || trimmed.Contains("||") ||
                trimmed.Contains('$') || trimmed.Contains('`'))
                return false;

            bool explicitPrefix = false;
            bool isOpenPrefix = false;
            string payload = trimmed;
            foreach (var prefix in new[] { "run ", "launch ", "open " })
            {
                if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    explicitPrefix = true;
                    isOpenPrefix = prefix.Equals("open ", StringComparison.OrdinalIgnoreCase);
                    payload = trimmed.Substring(prefix.Length).Trim();
                    break;
                }
            }
            if (string.IsNullOrWhiteSpace(payload)) return false;

            var (targetRaw, args) = SplitCommandTargetAndArgs(payload);
            if (string.IsNullOrWhiteSpace(targetRaw)) return false;

            // Windows URL / protocol URI or .exe launched from WSL.
            bool isUri = targetRaw.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || targetRaw.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || targetRaw.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)
                || targetRaw.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

            if ((isUri && explicitPrefix) || (targetRaw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !targetRaw.Contains('/')))
            {
                if (!ConfirmExternalLaunch(targetRaw, args, $"Windows application from {(_selectedWslDistro.Length > 0 ? _selectedWslDistro : "WSL")}"))
                {
                    AppendToSession(key, session, $"Launch cancelled: {targetRaw}");
                    return true;
                }
                try
                {
                    Win32ShellService.Launch(targetRaw, args, displayName: targetRaw);
                    AppendToSession(key, session, $"Launched (Windows): {targetRaw}{(string.IsNullOrEmpty(args) ? "" : " " + args)}");
                    return true;
                }
                catch (Exception ex)
                {
                    AppendToSession(key, session, $"Failed to launch '{targetRaw}': {ex.Message}");
                    return explicitPrefix;
                }
            }

            // Skip help/version flags so they print inline in the dropdown terminal.
            if (!explicitPrefix && (args.Equals("--help", StringComparison.OrdinalIgnoreCase)
                || args.Equals("-h", StringComparison.OrdinalIgnoreCase)
                || args.Equals("--version", StringComparison.OrdinalIgnoreCase)
                || args.Equals("-v", StringComparison.OrdinalIgnoreCase)))
                return false;

            if (!explicitPrefix)
                return false;

            if (!ConfirmExternalLaunch(payload, args, "Program from WSL"))
            {
                AppendToSession(key, session, $"Launch cancelled: {payload}");
                return true;
            }

            try
            {
                string wslExe = WslService.GetWslExePath();

                // Launch detached GUI / background app inside WSL with WSLg display vars.
                string cmdToRun = isOpenPrefix
                    ? $"xdg-open {QuotePosixArg(payload)}"
                    : payload;
                string script =
                    "export DISPLAY=\"${DISPLAY:-:0}\"; " +
                    "export WAYLAND_DISPLAY=\"${WAYLAND_DISPLAY:-wayland-0}\"; " +
                    "[ -d /mnt/wslg/runtime-dir ] && export XDG_RUNTIME_DIR=\"${XDG_RUNTIME_DIR:-/mnt/wslg/runtime-dir}\"; " +
                    $"nohup sh -c {QuotePosixArg(cmdToRun)} >/dev/null 2>&1 </dev/null &";

                var guiPsi = new ProcessStartInfo
                {
                    FileName = wslExe,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                if (!string.IsNullOrWhiteSpace(_selectedWslDistro))
                {
                    guiPsi.ArgumentList.Add("-d");
                    guiPsi.ArgumentList.Add(_selectedWslDistro);
                }
                guiPsi.ArgumentList.Add("--");
                guiPsi.ArgumentList.Add("/bin/sh");
                guiPsi.ArgumentList.Add("-c");
                guiPsi.ArgumentList.Add(script);
                Process.Start(guiPsi);

                AppendToSession(key, session, $"Launched in WSL ({(string.IsNullOrWhiteSpace(_selectedWslDistro) ? "default" : _selectedWslDistro)}): {payload}");
                return true;
            }
            catch (Exception ex)
            {
                AppendToSession(key, session, $"Failed to launch in WSL '{payload}': {ex.Message}");
                return true;
            }
        }

        private static readonly HashSet<string> BareGuiApps = new(StringComparer.OrdinalIgnoreCase)
        {
            "notepad", "notepad.exe",
            "calc", "calc.exe",
            "mspaint", "mspaint.exe",
            "explorer", "explorer.exe",
            "taskmgr", "taskmgr.exe",
            "regedit", "regedit.exe",
            "control", "control.exe",
            "winver", "winver.exe",
            "wt", "wt.exe",
            "cmd", "cmd.exe",
            "code", "code.exe",
            "snippingtool", "snippingtool.exe",
            "cleanmgr", "cleanmgr.exe",
            "services.msc", "devmgmt.msc", "eventvwr.msc", "diskmgmt.msc",
            "appwiz.cpl", "sysdm.cpl", "ncpa.cpl", "mmsys.cpl"
        };

        private static readonly string[] DirectLaunchExtensions = { ".exe", ".msc", ".cpl", ".lnk", ".url" };

        private static (string Target, string Args) SplitCommandTargetAndArgs(string input)
        {
            string s = input.Trim();
            if (string.IsNullOrEmpty(s)) return ("", "");
            if (s[0] == '"' || s[0] == '\'')
            {
                char q = s[0];
                int end = s.IndexOf(q, 1);
                if (end > 1)
                    return (s.Substring(1, end - 1).Trim(), s.Substring(end + 1).Trim());
                return (s.Trim(q), "");
            }
            int space = s.IndexOfAny(new[] { ' ', '\t' });
            if (space > 0 && (s.StartsWith("\\\\", StringComparison.Ordinal) || (s.Length >= 3 && char.IsLetter(s[0]) && s[1] == ':' && s[2] == '\\')))
            {
                int boundary = space;
                while (boundary > 0)
                {
                    string candidate = s[..boundary].Trim();
                    if (File.Exists(Environment.ExpandEnvironmentVariables(candidate)) || Directory.Exists(Environment.ExpandEnvironmentVariables(candidate)))
                        return (candidate, s[boundary..].Trim());
                    boundary = s.IndexOfAny(new[] { ' ', '\t' }, boundary + 1);
                }
            }
            if (space < 0) return (s, "");
            return (s.Substring(0, space).Trim(), s.Substring(space + 1).Trim());
        }

        private bool ConfirmExternalLaunch(string target, string arguments, string sourceShell)
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            var dialog = new Window
            {
                Title = "Review app launch",
                Owner = this,
                Width = 560,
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
                CornerRadius = new CornerRadius(classic ? 0 : 13),
                Padding = new Thickness(22),
                Margin = new Thickness(14),
                Effect = classic ? ThemeEngine.CreateClassicShadowEffect() : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 7, Opacity = 0.4 }
            };
            var content = new StackPanel();
            content.Children.Add(new TextBlock
            {
                Text = "Review external launch",
                FontSize = 22.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(0, 0, 0, 8)
            });
            content.Children.Add(new TextBlock
            {
                Text = $"This opens an app or file outside the terminal. Review the target and arguments before continuing. Source shell: {sourceShell}.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 0, 0, 10)
            });
            var launchText = new TextBox
            {
                Text = string.IsNullOrWhiteSpace(arguments) ? target : $"{target} {arguments}",
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 46,
                MaxHeight = 96,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(10, 8, 10, 8),
                Background = ThemeEngine.InputBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                FontFamily = TryFindResource("MonoFont") as System.Windows.Media.FontFamily ?? new System.Windows.Media.FontFamily("Consolas")
            };
            content.Children.Add(launchText);
            content.Children.Add(new TextBlock
            {
                Text = "Administrative approval may follow if the selected app requests elevation.",
                FontSize = 14.375,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 9, 0, 0)
            });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var cancel = new Button { Content = MakeTermBtnContent("Cancel", "fm-close.png", 11), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), IsCancel = true, Cursor = Cursors.Hand };
            var proceed = new Button { Content = MakeTermBtnContent("Launch", "fm-play.png", 11), Padding = new Thickness(16, 7, 16, 7), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderBrush = ThemeEngine.AccentBrush, BorderThickness = new Thickness(1), IsDefault = true, Cursor = Cursors.Hand };
            cancel.Click += (_, _) => dialog.DialogResult = false;
            proceed.Click += (_, _) => dialog.DialogResult = true;
            buttons.Children.Add(cancel);
            buttons.Children.Add(proceed);
            content.Children.Add(buttons);
            card.Child = content;
            dialog.Content = card;
            bool? result;
            _suppressDeactivateHide = true;
            try { result = dialog.ShowDialog(); }
            finally { _suppressDeactivateHide = false; }
            return result == true;
        }

        private static string? ResolveAppPathsRegistry(string nameOrExe)
        {
            string exeName = nameOrExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? nameOrExe : nameOrExe + ".exe";
            string subKey = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}";
            foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                try
                {
                    using var k = root.OpenSubKey(subKey);
                    if (k?.GetValue(null) is string val && !string.IsNullOrWhiteSpace(val))
                    {
                        string expanded = Environment.ExpandEnvironmentVariables(val.Trim().Trim('"'));
                        if (File.Exists(expanded)) return expanded;
                    }
                }
                catch { }
            }
            return null;
        }

        private static string? ResolveExecutableOnPath(string name)
        {
            try
            {
                string pathext = Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD;.MSC;.CPL";
                var exts = pathext.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                bool hasExt = Path.HasExtension(name);
                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (var rawDir in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    string dir = rawDir.Trim('"');
                    if (!Directory.Exists(dir)) continue;
                    if (hasExt)
                    {
                        string candidate = Path.Combine(dir, name);
                        if (File.Exists(candidate)) return candidate;
                    }
                    else
                    {
                        foreach (var ext in exts)
                        {
                            string candidate = Path.Combine(dir, name + ext);
                            if (File.Exists(candidate)) return candidate;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        private bool TryLaunchProgramFromTerminal(string key, ShellSession session, string rawCmd)
        {
            string trimmed = rawCmd.Trim();
            if (string.IsNullOrEmpty(trimmed)) return false;

            // Leave complex pipelines, redirections, variables, and compound commands to the shell.
            if (trimmed.Contains('|') || trimmed.Contains('>') || trimmed.Contains('<') ||
                trimmed.Contains(';') || trimmed.Contains("&&") || trimmed.Contains("||") ||
                trimmed.Contains('$') || trimmed.Contains('`'))
                return false;

            bool explicitPrefix = false;
            string payload = trimmed;
            foreach (var prefix in new[] { "run ", "open ", "launch " })
            {
                if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    explicitPrefix = true;
                    payload = trimmed.Substring(prefix.Length).Trim();
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(payload)) return false;
            var (targetRaw, args) = SplitCommandTargetAndArgs(payload);
            if (string.IsNullOrWhiteSpace(targetRaw)) return false;

            string expanded = Environment.ExpandEnvironmentVariables(targetRaw);

            // URLs or protocol URIs (e.g. open https://github.com, open ms-settings:display)
            bool isUri = expanded.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || expanded.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || expanded.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)
                || expanded.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

            // Skip CLI help/version probes so they print directly inside the terminal.
            if (!explicitPrefix && (args.Equals("--help", StringComparison.OrdinalIgnoreCase)
                || args.Equals("-h", StringComparison.OrdinalIgnoreCase)
                || args.Equals("/?", StringComparison.OrdinalIgnoreCase)
                || args.Equals("--version", StringComparison.OrdinalIgnoreCase)
                || args.Equals("-v", StringComparison.OrdinalIgnoreCase)))
                return false;

            string? resolved = null;
            if (isUri && explicitPrefix)
            {
                resolved = expanded;
            }
            else if (File.Exists(expanded))
            {
                string ext = Path.GetExtension(expanded);
                if (explicitPrefix || DirectLaunchExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                    resolved = Path.GetFullPath(expanded);
            }
            else if (Directory.Exists(expanded) && explicitPrefix)
            {
                resolved = Path.GetFullPath(expanded);
            }
            else if (explicitPrefix || BareGuiApps.Contains(expanded))
            {
                resolved = ResolveAppPathsRegistry(expanded) ?? ResolveExecutableOnPath(expanded);
                if (resolved == null && explicitPrefix && expanded.IndexOfAny(new[] { '\\', '/' }) < 0)
                    resolved = expanded; // Let ShellExecute try known shell aliases (e.g. shell:AppsFolder or app aliases)
            }

            if (string.IsNullOrWhiteSpace(resolved))
            {
                if (explicitPrefix)
                {
                    AppendToSession(key, session, $"Could not find program or path: '{targetRaw}'");
                    return true;
                }
                return false;
            }

            if (!ConfirmExternalLaunch(resolved, args, _currentShell.ToString()))
            {
                AppendToSession(key, session, $"Launch cancelled: {resolved}");
                return true;
            }

            try
            {
                if (resolved.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                    resolved.EndsWith(".msc", StringComparison.OrdinalIgnoreCase) ||
                    resolved.EndsWith(".cpl", StringComparison.OrdinalIgnoreCase) ||
                    resolved.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                    resolved.EndsWith(".url", StringComparison.OrdinalIgnoreCase) ||
                    isUri || Directory.Exists(resolved) || File.Exists(resolved))
                {
                    Win32ShellService.Launch(resolved, args, displayName: targetRaw);
                }
                else
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = resolved,
                        Arguments = args,
                        UseShellExecute = true,
                        WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                    };
                    Process.Start(psi);
                }
                AppendToSession(key, session, $"Launched: {resolved}{(string.IsNullOrEmpty(args) ? "" : " " + args)}");
                return true;
            }
            catch (Exception ex)
            {
                AppendToSession(key, session, $"Failed to launch '{targetRaw}': {ex.Message}");
                return explicitPrefix;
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
                FontFamily = new FontFamily("Bahnschrift, Trebuchet MS, Georgia"),
                FontSize = 48,
                FontWeight = FontWeights.ExtraBold,
                Foreground = new SolidColorBrush(Color.FromRgb(28, 22, 46)),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.White,
                    BlurRadius = 10,
                    ShadowDepth = 0,
                    Opacity = 0.85
                }
            };
            flag.Children.Add(message);
            Grid.SetRowSpan(message, colors.Length);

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

        private static string HistoryFilePath => Path.Combine(ConfigService.SettingsDirectory, "terminal_history.json");
        private static string WorkspaceFilePath => Path.Combine(ConfigService.SettingsDirectory, "terminal_workspace.json");
        private static string ProfileFilePath => Path.Combine(ConfigService.SettingsDirectory, "terminal_profiles.json");

        internal async Task ExerciseShellsAsync()
        {
            if (!ConfigService.IsTemporaryTest) throw new InvalidOperationException("Temporary settings required.");
            Show();
            try
            {
                foreach (var shell in new[] { ShellKind.PowerShell, ShellKind.Cmd })
                {
                    _tabShells[_activeTabId] = _currentShell = shell;
                    SwitchToActiveSession();
                    var session = _sessions[GetActiveSessionKey()];
                    for (int i = 1; i <= 5; i++)
                    {
                        TxtCommand.Text = shell == ShellKind.Cmd ? $"set /a 73000+{i}" : $"Write-Output (73000+{i})";
                        AutocompletePopup.IsOpen = false;
                        var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(TxtCommand),
                            Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                        TxtCommand.RaiseEvent(enter);
                        if (!enter.Handled || TxtCommand.Text.Length != 0)
                            throw new InvalidOperationException($"{shell} Enter did not submit the command.");
                        string expected = (73000 + i).ToString();
                        var timer = Stopwatch.StartNew();
                        while (!session.Buffer.ToString().Contains(expected, StringComparison.Ordinal))
                        {
                            if (timer.Elapsed.TotalSeconds > 10 || session.Process == null || session.Process.HasExited)
                                throw new InvalidOperationException($"{shell} command {i} did not return output.");
                            await Task.Delay(40);
                        }
                    }
                }
            }
            finally { Hide(); DisposeAllSessions(); }
        }

        private void LoadTerminalProfiles()
        {
            try
            {
                if (!File.Exists(ProfileFilePath) || new FileInfo(ProfileFilePath).Length > 256 * 1024) return;
                var profiles = System.Text.Json.JsonSerializer.Deserialize<List<TerminalProfileSnapshot>>(File.ReadAllText(ProfileFilePath));
                if (profiles == null) return;
                _terminalProfiles.AddRange(profiles.Where(profile => !string.IsNullOrWhiteSpace(profile.Name)).Take(50));
            }
            catch { }
        }

        private void SaveTerminalProfiles()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ProfileFilePath)!);
                string temp = ProfileFilePath + ".tmp";
                File.WriteAllText(temp, System.Text.Json.JsonSerializer.Serialize(_terminalProfiles.Take(50)));
                File.Move(temp, ProfileFilePath, overwrite: true);
            }
            catch { }
        }

        private void SaveCurrentTabAsProfile()
        {
            string? name = PromptForProfileName();
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            if (name.Length > 64) name = name[..64];
            var profile = new TerminalProfileSnapshot
            {
                Name = name,
                Shell = _tabShells.GetValueOrDefault(_activeTabId, _currentShell),
                Distro = _tabDistros.GetValueOrDefault(_activeTabId, _selectedWslDistro),
                WorkingDirectory = _tabWorkingDirectories.GetValueOrDefault(_activeTabId, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
                WslWorkingDirectory = _tabWslWorkingDirectories.GetValueOrDefault(_activeTabId, ""),
                SplitEnabled = _splitEnabledTabs.Contains(_activeTabId),
                SplitShell = _splitShells.GetValueOrDefault(_activeTabId, ShellKind.Cmd),
                SplitDistro = _splitDistros.GetValueOrDefault(_activeTabId, ""),
                SplitWorkingDirectory = _splitWorkingDirectories.GetValueOrDefault(_activeTabId, ""),
                SplitWslWorkingDirectory = _splitWslWorkingDirectories.GetValueOrDefault(_activeTabId, ""),
                SplitRatio = _splitRatios.GetValueOrDefault(_activeTabId, 0.5),
                SplitFontSize = _splitFontSizes.GetValueOrDefault(_activeTabId, 12)
            };
            _terminalProfiles.RemoveAll(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase));
            _terminalProfiles.Add(profile);
            if (_terminalProfiles.Count > 50) _terminalProfiles.RemoveAt(0);
            SaveTerminalProfiles();
            NotificationService.AddToast("Terminal", "Profile saved", name);
        }

        private void RenameTerminalProfile(TerminalProfileSnapshot profile)
        {
            string? name = PromptForProfileName(profile.Name);
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            if (_terminalProfiles.Any(existing => !ReferenceEquals(existing, profile) && string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                NotificationService.AddToast("Terminal", "Profile name already exists", name);
                return;
            }
            profile.Name = name.Length > 64 ? name[..64] : name;
            SaveTerminalProfiles();
            NotificationService.AddToast("Terminal", "Profile renamed", profile.Name);
        }

        private void DeleteTerminalProfile(TerminalProfileSnapshot profile)
        {
            if (MessageBox.Show(this, $"Delete terminal profile '{profile.Name}'?", "Delete terminal profile",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            _terminalProfiles.Remove(profile);
            SaveTerminalProfiles();
            NotificationService.AddToast("Terminal", "Profile deleted", profile.Name);
        }

        private string? PromptForProfileName(string? initialName = null)
        {
            var dialog = new Window
            {
                Title = "Save terminal profile", Owner = this, Width = 390, Height = 170,
                WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = ThemeEngine.PanelBgBrush, Foreground = ThemeEngine.TextBrush,
                ShowInTaskbar = false
            };
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = "Profile name", Margin = new Thickness(0, 0, 0, 6) });
            var input = new TextBox { Padding = new Thickness(7, 5, 7, 5), Text = initialName ?? $"{_currentShell} profile" };
            panel.Children.Add(input);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var cancel = new Button { Content = MakeTermBtnContent("Cancel", "fm-close.png", 11), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0) };
            cancel.Click += (_, _) => dialog.DialogResult = false;
            var save = new Button { Content = MakeTermBtnContent("Save", "fm-save.png", 11), Padding = new Thickness(12, 5, 12, 5), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush };
            save.Click += (_, _) => dialog.DialogResult = true;
            actions.Children.Add(cancel); actions.Children.Add(save); panel.Children.Add(actions);
            dialog.Content = panel;
            dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
            _suppressDeactivateHide = true;
            try { return dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(input.Text) ? input.Text.Trim() : null; }
            finally { _suppressDeactivateHide = false; }
        }

        private void LoadTerminalWorkspace()
        {
            try
            {
                if (!File.Exists(WorkspaceFilePath) || new FileInfo(WorkspaceFilePath).Length > 1024 * 1024) return;
                var snapshot = System.Text.Json.JsonSerializer.Deserialize<TerminalWorkspaceSnapshot>(File.ReadAllText(WorkspaceFilePath));
                if (snapshot == null) return;
                _restoreLastSession = snapshot.RestoreOnStartup;
                _persistScrollback = snapshot.PersistScrollback || snapshot.PersistTerminalText;
                _persistDraftCommand = snapshot.PersistDraftCommand || snapshot.PersistTerminalText;
                if (snapshot.WasRunning)
                {
                    _pendingRecoverySnapshot = snapshot;
                    return;
                }
                ApplyTerminalWorkspaceSnapshot(snapshot, _restoreLastSession, _persistScrollback, _persistDraftCommand);
            }
            catch { }
        }

        private void ApplyTerminalWorkspaceSnapshot(TerminalWorkspaceSnapshot snapshot, bool restoreTabs, bool restoreScrollback, bool restoreDraft)
        {
            if (restoreScrollback)
            {
                foreach (var tab in snapshot.Tabs.Take(32))
                    if (tab.Id > 0 && !string.IsNullOrEmpty(tab.Scrollback))
                        _restoredScrollback[tab.Id] = tab.Scrollback[..Math.Min(tab.Scrollback.Length, 16000)];
                if (!restoreTabs && snapshot.ActiveTabId != _activeTabId && _restoredScrollback.Remove(snapshot.ActiveTabId, out var activeTabOutput))
                    _restoredScrollback[_activeTabId] = activeTabOutput;
            }
            if (restoreDraft)
            {
                string draft = snapshot.StagedCommand ?? "";
                TxtCommand.Text = draft[..Math.Min(draft.Length, 2000)];
            }
            if (!restoreTabs) return;

            var tabs = snapshot.Tabs.Where(tab => tab.Id > 0 && Enum.IsDefined(tab.Shell)).Take(32).ToList();
                if (tabs.Count == 0) return;
                _tabIds.Clear();
                foreach (var tab in tabs)
                {
                    if (_tabIds.Contains(tab.Id)) continue;
                    _tabIds.Add(tab.Id);
                    _tabShells[tab.Id] = tab.Shell;
                    _tabDistros[tab.Id] = tab.Distro ?? "";
                    _tabNames[tab.Id] = tab.Name ?? "";
                    _tabWorkingDirectories[tab.Id] = IsUsableLocalWorkingDirectory(tab.WorkingDirectory)
                        ? tab.WorkingDirectory
                        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrWhiteSpace(tab.WslWorkingDirectory) && tab.WslWorkingDirectory.StartsWith('/', StringComparison.Ordinal) && !Regex.IsMatch(tab.WslWorkingDirectory, @"(^|/)\.\.(/|$)"))
                        _tabWslWorkingDirectories[tab.Id] = tab.WslWorkingDirectory;
                    if (tab.SplitEnabled) _splitEnabledTabs.Add(tab.Id);
                    _splitShells[tab.Id] = Enum.IsDefined(tab.SplitShell) ? tab.SplitShell : ShellKind.Cmd;
                    _splitDistros[tab.Id] = tab.SplitDistro ?? "";
                    _splitRatios[tab.Id] = double.IsFinite(tab.SplitRatio) ? Math.Clamp(tab.SplitRatio, 0.25, 0.75) : 0.5;
                    _splitFontSizes[tab.Id] = double.IsFinite(tab.SplitFontSize) ? Math.Clamp(tab.SplitFontSize, 8, 24) : 12;
                    if (IsUsableLocalWorkingDirectory(tab.SplitWorkingDirectory)) _splitWorkingDirectories[tab.Id] = tab.SplitWorkingDirectory;
                    if (tab.SplitWslWorkingDirectory?.StartsWith('/', StringComparison.Ordinal) == true && !Regex.IsMatch(tab.SplitWslWorkingDirectory, @"(^|/)\.\.(/|$)"))
                        _splitWslWorkingDirectories[tab.Id] = tab.SplitWslWorkingDirectory;
                }
                if (_tabIds.Count == 0)
                {
                    _tabIds.Add(1);
                    _tabShells[1] = ShellKind.PowerShell;
                    _tabDistros[1] = "";
                    _tabWorkingDirectories[1] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                }
                _activeTabId = _tabIds.Contains(snapshot.ActiveTabId) ? snapshot.ActiveTabId : _tabIds[0];
                _nextTabId = Math.Max(snapshot.NextTabId, _tabIds.Max() + 1);
                _currentShell = _tabShells.GetValueOrDefault(_activeTabId, ShellKind.PowerShell);
                _selectedWslDistro = _tabDistros.GetValueOrDefault(_activeTabId, "");
                RenderTabsBar();
        }

        private void HandlePendingRecovery()
        {
            if (_pendingRecoverySnapshot == null) return;
            var snapshot = _pendingRecoverySnapshot;
            _pendingRecoverySnapshot = null;
            var dialog = new Window
            {
                Title = "Recover terminal workspace", Owner = this, Width = 470, Height = 305,
                WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = ThemeEngine.PanelBgBrush, Foreground = ThemeEngine.TextBrush,
                ShowInTaskbar = false
            };
            var content = new StackPanel { Margin = new Thickness(18) };
            content.Children.Add(new TextBlock { Text = "Smart DE found a terminal workspace saved before an unexpected exit.", TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });
            var restoreTabs = new CheckBox { Content = "Restore terminal tabs and working folders", IsChecked = snapshot.RestoreOnStartup, Margin = new Thickness(0, 4, 0, 4) };
            var restoreOutput = new CheckBox { Content = "Restore saved scrollback", IsChecked = snapshot.PersistScrollback || snapshot.PersistTerminalText, Margin = new Thickness(0, 4, 0, 4) };
            var restoreDraft = new CheckBox { Content = "Restore the unsent command (it will not run)", IsChecked = snapshot.PersistDraftCommand || snapshot.PersistTerminalText, Margin = new Thickness(0, 4, 0, 4) };
            content.Children.Add(restoreTabs); content.Children.Add(restoreOutput); content.Children.Add(restoreDraft);
            content.Children.Add(new TextBlock { Text = "Shell processes are started fresh. Saved output and commands may contain sensitive text.", TextWrapping = TextWrapping.Wrap, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(0, 8, 0, 10) });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var clean = new Button { Content = MakeTermBtnContent("Start clean", "fm-trash.png", 11), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
            var recover = new Button { Content = MakeTermBtnContent("Recover selected", "fm-restore.png", 11), Padding = new Thickness(12, 6, 12, 6), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, IsDefault = true };
            clean.Click += (_, _) => dialog.DialogResult = false;
            recover.Click += (_, _) => dialog.DialogResult = true;
            buttons.Children.Add(clean); buttons.Children.Add(recover); content.Children.Add(buttons); dialog.Content = content;
            _suppressDeactivateHide = true;
            bool shouldRestore;
            try { shouldRestore = dialog.ShowDialog() == true; }
            finally { _suppressDeactivateHide = false; }
            if (shouldRestore)
            {
                bool tabs = restoreTabs.IsChecked == true;
                bool output = restoreOutput.IsChecked == true;
                bool draft = restoreDraft.IsChecked == true;
                ApplyTerminalWorkspaceSnapshot(snapshot, tabs, output, draft);
                NotificationService.AddToast("Terminal", "Workspace recovery applied", "Selected tabs, scrollback, and staged text were restored.");
            }
            else
            {
                _restoredScrollback.Clear();
                TxtCommand.Clear();
            }
            SaveTerminalWorkspace();
        }

        private void SaveTerminalWorkspace(bool cleanExit = false)
        {
            try
            {
                var snapshot = new TerminalWorkspaceSnapshot
                {
                    RestoreOnStartup = _restoreLastSession,
                    WasRunning = !cleanExit,
                    PersistTerminalText = false,
                    PersistScrollback = _persistScrollback,
                    PersistDraftCommand = _persistDraftCommand,
                    StagedCommand = _persistDraftCommand ? TxtCommand.Text : "",
                    ActiveTabId = _activeTabId,
                    NextTabId = _nextTabId,
                    Tabs = _tabIds.Select(id => new TerminalTabSnapshot
                    {
                        Id = id,
                        Name = _tabNames.GetValueOrDefault(id, ""),
                        Shell = _tabShells.GetValueOrDefault(id, ShellKind.PowerShell),
                        Distro = _tabDistros.GetValueOrDefault(id, ""),
                        WorkingDirectory = _tabWorkingDirectories.GetValueOrDefault(id, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
                        WslWorkingDirectory = _tabWslWorkingDirectories.GetValueOrDefault(id, ""),
                        SplitEnabled = _splitEnabledTabs.Contains(id),
                        SplitShell = _splitShells.GetValueOrDefault(id, ShellKind.Cmd),
                        SplitDistro = _splitDistros.GetValueOrDefault(id, ""),
                        SplitRatio = _splitRatios.GetValueOrDefault(id, 0.5),
                        SplitFontSize = _splitFontSizes.GetValueOrDefault(id, 12),
                        SplitWorkingDirectory = _splitWorkingDirectories.GetValueOrDefault(id, ""),
                        SplitWslWorkingDirectory = _splitWslWorkingDirectories.GetValueOrDefault(id, ""),
                        Scrollback = _persistScrollback ? GetPersistedOutputForTab(id) : ""
                    }).ToList()
                };
                string path = WorkspaceFilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = path + ".tmp";
                File.WriteAllText(temp, System.Text.Json.JsonSerializer.Serialize(snapshot));
                File.Move(temp, path, overwrite: true);
            }
            catch { }
        }

        private string GetPersistedOutputForTab(int id)
        {
            var session = _sessions.FirstOrDefault(pair => pair.Key.EndsWith("#" + id, StringComparison.Ordinal)).Value;
            string text = session?.Buffer.ToString() ?? _restoredScrollback.GetValueOrDefault(id, "");
            text = TokenRegex.Replace(text, "");
            return text.Length > 16000 ? text[^16000..] : text;
        }

        private static bool IsUsableLocalWorkingDirectory(string path)
            => !string.IsNullOrWhiteSpace(path) && !path.StartsWith("\\\\", StringComparison.Ordinal) && Directory.Exists(path);

        private void LoadTerminalHistory()
        {
            try
            {
                if (!File.Exists(HistoryFilePath)) return;
                string json = File.ReadAllText(HistoryFilePath);
                try
                {
                    var entries = System.Text.Json.JsonSerializer.Deserialize<List<TerminalHistoryEntry>>(json);
                    if (entries != null && entries.Any(entry => !string.IsNullOrWhiteSpace(entry.Command)))
                        _historyEntries.AddRange(entries.Where(entry => !string.IsNullOrWhiteSpace(entry.Command)).TakeLast(500));
                    else throw new System.Text.Json.JsonException("Legacy history format");
                }
                catch (System.Text.Json.JsonException)
                {
                    var legacy = (System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? new())
                        .Where(command => !string.IsNullOrWhiteSpace(command)).TakeLast(500).ToList();
                    DateTime migrationTime = DateTime.UtcNow;
                    for (int i = 0; i < legacy.Count; i++)
                        _historyEntries.Add(new TerminalHistoryEntry { Command = legacy[i], Shell = ShellKind.PowerShell, TabId = 1, UsedAt = migrationTime.AddTicks(i) });
                }
                _history.Clear();
                _history.AddRange(_historyEntries.OrderBy(entry => entry.UsedAt).Select(entry => entry.Command).Distinct(StringComparer.Ordinal).TakeLast(500));
                _historyIndex = _history.Count;
            }
            catch { }
        }

        private void SaveTerminalHistory()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(HistoryFilePath)!);
                string temp = HistoryFilePath + ".tmp";
                File.WriteAllText(temp, System.Text.Json.JsonSerializer.Serialize(_historyEntries.TakeLast(500)));
                File.Move(temp, HistoryFilePath, overwrite: true);
            }
            catch { }
        }

        private void RecordHistoryCommand(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return;
            _history.RemoveAll(h => string.Equals(h, cmd, StringComparison.Ordinal));
            _history.Add(cmd);
            if (_history.Count > 500) _history.RemoveRange(0, _history.Count - 500);
            bool pinned = _historyEntries.Any(entry => string.Equals(entry.Command, cmd, StringComparison.Ordinal) && entry.IsPinned);
            _historyEntries.RemoveAll(entry => string.Equals(entry.Command, cmd, StringComparison.Ordinal));
            _historyEntries.Add(new TerminalHistoryEntry
            {
                Command = cmd,
                Shell = _currentShell,
                Distro = _currentShell == ShellKind.Wsl ? _selectedWslDistro : "",
                TabId = _activeTabId,
                UsedAt = DateTime.UtcNow,
                IsPinned = pinned
            });
            if (_historyEntries.Count > 500) _historyEntries.RemoveRange(0, _historyEntries.Count - 500);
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

        private bool IsRunningWslTuiActive(ShellSession? session)
        {
            if (_currentShell != ShellKind.Wsl || session == null || !session.CommandRunning ||
                session.Process == null || session.Process.HasExited)
                return false;
            try
            {
                int len = session.Buffer.Length;
                if (len == 0) return false;
                int start = Math.Max(0, len - 4096);
                string tail = session.Buffer.ToString(start, len - start);
                return tail.Contains("Package configuration", StringComparison.OrdinalIgnoreCase)
                    || tail.Contains("<Ok>", StringComparison.OrdinalIgnoreCase)
                    || tail.Contains("<Cancel>", StringComparison.OrdinalIgnoreCase)
                    || tail.Contains("<Yes>", StringComparison.OrdinalIgnoreCase)
                    || tail.Contains("<No>", StringComparison.OrdinalIgnoreCase)
                    || (tail.Contains('┌') && tail.Contains('┘'));
            }
            catch
            {
                return false;
            }
        }

        private bool TryForwardKeyToRunningWslTui(KeyEventArgs e)
        {
            if (_rawInputMode || _currentShell != ShellKind.Wsl) return false;
            if (!string.IsNullOrEmpty(TxtCommand.Text)) return false;
            var mods = Keyboard.Modifiers;
            if ((mods & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return false;
            if (!_sessions.TryGetValue(GetActiveSessionKey(), out var session) || !IsRunningWslTuiActive(session))
                return false;

            string? seq = (mods & ModifierKeys.Shift) != 0 && e.Key == Key.Tab
                ? "\u001b[Z"
                : e.Key switch
                {
                    Key.Up or Key.Down or Key.Right or Key.Left => GetTerminalArrowSequence(e.Key, applicationCursorKeys: false),
                    Key.Enter => "\r",
                    Key.Tab => "\t",
                    Key.Space => " ",
                    Key.Escape => "\u001b",
                    Key.PageUp => "\u001b[5~",
                    Key.PageDown => "\u001b[6~",
                    Key.Home => "\u001b[H",
                    Key.End => "\u001b[F",
                    _ => null
                };
            if (seq == null) return false;

            try
            {
                session.Process!.StandardInput.Write(seq);
                session.Process.StandardInput.Flush();
                e.Handled = true;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void TxtCommand_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (TryForwardKeyToRunningWslTui(e)) return;
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift && GetTerminalKeyBinding("RunCommand").Equals("Enter", StringComparison.OrdinalIgnoreCase))
            {
                e.Handled = true;
                int start = TxtCommand.SelectionStart;
                TxtCommand.SelectedText = Environment.NewLine;
                TxtCommand.CaretIndex = start + Environment.NewLine.Length;
                return;
            }
            if (IsTerminalKeyBinding(e, "RunCommand"))
            {
                e.Handled = true;
                if (AutocompletePopup.IsOpen)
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
                        int insertion = TxtCommand.SelectionStart;
                        TxtCommand.SelectedText = clip;
                        TxtCommand.CaretIndex = Math.Clamp(insertion + clip.Length, 0, TxtCommand.Text.Length);
                    }
                }
                catch { }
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
            IEnumerable<TerminalHistoryEntry> entries = _historyEntries;
            switch (CmbHistoryFilter.SelectedIndex)
            {
                case 1: entries = entries.Where(entry => entry.IsPinned); break;
                case 2: entries = entries.Where(entry => entry.TabId == _activeTabId); break;
                case 3: entries = entries.Where(entry => entry.Shell == _currentShell &&
                    (entry.Shell != ShellKind.Wsl || string.Equals(entry.Distro, _selectedWslDistro, StringComparison.OrdinalIgnoreCase))); break;
            }
            var items = entries
                .Where(entry => string.IsNullOrWhiteSpace(filter) || entry.Command.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry => entry.IsPinned)
                .ThenByDescending(entry => entry.UsedAt)
                .Take(100)
                .Select(entry => new TerminalHistoryListItem(entry.Command,
                    $"{(entry.IsPinned ? "★ " : "  ")}{entry.Shell}{(entry.Shell == ShellKind.Wsl && !string.IsNullOrWhiteSpace(entry.Distro) ? "/" + entry.Distro : "")} · Tab {entry.TabId} · {entry.Command}", entry.IsPinned))
                .ToList();
            LstHistory.ItemsSource = items;
            if (items.Count > 0) LstHistory.SelectedIndex = 0;
            UpdateHistoryPinButton();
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
                FontSize = 23.75,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush
            });
            hdr.Children.Add(new TextBlock
            {
                Text = "Local Ollama",
                FontSize = 15,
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
                FontSize = 15.625,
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
            modelRow.Children.Add(new TextBlock { Text = "Ollama must be running locally", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 14.375, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) });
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
                FontSize = 16.875
            };
            content.Children.Add(resultBox);

            var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
            var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 310, Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 15 };
            DockPanel.SetDock(status, Dock.Left);
            footer.Children.Add(status);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelButton = new Button { Content = MakeTermBtnContent("Cancel", "fm-close.png", 11), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, IsCancel = true };
            var generateButton = new Button { Content = MakeTermBtnContent("Generate", "fm-ai.png", 12), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, IsDefault = true };
            var useButton = new Button { Content = MakeTermBtnContent("Use in terminal", "fm-terminal.png", 12), Padding = new Thickness(14, 7, 14, 7), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderBrush = ThemeEngine.AccentBrush, BorderThickness = new Thickness(1), FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand, IsEnabled = false };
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
            if (LstHistory.SelectedItem is TerminalHistoryListItem selected)
            {
                string cmd = selected.Command;
                HistoryPopup.IsOpen = false;
                TxtCommand.Text = cmd;
                TxtCommand.CaretIndex = cmd.Length;
                TxtCommand.Focus();
                SendCommandToActiveSession();
            }
        }

        private void BtnHistoryClear_Click(object sender, RoutedEventArgs e)
        {
            _historyEntries.RemoveAll(entry => !entry.IsPinned);
            _history.Clear();
            _history.AddRange(_historyEntries.OrderBy(entry => entry.UsedAt).Select(entry => entry.Command).Distinct(StringComparer.Ordinal));
            _historyIndex = _history.Count;
            SaveTerminalHistory();
            RefreshHistoryList(TxtHistorySearch.Text);
        }

        private void BtnHistoryPin_Click(object sender, RoutedEventArgs e)
        {
            if (LstHistory.SelectedItem is not TerminalHistoryListItem selected) return;
            var entry = _historyEntries.LastOrDefault(item => string.Equals(item.Command, selected.Command, StringComparison.Ordinal));
            if (entry == null) return;
            entry.IsPinned = !entry.IsPinned;
            SaveTerminalHistory();
            RefreshHistoryList(TxtHistorySearch.Text);
        }

        private void UpdateHistoryPinButton()
        {
            if (BtnHistoryPin == null) return;
            BtnHistoryPin.IsEnabled = LstHistory?.SelectedItem is TerminalHistoryListItem;
            BtnHistoryPin.Content = LstHistory?.SelectedItem is TerminalHistoryListItem selected && selected.IsPinned
                ? "Unpin selected" : "Pin selected";
        }

        private void CmbHistoryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded && LstHistory != null) RefreshHistoryList(TxtHistorySearch.Text);
        }

        private void LstHistory_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateHistoryPinButton();

        private void TxtCommand_KeyDown(object sender, KeyEventArgs e)
        {
            if (IsTerminalKeyBinding(e, "RunCommand"))
            {
                e.Handled = true;
                SendCommandToActiveSession();
            }
            else if (e.Key == Key.Up && _history.Count > 0 && !TxtCommand.Text.Contains('\n'))
            {
                _historyIndex = Math.Max(0, _historyIndex - 1);
                TxtCommand.Text = _history[_historyIndex];
                TxtCommand.CaretIndex = TxtCommand.Text.Length;
            }
            else if (e.Key == Key.Down && _history.Count > 0 && !TxtCommand.Text.Contains('\n'))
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

        private void TerminalWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            bool control = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            if (_rawInputMode)
            {
                if (control && shift && e.Key == Key.V)
                {
                    e.Handled = true;
                    try
                    {
                        SendRawTerminalPaste(Clipboard.GetText());
                    }
                    catch { }
                    return;
                }
                string? rawSequence = GetRawTerminalKeySequence(e);
                if (rawSequence == "__toggle__") { e.Handled = true; _suppressAutoRawInputForRun = true; ExitRawInputMode(); UpdateSessionStatus(); return; }
                if (rawSequence != null) { e.Handled = true; SendRawTerminalInput(rawSequence); return; }
                if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0 && e.Key is >= Key.A and <= Key.Z)
                    SendRawTerminalInput("\u001b");
                return;
            }
            if (IsTerminalKeyBinding(e, "FindOutput"))
            {
                e.Handled = true;
                BtnFindOutput_Click(sender, e);
            }
            else if (IsTerminalKeyBinding(e, "ReopenTab"))
            {
                e.Handled = true;
                ReopenClosedTab();
            }
            else if (IsTerminalKeyBinding(e, "CloseTab"))
            {
                e.Handled = true;
                if (_tabIds.Count > 1) CloseTab(_activeTabId);
            }
            else if (IsTerminalKeyBinding(e, "History"))
            {
                e.Handled = true;
                OpenHistoryPopup();
            }
            else if (IsTerminalKeyBinding(e, "CopyOutput"))
            {
                e.Handled = true;
                if (_interactiveMode && _interactiveTabId == _activeTabId && InteractiveOutput.SelectionLength > 0)
                    ClipboardService.CopyToClipboard(InteractiveOutput.SelectedText);
                else if (string.IsNullOrWhiteSpace(new TextRange(TxtOutput.Selection.Start, TxtOutput.Selection.End).Text))
                    BtnCopyOutput_Click(sender, e);
                else
                    CopySelectedOutput();
            }
            else if (control && shift && e.Key == Key.V && _interactiveMode && _interactiveTabId == _activeTabId && _interactiveSession != null)
            {
                e.Handled = true;
                try
                {
                    string paste = Clipboard.GetText();
                    if (_interactiveScreen?.BracketedPaste == true) paste = "\u001b[200~" + paste + "\u001b[201~";
                    _interactiveSession.Write(paste);
                }
                catch { }
            }
            else if (IsTerminalKeyBinding(e, "CopyCommand"))
            {
                e.Handled = true;
                BtnCopyCommand_Click(sender, e);
            }
            else if (IsTerminalKeyBinding(e, "InterruptCommand") && TxtCommand.IsKeyboardFocusWithin && string.IsNullOrEmpty(TxtCommand.Text) &&
                     _sessions.TryGetValue(GetActiveSessionKey(), out var activeSession) && activeSession.CommandRunning)
            {
                e.Handled = true;
                CancelActiveCommand();
            }
            else if (IsTerminalKeyBinding(e, "FocusCommand"))
            {
                e.Handled = true;
                TxtCommand.Focus();
            }
            else if (IsTerminalKeyBinding(e, "ToggleRawInput") && BtnRawInput.IsEnabled)
            {
                e.Handled = true;
                ToggleRawInputMode(!_rawInputMode);
            }
        }

        private void BtnRun_Click(object sender, RoutedEventArgs e) => SendCommandToActiveSession();

        private void BtnShortcutHelp_Click(object sender, RoutedEventArgs e)
        {
            string help =
                "Terminal keyboard controls\n\n" +
                $"{GetTerminalKeyBinding("RunCommand")} — run the staged command\n" +
                $"{GetTerminalKeyBinding("FocusCommand")} — focus command entry\n" +
                $"{GetTerminalKeyBinding("History")} — search command history\n" +
                $"{GetTerminalKeyBinding("FindOutput")} — search output across tabs\n" +
                $"{GetTerminalKeyBinding("CloseTab")} — close the active tab\n" +
                $"{GetTerminalKeyBinding("ReopenTab")} — reopen the last closed tab\n" +
                $"{GetTerminalKeyBinding("CopyCommand")} — copy the staged command\n" +
                $"{GetTerminalKeyBinding("CopyOutput")} — copy selected output, or all output\n" +
                $"{GetTerminalKeyBinding("InterruptCommand")} — interrupt the running command\n" +
                $"{GetTerminalKeyBinding("ToggleRawInput")} — toggle raw input for a running WSL text UI; Escape is sent to the program and this shortcut returns to command entry\n\n" +
                "Accessibility\n" +
                "Smart DE follows the Windows reduced-motion setting and supports Windows High Contrast. Choose the High Contrast terminal colour scheme for stronger terminal text contrast.";
            MessageBox.Show(this, help, "Terminal shortcuts and accessibility", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private static readonly Dictionary<string, string> DefaultTerminalKeyBindings = new(StringComparer.OrdinalIgnoreCase)
        {
            ["RunCommand"] = "Enter", ["FocusCommand"] = "F6", ["History"] = "Ctrl+R", ["FindOutput"] = "Ctrl+F",
            ["CloseTab"] = "Ctrl+W", ["ReopenTab"] = "Ctrl+Shift+T", ["CopyCommand"] = "Ctrl+Shift+X",
            ["CopyOutput"] = "Ctrl+Shift+C", ["InterruptCommand"] = "Ctrl+C", ["ToggleRawInput"] = "F7"
        };

        private string GetTerminalKeyBinding(string action)
        {
            var configured = ConfigService.Current.TerminalKeyBindings;
            return configured != null && configured.TryGetValue(action, out string? value) && TryParseTerminalKeyBinding(value, out _, out _)
                ? value : DefaultTerminalKeyBindings[action];
        }

        private bool IsTerminalKeyBinding(KeyEventArgs e, string action)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            return TryParseTerminalKeyBinding(GetTerminalKeyBinding(action), out Key expectedKey, out ModifierKeys expectedModifiers)
                && key == expectedKey && Keyboard.Modifiers == expectedModifiers;
        }

        private static bool TryParseTerminalKeyBinding(string? text, out Key key, out ModifierKeys modifiers)
        {
            key = Key.None; modifiers = ModifierKeys.None;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string[] parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0 || !Enum.TryParse(parts[^1], true, out key) || key == Key.None || key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt)
                return false;
            for (int i = 0; i < parts.Length - 1; i++)
            {
                switch (parts[i].ToLowerInvariant())
                {
                    case "ctrl": case "control": modifiers |= ModifierKeys.Control; break;
                    case "shift": modifiers |= ModifierKeys.Shift; break;
                    case "alt": modifiers |= ModifierKeys.Alt; break;
                    case "win": case "windows": modifiers |= ModifierKeys.Windows; break;
                    default: return false;
                }
            }
            return true;
        }

        private void EditTerminalKeyBindings()
        {
            var dialog = new Window
            {
                Title = "Terminal key bindings", Owner = this, Width = 470, Height = 560,
                WindowStyle = WindowStyle.ToolWindow, ResizeMode = ResizeMode.CanResize,
                MinWidth = 420, MinHeight = 430, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = ThemeEngine.PanelBgBrush, Foreground = ThemeEngine.TextBrush, ShowInTaskbar = false
            };
            var root = new DockPanel { Margin = new Thickness(16) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            DockPanel.SetDock(actions, Dock.Bottom);
            var defaults = new Button { Content = MakeTermBtnContent("Restore defaults", "fm-restore.png", 11), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0) };
            var cancel = new Button { Content = MakeTermBtnContent("Cancel", "fm-close.png", 11), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
            var save = new Button { Content = MakeTermBtnContent("Save", "fm-save.png", 11), Padding = new Thickness(12, 5, 12, 5), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush };
            var keys = new[] { ("RunCommand", "Run command"), ("FocusCommand", "Focus command entry"), ("History", "Command history"),
                ("FindOutput", "Find terminal output"), ("CloseTab", "Close active tab"), ("ReopenTab", "Reopen closed tab"),
                ("CopyCommand", "Copy staged command"), ("CopyOutput", "Copy output"), ("InterruptCommand", "Interrupt command"),
                ("ToggleRawInput", "Toggle WSL raw input") };
            var fields = new Dictionary<string, TextBox>(StringComparer.OrdinalIgnoreCase);
            var form = new StackPanel();
            form.Children.Add(new TextBlock { Text = "Enter key chords as names like Ctrl+Alt+R or F8.", Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(0, 0, 0, 10) });
            foreach (var (id, label) in keys)
            {
                var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                var field = new TextBox { Text = GetTerminalKeyBinding(id), Padding = new Thickness(6, 4, 6, 4) };
                System.Windows.Automation.AutomationProperties.SetName(field, label + " key binding");
                Grid.SetColumn(field, 1); row.Children.Add(field); fields[id] = field; form.Children.Add(row);
            }
            var scroll = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            root.Children.Add(scroll);
            actions.Children.Add(defaults); actions.Children.Add(cancel); actions.Children.Add(save); root.Children.Add(actions);
            dialog.Content = root;
            defaults.Click += (_, _) => { foreach (var (id, _) in keys) fields[id].Text = DefaultTerminalKeyBindings[id]; };
            cancel.Click += (_, _) => dialog.DialogResult = false;
            save.Click += (_, _) =>
            {
                var values = fields.ToDictionary(pair => pair.Key, pair => pair.Value.Text.Trim(), StringComparer.OrdinalIgnoreCase);
                if (values.Any(pair => !TryParseTerminalKeyBinding(pair.Value, out _, out _)))
                {
                    MessageBox.Show(dialog, "Each binding must contain a valid key name, optionally preceded by Ctrl, Shift, Alt, or Win.", "Invalid key binding", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (values.Values.GroupBy(value => value, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
                {
                    MessageBox.Show(dialog, "Each action needs a unique key chord.", "Duplicate key binding", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                ConfigService.Current.TerminalKeyBindings = values;
                ConfigService.Save();
                dialog.DialogResult = true;
            };
            _suppressDeactivateHide = true;
            try { dialog.ShowDialog(); }
            finally { _suppressDeactivateHide = false; }
        }

        private void BtnCopyCommand_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TxtCommand.Text)) return;
            ClipboardService.CopyToClipboard(TxtCommand.Text);
            NotificationService.AddToast("Terminal", "Command copied", "The current command text was copied.");
        }

        private void BtnCancelCommand_Click(object sender, RoutedEventArgs e) => CancelActiveCommand();

        private void UpdateSessionStatus()
        {
            bool running = _sessions.TryGetValue(GetActiveSessionKey(), out var session) && session.CommandRunning;
            bool interactiveForActiveTab = _interactiveMode && _interactiveTabId == _activeTabId;
            bool waiting = running && TxtPassword.Visibility == Visibility.Visible;
            bool tuiActive = running && IsRunningWslTuiActive(session);
            TxtSessionStatus.Text = running
                ? waiting ? "Waiting for input"
                : tuiActive ? "Interactive TUI · Arrows/Tab/Enter navigate"
                : $"Running · {(int)Math.Max(0, (DateTime.UtcNow - session!.CommandStartedAt).TotalSeconds)}s"
                : interactiveForActiveTab ? "Interactive console"
                : session != null && session.LastCommandFinishedAt != DateTime.MinValue && (DateTime.UtcNow - session.LastCommandFinishedAt).TotalSeconds < 8
                    ? $"{(session.CommandHadErrorOutput ? "Error output" : "Finished")} · {(int)session.LastCommandDuration.TotalSeconds}s (exit code unavailable)"
                    : "Ready";
            TxtSessionStatus.Foreground = running ? ThemeEngine.WarningBrush : ThemeEngine.TextSecondaryBrush;
            BtnCancelCommand.IsEnabled = running || interactiveForActiveTab;
            BtnRawInput.Visibility = (_rawInputMode || (_currentShell == ShellKind.Wsl && running)) ? Visibility.Visible : Visibility.Collapsed;
            BtnRawInput.IsEnabled = running || _rawInputMode;
            if (running) _commandClock.Start();
            else _commandClock.Stop();
        }

        private void CancelActiveCommand()
        {
            if (_interactiveMode && _interactiveTabId == _activeTabId && _interactiveSession != null)
            {
                try { _interactiveSession.Write("\u0003"); TxtSessionStatus.Text = "Interrupt sent"; }
                catch (Exception ex) { NotificationService.AddToast("Terminal", "Could not interrupt console", ex.Message); }
                return;
            }
            string key = GetActiveSessionKey();
            if (!_sessions.TryGetValue(key, out var session) || !session.CommandRunning || session.Process == null) return;
            if (_currentShell == ShellKind.Wsl)
            {
                try
                {
                    session.Process.StandardInput.Write("\u0003");
                    session.Process.StandardInput.Flush();
                    TxtSessionStatus.Text = "Interrupt sent";
                }
                catch (Exception ex) { NotificationService.AddToast("Terminal", "Could not interrupt command", ex.Message); }
                return;
            }

            string previousOutput = session.Buffer.ToString();
            session.IsBeingCancelled = true;
            _sessions.Remove(key);
            session.Dispose();
            var restarted = StartSession(key);
            restarted.Buffer.Insert(0, previousOutput + "\n--- Command cancelled; shell restarted at the tab working folder ---\n");
            _sessions[key] = restarted;
            RenderFullBuffer(restarted.Buffer.ToString());
            UpdateSessionStatus();
            NotificationService.AddToast("Terminal", "Command cancelled", "The shell restarted at this tab's saved working folder. In-memory shell variables were cleared.");
        }

        private void BtnShellPwsh_Click(object sender, RoutedEventArgs e)
        {
            StopInteractiveConsoleForActiveTab();
            _currentShell = ShellKind.PowerShell;
            _tabShells[_activeTabId] = _currentShell;
            RenderTabsBar();
            SaveTerminalWorkspace();
            SwitchToActiveSession();
            TxtCommand.Focus();
        }

        private void BtnShellCmd_Click(object sender, RoutedEventArgs e)
        {
            StopInteractiveConsoleForActiveTab();
            _currentShell = ShellKind.Cmd;
            _tabShells[_activeTabId] = _currentShell;
            RenderTabsBar();
            SaveTerminalWorkspace();
            SwitchToActiveSession();
            TxtCommand.Focus();
        }

        private void BtnShellWsl_Click(object sender, RoutedEventArgs e)
        {
            StopInteractiveConsoleForActiveTab();
            _currentShell = ShellKind.Wsl;
            _tabShells[_activeTabId] = _currentShell;
            _tabDistros[_activeTabId] = _selectedWslDistro;
            RenderTabsBar();
            SaveTerminalWorkspace();
            SwitchToActiveSession();
            TxtCommand.Focus();
        }

        private void CmbWslDistro_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingDistros) return;
            if (CmbWslDistro.SelectedItem is string s && !s.StartsWith("("))
            {
                if (!string.Equals(_selectedWslDistro, s, StringComparison.OrdinalIgnoreCase))
                    StopInteractiveConsoleForActiveTab();
                _selectedWslDistro = s;
                _currentShell = ShellKind.Wsl;
                _tabShells[_activeTabId] = ShellKind.Wsl;
                _tabDistros[_activeTabId] = s;
                RenderTabsBar();
                SaveTerminalWorkspace();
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
            StopInteractiveConsoleForActiveTab();
            TxtSessionBannerTitle.Text = "Starting a new shell session…";
            TxtSessionBannerTitle.Foreground = ThemeEngine.AccentBrush;
            string key = GetActiveSessionKey();
            if (_sessions.TryGetValue(key, out var old))
            {
                old.Dispose();
                _sessions.Remove(key);
            }
            SwitchToActiveSession();
            SessionExitedBanner.Visibility = Visibility.Collapsed;
            TxtCommand.Focus();
        }

        private void StopInteractiveConsoleForActiveTab()
        {
            if (!_interactiveMode || _interactiveTabId != _activeTabId) return;
            StopInteractiveConsole();
            string key = GetSessionKeyForTab(_activeTabId,
                _tabShells.GetValueOrDefault(_activeTabId, _currentShell),
                _tabDistros.GetValueOrDefault(_activeTabId, _selectedWslDistro));
            if (_sessions.TryGetValue(key, out var session))
                AppendToSession(key, session, "--- Interactive console stopped because the shell session changed ---");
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
                    : (wslExe, $"-d {QuoteWindowsArgument(_selectedWslDistro)} -- /bin/sh -c \"if command -v fish >/dev/null 2>&1; then exec fish -l; else exec bash -l; fi\""),
                _ => ("powershell.exe", "")
            };
        }

        private void BtnOpenExternal_Click(object sender, RoutedEventArgs e)
        {
            var (exe, args) = GetExternalLaunchArgs();
            Win32ShellService.Launch(exe, args, displayName: "Terminal");
        }

        private void BtnElevateNow_Click(object sender, RoutedEventArgs e)
        {
            var (exe, args) = GetExternalLaunchArgs();
            Win32ShellService.Launch(exe, args, asAdmin: true, displayName: "Administrator terminal");
        }

        private void BtnCopyOutput_Click(object sender, RoutedEventArgs e)
        {
            if (_interactiveMode && _interactiveTabId == _activeTabId && !string.IsNullOrWhiteSpace(InteractiveOutput.Text))
            {
                ClipboardService.CopyToClipboard(InteractiveOutput.Text);
                NotificationService.AddToast("Terminal", "Output Copied", "Interactive terminal screen copied to clipboard.");
                return;
            }
            string key = GetActiveSessionKey();
            string txt = _sessions.TryGetValue(key, out var sess) && sess.Buffer.Length > 0
                ? TokenRegex.Replace(sess.Buffer.ToString(), "")
                : new TextRange(TxtOutput.Document.ContentStart, TxtOutput.Document.ContentEnd).Text;
            if (string.IsNullOrWhiteSpace(txt)) return;
            ClipboardService.CopyToClipboard(txt.TrimEnd());
            NotificationService.AddToast("Terminal", "Output Copied", "Terminal buffer copied to clipboard.");
        }

        private void BtnPauseOutput_Click(object sender, RoutedEventArgs e)
        {
            string key = GetActiveSessionKey();
            if (!_sessions.TryGetValue(key, out var session)) return;
            session.OutputPaused = !session.OutputPaused;
            if (!session.OutputPaused)
                RenderFullBuffer(session.Buffer.ToString());
            UpdatePauseOutputButton();
            UpdateSessionStatus();
            UpdateSplitPaneForActiveTab();
        }

        private void UpdatePauseOutputButton()
        {
            bool paused = _sessions.TryGetValue(GetActiveSessionKey(), out var session) && session.OutputPaused;
            TxtPauseOutput.Text = paused ? "Resume" : "Pause";
            BtnPauseOutput.ToolTip = paused
                ? "Resume rendering output buffered by the active tab"
                : "Pause visible output while continuing to buffer output";
            IconPauseOutput.Source = EmptyStateCard.GetIcon(paused ? "fm-play.png" : "fm-pause.png");
        }

        private void BtnFindOutput_Click(object sender, RoutedEventArgs e)
        {
            OutputFindPopup.IsOpen = true;
            TxtOutputFind.Focus();
            TxtOutputFind.SelectAll();
            RefreshOutputFindMatches();
        }

        private void TxtOutputFind_TextChanged(object sender, TextChangedEventArgs e) => RefreshOutputFindMatches();

        private void RefreshOutputFindMatches()
        {
            if (TxtOutputFindCount == null || TxtOutputFind == null) return;
            _outputFindMatches.Clear();
            _outputFindIndex = -1;
            string query = TxtOutputFind.Text;
            _outputFindSources.Clear();
            foreach (int tabId in _tabIds)
            {
                string text = string.Join("\n", _sessions.Where(pair => pair.Key.EndsWith("#" + tabId, StringComparison.Ordinal))
                    .Select(pair => TokenRegex.Replace(pair.Value.Buffer.ToString(), "")));
                if (string.IsNullOrEmpty(text)) text = _restoredScrollback.GetValueOrDefault(tabId, "");
                if (tabId == _activeTabId && string.IsNullOrEmpty(text))
                    text = new TextRange(TxtOutput.Document.ContentStart, TxtOutput.Document.ContentEnd).Text;
                _outputFindSources[tabId] = text;
                if (string.IsNullOrWhiteSpace(query)) continue;
                bool errorOnly = CmbOutputFindFilter.SelectedIndex == 1;
                bool warningOnly = CmbOutputFindFilter.SelectedIndex == 2;
                int position = 0;
                while (position < text.Length && _outputFindMatches.Count < 2000)
                {
                    int found = text.IndexOf(query, position, StringComparison.OrdinalIgnoreCase);
                    if (found < 0) break;
                    int lineStart = text.LastIndexOf('\n', Math.Max(0, found - 1));
                    lineStart = lineStart < 0 ? 0 : lineStart + 1;
                    int lineEnd = text.IndexOf('\n', found);
                    if (lineEnd < 0) lineEnd = text.Length;
                    string line = text[lineStart..lineEnd];
                    bool classified = Regex.IsMatch(line, @"(?i)\b(error|exception|failed|fatal)\b");
                    bool warning = Regex.IsMatch(line, @"(?i)\b(warn(?:ing)?)\b");
                    if ((!errorOnly || classified) && (!warningOnly || warning)) _outputFindMatches.Add((tabId, found, query.Length));
                    position = found + Math.Max(1, query.Length);
                }
            }
            TxtOutputFindCount.Text = _outputFindMatches.Count == 0
                ? (string.IsNullOrWhiteSpace(query) ? "" : "No matches")
                : $"{_outputFindMatches.Count} matches";
            if (_outputFindMatches.Count > 0)
            {
                _outputFindIndex = 0;
                LstOutputFindResults.ItemsSource = _outputFindMatches.Select((match, index) =>
                {
                    string text = _outputFindSources.GetValueOrDefault(match.TabId, "");
                    int lineStart = text.LastIndexOf('\n', Math.Max(0, match.Start - 1));
                    lineStart = lineStart < 0 ? 0 : lineStart + 1;
                    int lineEnd = text.IndexOf('\n', match.Start);
                    if (lineEnd < 0) lineEnd = text.Length;
                    string line = text[lineStart..lineEnd].Trim();
                    string preview = line.Length > 170 ? line[..167] + "…" : line;
                    string tabName = _tabNames.GetValueOrDefault(match.TabId, $"Tab {match.TabId}");
                    return new OutputFindResult(index, match.TabId, $"[{tabName}] {preview}");
                }).ToList();
                LstOutputFindResults.SelectedIndex = 0;
            }
            else LstOutputFindResults.ItemsSource = null;
        }

        private void SelectOutputFindMatch()
        {
            if (_outputFindIndex < 0 || _outputFindIndex >= _outputFindMatches.Count) return;
            try
            {
                var match = _outputFindMatches[_outputFindIndex];
                if (match.TabId != _activeTabId)
                {
                    _activeTabId = match.TabId;
                    RestoreActiveTabContext(); RenderTabsBar(); SwitchToActiveSession();
                }
                TextPointer? start = TxtOutput.Document.ContentStart.GetPositionAtOffset(match.Start, LogicalDirection.Forward);
                TextPointer? end = start?.GetPositionAtOffset(match.Length, LogicalDirection.Forward);
                if (start == null || end == null) return;
                TxtOutput.Selection.Select(start, end);
                TxtOutputFindCount.Text = $"{_outputFindIndex + 1} / {_outputFindMatches.Count}";
            }
            catch { }
        }

        private void MoveOutputFindMatch(int delta)
        {
            if (_outputFindMatches.Count == 0) return;
            _outputFindIndex = (_outputFindIndex + delta + _outputFindMatches.Count) % _outputFindMatches.Count;
            LstOutputFindResults.SelectedIndex = _outputFindIndex;
            LstOutputFindResults.ScrollIntoView(LstOutputFindResults.SelectedItem);
            SelectOutputFindMatch();
        }

        private void BtnOutputFindPrevious_Click(object sender, RoutedEventArgs e) => MoveOutputFindMatch(-1);
        private void BtnOutputFindNext_Click(object sender, RoutedEventArgs e) => MoveOutputFindMatch(1);
        private void CmbOutputFindFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded) RefreshOutputFindMatches();
        }

        private void BtnOutputFindCopyContext_Click(object sender, RoutedEventArgs e)
        {
            if (_outputFindIndex < 0 || _outputFindIndex >= _outputFindMatches.Count) return;
            var match = _outputFindMatches[_outputFindIndex];
            string text = _outputFindSources.GetValueOrDefault(match.TabId, "");
            int start = text.LastIndexOf('\n', Math.Max(0, match.Start - 1)); start = start < 0 ? 0 : start + 1;
            int end = text.IndexOf('\n', match.Start); if (end < 0) end = text.Length;
            for (int i = 0; i < 2 && start > 0; i++) { int prev = text.LastIndexOf('\n', Math.Max(0, start - 2)); start = prev < 0 ? 0 : prev + 1; }
            for (int i = 0; i < 2 && end < text.Length; i++) { int next = text.IndexOf('\n', end + 1); end = next < 0 ? text.Length : next; }
            ClipboardService.CopyToClipboard(text[start..end].Trim());
            NotificationService.AddToast("Terminal", "Context copied", "The match and nearby lines were copied.");
        }

        private void LstOutputFindResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LstOutputFindResults.SelectedItem is OutputFindResult result)
            {
                _outputFindIndex = result.Index;
                SelectOutputFindMatch();
            }
        }

        private void TxtOutputFind_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                MoveOutputFindMatch((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? -1 : 1);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                OutputFindPopup.IsOpen = false;
                TxtCommand.Focus();
            }
        }

        private void OutputContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            if (sender is ContextMenu menu && menu.Items.Count > 0 && menu.Items[0] is MenuItem item)
                item.IsChecked = _copySelectionAutomatically;
        }

        private void MenuCopyOnSelection_Click(object sender, RoutedEventArgs e)
        {
            if (sender is MenuItem item) _copySelectionAutomatically = item.IsChecked;
            if (_copySelectionAutomatically) CopySelectedOutput();
        }

        private void TxtOutput_SelectionCommitted(object sender, MouseButtonEventArgs e)
        {
            if (_copySelectionAutomatically) CopySelectedOutput();
        }

        private void TxtOutput_KeyUp(object sender, KeyEventArgs e)
        {
            if (_copySelectionAutomatically && (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                CopySelectedOutput();
        }

        private void CopySelectedOutput()
        {
            string selected = new TextRange(TxtOutput.Selection.Start, TxtOutput.Selection.End).Text;
            if (!string.IsNullOrWhiteSpace(selected)) ClipboardService.CopyToClipboard(selected);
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

        private void BtnSplitPane_Click(object sender, RoutedEventArgs e)
        {
            if (_splitEnabledTabs.Contains(_activeTabId))
            {
                _splitEnabledTabs.Remove(_activeTabId);
                if (_splitSessions.Remove(_activeTabId, out var session)) session.Dispose();
            }
            else
            {
                _splitEnabledTabs.Add(_activeTabId);
                _splitShells.TryAdd(_activeTabId, ShellKind.Cmd);
                _splitDistros.TryAdd(_activeTabId, _selectedWslDistro);
            }
            SaveTerminalWorkspace();
            UpdateSplitPaneForActiveTab();
            if (_splitEnabledTabs.Contains(_activeTabId)) TxtSplitCommand.Focus();
        }

        private void BtnSwapSplit_Click(object sender, RoutedEventArgs e)
        {
            if (!_splitEnabledTabs.Contains(_activeTabId)) return;
            ShellKind mainShell = _tabShells.GetValueOrDefault(_activeTabId, _currentShell);
            string mainDistro = _tabDistros.GetValueOrDefault(_activeTabId, _selectedWslDistro);
            string mainWorkingDirectory = _tabWorkingDirectories.GetValueOrDefault(_activeTabId, Environment.CurrentDirectory);
            string mainWslDirectory = _tabWslWorkingDirectories.GetValueOrDefault(_activeTabId, "");
            string splitWorkingDirectory = _splitWorkingDirectories.GetValueOrDefault(_activeTabId, mainWorkingDirectory);
            string splitWslDirectory = _splitWslWorkingDirectories.GetValueOrDefault(_activeTabId, mainWslDirectory);
            _tabShells[_activeTabId] = _splitShells.GetValueOrDefault(_activeTabId, ShellKind.Cmd);
            _tabDistros[_activeTabId] = _splitDistros.GetValueOrDefault(_activeTabId, "");
            _tabWorkingDirectories[_activeTabId] = splitWorkingDirectory;
            _tabWslWorkingDirectories[_activeTabId] = splitWslDirectory;
            _splitShells[_activeTabId] = mainShell;
            _splitDistros[_activeTabId] = mainDistro;
            _splitWorkingDirectories[_activeTabId] = mainWorkingDirectory;
            _splitWslWorkingDirectories[_activeTabId] = mainWslDirectory;
            if (_splitSessions.Remove(_activeTabId, out var splitSession)) splitSession.Dispose();
            _currentShell = _tabShells[_activeTabId];
            _selectedWslDistro = _tabDistros[_activeTabId];
            SaveTerminalWorkspace();
            SwitchToActiveSession();
            UpdateSplitPaneForActiveTab();
        }

        private void BtnSplitToTab_Click(object sender, RoutedEventArgs e)
        {
            if (!_splitEnabledTabs.Contains(_activeTabId)) return;
            ShellKind splitShell = _splitShells.GetValueOrDefault(_activeTabId, ShellKind.Cmd);
            string splitDistro = _splitDistros.GetValueOrDefault(_activeTabId, "");
            string winDir = _splitWorkingDirectories.GetValueOrDefault(_activeTabId,
                _tabWorkingDirectories.GetValueOrDefault(_activeTabId, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
            string wslDir = _splitWslWorkingDirectories.GetValueOrDefault(_activeTabId, _tabWslWorkingDirectories.GetValueOrDefault(_activeTabId, ""));
            _splitEnabledTabs.Remove(_activeTabId);
            if (_splitSessions.Remove(_activeTabId, out var splitSession)) splitSession.Dispose();
            UpdateSplitPaneForActiveTab();
            CreateNewTab(splitShell, splitDistro, "Split", winDir, wslDir);
            SaveTerminalWorkspace();
        }

        private void BtnSplitFontDown_Click(object sender, RoutedEventArgs e) => SetSplitFontSize(_splitFontSizes.GetValueOrDefault(_activeTabId, 12) - 1);
        private void BtnSplitFontUp_Click(object sender, RoutedEventArgs e) => SetSplitFontSize(_splitFontSizes.GetValueOrDefault(_activeTabId, 12) + 1);
        private void SetSplitFontSize(double size)
        {
            size = Math.Clamp(size, 8, 24);
            _splitFontSizes[_activeTabId] = size;
            TxtSplitOutput.FontSize = size * ReadabilityFontScale;
            TxtSplitCommand.FontSize = size * ReadabilityFontScale;
            SaveTerminalWorkspace();
        }

        private void UpdateSplitPaneForActiveTab()
        {
            bool enabled = _splitEnabledTabs.Contains(_activeTabId);
            SplitConsoleBorder.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            TerminalGridSplitter.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            double splitRatio = _splitRatios.GetValueOrDefault(_activeTabId, 0.5);
            ColMain.Width = enabled ? new GridLength(1 - splitRatio, GridUnitType.Star) : new GridLength(1, GridUnitType.Star);
            ColSplit.Width = enabled ? new GridLength(6) : new GridLength(0);
            ColSplitPane.Width = enabled ? new GridLength(splitRatio, GridUnitType.Star) : new GridLength(0);
            if (!enabled) return;

            SetSplitFontSize(_splitFontSizes.GetValueOrDefault(_activeTabId, 12));

            ShellKind shell = _splitShells.GetValueOrDefault(_activeTabId, ShellKind.Cmd);
            _splitShells[_activeTabId] = shell;
            string distro = _splitDistros.GetValueOrDefault(_activeTabId, _selectedWslDistro);
            _updatingSplitPickers = true;
            try
            {
                CmbSplitShell.SelectedItem = shell switch
                {
                    ShellKind.PowerShell => "PowerShell",
                    ShellKind.Wsl => "WSL",
                    _ => "Command Prompt"
                };
                CmbSplitDistro.SelectedItem = distro;
                CmbSplitDistro.IsEnabled = shell == ShellKind.Wsl;
                CmbSplitDistro.Opacity = shell == ShellKind.Wsl ? 1 : 0.55;
                TxtSplitHeader.Text = shell == ShellKind.Wsl && !string.IsNullOrWhiteSpace(distro)
                    ? $"Split Pane · {distro}"
                    : $"Split Pane · {CmbSplitShell.SelectedItem}";
            }
            finally { _updatingSplitPickers = false; }

            if (!_splitSessions.TryGetValue(_activeTabId, out var split) || split.Process == null || split.Process.HasExited ||
                split.Shell != shell || !string.Equals(split.Distro, distro, StringComparison.OrdinalIgnoreCase))
                StartSplitShellSession(_activeTabId, shell, distro);
            else
            {
                TxtSplitOutput.Text = split.Buffer.ToString();
                SplitOutputScroll.ScrollToEnd();
            }
        }

        private void StartSplitShellSession(int tabId, ShellKind shell, string distro)
        {
            if (_splitSessions.Remove(tabId, out var old)) old.Dispose();
            var split = new SplitShellSession { Shell = shell, Distro = distro };
            _splitSessions[tabId] = split;
            if (tabId == _activeTabId) TxtSplitOutput.Clear();
            try
            {
                string workingDirectory = _splitWorkingDirectories.GetValueOrDefault(tabId,
                    _tabWorkingDirectories.GetValueOrDefault(tabId, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
                var psi = new ProcessStartInfo
                {
                    WorkingDirectory = IsUsableLocalWorkingDirectory(workingDirectory) ? workingDirectory : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = shell == ShellKind.Wsl ? Encoding.UTF8 : null,
                    StandardErrorEncoding = shell == ShellKind.Wsl ? Encoding.UTF8 : null,
                    StandardInputEncoding = shell == ShellKind.Wsl ? new UTF8Encoding(false) : null
                };
                if (shell == ShellKind.Wsl)
                {
                    psi.FileName = WslService.GetWslExePath();
                    if (!string.IsNullOrWhiteSpace(distro)) { psi.ArgumentList.Add("-d"); psi.ArgumentList.Add(distro); }
                    psi.ArgumentList.Add("--");
                    psi.ArgumentList.Add("/bin/sh");
                    psi.ArgumentList.Add("-c");
                    string wslDirectory = _splitWslWorkingDirectories.GetValueOrDefault(tabId, _tabWslWorkingDirectories.GetValueOrDefault(tabId, ""));
                    if (string.IsNullOrWhiteSpace(wslDirectory) && IsUsableLocalWorkingDirectory(workingDirectory))
                        wslDirectory = WslService.WindowsPathToWsl(workingDirectory).WslPath;
                    string cdPrefix = !string.IsNullOrWhiteSpace(wslDirectory)
                        ? WslCdCommand(wslDirectory) + " 2>/dev/null || true; "
                        : "";
                    psi.ArgumentList.Add(cdPrefix + "if command -v python3 >/dev/null 2>&1; then exec python3 -c 'import pty; pty.spawn([\"bash\",\"-i\"])'; else exec /bin/bash -i; fi");
                }
                else
                {
                    psi.FileName = shell == ShellKind.PowerShell
                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe")
                        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
                    psi.Arguments = shell == ShellKind.PowerShell ? "-NoLogo -NoExit" : "/Q";
                }

                var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
                split.Process = process;
                process.OutputDataReceived += (_, args) => AppendSplitOutput(tabId, split, args.Data);
                process.ErrorDataReceived += (_, args) => AppendSplitOutput(tabId, split, args.Data);
                process.Exited += (_, _) => Dispatcher.BeginInvoke(() =>
                {
                    if (tabId == _activeTabId && SplitConsoleBorder.Visibility == Visibility.Visible)
                        TxtSplitHeader.Text = "Split Pane · session ended";
                });
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                AppendSplitOutput(tabId, split, $"--- {shell} split shell ready ---");
                if (tabId == _activeTabId) TxtSplitCommand.Focus();
            }
            catch (Exception ex)
            {
                try { split.Process?.Dispose(); } catch { }
                split.Process = null;
                split.Buffer.AppendLine($"Could not start split shell: {ex.Message}");
                if (tabId == _activeTabId) TxtSplitOutput.Text = split.Buffer.ToString();
            }
            SaveTerminalWorkspace();
        }

        private void AppendSplitOutput(int tabId, SplitShellSession session, string? text)
        {
            if (text == null || App.IsShuttingDown) return;
            bool queueDispatch = false;
            lock (session.PendingOutputSync)
            {
                session.PendingOutput.AppendLine(text);
                if (session.PendingOutput.Length > 120000)
                    session.PendingOutput.Remove(0, session.PendingOutput.Length - 90000);
                if (!session.OutputDispatchQueued)
                {
                    session.OutputDispatchQueued = true;
                    queueDispatch = true;
                }
            }
            if (!queueDispatch) return;
            try { Dispatcher.BeginInvoke(() => DrainSplitOutput(tabId, session), System.Windows.Threading.DispatcherPriority.Background); }
            catch { lock (session.PendingOutputSync) { session.OutputDispatchQueued = false; } }
        }

        private void DrainSplitOutput(int tabId, SplitShellSession session)
        {
            string text;
            lock (session.PendingOutputSync)
            {
                text = session.PendingOutput.ToString();
                session.PendingOutput.Clear();
                session.OutputDispatchQueued = false;
            }
            if (text.Length == 0 || !_splitSessions.TryGetValue(tabId, out var current) || !ReferenceEquals(current, session)) return;
            session.Buffer.Append(text);
            if (session.Buffer.Length > 120000)
                session.Buffer.Remove(0, session.Buffer.Length - 90000);
            if (tabId == _activeTabId && SplitConsoleBorder.Visibility == Visibility.Visible)
            {
                TxtSplitOutput.AppendText(text);
                SplitOutputScroll.ScrollToEnd();
            }
        }

        private void CmbSplitShell_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingSplitPickers || CmbSplitShell.SelectedItem is not string selected) return;
            ShellKind shell = selected switch
            {
                "PowerShell" => ShellKind.PowerShell,
                "WSL" => ShellKind.Wsl,
                _ => ShellKind.Cmd
            };
            _splitShells[_activeTabId] = shell;
            if (shell == ShellKind.Wsl && string.IsNullOrWhiteSpace(_splitDistros.GetValueOrDefault(_activeTabId)))
                _splitDistros[_activeTabId] = _selectedWslDistro;
            SaveTerminalWorkspace();
            UpdateSplitPaneForActiveTab();
        }

        private void CmbSplitDistro_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingSplitPickers || CmbSplitDistro.SelectedItem is not string distro || distro.StartsWith("(", StringComparison.Ordinal)) return;
            _splitDistros[_activeTabId] = distro;
            if (_splitEnabledTabs.Contains(_activeTabId) && _splitShells.GetValueOrDefault(_activeTabId) == ShellKind.Wsl)
                StartSplitShellSession(_activeTabId, ShellKind.Wsl, distro);
            SaveTerminalWorkspace();
        }

        private void TerminalGridSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            double total = ColMain.ActualWidth + ColSplitPane.ActualWidth;
            if (total <= 0) return;
            _splitRatios[_activeTabId] = Math.Clamp(ColSplitPane.ActualWidth / total, 0.25, 0.75);
            SaveTerminalWorkspace();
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
                if (!_splitSessions.TryGetValue(_activeTabId, out var split) || split.Process == null) return;
                UpdateSplitWorkingDirectoryFromCommand(cmd, split.Shell);
                try
                {
                    if (split.Shell == ShellKind.Wsl) split.Process.StandardInput.Write(cmd + "\n");
                    else split.Process.StandardInput.WriteLine(cmd);
                    split.Process.StandardInput.Flush();
                }
                catch { }
            }
        }

        private void UpdateSplitWorkingDirectoryFromCommand(string command, ShellKind shell)
        {
            string currentWin = _splitWorkingDirectories.GetValueOrDefault(_activeTabId,
                _tabWorkingDirectories.GetValueOrDefault(_activeTabId, Environment.CurrentDirectory));
            string currentWsl = _splitWslWorkingDirectories.GetValueOrDefault(_activeTabId,
                _tabWslWorkingDirectories.GetValueOrDefault(_activeTabId, ""));
            if (!TryResolveWorkingDirectoryCommand(command, shell, currentWin, currentWsl, out string win, out string wsl)) return;
            if (shell == ShellKind.Wsl) _splitWslWorkingDirectories[_activeTabId] = wsl;
            else _splitWorkingDirectories[_activeTabId] = win;
            SaveTerminalWorkspace();
        }

        private void BtnFolderBookmarks_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu();
            void AddJump(string label, string dir, string iconFile)
            {
                var mi = new MenuItem { Header = label, Icon = EmptyStateCard.MakeIcon(iconFile) };
                mi.Click += (_, _) =>
                {
                    SetActiveWorkingDirectory(dir);
                };
                menu.Items.Add(mi);
            }
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            AddJump("User Profile", user, "fm-home.png");
            AddJump("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "fm-desktop.png");
            AddJump("Downloads", Path.Combine(user, "Downloads"), "fm-downloads.png");
            AddJump("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "fm-documents.png");
            BtnFolderBookmarks.ContextMenu = menu;
            menu.IsOpen = true;
        }

        private void BtnSetWorkingDirectory_Click(object sender, RoutedEventArgs e)
        {
            using var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Choose this tab's working folder",
                SelectedPath = _tabWorkingDirectories.GetValueOrDefault(_activeTabId, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
                ShowNewFolderButton = true
            };
            System.Windows.Forms.DialogResult result;
            _suppressDeactivateHide = true;
            try { result = dlg.ShowDialog(); }
            finally { _suppressDeactivateHide = false; }
            if (result == System.Windows.Forms.DialogResult.OK)
                SetActiveWorkingDirectory(dlg.SelectedPath);
        }

        private void SetActiveWorkingDirectory(string windowsDirectory)
        {
            if (!Directory.Exists(windowsDirectory))
            {
                NotificationService.AddToast("Terminal", "Folder not found", windowsDirectory);
                return;
            }
            _tabWorkingDirectories[_activeTabId] = windowsDirectory;
            string command;
            if (_currentShell == ShellKind.Wsl)
            {
                var (_, wslPath) = WslService.WindowsPathToWsl(windowsDirectory);
                _tabWslWorkingDirectories[_activeTabId] = wslPath;
                command = $"cd -- {QuotePosixArg(wslPath)}";
            }
            else if (_currentShell == ShellKind.Cmd)
                command = $"cd /d \"{windowsDirectory}\"";
            else
                command = $"Set-Location -LiteralPath '{windowsDirectory.Replace("'", "''")}'";

            TxtCommand.Text = command;
            SendCommandToActiveSession();
            RenderTabsBar();
            SaveTerminalWorkspace();
            TxtCommand.Focus();
        }

        private void UpdateTabWorkingDirectoryFromCommand(string command)
        {
            string currentWin = _tabWorkingDirectories.GetValueOrDefault(_activeTabId, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            string currentWsl = _tabWslWorkingDirectories.GetValueOrDefault(_activeTabId, "");
            if (!TryResolveWorkingDirectoryCommand(command, _currentShell, currentWin, currentWsl, out string win, out string wsl)) return;
            if (_currentShell == ShellKind.Wsl) _tabWslWorkingDirectories[_activeTabId] = wsl;
            else _tabWorkingDirectories[_activeTabId] = win;
            RenderTabsBar();
            SaveTerminalWorkspace();
        }

        private static bool TryResolveWorkingDirectoryCommand(string command, ShellKind shell, string currentWin, string currentWsl,
            out string windowsDirectory, out string wslDirectory)
        {
            windowsDirectory = currentWin;
            wslDirectory = currentWsl;
            Match match = Regex.Match(command.Trim(), @"^(?:cd|chdir|pushd|set-location|sl)\s+(?<path>.+)$", RegexOptions.IgnoreCase);
            if (!match.Success) return false;
            string target = match.Groups["path"].Value.Trim();
            if (target.StartsWith("-- ", StringComparison.Ordinal)) target = target[3..].Trim();
            if (target.StartsWith("-LiteralPath ", StringComparison.OrdinalIgnoreCase)) target = target[13..].Trim();
            if (shell == ShellKind.Cmd && target.StartsWith("/d ", StringComparison.OrdinalIgnoreCase)) target = target[3..].Trim();
            if (target.Length >= 2 && ((target[0] == '"' && target[^1] == '"') || (target[0] == '\'' && target[^1] == '\'')))
                target = target[1..^1];
            else if (target.Contains(' ') || target.Contains(';') || target.Contains('|')) return false;

            if (shell == ShellKind.Wsl)
            {
                wslDirectory = NormalizeWslWorkingDirectory(currentWsl, target);
                return !string.IsNullOrWhiteSpace(wslDirectory);
            }

            if (target.Equals("~", StringComparison.Ordinal)) target = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            try
            {
                windowsDirectory = Path.GetFullPath(Environment.ExpandEnvironmentVariables(target), currentWin);
                return Directory.Exists(windowsDirectory);
            }
            catch { return false; }
        }

        private static string NormalizeWslWorkingDirectory(string current, string target)
        {
            target = target.Trim();
            if (target == "~") return "~";
            if (target.StartsWith("~/", StringComparison.Ordinal)) return target;
            if (!target.StartsWith('/', StringComparison.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(current) || current == "~") return "";
                target = current.TrimEnd('/') + "/" + target;
            }
            var parts = new List<string>();
            foreach (string part in target.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == ".") continue;
                if (part == "..")
                {
                    if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                    continue;
                }
                parts.Add(part);
            }
            return "/" + string.Join('/', parts);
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

            if (_closedTabs.Count > 0)
            {
                var closed = _closedTabs.Peek();
                var reopen = new MenuItem
                {
                    Header = $"Reopen {closed.Name}  ·  Ctrl+Shift+T",
                    Icon = EmptyStateCard.MakeIcon("fm-restore.png"),
                    Foreground = ThemeEngine.TextBrush,
                    Padding = new Thickness(10, 7, 10, 7)
                };
                reopen.Click += (_, _) => ReopenClosedTab();
                menu.Items.Add(reopen);
            }
            else
                menu.Items.Add(new MenuItem { Header = "No recently closed tabs", IsEnabled = false, Foreground = ThemeEngine.TextSecondaryBrush, Padding = new Thickness(10, 7, 10, 7) });

            var restoreSessionItem = new MenuItem
            {
                Header = "Restore tabs on app startup",
                IsCheckable = true,
                IsChecked = _restoreLastSession,
                Foreground = ThemeEngine.TextBrush,
                Padding = new Thickness(10, 6, 10, 6)
            };
            restoreSessionItem.Click += (_, _) =>
            {
                _restoreLastSession = restoreSessionItem.IsChecked;
                SaveTerminalWorkspace();
            };
            menu.Items.Add(restoreSessionItem);
            var persistTextItem = new MenuItem
            {
                Header = "Restore scrollback and staged command (stores terminal text locally)",
                IsCheckable = true,
                IsChecked = _persistScrollback,
                Foreground = ThemeEngine.TextBrush,
                Padding = new Thickness(10, 6, 10, 6),
                ToolTip = "Terminal output can contain sensitive text. This is off by default."
            };
            persistTextItem.Header = "Save scrollback for crash recovery";
            persistTextItem.Click += (_, _) => { _persistScrollback = persistTextItem.IsChecked; SaveTerminalWorkspace(); };
            menu.Items.Add(persistTextItem);
            var persistDraftItem = new MenuItem
            {
                Header = "Save unsent command for crash recovery",
                IsCheckable = true,
                IsChecked = _persistDraftCommand,
                Foreground = ThemeEngine.TextBrush,
                Padding = new Thickness(10, 6, 10, 6),
                ToolTip = "The staged command is stored locally and never runs automatically."
            };
            persistDraftItem.Click += (_, _) => { _persistDraftCommand = persistDraftItem.IsChecked; SaveTerminalWorkspace(); };
            menu.Items.Add(persistDraftItem);
            menu.Items.Add(new Separator { Background = ThemeEngine.BorderBrush });
            var profileMenu = new MenuItem
            {
                Header = "Terminal profiles",
                Foreground = ThemeEngine.TextBrush,
                Padding = new Thickness(10, 6, 10, 6)
            };
            if (_terminalProfiles.Count == 0)
                profileMenu.Items.Add(new MenuItem { Header = "No saved profiles", IsEnabled = false, Foreground = ThemeEngine.TextSecondaryBrush });
            foreach (var profile in _terminalProfiles.OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase))
            {
                var profileItem = new MenuItem
                {
                    Header = $"{profile.Name}  ·  {profile.Shell}{(profile.Shell == ShellKind.Wsl && !string.IsNullOrWhiteSpace(profile.Distro) ? " / " + profile.Distro : "")}",
                    Foreground = ThemeEngine.TextBrush,
                    Padding = new Thickness(10, 6, 10, 6)
                };
                var openProfile = new MenuItem { Header = "Open in new tab", Foreground = ThemeEngine.TextBrush };
                openProfile.Click += (_, _) =>
                {
                    CreateNewTab(profile.Shell, profile.Distro, profile.Name, profile.WorkingDirectory, profile.WslWorkingDirectory);
                    if (profile.SplitEnabled)
                    {
                        _splitEnabledTabs.Add(_activeTabId);
                        _splitShells[_activeTabId] = profile.SplitShell;
                        _splitDistros[_activeTabId] = profile.SplitDistro;
                        _splitWorkingDirectories[_activeTabId] = profile.SplitWorkingDirectory;
                        _splitWslWorkingDirectories[_activeTabId] = profile.SplitWslWorkingDirectory;
                        _splitRatios[_activeTabId] = Math.Clamp(profile.SplitRatio, 0.25, 0.75);
                        _splitFontSizes[_activeTabId] = Math.Clamp(profile.SplitFontSize, 8, 24);
                        UpdateSplitPaneForActiveTab();
                    }
                    SaveTerminalWorkspace();
                };
                var renameProfile = new MenuItem { Header = "Rename…", Foreground = ThemeEngine.TextBrush };
                renameProfile.Click += (_, _) => RenameTerminalProfile(profile);
                var deleteProfile = new MenuItem { Header = "Delete", Foreground = ThemeEngine.DangerBrush };
                deleteProfile.Click += (_, _) => DeleteTerminalProfile(profile);
                profileItem.Items.Add(openProfile);
                profileItem.Items.Add(renameProfile);
                profileItem.Items.Add(deleteProfile);
                profileMenu.Items.Add(profileItem);
            }
            profileMenu.Items.Add(new Separator { Background = ThemeEngine.BorderBrush });
            var saveProfileItem = new MenuItem { Header = "Save current tab as profile…", Foreground = ThemeEngine.TextBrush, Padding = new Thickness(10, 6, 10, 6) };
            saveProfileItem.Click += (_, _) => SaveCurrentTabAsProfile();
            profileMenu.Items.Add(saveProfileItem);
            menu.Items.Add(profileMenu);
            var editKeysItem = new MenuItem { Header = "Customize terminal key bindings…", Foreground = ThemeEngine.TextBrush, Padding = new Thickness(10, 6, 10, 6) };
            editKeysItem.Click += (_, _) => EditTerminalKeyBindings();
            menu.Items.Add(editKeysItem);
            menu.Items.Add(new Separator { Background = ThemeEngine.BorderBrush });
            ShellKind tabShell = _tabShells.GetValueOrDefault(_activeTabId, _currentShell);
            string tabDistro = _tabDistros.GetValueOrDefault(_activeTabId, _selectedWslDistro);
            AddNewTabMenuItem(menu, "PowerShell", "Windows  •  ps", "fm-terminal.png", ShellKind.PowerShell, "", tabShell == ShellKind.PowerShell);
            AddNewTabMenuItem(menu, "Command Prompt", "Windows  •  cmd", "fm-run.png", ShellKind.Cmd, "", tabShell == ShellKind.Cmd);

            var wslHeader = new MenuItem
            {
                Header = "WSL distributions",
                IsEnabled = false,
                Foreground = ThemeEngine.TextSecondaryBrush,
                FontSize = 12.5,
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
                        tabShell == ShellKind.Wsl && string.Equals(tabDistro, distro, StringComparison.OrdinalIgnoreCase));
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
                FontSize = 15.625,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush
            });
            txtStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 13.125,
                Foreground = ThemeEngine.TextSecondaryBrush
            });
            Grid.SetColumn(txtStack, 1);
            row.Children.Add(txtStack);

            var arrow = new TextBlock
            {
                Text = isCurrent ? "Active" : "Open →",
                FontSize = 13.125,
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

        private void CreateNewTab(ShellKind shell, string distro, string? customName = null, string? workingDirectory = null, string? wslWorkingDirectory = null)
        {
            string inheritedDirectory = workingDirectory ?? _tabWorkingDirectories.GetValueOrDefault(_activeTabId, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            _currentShell = shell;
            _selectedWslDistro = shell == ShellKind.Wsl ? distro : _selectedWslDistro;
            int id = _nextTabId++;
            _tabShells[id] = shell;
            _tabDistros[id] = shell == ShellKind.Wsl ? distro : "";
            _tabWorkingDirectories[id] = inheritedDirectory;
            if (shell == ShellKind.Wsl)
                _tabWslWorkingDirectories[id] = wslWorkingDirectory ?? (_tabShells.GetValueOrDefault(_activeTabId) == ShellKind.Wsl
                    ? _tabWslWorkingDirectories.GetValueOrDefault(_activeTabId, "")
                    : "");
            if (!string.IsNullOrWhiteSpace(customName)) _tabNames[id] = customName;
            if (shell == ShellKind.Wsl && !string.IsNullOrWhiteSpace(distro))
            {
                _selectedWslDistro = distro;
                _updatingDistros = true;
                try { CmbWslDistro.SelectedItem = distro; }
                finally { _updatingDistros = false; }
            }
            _tabIds.Add(id);
            _activeTabId = id;
            RenderTabsBar();
            SaveTerminalWorkspace();
            SwitchToActiveSession();
            TxtCommand.Focus();
        }

        private void ReopenClosedTab()
        {
            if (_closedTabs.Count == 0) return;
            ClosedTerminalTab closed = _closedTabs.Pop();
            CreateNewTab(closed.Shell, closed.Distro, closed.Name, closed.WorkingDirectory, closed.WslWorkingDirectory);
            if (closed.SplitEnabled)
            {
                _splitEnabledTabs.Add(_activeTabId);
                _splitShells[_activeTabId] = closed.SplitShell;
                _splitDistros[_activeTabId] = closed.SplitDistro;
                _splitRatios[_activeTabId] = closed.SplitRatio;
                _splitFontSizes[_activeTabId] = closed.SplitFontSize;
                _splitWorkingDirectories[_activeTabId] = closed.SplitWorkingDirectory;
                _splitWslWorkingDirectories[_activeTabId] = closed.SplitWslWorkingDirectory;
                UpdateSplitPaneForActiveTab();
            }
            SaveTerminalWorkspace();
            RenderTabsBar();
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
                ShellKind tabShell = _tabShells.GetValueOrDefault(id, ShellKind.PowerShell);
                string shellLabel = tabShell switch
                {
                    ShellKind.PowerShell => "PowerShell",
                    ShellKind.Cmd => "CMD",
                    ShellKind.Wsl => _tabDistros.GetValueOrDefault(id, "WSL") is string distro && !string.IsNullOrWhiteSpace(distro) ? distro : "WSL",
                    _ => "Shell"
                };
                string displayName = _tabNames.TryGetValue(id, out var customName) && !string.IsNullOrWhiteSpace(customName)
                    ? customName
                    : $"Tab {id}";
                string tabTitle = $"{shellLabel} · {displayName}";
                var lbl = new TextBlock
                {
                    Text = tabTitle,
                    FontSize = 13.75,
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
                        FontSize = 14.375,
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
                string workingDirectory = tabShell == ShellKind.Wsl
                    ? _tabWslWorkingDirectories.GetValueOrDefault(id, _tabWorkingDirectories.GetValueOrDefault(id, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
                    : _tabWorkingDirectories.GetValueOrDefault(id, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                chip.ToolTip = $"{shellLabel} · {displayName}\n{workingDirectory}\nClick to switch · Double-click or right-click to rename";
                chip.MouseLeftButtonUp += (_, ev) =>
                {
                    if (ev.ClickCount == 2)
                    {
                        PromptRenameTab(tabCopy);
                        return;
                    }
                    _activeTabId = tabCopy;
                    RenderTabsBar();
                    SaveTerminalWorkspace();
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
            st.Children.Add(new TextBlock { Text = "Rename tab", FontSize = 21.25, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(0, 0, 0, 4) });
            st.Children.Add(new TextBlock { Text = "Choose a label for this session.", FontSize = 15, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(0, 0, 0, 12) });
            var tb = new TextBox { Text = cur, Background = ThemeEngine.InputBrush, Foreground = ThemeEngine.TextBrush, CaretBrush = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 16) };
            tb.KeyDown += (_, ke) =>
            {
                if (ke.Key == Key.Enter) dlg.DialogResult = true;
                else if (ke.Key == Key.Escape) dlg.DialogResult = false;
            };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = MakeTermBtnContent("Cancel", "fm-close.png", 11), MinWidth = 90, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(0, 0, 8, 0), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, IsCancel = true };
            cancel.Click += (_, _) => dlg.DialogResult = false;
            var ok = new Button { Content = MakeTermBtnContent("Rename", "fm-rename.png", 11), MinWidth = 90, Padding = new Thickness(14, 7, 14, 7), Background = ThemeEngine.AccentBrush, Foreground = ThemeEngine.ContrastOnAccentBrush, BorderBrush = ThemeEngine.AccentBrush, BorderThickness = new Thickness(1), FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand, IsDefault = true };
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
                SaveTerminalWorkspace();
            }
        }

        private void CloseTab(int tabId)
        {
            if (_tabIds.Count <= 1) return;
            ShellKind shell = _tabShells.GetValueOrDefault(tabId, ShellKind.PowerShell);
            string distro = _tabDistros.GetValueOrDefault(tabId, "");
            string name = _tabNames.GetValueOrDefault(tabId, $"Tab {tabId}");
            string workingDirectory = _tabWorkingDirectories.GetValueOrDefault(tabId, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            string wslWorkingDirectory = _tabWslWorkingDirectories.GetValueOrDefault(tabId, "");
            bool hasLiveShell = _sessions.Any(pair => pair.Key.EndsWith($"#{tabId}", StringComparison.OrdinalIgnoreCase) &&
                pair.Value.Process is { HasExited: false });
            if (hasLiveShell && MessageBox.Show(this,
                    "Closing this tab stops its shell session and any foreground command. Close it?",
                    "Close terminal tab", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            if (_interactiveMode && _interactiveTabId == tabId)
            {
                StopInteractiveConsole();
                if (_sessions.TryGetValue(GetSessionKeyForTab(tabId, shell, distro), out var ownerSession))
                    AppendToSession(GetSessionKeyForTab(tabId, shell, distro), ownerSession, "--- Interactive console stopped because its tab was closed ---");
            }

            ShellKind splitShell = _splitShells.GetValueOrDefault(tabId, ShellKind.Cmd);
            string splitDistro = _splitDistros.GetValueOrDefault(tabId, "");
            _closedTabs.Push(new ClosedTerminalTab(shell, distro, name, workingDirectory, wslWorkingDirectory,
                _splitEnabledTabs.Contains(tabId), splitShell, splitDistro, _splitRatios.GetValueOrDefault(tabId, 0.5),
                _splitFontSizes.GetValueOrDefault(tabId, 12),
                _splitWorkingDirectories.GetValueOrDefault(tabId, workingDirectory),
                _splitWslWorkingDirectories.GetValueOrDefault(tabId, wslWorkingDirectory)));
            string suffix = $"#{tabId}";
            foreach (var k in _sessions.Keys.Where(k => k.EndsWith(suffix, StringComparison.Ordinal)).ToList())
            {
                _sessions[k].IsBeingCancelled = true;
                _sessions[k].Dispose();
                _sessions.Remove(k);
            }
            if (_splitSessions.Remove(tabId, out var split)) split.Dispose();
            _tabIds.Remove(tabId);
            _tabNames.Remove(tabId);
            _tabShells.Remove(tabId);
            _tabDistros.Remove(tabId);
            _tabWorkingDirectories.Remove(tabId);
            _tabWslWorkingDirectories.Remove(tabId);
            _splitEnabledTabs.Remove(tabId);
            _splitShells.Remove(tabId);
            _splitDistros.Remove(tabId);
            _splitRatios.Remove(tabId);
            _splitFontSizes.Remove(tabId);
            _splitWorkingDirectories.Remove(tabId);
            _splitWslWorkingDirectories.Remove(tabId);
            if (_activeTabId == tabId) _activeTabId = _tabIds[0];
            RenderTabsBar();
            SaveTerminalWorkspace();
            SwitchToActiveSession();
        }

        private string GetSessionKeyForTab(int tabId, ShellKind shell, string distro)
        {
            string shellKey = shell switch
            {
                ShellKind.PowerShell => "PowerShell",
                ShellKind.Cmd => "CMD",
                ShellKind.Wsl => string.IsNullOrEmpty(distro) ? "WSL:Default" : $"WSL:{distro}",
                _ => "PowerShell"
            };
            return $"{shellKey}#{tabId}";
        }

        private void StopInteractiveConsole()
        {
            _interactiveMode = false;
            _interactiveReadCts?.Cancel();
            _interactiveReadCts?.Dispose();
            _interactiveReadCts = null;
            _interactiveSession?.Dispose();
            _interactiveSession = null;
            _interactiveScreen = null;
            _interactiveTabId = 0;
            InteractiveConsoleBorder.Visibility = Visibility.Collapsed;
            ConsoleBorder.Visibility = Visibility.Visible;
            BtnCancelCommand.IsEnabled = false;
            if (IsLoaded) TxtCommand.Focus();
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
                    FontSize = 13.125,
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
                FontSize = 13.125,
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

        private static StackPanel MakeTermBtnContent(string label, string fmFile, double size = 12)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var img = EmptyStateCard.MakeIcon(fmFile, size);
            img.Margin = new Thickness(0, 0, 5, 0);
            sp.Children.Add(img);
            sp.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Hide();
    }
}
