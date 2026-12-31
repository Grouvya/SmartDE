using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    /// <summary>
    /// First-run question (19.8.4): "Start Smart DE with Windows?"
    ///
    /// Shown exactly once — the first time Smart DE runs with a config
    /// that has not answered it (DesktopConfig.AutostartPromptDone) and
    /// only when the autostart service is not already installed (App
    /// checks ServiceManager.IsInstalled() before showing; an installed
    /// service marks the question done silently). Either answer sets
    /// AutostartPromptDone, so it never appears again; the choice can
    /// be reversed any time in Settings → Tray &amp; Shell → "Start with
    /// Windows (Service)".
    ///
    /// YES runs the standard service install + start flow (the same
    /// ServiceManager calls the Settings buttons use, including the
    /// elevated relaunch when Smart DE is not running as administrator).
    /// The service is ONLY an autostart mechanism: it sets no Winlogon
    /// Shell value and enables no shell-mode behaviour (shell mode was
    /// removed in 19.8.4). If the install fails or the UAC prompt is
    /// declined, the app simply keeps running normally — the outcome is
    /// reported with a toast and written to app.log, never blocking.
    ///
    /// NO installs and registers nothing; after the dialog closes, a
    /// toast reminds the user: "You can still do this in Settings
    /// later." (the same sentence also appears as a subtle note inside
    /// the dialog).
    ///
    /// (This window replaces the pre-19.8.4 first-run setup, which
    /// offered a shell-replacement checkbox — that feature is gone.)
    /// </summary>
    public class FirstRunSetupWindow : Window
    {
        public event Action? PresetApplied;

        public FirstRunSetupWindow()
        {
            Title = "Welcome to Smart DE";
            Width = 830;
            SizeToContent = SizeToContent.Height;
            ContentAwareWindowHelper.Attach(this);
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;

            bool classic = ThemeEngine.IsClassicRetroMode;
            var root = new Border
            {
                CornerRadius = new CornerRadius(classic ? 0 : 14),
                Background = ThemeEngine.PanelBgBrush,
                BorderBrush = classic ? ThemeEngine.TextBrush : ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(classic ? 2 : 1),
                Padding = new Thickness(28, 26, 28, 26),
                Margin = new Thickness(12),
                Effect = classic
                    ? ThemeEngine.CreateClassicShadowEffect()
                    : new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 28,
                        ShadowDepth = 8,
                        Opacity = 0.45
                    }
            };

            var stack = new StackPanel();
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
            var welcomeIcon = new Image
            {
                Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-welcome.png")),
                Width = 30,
                Height = 30,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(welcomeIcon, BitmapScalingMode.HighQuality);
            titleRow.Children.Add(welcomeIcon);
            var titleTb = new TextBlock
            {
                Text = "Start Smart DE with Windows?",
                FontSize = 27.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleRow.Children.Add(titleTb);
            stack.Children.Add(titleRow);
            var descTb = new TextBlock
            {
                Text = "You can change startup and desktop integration later in Settings.",
                FontSize = 16.875,
                Foreground = ThemeEngine.TextSecondaryBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 22)
            };
            stack.Children.Add(descTb);

            var presetCards = new System.Collections.Generic.List<(string Name, Border Card, TextBlock Label)>();
            var presetRow = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(-6, 0, -6, 26) };
            string selectedPreset = "Productivity";

            void RefreshPresetHighlights()
            {
                foreach (var (name, card, lbl) in presetCards)
                {
                    bool sel = name == selectedPreset;
                    card.BorderBrush = sel ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
                    card.BorderThickness = new Thickness(sel ? 2 : 1);
                    lbl.Foreground = sel ? ThemeEngine.AccentBrush : ThemeEngine.TextBrush;
                }
            }

            foreach (var (pName, theme, accent, transparency, iconSize, bars, sampleOpacity) in new[]
            {
                ("Minimalist", "Ember", "#FFAD75", 10, 40, 2, 0.96),
                ("Productivity", "Ember", "#FFAD75", 15, 50, 3, 0.96),
                ("Glass Studio", "Ember", "#88DDC1", 28, 60, 4, 0.64)
            })
            {
                string capTheme = theme, capAccent = accent, capName = pName;
                int capSize = iconSize, capTrans = transparency;

                var outer = new StackPanel { Margin = new Thickness(6, 0, 6, 0), Cursor = Cursors.Hand };
                var barsStack = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
                for (int k = 0; k < bars; k++)
                {
                    barsStack.Children.Add(new Border
                    {
                        Height = 11,
                        Width = 118 + k * 14,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        CornerRadius = new CornerRadius(3),
                        Margin = new Thickness(0, 0, 0, 10),
                        Background = k == 0 ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush
                    });
                }
                var miniWin = new Border
                {
                    Background = capName == "Productivity" ? ThemeEngine.InputBrush : ThemeEngine.SurfaceBrush,
                    Opacity = sampleOpacity,
                    CornerRadius = new CornerRadius(classic ? 0 : 7),
                    Height = 108,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Child = barsStack
                };
                var cardBorder = new Border
                {
                    Background = ThemeEngine.SurfaceBrush,
                    CornerRadius = new CornerRadius(classic ? 0 : 9),
                    Padding = new Thickness(16),
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Child = miniWin
                };
                var labelTb = new TextBlock
                {
                    Text = capName,
                    FontSize = 17.5,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 10, 0, 0),
                    Foreground = ThemeEngine.TextBrush
                };
                outer.Children.Add(cardBorder);
                outer.Children.Add(labelTb);
                outer.MouseLeftButtonUp += (_, _) =>
                {
                    selectedPreset = capName;
                    ApplyPreset(capName, capTheme, capAccent, capTrans, capSize, announce: true);
                    RefreshPresetHighlights();
                };
                presetCards.Add((capName, cardBorder, labelTb));
                presetRow.Children.Add(outer);
            }
            void ApplyPreset(string name, string theme, string accent, int transparency, int iconSize, bool announce)
            {
                ConfigService.Current.ThemeName = theme;
                ConfigService.Current.AccentColor = accent;
                ConfigService.Current.TransparencyPercent = transparency;
                ConfigService.Current.DockIconSize = iconSize;
                ConfigService.Current.ShowDesktopWidgets = name == "Productivity";
                ConfigService.Current.EnableSnapAssist = name != "Minimalist";
                ConfigService.Save();
                ThemeEngine.SetTheme(theme, accent, transparency);
                PresetApplied?.Invoke();
                if (announce)
                    NotificationService.AddToast("Preset Applied", $"{name} Preset", $"{theme} theme ready.");
            }

            RefreshPresetHighlights();
            stack.Children.Add(presetRow);
            // The highlighted card is the choice until the user picks another one.
            ApplyPreset("Productivity", "Ember", "#FFAD75", 15, 50, announce: false);

            var btnRow = new Grid();
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var btnNotNow = new Button
            {
                Content = EmptyStateCard.MakeIconText("Not now", "fm-exit.png"),
                MinWidth = 140,
                Padding = new Thickness(18, 9, 18, 9),
                Margin = new Thickness(0, 0, 10, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            btnNotNow.Click += (_, _) =>
            {
                MarkPromptAnswered();
                Close();
                NotificationService.AddToast("Smart DE",
                    "You can still do this in Settings later.",
                    "Settings → Tray & Shell → Startup & Crash Recovery.");
            };

            var btnYes = new Button
            {
                Content = EmptyStateCard.MakeIconText("Start with Windows", "fm-run.png"),
                MinWidth = 190,
                Padding = new Thickness(20, 9, 20, 9),
                FontWeight = FontWeights.SemiBold,
                Background = ThemeEngine.AccentBrush,
                Foreground = ThemeEngine.ContrastOnAccentBrush,
                BorderBrush = ThemeEngine.AccentBrush,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
            btnYes.Click += (_, _) =>
            {
                MarkPromptAnswered();
                Close();
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        if (ServiceManager.IsAdministrator())
                        {
                            var r = ServiceManager.Install();
                            if (r.Ok)
                            {
                                var started = ServiceManager.Start();
                                NotificationService.AddToast("Smart DE",
                                    started.Ok ? "Start with Windows is ON" : "Startup service did not start",
                                    started.Ok
                                        ? "The Smart DE service was installed and started."
                                        : started.Error);
                            }
                            else
                            {
                                NotificationService.AddToast("Smart DE", "Service install failed",
                                    string.IsNullOrWhiteSpace(r.Error)
                                        ? "Smart DE will run normally; you can try again in Settings."
                                        : r.Error);
                            }
                        }
                        else if (ServiceManager.RunElevatedMode("--install-service"))
                        {
                            bool running = false;
                            for (int i = 0; i < 15; i++)
                            {
                                if (ServiceManager.GetState() == SmartDeServiceState.Running)
                                {
                                    running = true;
                                    break;
                                }
                                System.Threading.Thread.Sleep(1000);
                            }
                            NotificationService.AddToast("Smart DE",
                                running ? "Start with Windows is ON" : "Startup service did not start",
                                running
                                    ? "The Smart DE service was installed and started."
                                    : "The elevated install did not bring the watchdog service online. Review the service log or try again in Settings.");
                        }
                        else
                        {
                            NotificationService.AddToast("Smart DE", "Start with Windows not set up",
                                "The administrator (UAC) prompt was cancelled, so nothing was installed. Smart DE will run normally.");
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLog.Write($"FirstRun: autostart service install failed: {ex}");
                        NotificationService.AddToast("Smart DE", "Start with Windows not set up",
                            "Something went wrong during the service install. Smart DE will run normally.");
                    }
                });
            };
            Grid.SetColumn(btnYes, 1);

            btnRow.Children.Add(btnNotNow);
            btnRow.Children.Add(btnYes);
            stack.Children.Add(btnRow);

            root.Child = stack;
            Content = root;

            Action themeHandler = () => Dispatcher.BeginInvoke(() =>
            {
                root.Background = ThemeEngine.PanelBgBrush;
                root.BorderBrush = ThemeEngine.IsClassicRetroMode ? ThemeEngine.TextBrush : ThemeEngine.BorderBrush;
                titleTb.Foreground = ThemeEngine.TextBrush;
                descTb.Foreground = ThemeEngine.TextSecondaryBrush;
                RefreshPresetHighlights();
                btnNotNow.Background = ThemeEngine.SurfaceBrush;
                btnNotNow.Foreground = ThemeEngine.TextBrush;
                btnNotNow.BorderBrush = ThemeEngine.BorderBrush;
                btnYes.Background = ThemeEngine.AccentBrush;
                btnYes.Foreground = ThemeEngine.ContrastOnAccentBrush;
                btnYes.BorderBrush = ThemeEngine.AccentBrush;
            });
            ThemeEngine.ThemeChanged += themeHandler;

            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: !ThemeEngine.IsClassicRetroMode); };
            Loaded += (_, _) => UiAnimationHelper.AnimatePopIn(this, 160);
            KeyDown += (_, e) => { if (e.Key == Key.Escape) { MarkPromptAnswered(); Close(); } };
            // Safety net: however this window goes away — a button, an
            // Alt+F4, a windowing error — the question counts as
            // answered, so it can never nag on every launch. (Both
            // buttons already mark it before acting; this covers every
            // other exit path.)
            Closed += (_, _) => { ThemeEngine.ThemeChanged -= themeHandler; try { MarkPromptAnswered(); } catch { } };
        }

        /// <summary>Either answer retires the question for good (and
        /// also retires the pre-19.8.4 first-run flag, whose dialog this
        /// window replaced).</summary>
        private static void MarkPromptAnswered()
        {
            ConfigService.Current.AutostartPromptDone = true;
            ConfigService.Current.HasCompletedFirstRunPrompt = true;
            ConfigService.Save();
        }
    }
}
