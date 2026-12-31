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
        private readonly Border _root;
        private readonly Border _rulesCard;
        private readonly Border _previewCard;
        private readonly TextBlock _titleBlock;
        private readonly TextBlock _previewTitle;
        private readonly Button _btnClose;
        private readonly Button _btnAddFiles;
        private readonly Button _btnReverse;
        private readonly Button _btnClear;
        private readonly Button _btnApply;
        private readonly TextBox _txtFind;
        private readonly TextBox _txtReplace;
        private readonly TextBox _txtPrefix;
        private readonly TextBox _txtSuffix;
        private readonly CheckBox _chkNumber;
        private readonly CheckBox _chkRegex;
        private readonly ComboBox _cmbCase;
        private readonly Button _btnUndo;
        private readonly Stack<List<FileOperationSafety.Rename>> _undoStack = new();
        private readonly ListBox _previewList;
        private readonly Border _resultBanner;
        private readonly Border _resultStripe;
        private readonly TextBlock _resultText;
        private readonly TextBlock _txtStatus;
        private readonly Action _themeChangedHandler;
        private readonly bool _isSingleton;

        public BatchRenameWindow(bool isSingleton = true)
        {
            _isSingleton = isSingleton;
            Title = "Batch File Renamer";
            Width = 980;
            Height = 580;
            MinWidth = 740;
            MinHeight = 440;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            AllowDrop = true;
            ContentAwareWindowHelper.Attach(this, preferredWidth: 980, preferredHeight: 580);

            _root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 16),
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(18),
                Margin = new Thickness(8),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 5, Opacity = 0.45 }
            };

            var grid = new Grid();
            grid.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(14, -15, 14, 0), Background = ThemeEngine.BorderBrush, Opacity = 0.4, IsHitTestVisible = false });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var titleIcon = new Image
            {
                Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/FileManager/fm-batch.png")),
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(titleIcon, BitmapScalingMode.HighQuality);
            titleRow.Children.Add(titleIcon);
            _titleBlock = new TextBlock { Text = "Batch File Renamer (Drop files here)", FontSize = 19.375, FontWeight = FontWeights.Bold, Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(_titleBlock);
            header.Children.Add(titleRow);
            _btnClose = new Button { Content = EmptyStateCard.MakeIcon("fm-close.png", 12), HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(8, 5, 8, 5), Background = ThemeEngine.SurfaceBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ToolTip = "Close" };
            _btnClose.Click += (_, _) => { if (_isSingleton) Hide(); else Close(); };
            header.Children.Add(_btnClose);
            grid.Children.Add(header);

            var controls = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            StackPanel LabeledBox(string caption, TextBox box)
            {
                var p = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
                p.Children.Add(new TextBlock { Text = caption, FontSize = 14.375, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(2, 0, 0, 3) });
                p.Children.Add(box);
                return p;
            }
            _txtFind = MakeBox("Find text");
            _txtReplace = MakeBox("Replace with");
            _txtPrefix = MakeBox("Prefix");
            _txtSuffix = MakeBox("Suffix");
            controls.Children.Add(LabeledBox("Find", _txtFind));
            controls.Children.Add(LabeledBox("Replace with", _txtReplace));
            controls.Children.Add(LabeledBox("Prefix", _txtPrefix));
            controls.Children.Add(LabeledBox("Suffix", _txtSuffix));

            var row3 = new WrapPanel { Orientation = Orientation.Horizontal };
            _chkNumber = new CheckBox { Content = "Add numbering", Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 10, 4) };
            _chkNumber.Checked += (_, _) => RefreshPreview();
            _chkNumber.Unchecked += (_, _) => RefreshPreview();
            _chkRegex = new CheckBox { Content = "Use regular expression", Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 10, 4) };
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
            StackPanel IconBtnContent(string label, string fmFile)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                var img = EmptyStateCard.MakeIcon(fmFile, 13);
                img.Margin = new Thickness(0, 0, 5, 0);
                sp.Children.Add(img);
                sp.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                return sp;
            }
            _btnAddFiles = MakeBtn("", false);
            _btnAddFiles.Content = IconBtnContent("Add Files...", "fm-plus.png");
            _btnAddFiles.Margin = new Thickness(0, 2, 6, 4);
            _btnAddFiles.Click += (_, _) => PickFiles();
            _btnReverse = MakeBtn("", false);
            _btnReverse.Content = EmptyStateCard.MakeIcon("fm-sort.png", 13);
            _btnReverse.Margin = new Thickness(0, 2, 6, 4);
            _btnReverse.ToolTip = "Reverse File Order";
            _btnReverse.Click += (_, _) => { _files.Reverse(); RefreshPreview(); };
            _btnClear = MakeBtn("", false);
            _btnClear.Content = IconBtnContent("Clear", "fm-trash.png");
            _btnClear.Margin = new Thickness(0, 2, 0, 4);
            _btnClear.Click += (_, _) => { _files.Clear(); RefreshPreview(); };
            row3.Children.Add(_chkNumber);
            row3.Children.Add(_chkRegex);
            row3.Children.Add(_cmbCase);
            row3.Children.Add(_btnAddFiles);
            row3.Children.Add(_btnReverse);
            row3.Children.Add(_btnClear);
            controls.Children.Add(row3);

            _previewList = new ListBox
            {
                Background = ThemeEngine.InputBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };

            var editor = new Grid { Margin = new Thickness(0, 0, 0, 2) };
            editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
            editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _rulesCard = new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 12),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 8, 0),
                Child = new StackPanel
                {
                    Children =
                    {
                        new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 8), Children = { EmptyStateCard.MakeIcon("fm-rules.png", 14), new TextBlock { Text = "Rename rules", FontSize = 16.25, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } } },
                        controls
                    }
                }
            };
            Grid.SetColumn(_rulesCard, 0);
            editor.Children.Add(_rulesCard);

            var previewGrid = new Grid();
            previewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            previewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            previewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            previewGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _previewTitle = new TextBlock
            {
                Text = "Preview",
                FontSize = 16.25,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var previewHdrRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 6) };
            previewHdrRow.Children.Add(EmptyStateCard.MakeIcon("fm-preview.png", 14));
            previewHdrRow.Children.Add(_previewTitle);
            previewGrid.Children.Add(previewHdrRow);
            _resultStripe = new Border { Width = 4, CornerRadius = new CornerRadius(2, 0, 0, 2), Background = ThemeEngine.SuccessBrush };
            _resultText = new TextBlock { FontSize = 16.25, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.SuccessBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 10, 14, 10) };
            var resultInner = new Grid();
            resultInner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            resultInner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            resultInner.Children.Add(_resultStripe);
            Grid.SetColumn(_resultText, 1);
            resultInner.Children.Add(_resultText);
            _resultBanner = new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(0, 0, 0, 8),
                ClipToBounds = true,
                Visibility = Visibility.Collapsed,
                Child = resultInner
            };
            Grid.SetRow(_resultBanner, 1);
            previewGrid.Children.Add(_resultBanner);
            var colHeaders = new Grid { Margin = new Thickness(8, 0, 8, 4) };
            colHeaders.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            colHeaders.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            colHeaders.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var hdrOrig = new TextBlock { Text = "Original name", FontSize = 14.375, FontWeight = FontWeights.SemiBold };
            hdrOrig.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextSecondaryBrush");
            var hdrNew = new TextBlock { Text = "New name", FontSize = 14.375, FontWeight = FontWeights.SemiBold };
            hdrNew.SetResourceReference(TextBlock.ForegroundProperty, "ThemeTextSecondaryBrush");
            Grid.SetColumn(hdrNew, 2);
            colHeaders.Children.Add(hdrOrig);
            colHeaders.Children.Add(hdrNew);
            Grid.SetRow(colHeaders, 2);
            previewGrid.Children.Add(colHeaders);
            Grid.SetRow(_previewList, 3);
            previewGrid.Children.Add(_previewList);
            _previewCard = new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 0 : 12),
                Padding = new Thickness(10),
                Child = previewGrid
            };
            Grid.SetColumn(_previewCard, 1);
            editor.Children.Add(_previewCard);
            Grid.SetRow(editor, 1);
            grid.Children.Add(editor);

            var footer = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _txtStatus = new TextBlock { Text = "Drop files or click Add Files...", FontSize = 14.375, Foreground = ThemeEngine.TextSecondaryBrush, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 10, 0) };
            var btnRow = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var undoSp = new StackPanel { Orientation = Orientation.Horizontal };
            var undoImg = EmptyStateCard.MakeIcon("fm-restore.png", 13);
            undoImg.Margin = new Thickness(0, 0, 5, 0);
            RenderOptions.SetBitmapScalingMode(undoImg, BitmapScalingMode.HighQuality);
            undoSp.Children.Add(undoImg);
            undoSp.Children.Add(new TextBlock { Text = "Undo", VerticalAlignment = VerticalAlignment.Center });
            _btnUndo = MakeBtn("", false);
            _btnUndo.Content = undoSp;
            _btnUndo.IsEnabled = false;
            _btnUndo.Click += (_, _) => UndoLastRename();
            var applySp = new StackPanel { Orientation = Orientation.Horizontal };
            var applyImg = EmptyStateCard.MakeIcon("fm-batch.png", 13);
            applyImg.Margin = new Thickness(0, 0, 5, 0);
            RenderOptions.SetBitmapScalingMode(applyImg, BitmapScalingMode.HighQuality);
            applySp.Children.Add(applyImg);
            applySp.Children.Add(new TextBlock { Text = "Rename Files", VerticalAlignment = VerticalAlignment.Center });
            _btnApply = MakeBtn("", true);
            _btnApply.Content = applySp;
            _btnApply.Click += (_, _) => ApplyRename();
            btnRow.Children.Add(_btnUndo);
            btnRow.Children.Add(_btnApply);
            Grid.SetColumn(_txtStatus, 0);
            Grid.SetColumn(btnRow, 1);
            footer.Children.Add(_txtStatus);
            footer.Children.Add(btnRow);
            Grid.SetRow(footer, 2);
            grid.Children.Add(footer);

            _root.Child = grid;
            Content = _root;

            _themeChangedHandler = () => Dispatcher.BeginInvoke(ApplyTheme);
            ThemeEngine.ThemeChanged += _themeChangedHandler;
            ApplyTheme();

            SourceInitialized += (_, _) => { Win32ShellService.PinToAllWorkspaces(this); ThemeEngine.ApplyGlassBackdrop(this, rounded: !ThemeEngine.IsClassicRetroMode); };
            Closing += (_, e) => { if (_isSingleton && !App.IsShuttingDown) { e.Cancel = true; Hide(); } };
            Closed += (_, _) => ThemeEngine.ThemeChanged -= _themeChangedHandler;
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

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;
            var fg = ThemeEngine.TextBrush;
            var surf = ThemeEngine.SurfaceBrush;
            var bdr = ThemeEngine.BorderBrush;

            _root.Background = ThemeEngine.BlendedBgBrush;
            _root.BorderBrush = bdr;
            _root.BorderThickness = new Thickness(classic ? 2 : 1);
            _root.CornerRadius = new CornerRadius(classic ? 0 : 16);
            _root.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 22, ShadowDepth = 5, Opacity = 0.45 };

            _titleBlock.Foreground = fg;
            _previewTitle.Foreground = fg;
            foreach (var card in new[] { _rulesCard, _previewCard })
            {
                card.Background = surf;
                card.BorderBrush = bdr;
            }
            var input = ThemeEngine.InputBrush;
            foreach (var tb in new[] { _txtPrefix, _txtSuffix, _txtFind, _txtReplace })
            {
                tb.Background = input;
                tb.Foreground = fg;
                tb.CaretBrush = fg;
                tb.BorderBrush = bdr;
            }
            _chkNumber.Foreground = fg;
            _chkRegex.Foreground = fg;
            _cmbCase.Background = input;
            _cmbCase.Foreground = fg;
            _cmbCase.BorderBrush = bdr;
            _previewList.Background = input;
            _previewList.Foreground = fg;
            _previewList.BorderBrush = bdr;
            foreach (var b in new[] { _btnClose, _btnAddFiles, _btnReverse, _btnClear, _btnUndo })
            {
                b.Background = surf;
                b.Foreground = fg;
                b.BorderBrush = bdr;
            }
            _btnApply.Background = ThemeEngine.AccentBrush;
            _btnApply.Foreground = ThemeEngine.ContrastOnAccentBrush;
            _btnApply.BorderBrush = ThemeEngine.AccentBrush;
            _resultBanner.Background = ThemeEngine.InputBrush;
            _resultBanner.BorderBrush = bdr;
            ThemeEngine.ApplyGlassBackdrop(this, rounded: !classic);
            RefreshPreview();
        }

        public void OpenWindow()
        {
            ApplyTheme();
            Show();
            UiAnimationHelper.AnimatePopIn(this, 160);
            Activate();
        }

        public void OpenWindowWithFiles(IEnumerable<string> paths, bool replace = false)
        {
            if (replace) _files.Clear();
            foreach (var f in paths)
            {
                if (File.Exists(f) && !_files.Contains(f, StringComparer.OrdinalIgnoreCase))
                    _files.Add(f);
            }
            RefreshPreview();
            OpenWindow();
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

        private static string SanitizeFileName(string name, string fallback)
        {
            if (string.IsNullOrWhiteSpace(name)) return fallback;
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new System.Text.StringBuilder(name.Length);
            foreach (char c in name)
            {
                if (c is '\\' or '/' or ':' || Array.IndexOf(invalid, c) >= 0) continue;
                sb.Append(c);
            }
            string cleaned = sb.ToString().Trim().TrimEnd('.');
            if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
                return fallback;
            return cleaned;
        }

        private string ComputeNewName(string path, int index)
        {
            string origName = Path.GetFileName(path);
            string stem = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            if (!string.IsNullOrEmpty(_txtFind.Text))
            {
                if (_chkRegex.IsChecked == true)
                {
                    try
                    {
                        stem = System.Text.RegularExpressions.Regex.Replace(
                            stem,
                            _txtFind.Text,
                            _txtReplace.Text ?? "",
                            System.Text.RegularExpressions.RegexOptions.None,
                            TimeSpan.FromMilliseconds(200));
                    }
                    catch (Exception ex) when (ex is ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException)
                    {
                        throw new InvalidOperationException("The regular expression is invalid or took too long. Adjust it before renaming.", ex);
                    }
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
            string raw = $"{_txtPrefix.Text}{num}{stem}{_txtSuffix.Text}{ext}";
            return SanitizeFileName(raw, origName);
        }

        private void RefreshPreview()
        {
            _previewList.Items.Clear();
            var sourceSet = new HashSet<string>(_files, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int collisions = 0;
            for (int i = 0; i < _files.Count; i++)
            {
                string nextName;
                try { nextName = ComputeNewName(_files[i], i); }
                catch (InvalidOperationException ex)
                {
                    _previewList.Items.Clear();
                    _txtStatus.Foreground = ThemeEngine.DangerBrush;
                    _txtStatus.Text = ex.Message;
                    _resultBanner.Visibility = Visibility.Collapsed;
                    return;
                }
                string origName = Path.GetFileName(_files[i]);
                string destPath = Path.Combine(Path.GetDirectoryName(_files[i]) ?? "", nextName);
                // Allow case-only renames and swaps/shifts among queued source files; flag duplicates or external collisions.
                bool collides = !FileOperationSafety.ValidName(nextName) || !seen.Add(destPath) || (!sourceSet.Contains(destPath) && Path.Exists(destPath));
                if (collides) collisions++;
                var rowGrid = new Grid { Margin = new Thickness(4, 3, 4, 3) };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var origWrap = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                ImageSource? fileIcon = null;
                try { fileIcon = IconHelper.GetIconForPath(_files[i], false); } catch { }
                if (fileIcon != null)
                    origWrap.Children.Add(new Image { Source = fileIcon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
                origWrap.Children.Add(new TextBlock { Text = origName, FontSize = 15.625, Foreground = ThemeEngine.TextBrush, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });

                var arrowTb = new TextBlock { Text = "→", FontSize = 16.25, Foreground = ThemeEngine.TextSecondaryBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(arrowTb, 1);

                var newTb = new TextBlock
                {
                    Text = collides ? $"{nextName} (collision)" : nextName,
                    FontSize = 15.625,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = collides ? ThemeEngine.DangerBrush : ThemeEngine.SuccessBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(newTb, 2);

                rowGrid.Children.Add(origWrap);
                rowGrid.Children.Add(arrowTb);
                rowGrid.Children.Add(newTb);
                _previewList.Items.Add(rowGrid);
            }
            _txtStatus.Foreground = collisions > 0 ? ThemeEngine.DangerBrush : ThemeEngine.TextSecondaryBrush;
            _txtStatus.Text = collisions > 0
                ? $"{_files.Count} file(s) queued  •  ⚠️ {collisions} name collision(s)!"
                : $"{_files.Count} file(s) queued";
            if (collisions > 0)
            {
                _resultStripe.Background = ThemeEngine.DangerBrush;
                _resultText.Foreground = ThemeEngine.DangerBrush;
                _resultText.Text = collisions == 1
                    ? "⚠   1 name collision detected — rename or adjust rules"
                    : $"⚠   {collisions} name collisions detected — rename or adjust rules";
                _resultBanner.Visibility = Visibility.Visible;
            }
            else if (_resultText.Text.StartsWith("⚠"))
            {
                _resultBanner.Visibility = Visibility.Collapsed;
            }
        }

        private void ApplyRename() => RunRename(false);
        private void UndoLastRename() => RunRename(true);

        private void RunRename(bool undo)
        {
            if (undo && _undoStack.Count == 0) return;
            try
            {
                var plan = undo ? _undoStack.Peek() : new List<FileOperationSafety.Rename>();
                if (!undo)
                {
                    for (int i = 0; i < _files.Count; i++)
                    {
                        string source = _files[i];
                        string target = Path.Combine(Path.GetDirectoryName(source) ?? "", ComputeNewName(source, i));
                        if (source == target) continue;
                        var stamp = FileStamp.Read(source) ?? throw new IOException($"Cannot verify file: {source}");
                        plan.Add(new(source, target, stamp));
                    }
                }
                if (plan.Count == 0) { _txtStatus.Text = "No names to change."; return; }
                var mapping = plan.ToDictionary(p => p.Source, p => p.Target, StringComparer.OrdinalIgnoreCase);
                FileOperationSafety.Apply(plan);
                // Update each original row exactly once, even for A ↔ B swaps.
                for (int i = 0; i < _files.Count; i++)
                    if (mapping.TryGetValue(_files[i], out var target)) _files[i] = target;
                if (undo) _undoStack.Pop();
                else
                {
                    _undoStack.Push(plan.Select(p => new FileOperationSafety.Rename(p.Target, p.Source, p.Stamp)).ToList());
                    // The files already have the new names; leaving the rules on would rename them again.
                    _txtFind.Text = "";
                    _txtReplace.Text = "";
                    _txtPrefix.Text = "";
                    _txtSuffix.Text = "";
                    _chkNumber.IsChecked = false;
                    _chkRegex.IsChecked = false;
                    _cmbCase.SelectedIndex = 0;
                }
                _btnUndo.IsEnabled = _undoStack.Count > 0;
                RefreshPreview();
                _resultStripe.Background = _resultText.Foreground = ThemeEngine.SuccessBrush;
                _resultText.Text = _txtStatus.Text = undo ? $"Undid {plan.Count} rename(s)." : $"Renamed {plan.Count} file(s).";
                _resultBanner.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                _resultStripe.Background = _resultText.Foreground = ThemeEngine.DangerBrush;
                _resultText.Text = _txtStatus.Text = undo ? "Undo failed. Resolve the conflict and retry." : "Rename failed.";
                _resultBanner.Visibility = Visibility.Visible;
                EmberMessageDialog.Show(this, ex.Message, "Batch Rename", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
