using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public class CommandPaletteWindow : Window
    {
        private readonly List<(string Title, string Category, Action Run)> _commands = new();
        private List<(string Title, string Category, Action Run)> _filtered = new();
        private readonly TextBox _txtSearch;
        private readonly ListBox _list;
        private readonly Border _root;

        public CommandPaletteWindow()
        {
            Title = "Smart DE Command Palette";
            Width = 520;
            Height = 400;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            Topmost = true;

            _root = new Border
            {
                CornerRadius = new CornerRadius(16),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14),
                Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 6, Opacity = 0.48 }
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            _txtSearch = new TextBox
            {
                FontSize = 14,
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 10),
                BorderThickness = new Thickness(1),
                ToolTip = "Type a Smart DE command • Enter to run • Esc to close"
            };
            _txtSearch.TextChanged += (_, _) => Filter(_txtSearch.Text);
            _txtSearch.PreviewKeyDown += OnKeyDown;
            grid.Children.Add(_txtSearch);

            _list = new ListBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent
            };
            _list.MouseDoubleClick += (_, _) => RunSelected();
            _list.PreviewKeyDown += OnKeyDown;
            Grid.SetRow(_list, 1);
            grid.Children.Add(_list);

            _root.Child = grid;
            Content = _root;

            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: true); };
            Deactivated += (_, _) => { if (IsVisible) Hide(); };
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            ThemeEngine.ThemeChanged += () => Dispatcher.BeginInvoke(ApplyTheme);
            ApplyTheme();
        }

        public void RegisterCommand(string title, string category, Action run)
            => _commands.Add((title, category, run));

        public void OpenPalette()
        {
            ApplyTheme();
            _txtSearch.Text = "";
            Filter("");
            Show();
            UiAnimationHelper.AnimatePopIn(this, 140);
            Activate();
            _txtSearch.Focus();
        }

        private void ApplyTheme()
        {
            _root.Background = ThemeEngine.BlendedBgBrush;
            _root.BorderBrush = ThemeEngine.BorderBrush;
            _txtSearch.Background = ThemeEngine.SurfaceBrush;
            _txtSearch.Foreground = ThemeEngine.TextBrush;
            _txtSearch.CaretBrush = ThemeEngine.TextBrush;
            _txtSearch.BorderBrush = ThemeEngine.AccentBrush;
        }

        private void Filter(string q)
        {
            string s = q.Trim();
            _filtered = string.IsNullOrEmpty(s)
                ? _commands.ToList()
                : _commands.Where(c => c.Title.Contains(s, StringComparison.OrdinalIgnoreCase) ||
                                       c.Category.Contains(s, StringComparison.OrdinalIgnoreCase)).ToList();

            _list.Items.Clear();
            foreach (var c in _filtered)
            {
                var row = new Grid { Margin = new Thickness(2, 3, 2, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = c.Title, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush });
                var cat = new TextBlock { Text = c.Category, FontSize = 10.5, Foreground = ThemeEngine.AccentBrush, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(cat, 1);
                row.Children.Add(cat);
                _list.Items.Add(row);
            }
            if (_list.Items.Count > 0) _list.SelectedIndex = 0;
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
            else if (e.Key == Key.Enter) { RunSelected(); e.Handled = true; }
            else if (e.Key == Key.Down && _list.Items.Count > 0)
            {
                _list.SelectedIndex = (_list.SelectedIndex + 1) % _list.Items.Count;
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
            }
            else if (e.Key == Key.Up && _list.Items.Count > 0)
            {
                _list.SelectedIndex = (_list.SelectedIndex - 1 + _list.Items.Count) % _list.Items.Count;
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
            }
        }

        private void RunSelected()
        {
            int idx = _list.SelectedIndex;
            if (idx < 0 || idx >= _filtered.Count) return;
            var action = _filtered[idx].Run;
            Hide();
            action();
        }
    }
}
