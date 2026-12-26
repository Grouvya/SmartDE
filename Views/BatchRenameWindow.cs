using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public class BatchRenameWindow : Window
    {
        private readonly List<string> _files = new();
        private readonly TextBox _txtFind;
        private readonly TextBox _txtReplace;
        private readonly TextBox _txtPrefix;
        private readonly TextBox _txtSuffix;
        private readonly CheckBox _chkNumber;
        private readonly ListBox _previewList;
        private readonly TextBlock _txtStatus;

        public BatchRenameWindow()
        {
            Title = "Batch File Renamer";
            Width = 580;
            Height = 520;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            AllowDrop = true;

            var root = new Border
            {
                CornerRadius = new CornerRadius(16),
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18),
                Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 5, Opacity = 0.45 }
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            header.Children.Add(new TextBlock { Text = "Batch File Renamer (Drop files here)", FontSize = 15.5, FontWeight = FontWeights.Bold, Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center });
            var btnClose = new Button { Content = "✕", HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(8, 4, 8, 4), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
            btnClose.Click += (_, _) => Hide();
            header.Children.Add(btnClose);
            grid.Children.Add(header);

            var controls = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var row1 = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 6) };
            _txtPrefix = MakeBox("Prefix");
            _txtSuffix = MakeBox("Suffix");
            row1.Children.Add(_txtPrefix);
            row1.Children.Add(_txtSuffix);
            controls.Children.Add(row1);

            var row2 = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 6) };
            _txtFind = MakeBox("Find text");
            _txtReplace = MakeBox("Replace with");
            row2.Children.Add(_txtFind);
            row2.Children.Add(_txtReplace);
            controls.Children.Add(row2);

            var row3 = new StackPanel { Orientation = Orientation.Horizontal };
            _chkNumber = new CheckBox { Content = "Add 01, 02... numbering", Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            _chkNumber.Checked += (_, _) => RefreshPreview();
            _chkNumber.Unchecked += (_, _) => RefreshPreview();
            var btnAddFiles = MakeBtn("Add Files...", false);
            btnAddFiles.Click += (_, _) => PickFiles();
            var btnClear = MakeBtn("Clear", false);
            btnClear.Click += (_, _) => { _files.Clear(); RefreshPreview(); };
            row3.Children.Add(_chkNumber);
            row3.Children.Add(btnAddFiles);
            row3.Children.Add(btnClear);
            controls.Children.Add(row3);

            Grid.SetRow(controls, 1);
            grid.Children.Add(controls);

            _previewList = new ListBox
            {
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1)
            };
            Grid.SetRow(_previewList, 2);
            grid.Children.Add(_previewList);

            var footer = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            _txtStatus = new TextBlock { Text = "Drop files or click Add Files...", FontSize = 11.5, Foreground = ThemeEngine.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center };
            var btnApply = MakeBtn("Rename Files", true);
            btnApply.HorizontalAlignment = HorizontalAlignment.Right;
            btnApply.Click += (_, _) => ApplyRename();
            footer.Children.Add(_txtStatus);
            footer.Children.Add(btnApply);
            Grid.SetRow(footer, 3);
            grid.Children.Add(footer);

            root.Child = grid;
            Content = root;

            SourceInitialized += (_, _) => Win32ShellService.PinToAllWorkspaces(this);
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
            DragOver += (_, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
            Drop += (_, e) =>
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] dropped)
                {
                    foreach (var p in dropped.Where(File.Exists))
                        if (!_files.Contains(p, StringComparer.OrdinalIgnoreCase)) _files.Add(p);
                    RefreshPreview();
                }
            };
        }

        private TextBox MakeBox(string tip)
        {
            var tb = new TextBox
            {
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(2),
                ToolTip = tip
            };
            tb.TextChanged += (_, _) => RefreshPreview();
            return tb;
        }

        private static Button MakeBtn(string text, bool accent) => new()
        {
            Content = text,
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(3, 0, 3, 0),
            Background = accent ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush,
            Foreground = accent ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
            BorderBrush = accent ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand
        };

        public void OpenWindow()
        {
            RefreshPreview();
            Show();
            UiAnimationHelper.AnimatePopIn(this, 160);
            Activate();
        }

        private void PickFiles()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Select Files to Rename" };
            if (dlg.ShowDialog() == true)
            {
                foreach (var f in dlg.FileNames)
                    if (!_files.Contains(f, StringComparer.OrdinalIgnoreCase)) _files.Add(f);
                RefreshPreview();
            }
        }

        private string ComputeNewName(string path, int index)
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            if (!string.IsNullOrEmpty(_txtFind.Text))
                stem = stem.Replace(_txtFind.Text, _txtReplace.Text ?? "");
            string num = _chkNumber.IsChecked == true ? $"{index + 1:D2}_" : "";
            return $"{_txtPrefix.Text}{num}{stem}{_txtSuffix.Text}{ext}";
        }

        private void RefreshPreview()
        {
            _previewList.Items.Clear();
            for (int i = 0; i < _files.Count; i++)
                _previewList.Items.Add($"{Path.GetFileName(_files[i])}  →  {ComputeNewName(_files[i], i)}");
            _txtStatus.Text = $"{_files.Count} file(s) queued";
        }

        private void ApplyRename()
        {
            int renamed = 0;
            for (int i = 0; i < _files.Count; i++)
            {
                string src = _files[i];
                if (!File.Exists(src)) continue;
                string dest = Path.Combine(Path.GetDirectoryName(src) ?? "", ComputeNewName(src, i));
                if (!src.Equals(dest, StringComparison.OrdinalIgnoreCase) && !File.Exists(dest))
                {
                    try { File.Move(src, dest); _files[i] = dest; renamed++; } catch { }
                }
            }
            RefreshPreview();
            _txtStatus.Text = $"Renamed {renamed} file(s).";
        }
    }
}
