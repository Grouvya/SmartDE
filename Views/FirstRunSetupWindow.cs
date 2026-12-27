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
        public FirstRunSetupWindow()
        {
            Title = "Welcome to Smart DE";
            Width = 470;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;

            var root = new Border
            {
                CornerRadius = new CornerRadius(16),
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(20),
                Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 24,
                    ShadowDepth = 5,
                    Opacity = 0.45
                }
            };

            var stack = new StackPanel();
            stack.Children.Add(new Border { Height = 1, Margin = new Thickness(14, -19, 14, 18), Background = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)), IsHitTestVisible = false });
            stack.Children.Add(new TextBlock
            {
                Text = "Start Smart DE with Windows?",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(0, 0, 0, 4)
            });
            stack.Children.Add(new TextBlock
            {
                Text = "Smart DE can register itself as a Windows service so it starts automatically when you sign in. You can change this later in Settings.",
                FontSize = 12,
                Foreground = ThemeEngine.TextSecondaryBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            });
            stack.Children.Add(new TextBlock
            {
                Text = "You can still do this in Settings later.",
                FontSize = 11,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 0, 0, 12)
            });

            var presetLabel = new TextBlock
            {
                Text = "Optional Style Preset:",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 0, 0, 6)
            };
            stack.Children.Add(presetLabel);

            var presetRow = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 14) };
            foreach (var (pName, theme, accent, iconSize) in new[]
            {
                ("Minimalist", "Light", "#0F766E", 42),
                ("Developer", "Dark", "#6200EA", 46),
                ("Creator", "Dark", "#D97706", 52)
            })
            {
                string capTheme = theme, capAccent = accent, capName = pName;
                int capSize = iconSize;
                var pb = new Button
                {
                    Content = capName,
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(2, 0, 2, 0),
                    Background = ThemeEngine.SurfaceBrush,
                    Foreground = ThemeEngine.TextBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand
                };
                pb.Click += (_, _) =>
                {
                    ConfigService.Current.ThemeName = capTheme;
                    ConfigService.Current.AccentColor = capAccent;
                    ConfigService.Current.DockIconSize = capSize;
                    ConfigService.Save();
                    ThemeEngine.SetTheme(capTheme, capAccent, ConfigService.Current.TransparencyPercent);
                    NotificationService.AddToast("Preset Applied", $"{capName} Preset", $"{capTheme} theme ready.");
                };
                presetRow.Children.Add(pb);
            }
            stack.Children.Add(presetRow);

            var btnRow = new Grid();
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var btnNotNow = new Button
            {
                Content = "Not now",
                Padding = new Thickness(14, 7, 14, 7),
                HorizontalAlignment = HorizontalAlignment.Left,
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
                    "Settings → Tray & Shell → Start with Windows (Service).");
            };

            var btnYes = new Button
            {
                Content = "Yes, start with Windows",
                Padding = new Thickness(16, 7, 16, 7),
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
                try
                {
                    // Write the shared config from THIS process first (it
                    // holds the user's real settings); the elevated copy
                    // only creates it if missing.
                    ServiceManager.WriteSharedConfig();
                    if (ServiceManager.IsAdministrator())
                    {
                        var r = ServiceManager.Install();
                        if (r.Ok)
                        {
                            ServiceManager.Start();
                            NotificationService.AddToast("Smart DE", "Start with Windows is ON",
                                "The Smart DE service was installed — Smart DE will start automatically when you sign in.");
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
                        NotificationService.AddToast("Smart DE", "Approve the UAC prompt",
                            "An elevated copy of Smart DE is installing the autostart service.");
                    }
                    else
                    {
                        NotificationService.AddToast("Smart DE", "Start with Windows not set up",
                            "The administrator (UAC) prompt was cancelled, so nothing was installed. Smart DE will run normally.");
                    }
                }
                catch (Exception ex)
                {
                    // Never block the app on this: log + toast, run normally.
                    try
                    {
                        string dir = System.IO.Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrouvyaDesktop");
                        System.IO.Directory.CreateDirectory(dir);
                        System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "app.log"),
                            $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] FirstRun: autostart service install failed: {ex}{Environment.NewLine}");
                    }
                    catch { }
                    NotificationService.AddToast("Smart DE", "Start with Windows not set up",
                        "Something went wrong during the service install. Smart DE will run normally.");
                }
                Close();
            };
            Grid.SetColumn(btnYes, 1);

            btnRow.Children.Add(btnNotNow);
            btnRow.Children.Add(btnYes);
            stack.Children.Add(btnRow);

            root.Child = stack;
            Content = root;

            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Loaded += (_, _) => UiAnimationHelper.AnimatePopIn(this, 160);
            KeyDown += (_, e) => { if (e.Key == Key.Escape) { MarkPromptAnswered(); Close(); } };
            // Safety net: however this window goes away — a button, an
            // Alt+F4, a windowing error — the question counts as
            // answered, so it can never nag on every launch. (Both
            // buttons already mark it before acting; this covers every
            // other exit path.)
            Closed += (_, _) => { try { MarkPromptAnswered(); } catch { } };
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
