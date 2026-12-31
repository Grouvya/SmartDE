using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;
using Microsoft.Win32;

namespace GrouvyaDesktop.Views
{
    /// <summary>
    /// A classic Run dialog (the Win+R box Windows ships), which Smart DE did not
    /// have: type a program, folder, document, settings URI (ms-settings:…) or URL
    /// and it is opened through the shell. Remembers the last 15 commands in
    /// ConfigService (DesktopConfig.RunHistory). Code-only window, styled like
    /// CommandPaletteWindow.
    /// </summary>
    public class RunDialogWindow : Window
    {
        private readonly ComboBox _combo;
        private readonly Border _root;
        private readonly TextBlock _lblTitle;
        private readonly TextBlock _lblHint;
        private readonly TextBlock _lblOpen;
        private readonly Button _btnBrowse;
        private readonly Button _btnClearHist;
        private readonly CheckBox _chkAdmin;
        private readonly Button _btnOk;
        private readonly Button _btnCancel;
        private bool _suppressDeactivateHide;

        public RunDialogWindow()
        {
            Title = "Run";
            Width = 470;
            Height = 262;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;

            _root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 16),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(16),
                Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 24,
                    ShadowDepth = 6,
                    Opacity = 0.48
                }
            };

            var panel = new StackPanel();
            panel.Children.Add(new Border { Height = 1, Margin = new Thickness(14, -15, 14, 14), Background = ThemeEngine.BorderBrush, Opacity = 0.4, IsHitTestVisible = false });

            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var runIcon = new Image
            {
                Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-run.png")),
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(runIcon, BitmapScalingMode.HighQuality);
            titleRow.Children.Add(runIcon);
            _lblTitle = new TextBlock { Text = "Run", FontSize = 18.75, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(_lblTitle);
            panel.Children.Add(titleRow);

            _lblHint = new TextBlock
            {
                Text = "Type the name of a program, folder, document, settings page (e.g. ms-settings:) or web address, and Smart DE will open it.",
                FontSize = 14.375,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 12)
            };
            panel.Children.Add(_lblHint);

            _lblOpen = new TextBlock { Text = "Open:", FontSize = 14.375, Margin = new Thickness(0, 0, 0, 4) };
            panel.Children.Add(_lblOpen);

            var inputRow = new Grid();
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _combo = new ComboBox
            {
                IsEditable = true,
                IsTextSearchEnabled = false,
                FontSize = 15.625,
                Padding = new Thickness(6, 3, 6, 3)
            };
            _combo.PreviewKeyDown += OnComboKeyDown;
            inputRow.Children.Add(_combo);

            _btnBrowse = new Button
            {
                Content = EmptyStateCard.MakeIconText("Browse...", "fm-folder.png"),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(8, 0, 0, 0),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            _btnBrowse.Click += BtnBrowse_Click;
            Grid.SetColumn(_btnBrowse, 1);
            inputRow.Children.Add(_btnBrowse);
            panel.Children.Add(inputRow);

            _chkAdmin = new CheckBox
            {
                Content = "Run as Administrator",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 10, 0, 0)
            };
            panel.Children.Add(_chkAdmin);

            var footerGrid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            _btnClearHist = new Button
            {
                Content = EmptyStateCard.MakeIconText("Clear History", "fm-trash.png"),
                Padding = new Thickness(10, 5, 10, 5),
                HorizontalAlignment = HorizontalAlignment.Left,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            _btnClearHist.Click += (_, _) =>
            {
                ConfigService.Current.RunHistory.Clear();
                ConfigService.Save();
                _combo.Items.Clear();
            };
            footerGrid.Children.Add(_btnClearHist);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            _btnCancel = new Button
            {
                Content = EmptyStateCard.MakeIconText("Cancel", "fm-exit.png"),
                Padding = new Thickness(14, 5, 14, 5),
                Margin = new Thickness(0, 0, 8, 0),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            _btnCancel.Click += (_, _) => Hide();
            btnRow.Children.Add(_btnCancel);

            _btnOk = new Button
            {
                Content = EmptyStateCard.MakeIconText("OK", "fm-run.png"),
                Padding = new Thickness(18, 5, 18, 5),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                IsDefault = true
            };
            _btnOk.Click += (_, _) => Execute();
            btnRow.Children.Add(_btnOk);
            footerGrid.Children.Add(btnRow);
            panel.Children.Add(footerGrid);

            _root.Child = panel;
            Content = _root;

            ContentAwareWindowHelper.Attach(this, preferredWidth: 470, preferredHeight: 262);
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: !ThemeEngine.IsClassicRetroMode);
            };
            Deactivated += (_, _) => { if (IsVisible && !_suppressDeactivateHide) Hide(); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            Action themeHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += themeHandler;
            Closed += (_, _) => ThemeEngine.ThemeChanged -= themeHandler;
            ApplyTheme();
        }

        public void OpenDialog()
        {
            ApplyTheme();
            _combo.Items.Clear();
            foreach (var h in ConfigService.Current.RunHistory)
                _combo.Items.Add(h);
            foreach (var preset in new[] { "wt", "powershell", "cmd", "taskmgr", "regedit", "services.msc", "control", "ms-settings:" })
            {
                if (!ConfigService.Current.RunHistory.Contains(preset, StringComparer.OrdinalIgnoreCase))
                    _combo.Items.Add(preset);
            }
            _combo.Text = "";
            _chkAdmin.IsChecked = false;
            Show();
            UiAnimationHelper.AnimatePopIn(this, 140);
            Activate();
            _combo.Focus();
        }

        private void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            _root.Background = ThemeEngine.BlendedBgBrush;
            _root.BorderBrush = ThemeEngine.BorderBrush;
            _root.BorderThickness = new Thickness(classic ? 2 : 1);
            _root.CornerRadius = new CornerRadius(classic ? 0 : 16);
            _root.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.48 };
            _lblTitle.Foreground = ThemeEngine.TextBrush;
            _lblHint.Foreground = ThemeEngine.TextSecondaryBrush;
            _lblOpen.Foreground = ThemeEngine.TextBrush;
            _combo.Background = ThemeEngine.SurfaceBrush;
            _combo.Foreground = ThemeEngine.TextBrush;
            _combo.BorderBrush = ThemeEngine.BorderBrush;
            _btnBrowse.Background = ThemeEngine.SurfaceBrush;
            _btnBrowse.Foreground = ThemeEngine.TextBrush;
            _btnBrowse.BorderBrush = ThemeEngine.BorderBrush;
            _chkAdmin.Foreground = ThemeEngine.TextBrush;
            _btnClearHist.Background = ThemeEngine.SurfaceBrush;
            _btnClearHist.Foreground = ThemeEngine.TextSecondaryBrush;
            _btnClearHist.BorderBrush = ThemeEngine.BorderBrush;
            _btnCancel.Background = ThemeEngine.SurfaceBrush;
            _btnCancel.Foreground = ThemeEngine.TextBrush;
            _btnCancel.BorderBrush = ThemeEngine.BorderBrush;
            _btnOk.Background = ThemeEngine.AccentBrush;
            _btnOk.Foreground = ThemeEngine.ContrastOnAccentBrush;
            _btnOk.BorderBrush = ThemeEngine.AccentBrush;
        }

        private void OnComboKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                _combo.IsDropDownOpen = false;
                if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) _chkAdmin.IsChecked = true;
                Execute();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && !_combo.IsDropDownOpen)
            {
                Hide();
                e.Handled = true;
            }
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Browse",
                Filter = "Programs (*.exe;*.com;*.bat;*.cmd)|*.exe;*.com;*.bat;*.cmd|All Files (*.*)|*.*"
            };
            bool? picked;
            _suppressDeactivateHide = true;
            try { picked = dlg.ShowDialog(this); }
            finally { _suppressDeactivateHide = false; }
            if (picked == true)
            {
                _combo.Text = dlg.FileName.Contains(' ') ? $"\"{dlg.FileName}\"" : dlg.FileName;
            }
            Activate();
            _combo.Focus();
        }

        private void Execute()
        {
            string input = (_combo.Text ?? "").Trim();
            if (string.IsNullOrEmpty(input)) return;

            var (file, args) = ParseCommand(input);

            var hist = ConfigService.Current.RunHistory;
            hist.RemoveAll(h => h.Equals(input, StringComparison.OrdinalIgnoreCase));
            hist.Insert(0, input);
            while (hist.Count > 15) hist.RemoveAt(hist.Count - 1);
            ConfigService.Save();

            bool asAdmin = _chkAdmin.IsChecked == true;
            Hide();
            Win32ShellService.Launch(file, args, asAdmin: asAdmin, displayName: file);
        }

        internal static (string File, string Args) ParseCommand(string input)
        {
            string file;
            string args;
            input = Environment.ExpandEnvironmentVariables(input);
            string expandedInput = input;
            if (input.StartsWith("\""))
            {
                int close = input.IndexOf('"', 1);
                if (close > 1)
                {
                    file = input.Substring(1, close - 1);
                    args = input.Substring(close + 1).Trim();
                }
                else
                {
                    file = input.Trim('"');
                    args = "";
                }
            }
            else if (System.IO.File.Exists(expandedInput) || System.IO.Directory.Exists(expandedInput))
            {
                // Preserve unquoted file/folder paths containing spaces intact.
                file = expandedInput;
                args = "";
            }
            else
            {
                int sp = input.IndexOf(' ');
                // Unquoted "C:\Program Files\App\app.exe --flag": split after the executable.
                if (sp > 0 && System.IO.Path.IsPathFullyQualified(expandedInput))
                {
                    input = expandedInput;
                    for (int i = input.IndexOf(' '); i > 0; i = input.IndexOf(' ', i + 1))
                    {
                        sp = input.IndexOf(' ');
                        string head = input[..i];
                        if (System.IO.File.Exists(head) || System.IO.File.Exists(head + ".exe")) { sp = i; break; }
                    }
                }
                if (sp > 0)
                {
                    file = input.Substring(0, sp);
                    args = input.Substring(sp + 1).Trim();
                }
                else
                {
                    file = input;
                    args = "";
                }
            }

            return (Environment.ExpandEnvironmentVariables(file), args);
        }
    }
}
