using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class DesktopWidgetsWindow : Window
    {
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private readonly DispatcherTimer _swTimer;
        private readonly DispatcherTimer _widgetInfoTimer;
        private readonly DispatcherTimer _positionSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(600) };
        private bool _positionReady = false;
        private int _elapsedSeconds = 0;
        private bool _swRunning = false;
        private bool _loading = true;

        public DesktopWidgetsWindow()
        {
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this, preferredWidth: 360, preferredHeight: 530);
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: true);
                PositionDefault();
                // 19.9.0: restore the panel's last position (saved on
                // move) so a pinned panel is still where she left it
                // after a restart.
                if (!double.IsNaN(ConfigService.Current.WidgetsPanelLeft) &&
                    !double.IsNaN(ConfigService.Current.WidgetsPanelTop))
                {
                    Left = ConfigService.Current.WidgetsPanelLeft;
                    Top = ConfigService.Current.WidgetsPanelTop;
                }
                SendToBottom();
                _positionReady = true;
            };
            // 19.9.0: while pinned, the panel cannot be dragged at all.
            MouseLeftButtonDown += (_, e) =>
            {
                if (e.ButtonState == MouseButtonState.Pressed &&
                    !ConfigService.Current.WidgetsPanelPinned)
                    try { DragMove(); } catch { }
            };
            LocationChanged += (_, _) =>
            {
                if (!_positionReady) return;
                _positionSaveTimer.Stop();
                _positionSaveTimer.Start();
            };

            if (ConfigService.Current.StickyNotes == null || ConfigService.Current.StickyNotes.Count < 3)
                ConfigService.Current.StickyNotes = new() { ConfigService.Current.StickyNoteText, "", "" };
            else if (string.IsNullOrEmpty(ConfigService.Current.StickyNotes[0]) && !string.IsNullOrEmpty(ConfigService.Current.StickyNoteText))
                ConfigService.Current.StickyNotes[0] = ConfigService.Current.StickyNoteText;

            int noteIdx = Math.Clamp(ConfigService.Current.ActiveStickyNoteIndex, 0, 2);
            TxtStickyNote.Text = ConfigService.Current.StickyNotes[noteIdx];
            TxtStickyNote.FontSize = Math.Clamp(ConfigService.Current.StickyNoteFontSize, 9, 24);
            _loading = false;

            _positionSaveTimer.Tick += (_, _) =>
            {
                _positionSaveTimer.Stop();
                ConfigService.Current.WidgetsPanelLeft = Left;
                ConfigService.Current.WidgetsPanelTop = Top;
                ConfigService.Save();
            };

            BuildNoteColorDots();
            ApplyTheme();
            UpdatePinUi();
            ThemeEngine.ThemeChanged += () => Dispatcher.BeginInvoke(ApplyTheme);

            _swTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _swTimer.Tick += (_, _) =>
            {
                if (_countdownMode)
                {
                    if (_elapsedSeconds > 0) _elapsedSeconds--;
                    TxtTimer.Text = TimeSpan.FromSeconds(_elapsedSeconds).ToString(@"mm\:ss");
                    if (_elapsedSeconds == 0)
                    {
                        _swTimer.Stop();
                        _swRunning = false;
                        _countdownMode = false;
                        BtnTimerToggle.Content = "\uE768";
                        try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
                        NotificationService.AddToast("Desktop Timer", "Time's Up!", "Countdown reached 00:00.");
                    }
                }
                else
                {
                    _elapsedSeconds++;
                    TxtTimer.Text = TimeSpan.FromSeconds(_elapsedSeconds).ToString(@"mm\:ss");
                }
            };

            _widgetInfoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _widgetInfoTimer.Tick += (_, _) => { UpdateWidgetInfo(); RefreshCustomWidgetsAsync(); };
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible) { UpdateWidgetInfo(); RefreshCustomWidgetsAsync(); _widgetInfoTimer.Start(); }
                else _widgetInfoTimer.Stop();
            };
        }

        private bool _compactMode = false;

        private void BtnWidgetCompact_Click(object sender, RoutedEventArgs e)
        {
            _compactMode = !_compactMode;
            var vis = _compactMode ? Visibility.Collapsed : Visibility.Visible;
            NoteHeaderRow.Visibility = vis;
            NoteBox.Visibility = vis;
            CustomWidgetsSection.Visibility = vis;
            MiniCalcRow.Visibility = vis;
            Height = _compactMode ? 175 : 490;
            BtnWidgetCompact.Background = _compactMode ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
            BtnWidgetCompact.Foreground = _compactMode ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
        }

        private void UpdateWidgetInfo()
        {
            TxtWidgetDate.Text = DateTime.Now.ToString("ddd, MMM d");
            var (cpu, ram) = SystemMonitorService.CaptureLite();
            TxtWidgetStats.Text = $"CPU {cpu:F0}%  RAM {ram:F0}%";
            TxtMediaTrack.Text = MediaService.GetNowPlayingLabel();
            RenderReminders();
            try
            {
                var utc = DateTime.UtcNow;
                string zrh = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time")).ToString("HH:mm");
                string lon = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time")).ToString("HH:mm");
                string nyc = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time")).ToString("HH:mm");
                string tyo = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time")).ToString("HH:mm");
                TxtWorldClock.Text = $"ZRH {zrh}  •  LON {lon}  •  NYC {nyc}  •  TYO {tyo}";
            }
            catch { }

            _ = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var snap = SystemMonitorService.Capture();
                    long pingMs = -1;
                    try
                    {
                        using var ping = new System.Net.NetworkInformation.Ping();
                        var reply = ping.Send("1.1.1.1", 800);
                        if (reply.Status == System.Net.NetworkInformation.IPStatus.Success)
                            pingMs = reply.RoundtripTime;
                    }
                    catch { }
                    string pingStr = pingMs >= 0 ? $"{pingMs} ms" : "-- ms";
                    Dispatcher.BeginInvoke(() =>
                    {
                        TxtWidgetNetPing.Text = $"↓ {snap.NetworkDownMbps:F1} Mbps  ↑ {snap.NetworkUpMbps:F1} Mbps  •  Ping {pingStr}";
                    });
                }
                catch { }
            });
        }

        private void PositionDefault()
        {
            var bounds = System.Windows.Forms.Screen.PrimaryScreen?.Bounds
                ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            var src = PresentationSource.FromVisual(this);
            double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            Left = (bounds.Right / sx) - Width - 120;
            // 19.8.3: widgets are desktop-anchored too — offset by the
            // (always two-row) Top Bar height + margin, like the icons.
            Top = (bounds.Top / sy) + Win32ShellService.EffectiveTopBarHeightDip + 16;
        }

        private void SendToBottom()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, new IntPtr(1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
            }
            catch { }
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            RootBorder.Background = ThemeEngine.BlendedBgBrush;
            RootBorder.BorderBrush = ThemeEngine.BorderBrush;
            RootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
            RootBorder.CornerRadius = new CornerRadius(classic ? 10 : 16);
            RootBorder.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 18, ShadowDepth = 4, Opacity = 0.4 };
            ApplyNoteColor();
            NoteBox.BorderBrush = ThemeEngine.BorderBrush;
            NoteBox.BorderThickness = new Thickness(classic ? 1.5 : 1);
            NoteBox.CornerRadius = new CornerRadius(classic ? 8 : 12);
            MediaCard.Background = classic ? ThemeEngine.BrushFromHex("#74B9DA") : ThemeEngine.SurfaceBrush;
            MediaCard.BorderBrush = ThemeEngine.BorderBrush;
            MediaCard.BorderThickness = new Thickness(classic ? 1.5 : 1);
            MediaCard.CornerRadius = new CornerRadius(classic ? 8 : 12);
            StatsStrip.Background = ThemeEngine.SurfaceBrush;
            StatsStrip.BorderBrush = ThemeEngine.BorderBrush;

            var fg = ThemeEngine.TextBrush;
            TxtTitle.Foreground = fg;
            LblMediaHeader.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtMediaTrack.Foreground = fg;
            TxtWidgetDate.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtWidgetStats.Foreground = ThemeEngine.AccentBrush;
            TxtMiniCalc.Background = ThemeEngine.BgBrush;
            TxtMiniCalc.Foreground = fg;
            TxtMiniCalc.BorderBrush = ThemeEngine.BorderBrush;
            BtnMiniCalcResult.Background = ThemeEngine.AccentBrush;
            BtnMiniCalcResult.Foreground = ThemeEngine.ContrastOnAccentBrush;
            BtnMiniCalcResult.BorderBrush = ThemeEngine.AccentBrush;
            LblNote.Foreground = ThemeEngine.TextSecondaryBrush;
            LblCustomWidgets.Foreground = ThemeEngine.TextSecondaryBrush;
            TxtTimer.Foreground = ThemeEngine.AccentBrush;
            TxtStickyNote.Foreground = fg;
            TxtStickyNote.CaretBrush = fg;

            foreach (var tb in new[] { TxtWidgetCmdTitle, TxtWidgetCmd })
            {
                tb.Background = ThemeEngine.SurfaceBrush;
                tb.Foreground = fg;
                tb.BorderBrush = ThemeEngine.BorderBrush;
            }

            foreach (var b in new[] { BtnTimerToggle, BtnTimerReset, BtnTimerAdd5, BtnAddCustomWidget, BtnRefreshCustomWidgets, BtnNoteFontDec, BtnNoteFontInc, BtnNoteCopy, BtnNoteSaveMd, BtnNoteClear })
            {
                b.Background = ThemeEngine.SurfaceBrush;
                b.Foreground = fg;
                b.BorderBrush = ThemeEngine.BorderBrush;
            }
            TxtNoteStats.Foreground = ThemeEngine.TextSecondaryBrush;
            UpdateNoteStats();
            foreach (var b in new[] { BtnWPrev, BtnWPlay, BtnWNext })
            {
                b.Background = Brushes.Transparent;
                b.Foreground = fg;
            }
            UpdatePinUi();
        }

        private void TxtStickyNote_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            UpdateNoteStats();
            if (_loading) return;
            ConfigService.Current.StickyNoteText = TxtStickyNote.Text;
            int noteIdx = Math.Clamp(ConfigService.Current.ActiveStickyNoteIndex, 0, 2);
            if (ConfigService.Current.StickyNotes.Count > noteIdx)
                ConfigService.Current.StickyNotes[noteIdx] = TxtStickyNote.Text;
            ConfigService.Save();
        }

        private void UpdateNoteStats()
        {
            string txt = TxtStickyNote.Text ?? "";
            int chars = txt.Length;
            int words = string.IsNullOrWhiteSpace(txt)
                ? 0
                : txt.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
            TxtNoteStats.Text = $"{words} {(words == 1 ? "word" : "words")} · {chars} chars";
        }

        private void BtnNoteClear_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(TxtStickyNote.Text)) return;
            TxtStickyNote.Clear();
            UpdateNoteStats();
            NotificationService.AddToast("Sticky Note", "Note Cleared", "Sticky note cleared.");
        }

        private void BtnNoteFontDec_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.StickyNoteFontSize = Math.Clamp(ConfigService.Current.StickyNoteFontSize - 1, 9, 24);
            TxtStickyNote.FontSize = ConfigService.Current.StickyNoteFontSize;
            ConfigService.Save();
        }

        private void BtnNoteFontInc_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.StickyNoteFontSize = Math.Clamp(ConfigService.Current.StickyNoteFontSize + 1, 9, 24);
            TxtStickyNote.FontSize = ConfigService.Current.StickyNoteFontSize;
            ConfigService.Save();
        }

        private void BtnNoteCopy_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TxtStickyNote.Text)) return;
            ClipboardService.CopyToClipboard(TxtStickyNote.Text);
            NotificationService.AddToast("Sticky Note", "Note Copied", "Copied to clipboard.");
        }

        private void BtnNoteSaveMd_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TxtStickyNote.Text)) return;
            try
            {
                string dest = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    $"StickyNote-{DateTime.Now:yyyyMMdd-HHmmss}.md");
                System.IO.File.WriteAllText(dest, TxtStickyNote.Text);
                NotificationService.AddToast("Sticky Note", "Exported to Desktop", System.IO.Path.GetFileName(dest));
            }
            catch { }
        }

        private void BtnNoteTab_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int idx))
            {
                _loading = true;
                ConfigService.Current.ActiveStickyNoteIndex = Math.Clamp(idx, 0, 2);
                TxtStickyNote.Text = ConfigService.Current.StickyNotes[ConfigService.Current.ActiveStickyNoteIndex];
                _loading = false;
                ConfigService.Save();
                UpdateNoteTabStyles();
                UpdateNoteStats();
            }
        }

        private void BuildNoteColorDots()
        {
            NoteColorDots.Children.Clear();
            foreach (var hex in new[] { "", "#78350F", "#064E3B", "#0C4A6E", "#881337" })
            {
                string captured = hex;
                var dot = new Button
                {
                    Width = 12,
                    Height = 12,
                    Margin = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(0),
                    Background = string.IsNullOrEmpty(captured) ? ThemeEngine.SurfaceBrush : ThemeEngine.BrushFromHex(captured),
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = string.IsNullOrEmpty(captured) ? "Default Theme Color" : "Note Accent"
                };
                dot.Click += (_, _) =>
                {
                    ConfigService.Current.StickyNoteColorHex = captured;
                    ConfigService.Save();
                    ApplyNoteColor();
                };
                NoteColorDots.Children.Add(dot);
            }
        }

        private void ApplyNoteColor()
        {
            string hex = ConfigService.Current.StickyNoteColorHex;
            NoteBox.Background = string.IsNullOrWhiteSpace(hex) ? ThemeEngine.SurfaceBrush : ThemeEngine.BrushFromHex(hex, 0.55);
            UpdateNoteTabStyles();
        }

        private void UpdateNoteTabStyles()
        {
            int cur = Math.Clamp(ConfigService.Current.ActiveStickyNoteIndex, 0, 2);
            var btns = new[] { BtnNote1, BtnNote2, BtnNote3 };
            for (int i = 0; i < btns.Length; i++)
            {
                bool active = i == cur;
                btns[i].Background = active ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
                btns[i].Foreground = active ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
                btns[i].BorderBrush = active ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
            }
        }

        public void StartFocusTimerIfStopped()
        {
            if (!_swRunning)
            {
                _swRunning = true;
                _swTimer.Start();
                BtnTimerToggle.Content = "\uE769";
            }
        }

        private void BtnTimerToggle_Click(object sender, RoutedEventArgs e)
        {
            _swRunning = !_swRunning;
            if (_swRunning) _swTimer.Start();
            else _swTimer.Stop();
            BtnTimerToggle.Content = _swRunning ? "\uE769" : "\uE768";
        }

        private bool _countdownMode;

        private void BtnTimerAdd5_Click(object sender, RoutedEventArgs e)
        {
            if (!_countdownMode)
            {
                _countdownMode = true;
                _elapsedSeconds = 0;
            }
            _elapsedSeconds += 300;
            TxtTimer.Text = TimeSpan.FromSeconds(_elapsedSeconds).ToString(@"mm\:ss");
            if (!_swRunning)
            {
                _swRunning = true;
                _swTimer.Start();
                BtnTimerToggle.Content = "\uE769";
            }
        }

        private void BtnTimerReset_Click(object sender, RoutedEventArgs e)
        {
            _swTimer.Stop();
            _swRunning = false;
            _countdownMode = false;
            _elapsedSeconds = 0;
            TxtTimer.Text = "00:00";
            BtnTimerToggle.Content = "\uE768";
        }

        // ── 19.9.0: widget pinning (replaces collapsing) ────────────────
        // The collapse feature is removed entirely: the panel always
        // shows its full content and the collapse control is gone, so a
        // panel saved in any earlier state simply loads expanded (the
        // collapsed state was never persisted). In its place, Pin locks
        // the panel in place: while pinned, dragging is fully disabled
        // (see the MouseLeftButtonDown handler) and the panel's position
        // — saved on every move — is restored on restart.

        private void BtnWidgetPin_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.Current.WidgetsPanelPinned = !ConfigService.Current.WidgetsPanelPinned;
            ConfigService.Save();
            UpdatePinUi();
            NotificationService.AddToast("Desktop Widgets",
                ConfigService.Current.WidgetsPanelPinned ? "Widgets Pinned" : "Widgets Unpinned",
                ConfigService.Current.WidgetsPanelPinned
                    ? "The widgets panel is locked in place."
                    : "The widgets panel can be dragged again.");
        }

        private void UpdatePinUi()
        {
            bool pinned = ConfigService.Current.WidgetsPanelPinned;
            BtnWidgetPin.Background = pinned ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush;
            BtnWidgetPin.Foreground = pinned ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;
            BtnWidgetPin.BorderBrush = pinned ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
            BtnWidgetPin.ToolTip = pinned
                ? "Pinned — the widgets panel can't be moved. Click to unpin."
                : "Pin Widgets in Place";
        }

        private string _miniCalcCopyVal = "";

        private void TxtMiniCalc_TextChanged(object sender, TextChangedEventArgs e)
        {
            string q = TxtMiniCalc.Text.Trim();
            if (string.IsNullOrEmpty(q))
            {
                _miniCalcCopyVal = "";
                BtnMiniCalcResult.Content = "=";
                return;
            }
            var res = SearchActionService.EvaluateQuickAction(q.StartsWith("=") || q.Contains(" to ", StringComparison.OrdinalIgnoreCase) ? q : "=" + q);
            if (res != null && res.IsCopyAction)
            {
                _miniCalcCopyVal = res.CopyValue;
                BtnMiniCalcResult.Content = res.Title;
            }
            else
            {
                _miniCalcCopyVal = "";
                BtnMiniCalcResult.Content = "?";
            }
        }

        private void BtnMiniCalcResult_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_miniCalcCopyVal)) return;
            ClipboardService.CopyToClipboard(_miniCalcCopyVal);
            NotificationService.AddToast("Calculator", "Result Copied", _miniCalcCopyVal);
        }

        private void RenderReminders()
        {
            RemindersPanel.Children.Clear();
            var upcoming = ConfigService.Current.Reminders.Where(r => !r.Done).Take(3).ToList();
            RemindersSection.Visibility = upcoming.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var r in upcoming)
            {
                var captured = r;
                var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = $"🔔 {captured.Title} ({captured.Date})", FontSize = 11, Foreground = ThemeEngine.TextBrush, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                var done = new Button { Content = "✓", FontSize = 10, Padding = new Thickness(5, 1, 5, 1), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.AccentBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                done.Click += (_, _) => { captured.Done = true; ConfigService.Save(); RenderReminders(); };
                Grid.SetColumn(done, 1);
                row.Children.Add(done);
                RemindersPanel.Children.Add(row);
            }
        }

        private void BtnWPrev_Click(object sender, RoutedEventArgs e) => MediaService.PrevTrack();
        private void BtnWPlay_Click(object sender, RoutedEventArgs e) => MediaService.PlayPause();
        private void BtnWNext_Click(object sender, RoutedEventArgs e) => MediaService.NextTrack();

        private void BtnAddCustomWidget_Click(object sender, RoutedEventArgs e)
        {
            string title = TxtWidgetCmdTitle.Text.Trim();
            string cmd = TxtWidgetCmd.Text.Trim();
            if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(cmd)) return;

            ConfigService.Current.CustomWidgets.Add(new Models.CustomWidgetConfig
            {
                Title = title,
                Shell = "PowerShell",
                Command = cmd,
                RefreshSeconds = 10
            });
            ConfigService.Save();
            TxtWidgetCmdTitle.Text = "";
            TxtWidgetCmd.Text = "";
            RefreshCustomWidgetsAsync();
        }

        private bool _customWidgetsInFlight = false;

        private void BtnRefreshCustomWidgets_Click(object sender, RoutedEventArgs e) => RefreshCustomWidgetsAsync();

        private async void RefreshCustomWidgetsAsync()
        {
            if (_customWidgetsInFlight) return;
            var widgets = ConfigService.Current.CustomWidgets.ToList();
            if (widgets.Count == 0)
            {
                CustomWidgetsPanel.Children.Clear();
                return;
            }

            _customWidgetsInFlight = true;
            try
            {
                var results = await System.Threading.Tasks.Task.Run(() =>
                {
                    var list = new System.Collections.Generic.List<(Models.CustomWidgetConfig Cfg, string Output)>();
                    foreach (var w in widgets)
                    {
                        string outStr = "(no output)";
                        try
                        {
                            var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -Command \"{w.Command.Replace("\"", "\\\"")}\"")
                            {
                                RedirectStandardOutput = true,
                                RedirectStandardError = true,
                                UseShellExecute = false,
                                CreateNoWindow = true
                            };
                            using var p = System.Diagnostics.Process.Start(psi);
                            if (p != null)
                            {
                                var outTask = p.StandardOutput.ReadToEndAsync();
                                _ = p.StandardError.ReadToEndAsync();
                                if (!p.WaitForExit(2500))
                                {
                                    try { p.Kill(entireProcessTree: true); } catch { }
                                }
                                string stdout = (outTask.Wait(500) ? outTask.Result : "").Trim();
                                if (!string.IsNullOrEmpty(stdout)) outStr = stdout;
                            }
                        }
                        catch (Exception ex) { outStr = ex.Message; }
                        list.Add((w, outStr));
                    }
                    return list;
                });

                CustomWidgetsPanel.Children.Clear();
                foreach (var (cfg, output) in results)
                {
                    var card = new System.Windows.Controls.Border
                    {
                        Background = ThemeEngine.SurfaceBrush,
                        BorderBrush = ThemeEngine.BorderBrush,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(8, 5, 8, 5),
                        Margin = new Thickness(0, 0, 0, 4)
                    };
                    var g = new System.Windows.Controls.Grid();
                    g.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

                    var sp = new System.Windows.Controls.StackPanel();
                    sp.Children.Add(new System.Windows.Controls.TextBlock { Text = cfg.Title, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.AccentBrush });
                    sp.Children.Add(new System.Windows.Controls.TextBlock { Text = output, FontSize = 11.5, Foreground = ThemeEngine.TextBrush, TextWrapping = TextWrapping.Wrap });
                    System.Windows.Controls.Grid.SetColumn(sp, 0);
                    g.Children.Add(sp);

                    var btnsRow = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
                    string capOut = output;
                    string capTitle = cfg.Title;
                    var copyW = new System.Windows.Controls.Button
                    {
                        Content = "📋",
                        Background = Brushes.Transparent,
                        Foreground = ThemeEngine.TextSecondaryBrush,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(4, 0, 4, 0),
                        Cursor = Cursors.Hand,
                        ToolTip = "Copy Widget Output"
                    };
                    copyW.Click += (_, _) =>
                    {
                        ClipboardService.CopyToClipboard(capOut);
                        NotificationService.AddToast("Widget", $"{capTitle} Copied", capOut);
                    };
                    btnsRow.Children.Add(copyW);

                    var del = new System.Windows.Controls.Button
                    {
                        Content = "✕",
                        Background = Brushes.Transparent,
                        Foreground = ThemeEngine.DangerBrush,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(4, 1, 4, 1),
                        Cursor = Cursors.Hand,
                        VerticalAlignment = VerticalAlignment.Top
                    };
                    var captured = cfg;
                    del.Click += (_, _) =>
                    {
                        ConfigService.Current.CustomWidgets.Remove(captured);
                        ConfigService.Save();
                        RefreshCustomWidgetsAsync();
                    };
                    btnsRow.Children.Add(del);
                    System.Windows.Controls.Grid.SetColumn(btnsRow, 1);
                    g.Children.Add(btnsRow);

                    card.Child = g;
                    CustomWidgetsPanel.Children.Add(card);
                }
            }
            catch { }
            finally { _customWidgetsInFlight = false; }
        }
    }
}
