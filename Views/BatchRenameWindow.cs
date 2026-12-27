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
        private readonly CheckBox _chkRegex;
        private readonly ComboBox _cmbCase;
        private readonly Button _btnUndo;
        private readonly Stack<List<(string OldPath, string NewPath)>> _undoStack = new();
        private readonly ListBox _previewList;
        private readonly TextBlock _txtStatus;

        public BatchRenameWindow()
        {
            Title = "Batch File Renamer";
            Width = 640;
            Height = 540;
            MinWidth = 480;
            MinHeight = 380;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            AllowDrop = true;
            ContentAwareWindowHelper.Attach(this, preferredWidth: 640, preferredHeight: 540);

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
            grid.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, -15, 14, 0), Background = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)), IsHitTestVisible = false });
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

            var row3 = new WrapPanel { Orientation = Orientation.Horizontal };
            _chkNumber = new CheckBox { Content = "01, 02...", Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 10, 4) };
            _chkNumber.Checked += (_, _) => RefreshPreview();
            _chkNumber.Unchecked += (_, _) => RefreshPreview();
            _chkRegex = new CheckBox { Content = "Use Regex", Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 10, 4) };
            _chkRegex.Checked += (_, _) => RefreshPreview();
            _chkRegex.Unchecked += (_, _) => RefreshPreview();
            _cmbCase = new ComboBox
            {
                Width = 108,
                Margin = new Thickness(0, 2, 8, 4),
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            foreach (var cOpt in new[] { "Keep Case", "Title Case", "lowercase", "UPPERCASE" }) _cmbCase.Items.Add(cOpt);
            _cmbCase.SelectedIndex = 0;
            _cmbCase.SelectionChanged += (_, _) => RefreshPreview();
            var btnAddFiles = MakeBtn("Add Files...", false);
            btnAddFiles.Margin = new Thickness(0, 2, 6, 4);
            btnAddFiles.Click += (_, _) => PickFiles();
            var btnReverse = MakeBtn("⇅", false);
            btnReverse.Margin = new Thickness(0, 2, 6, 4);
            btnReverse.ToolTip = "Reverse File Order";
            btnReverse.Click += (_, _) => { _files.Reverse(); RefreshPreview(); };
            var btnClear = MakeBtn("Clear", false);
            btnClear.Margin = new Thickness(0, 2, 0, 4);
            btnClear.Click += (_, _) => { _files.Clear(); RefreshPreview(); };
            row3.Children.Add(_chkNumber);
            row3.Children.Add(_chkRegex);
            row3.Children.Add(_cmbCase);
            row3.Children.Add(btnAddFiles);
            row3.Children.Add(btnReverse);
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
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _txtStatus = new TextBlock { Text = "Drop files or click Add Files...", FontSize = 11.5, Foreground = ThemeEngine.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 10, 0) };
            var btnRow = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            _btnUndo = MakeBtn("↩ Undo", false);
            _btnUndo.IsEnabled = false;
            _btnUndo.Click += (_, _) => UndoLastRename();
            var btnApply = MakeBtn("Rename Files", true);
            btnApply.Click += (_, _) => ApplyRename();
            btnRow.Children.Add(_btnUndo);
            btnRow.Children.Add(btnApply);
            Grid.SetColumn(_txtStatus, 0);
            Grid.SetColumn(btnRow, 1);
            footer.Children.Add(_txtStatus);
            footer.Children.Add(btnRow);
            Grid.SetRow(footer, 3);
            grid.Children.Add(footer);

            root.Child = grid;
            Content = root;

            SourceInitialized += (_, _) => Win32ShellService.PinToAllWorkspaces(this);
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { } };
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
                CaretBrush = ThemeEngine.TextBrush,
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
            {
                if (_chkRegex.IsChecked == true)
                {
                    try { stem = System.Text.RegularExpressions.Regex.Replace(stem, _txtFind.Text, _txtReplace.Text ?? ""); }
                    catch { }
                }
                else
                {
                    stem = stem.Replace(_txtFind.Text, _txtReplace.Text ?? "");
                }
            }
            switch (_cmbCase.SelectedIndex)
            {
                case 1: stem = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(stem.ToLower()); break;
                case 2: stem = stem.ToLowerInvariant(); break;
                case 3: stem = stem.ToUpperInvariant(); break;
            }
            string num = _chkNumber.IsChecked == true ? $"{index + 1:D2}_" : "";
            return $"{_txtPrefix.Text}{num}{stem}{_txtSuffix.Text}{ext}";
        }

        private void RefreshPreview()
        {
            _previewList.Items.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int collisions = 0;
            for (int i = 0; i < _files.Count; i++)
            {
                string nextName = ComputeNewName(_files[i], i);
                string destPath = Path.Combine(Path.GetDirectoryName(_files[i]) ?? "", nextName);
                bool collides = !seen.Add(destPath) || (!destPath.Equals(_files[i], StringComparison.OrdinalIgnoreCase) && File.Exists(destPath));
                if (collides) collisions++;
                _previewList.Items.Add(collides
                    ? $"⚠️ {Path.GetFileName(_files[i])}  →  {nextName} (COLLISION)"
                    : $"{Path.GetFileName(_files[i])}  →  {nextName}");
            }
            _txtStatus.Foreground = collisions > 0 ? ThemeEngine.DangerBrush : ThemeEngine.TextSecondaryBrush;
            _txtStatus.Text = collisions > 0
                ? $"{_files.Count} file(s) queued  •  ⚠️ {collisions} name collision(s)!"
                : $"{_files.Count} file(s) queued";
        }

        private void ApplyRename()
        {
            int renamed = 0;
            var batch = new List<(string OldPath, string NewPath)>();
            for (int i = 0; i < _files.Count; i++)
            {
                string src = _files[i];
                if (!File.Exists(src)) continue;
                string dest = Path.Combine(Path.GetDirectoryName(src) ?? "", ComputeNewName(src, i));
                if (!src.Equals(dest, StringComparison.OrdinalIgnoreCase) && !File.Exists(dest))
                {
                    try
                    {
                        File.Move(src, dest);
                        batch.Add((src, dest));
                        _files[i] = dest;
                        renamed++;
                    }
                    catch { }
                }
            }
            if (batch.Count > 0)
            {
                _undoStack.Push(batch);
                _btnUndo.IsEnabled = true;
            }
            RefreshPreview();
            _txtStatus.Text = $"Renamed {renamed} file(s).";
        }

        private void UndoLastRename()
        {
            if (_undoStack.Count == 0) return;
            var batch = _undoStack.Pop();
            int undone = 0;
            for (int i = batch.Count - 1; i >= 0; i--)
            {
                var (oldPath, newPath) = batch[i];
                if (!File.Exists(newPath) || File.Exists(oldPath)) continue;
                try
                {
                    File.Move(newPath, oldPath);
                    int idx = _files.FindIndex(f => f.Equals(newPath, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0) _files[idx] = oldPath;
                    undone++;
                }
                catch { }
            }
            _btnUndo.IsEnabled = _undoStack.Count > 0;
            RefreshPreview();
            _txtStatus.Text = $"Undid {undone} rename(s).";
        }
    }
}
