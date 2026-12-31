using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EmojiFolderIcon.Core;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using IconPreset = EmojiFolderIcon.Core.UserSettings.IconPreset;
using Panel = System.Windows.Controls.Panel;
using Orientation = System.Windows.Controls.Orientation;

namespace EmojiFolderIcon.UI;

public partial class MainWindow
{
    private const string TransferMarker = "EmojiFolderIconTransfer";
    public void SelectStartupFolder(string path)
    {
        if (!Directory.Exists(path))
        {
            ThemedMessageDialog.Show("The selected folder does not exist.", "Emoji Folder Icon");
            return;
        }
        _selectedFolders.Clear();
        AddFolder(path);
    }

    private void AddFolder(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!_selectedFolders.Contains(path, StringComparer.OrdinalIgnoreCase))
            _selectedFolders.Add(path);
        if (!_initializing && Directory.Exists(path))
        {
            _settings.AddRecentFolder(path);
            SaveSettings();
        }
        UpdateFolderSummary();
    }

    private void Window_DragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] paths) return;
        HandleDroppedPaths(paths);
        e.Handled = true;
    }

    private void HandleDroppedPaths(string[] paths)
    {
        var images = new List<string>();
        var invalid = new List<string>();
        foreach (string path in paths)
        {
            if (Directory.Exists(path)) AddFolder(path);
            else if (File.Exists(path) && new[] { ".png", ".jpg", ".jpeg", ".bmp", ".ico", ".webp", ".gif", ".svg" }
                         .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                images.Add(path);
            else invalid.Add(path);
        }
        if (images.Count == 1)
        {
            try { SelectImage(images[0]); }
            catch (Exception ex) { ThemedMessageDialog.Show($"Could not load the image: {ex.Message}"); }
        }
        else if (images.Count > 1)
            ThemedMessageDialog.Show("Drop only one image at a time. Folders were added.");
        if (invalid.Count > 0)
            ThemedMessageDialog.Show("Unsupported or missing items:\n" + string.Join("\n", invalid));
    }

    private void BtnQuickPreset_Click(object sender, RoutedEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu();
        if (_settings.Presets.Count == 0)
        {
            menu.Items.Add(new System.Windows.Controls.MenuItem { Header = "(No saved presets)", IsEnabled = false });
        }
        else
        {
            foreach (var preset in _settings.Presets)
            {
                var item = new System.Windows.Controls.MenuItem { Header = preset.Name };
                item.Click += (_, _) =>
                {
                    try { ApplyPreset(preset); }
                    catch (Exception ex) { ThemedMessageDialog.Show(ex.Message, "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Error); }
                };
                menu.Items.Add(item);
            }
        }
        menu.Items.Add(new System.Windows.Controls.Separator());
        var saveItem = new System.Windows.Controls.MenuItem
        {
            Header = "Save current as preset...",
            Icon = MakeEmberToolIcon("Save current preset", 13)
        };
        saveItem.Click += (_, _) =>
        {
            try { SavePreset(); }
            catch (Exception ex) { ThemedMessageDialog.Show(ex.Message, "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Error); }
        };
        menu.Items.Add(saveItem);
        var manageItem = new System.Windows.Controls.MenuItem
        {
            Header = "Manage presets...",
            Icon = MakeEmberToolIcon("Manage presets", 13)
        };
        manageItem.Click += (_, _) => ManagePresets();
        menu.Items.Add(manageItem);

        menu.PlacementTarget = BtnQuickPreset;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void BtnTools_Click(object sender, RoutedEventArgs e)
    {
        var dialog = CreateDialog("Tools", 600, 680);
        var list = new StackPanel { Margin = new Thickness(20) };
        var ver = typeof(MainWindow).Assembly.GetName().Version;
        string verText = ver != null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "";
        var titleTb = new TextBlock { Text = "Your creative toolkit", FontSize = 26.25, FontWeight = FontWeights.SemiBold };
        titleTb.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        list.Children.Add(titleTb);
        var subTb = new TextBlock { Text = $"Emoji Folder Icon {verText} — Save your favorites, preview your work, and manage your app.".Trim(), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 18) };
        subTb.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        list.Children.Add(subTb);
        var presets = AddToolGroup(list, "Presets & packs", "Keep your favorite looks and share them.");
        AddAction(presets, "Save current preset", () => SavePreset());
        AddAction(presets, "Manage presets", () => ManagePresets());
        AddAction(presets, "Export all presets...", () => ExportAllPresets());
        AddAction(presets, "Export pack", () => ExportData(true));
        AddAction(presets, "Import pack", () => ImportData(true));
        var appearance = AddToolGroup(list, "Appearance", "See how your icon looks in Explorer.");
        AddAction(appearance, "Preview Explorer sizes", () => PreviewSizes());
        AddAction(appearance, "Export as .ico / .png...", () => ExportIconFile());
        AddAction(appearance, "Suggest emoji for folder", () => SuggestEmojiForSelectedFolder(dialog));
        AddAction(appearance, "Auto-assign by folder name", () => AutoAssignByFolderName(dialog));
        AddAction(appearance, "Custom auto-assign rules", () => ManageFolderRules());
        AddAction(appearance, "Create text / monogram icon", () => CreateMonogramIcon(dialog));
        AddAction(appearance, "System & desktop icons", () => ChangeDesktopIcons());
        var settings = AddToolGroup(list, "Settings & maintenance", "Manage integration, files, and preferences.");
        AddAction(settings, "Customized folders", () => ManageCustomizedFolders());
        AddAction(settings, "Review icon files", () => ReviewIconFiles());
        AddAction(settings, "Migrate to portable", () => MigrateFolderStorage(true));
        AddAction(settings, "Migrate to central", () => MigrateFolderStorage(false));
        if (!EmbeddedInHost)
        {
            AddAction(settings, "Enable Explorer menu", () => SetExplorerIntegration(true));
            AddAction(settings, "Disable Explorer menu", () => SetExplorerIntegration(false));
        }
        AddAction(settings, "Export settings", () => ExportData(false));
        AddAction(settings, "Import settings", () => ImportData(false));
        SetDialogBody(dialog, new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        dialog.ShowDialog();
    }

    private sealed class SystemIconListItem
    {
        public required string Label { get; init; }
        public required string Category { get; init; }
        public DesktopIconTarget? DesktopTarget { get; init; }
        public ShellIconTarget? ShellTarget { get; init; }
        public string? UserFolderPath { get; init; }
        public bool IsCustomized { get; init; }
        public string Display => IsCustomized ? $"[{Category}] {Label}  (customized)" : $"[{Category}] {Label}";
    }

    private void ChangeDesktopIcons()
    {
        var dialog = CreateDialog("Windows 11 system & desktop icons", 660, 520);
        var panel = new DockPanel { Margin = new Thickness(18) };
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        header.Children.Add(new TextBlock
        {
            Text = "Customize Windows 11 default system icons, desktop icons, and user folders using the icon selected in the main window. Changes apply per user and are safely backed up for restoration.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        });

        var filterRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        filterRow.Children.Add(new TextBlock { Text = "Category:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Foreground = (System.Windows.Media.Brush)FindResource("SecondaryTextBrush") });
        var catBox = new System.Windows.Controls.ComboBox
        {
            Width = 200, MinHeight = 30, SelectedIndex = 0,
            ItemsSource = new[] { "All", "Desktop & Namespace", "Folders", "Drives", "Files", "Overlays", "System", "User Folders" },
            Style = (Style)FindResource(typeof(System.Windows.Controls.ComboBox))
        };
        catBox.Resources[typeof(System.Windows.Controls.ComboBoxItem)] = FindResource(typeof(System.Windows.Controls.ComboBoxItem));
        filterRow.Children.Add(catBox);
        header.Children.Add(filterRow);

        var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        var actions = new WrapPanel();
        footer.Children.Add(actions);
        footer.Children.Add(new TextBlock
        {
            Text = "Note: Default Folder, Drive, File, and Overlay icons (Shell Icons) may require restarting Explorer or signing out to refresh across all windows.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), FontSize = 13.75,
            Foreground = (System.Windows.Media.Brush)FindResource("SecondaryTextBrush")
        });

        var manager = new DesktopIconManager();
        var specialFolders = new (string Name, Environment.SpecialFolder Folder)[]
        {
            ("Desktop Folder", Environment.SpecialFolder.DesktopDirectory),
            ("Documents Folder", Environment.SpecialFolder.MyDocuments),
            ("Music Folder", Environment.SpecialFolder.MyMusic),
            ("Pictures Folder", Environment.SpecialFolder.MyPictures),
            ("Videos Folder", Environment.SpecialFolder.MyVideos),
        };

        List<SystemIconListItem> BuildItems()
        {
            string filter = catBox.SelectedItem as string ?? "All";
            var items = new List<SystemIconListItem>();
            if (filter is "All" or "Desktop & Namespace")
            {
                foreach (var t in DesktopIconManager.Targets)
                    items.Add(new SystemIconListItem { Label = t.Name, Category = "Desktop & Namespace", DesktopTarget = t, IsCustomized = manager.HasRestoreRecord(t) });
            }
            foreach (var s in DesktopIconManager.ShellIconTargets)
            {
                if (filter == "All" || string.Equals(filter, s.Category, StringComparison.Ordinal))
                    items.Add(new SystemIconListItem { Label = s.Name, Category = s.Category, ShellTarget = s, IsCustomized = manager.HasShellIconRestoreRecord(s) });
            }
            if (filter is "All" or "User Folders")
            {
                foreach (var (name, sf) in specialFolders)
                {
                    string p = Environment.GetFolderPath(sf);
                    if (!string.IsNullOrEmpty(p) && Directory.Exists(p))
                        items.Add(new SystemIconListItem { Label = name, Category = "User Folders", UserFolderPath = p, IsCustomized = _shellManager.GetFolderIconStatus(p).HasRestoreRecord });
                }
                string downloads = GetDownloadsFolder();
                if (Directory.Exists(downloads))
                    items.Add(new SystemIconListItem { Label = "Downloads Folder", Category = "User Folders", UserFolderPath = downloads, IsCustomized = _shellManager.GetFolderIconStatus(downloads).HasRestoreRecord });
            }
            return items;
        }

        var list = new System.Windows.Controls.ListBox { ItemsSource = BuildItems(), DisplayMemberPath = nameof(SystemIconListItem.Display) };
        catBox.SelectionChanged += (_, _) => list.ItemsSource = BuildItems();

        string CreateSystemIconFile()
        {
            if (_selectedMonogram == null && string.IsNullOrEmpty(_selectedEmoji) && string.IsNullOrEmpty(_selectedImage))
                throw new InvalidOperationException("Select an emoji, image, online icon, or monogram in the main window first.");
            string path = Path.Combine(Path.GetDirectoryName(IconStorage.CreateIconPath())!, $"SystemIcon_{Guid.NewGuid():N}.ico");
            var badge = GetFolderBadgeOptions();
            if (_selectedMonogram != null)
                _converter.ConvertMonogramToIcon(_selectedMonogram, path, badge);
            else if (!string.IsNullOrEmpty(_selectedImage))
                _converter.ConvertImageToIcon(_selectedImage, path, GetImageOptions(_selectedImage), badge);
            else
                _converter.ConvertToIcon(_selectedEmoji, path, badge);
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
            return path;
        }

        void RefreshListPreservingSelection()
        {
            int idx = list.SelectedIndex;
            list.ItemsSource = BuildItems();
            if (idx >= 0 && idx < list.Items.Count) list.SelectedIndex = idx;
        }

        AddAction(actions, "Apply to selected", () =>
        {
            if (list.SelectedItem is not SystemIconListItem item)
                throw new InvalidOperationException("Select a system icon target first.");
            string path = CreateSystemIconFile();
            if (item.DesktopTarget != null) manager.Apply(item.DesktopTarget, path);
            else if (item.ShellTarget != null) manager.ApplyShellIcon(item.ShellTarget, path);
            else if (item.UserFolderPath != null) _shellManager.SetFolderIcon(item.UserFolderPath, path, PortableIcons.IsChecked == true);
            RefreshListPreservingSelection();
            ThemedMessageDialog.Show($"Updated '{item.Label}'.", "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Information);
        });
        AddAction(actions, "Restore selected", () =>
        {
            if (list.SelectedItem is not SystemIconListItem item)
                throw new InvalidOperationException("Select a system icon target first.");
            bool changed = item.DesktopTarget != null ? manager.Restore(item.DesktopTarget)
                : item.ShellTarget != null ? manager.RestoreShellIcon(item.ShellTarget)
                : item.UserFolderPath != null && _shellManager.RemoveFolderIcon(item.UserFolderPath);
            RefreshListPreservingSelection();
            ThemedMessageDialog.Show(changed ? $"Restored '{item.Label}'." : "This app has no saved original for that icon.",
                "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Information);
        });
        AddAction(actions, "Restore all system icons", () =>
        {
            int count = 0;
            foreach (var t in DesktopIconManager.Targets)
                if (manager.Restore(t)) count++;
            foreach (var s in DesktopIconManager.ShellIconTargets)
                if (manager.RestoreShellIcon(s)) count++;
            foreach (var (_, sf) in specialFolders)
            {
                string p = Environment.GetFolderPath(sf);
                if (!string.IsNullOrEmpty(p) && Directory.Exists(p) && _shellManager.RemoveFolderIcon(p)) count++;
            }
            string dl = GetDownloadsFolder();
            if (Directory.Exists(dl) && _shellManager.RemoveFolderIcon(dl)) count++;
            RefreshListPreservingSelection();
            ThemedMessageDialog.Show(count > 0 ? $"Restored {count} system/folder icon(s)." : "No customized system icons to restore.",
                "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Information);
        });
        AddAction(actions, "Restart Explorer", () =>
        {
            if (ThemedMessageDialog.Show("Restart Windows Explorer now to refresh all system icons?",
                    "Restart Explorer", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            foreach (var proc in System.Diagnostics.Process.GetProcessesByName("explorer"))
            {
                using (proc)
                {
                    try { proc.Kill(); proc.WaitForExit(3000); } catch { }
                }
            }
            using var restarted = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = true });
        });

        panel.Children.Add(header);
        panel.Children.Add(footer);
        panel.Children.Add(list);
        SetDialogBody(dialog, panel);
        dialog.ShowDialog();
    }

    private WrapPanel AddToolGroup(Panel container, string title, string description)
    {
        var card = new Border
        {
            Style = (Style)FindResource("CardStyle"),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12)
        };
        var content = new StackPanel();
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var groupIcon = MakeEmberToolIcon(title, 15);
        groupIcon.Margin = new Thickness(0, 0, 7, 0);
        titleRow.Children.Add(groupIcon);
        var titleBlock = new TextBlock { Text = title, FontSize = 18.75, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        titleRow.Children.Add(titleBlock);
        content.Children.Add(titleRow);
        var descBlock = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, FontSize = 13.75, Margin = new Thickness(0, 4, 0, 12) };
        descBlock.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        content.Children.Add(descBlock);
        var actions = new WrapPanel();
        content.Children.Add(actions);
        card.Child = content;
        container.Children.Add(card);
        return actions;
    }

    private Window CreateDialog(string title, double width, double height)
    {
        var wa = SystemParameters.WorkArea;
        double maxW = Math.Max(360, wa.Width - 36);
        double maxH = Math.Max(260, wa.Height - 36);
        double clampedW = Math.Clamp(width, Math.Min(340, maxW), maxW);
        double clampedH = Math.Clamp(height, Math.Min(220, maxH), maxH);

        var dialog = new Window
        {
            Title = title,
            Owner = this,
            Width = clampedW,
            Height = clampedH,
            MinWidth = Math.Min(340, maxW),
            MinHeight = Math.Min(200, maxH),
            MaxWidth = maxW,
            MaxHeight = maxH,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = System.Windows.Media.Brushes.Transparent,
            ResizeMode = ResizeMode.CanResizeWithGrip,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Foreground = (System.Windows.Media.Brush)FindResource("TextBrush"),
            FontFamily = FontFamily,
            UseLayoutRounding = true,
            SnapsToDevicePixels = true
        };

        var chrome = new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 42,
            ResizeBorderThickness = new Thickness(8),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        };
        System.Windows.Shell.WindowChrome.SetWindowChrome(dialog, chrome);

        var rootBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(8),
            ClipToBounds = true
        };

        var shell = new Grid();
        shell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        shell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var headerBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8, 10, 8)
        };
        headerBorder.MouseLeftButtonDown += (_, ev) =>
        {
            if (ev.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
                try { dialog.DragMove(); } catch { }
        };
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleBlock = new TextBlock
        {
            Text = title,
            FontSize = 17.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Grid.SetColumn(titleBlock, 0);
        var closeBtn = new System.Windows.Controls.Button
        {
            Content = new System.Windows.Controls.Viewbox
            {
                Width = 11,
                Height = 11,
                Child = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M 2,2 L 10,10 M 10,2 L 2,10"),
                    Stroke = (System.Windows.Media.Brush)FindResource("TextBrush"),
                    StrokeThickness = 1.8,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                }
            },
            Style = (Style)FindResource("ChromeButtonStyle"),
            ToolTip = "Close"
        };
        closeBtn.Click += (_, _) => dialog.Close();
        Grid.SetColumn(closeBtn, 1);
        headerGrid.Children.Add(titleBlock);
        headerGrid.Children.Add(closeBtn);
        headerBorder.Child = headerGrid;
        Grid.SetRow(headerBorder, 0);
        shell.Children.Add(headerBorder);

        var bodyHost = new ContentControl { Name = "DialogBodyHost" };
        Grid.SetRow(bodyHost, 1);
        shell.Children.Add(bodyHost);

        rootBorder.Child = shell;
        dialog.Content = rootBorder;
        dialog.Tag = bodyHost;

        ApplyThemeResourcesToDialog(dialog, rootBorder, headerBorder, titleBlock);

        var entry = (dialog, rootBorder, headerBorder, titleBlock);
        _openDialogs.Add(entry);
        dialog.Closed += (_, _) => _openDialogs.Remove(entry);
        dialog.KeyDown += (_, ke) => { if (ke.Key == System.Windows.Input.Key.Escape) dialog.Close(); };

        _hostTheme?.AttachHostWindow?.Invoke(dialog);
        return dialog;
    }

    private static void SetDialogBody(Window dialog, object body)
    {
        if (dialog.Tag is ContentControl host)
            host.Content = body;
        else
            dialog.Content = body;
    }

    private void ApplyThemeResourcesToDialog(Window dialog, Border rootBorder, Border headerBorder, TextBlock titleBlock)
    {
        foreach (string key in new[]
        {
            "WindowBackgroundBrush", "AppBackground", "InputBackgroundBrush",
            "SurfaceBrush", "SurfaceHoverBrush", "TextBrush", "SecondaryTextBrush",
            "OutlineBrush", "AccentBrush", "AccentGradientBrush", "AccentTextBrush",
            "CardStyle", "ActionButtonStyle", "AccentButtonStyle", "ChromeButtonStyle", "SearchBoxStyle"
        })
        {
            var res = TryFindResource(key);
            if (res != null) dialog.Resources[key] = res;
        }
        foreach (Type t in new[] { typeof(System.Windows.Controls.ComboBox), typeof(System.Windows.Controls.ComboBoxItem), typeof(System.Windows.Controls.CheckBox), typeof(System.Windows.Controls.ListBox), typeof(System.Windows.Controls.ListBoxItem) })
        {
            var res = TryFindResource(t);
            if (res != null) dialog.Resources[t] = res;
        }

        bool classic = _hostTheme?.IsClassicRetroMode == true;
        rootBorder.Background = (System.Windows.Media.Brush)FindResource("WindowBackgroundBrush");
        rootBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("OutlineBrush");
        rootBorder.BorderThickness = new Thickness(classic ? 2 : 1);
        rootBorder.CornerRadius = new CornerRadius(classic ? 10 : 14);
        rootBorder.Effect = classic
            ? new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = _hostTheme?.IsClassicRetroDark == true ? System.Windows.Media.Color.FromRgb(116, 185, 218) : System.Windows.Media.Colors.Black,
                BlurRadius = 0,
                ShadowDepth = 4,
                Direction = 315,
                Opacity = 1.0
            }
            : new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = System.Windows.Media.Colors.Black,
                BlurRadius = 22,
                ShadowDepth = 5,
                Opacity = 0.45
            };
        headerBorder.CornerRadius = new CornerRadius(classic ? 8 : 13, classic ? 8 : 13, 0, 0);
        headerBorder.Background = classic
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(116, 185, 218))
            : (System.Windows.Media.Brush)FindResource("SurfaceBrush");
        headerBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("OutlineBrush");
        titleBlock.Foreground = classic ? System.Windows.Media.Brushes.Black : (System.Windows.Media.Brush)FindResource("TextBrush");
        dialog.Foreground = (System.Windows.Media.Brush)FindResource("TextBrush");
    }

    private static System.Windows.Controls.Viewbox MakeEmberToolIcon(string label, double size = 13)
    {
        string lower = (label ?? "").ToLowerInvariant();
        string data;
        string strokeHex;
        string fillHex;

        if (lower.Contains("delete") || lower.Contains("remove"))
        {
            data = "M 4,7 H 20 M 9,7 V 4.8 C 9,4.3 9.4,4 10,4 H 14 C 14.6,4 15,4.3 15,4.8 V 7 M 6.5,7 L 7.4,19.2 C 7.5,19.9 8.1,20.5 8.8,20.5 H 15.2 C 15.9,20.5 16.5,19.9 16.6,19.2 L 17.5,7";
            strokeHex = "#E88D8D"; fillHex = "#28E88D8D";
        }
        else if (lower.Contains("export"))
        {
            data = "M 12,15 V 4 M 8,8 L 12,4 L 16,8 M 5,15 V 19 C 5,19.6 5.4,20 6,20 H 18 C 18.6,20 19,19.6 19,19 V 15";
            strokeHex = "#88DDC1"; fillHex = "#00000000";
        }
        else if (lower.Contains("import"))
        {
            data = "M 12,4 V 15 M 8,11 L 12,15 L 16,11 M 5,15 V 19 C 5,19.6 5.4,20 6,20 H 18 C 18.6,20 19,19.6 19,19 V 15";
            strokeHex = "#9EC8E1"; fillHex = "#00000000";
        }
        else if (lower.Contains("save") || lower.Contains("update") || lower.Contains("add"))
        {
            data = "M 5,4.5 H 16.5 L 19.5,7.5 V 19.5 H 4.5 V 4.5 Z M 8,4.5 V 9.5 H 15 V 4.5 M 8,14 H 16 V 19.5 H 8 Z";
            strokeHex = "#88DDC1"; fillHex = "#2488DDC1";
        }
        else if (lower.Contains("preset") || lower.Contains("pack"))
        {
            data = "M 12,3.5 L 14.5,8.8 L 20.3,9.5 L 16,13.6 L 17.1,19.3 L 12,16.5 L 6.9,19.3 L 8,13.6 L 3.7,9.5 L 9.5,8.8 Z";
            strokeHex = "#E3C980"; fillHex = "#2CE3C980";
        }
        else if (lower.Contains("preview") || lower.Contains("review") || lower.Contains("appearance"))
        {
            data = "M 2.5,12 C 5.2,7.2 8.4,5.5 12,5.5 C 15.6,5.5 18.8,7.2 21.5,12 C 18.8,16.8 15.6,18.5 12,18.5 C 8.4,18.5 5.2,16.8 2.5,12 Z M 12,9 A 3,3 0 1 0 12,15 A 3,3 0 1 0 12,9";
            strokeHex = "#9EC8E1"; fillHex = "#249EC8E1";
        }
        else if (lower.Contains("suggest") || lower.Contains("auto") || lower.Contains("rule"))
        {
            data = "M 12,3 L 13.8,8.2 L 19,10 L 13.8,11.8 L 12,17 L 10.2,11.8 L 5,10 L 10.2,8.2 Z M 18.5,15.5 L 19.3,17.7 L 21.5,18.5 L 19.3,19.3 L 18.5,21.5 L 17.7,19.3 L 15.5,18.5 L 17.7,17.7 Z";
            strokeHex = "#FFAD75"; fillHex = "#2AFFAD75";
        }
        else if (lower.Contains("monogram") || lower.Contains("text"))
        {
            data = "M 5,6 H 19 M 12,6 V 19 M 8.5,19 H 15.5";
            strokeHex = "#FFAD75"; fillHex = "#00000000";
        }
        else if (lower.Contains("move up") || lower.Contains("sort"))
        {
            data = "M 12,19 V 5 M 7,10 L 12,5 L 17,10";
            strokeHex = "#88DDC1"; fillHex = "#00000000";
        }
        else if (lower.Contains("move down"))
        {
            data = "M 12,5 V 19 M 7,14 L 12,19 L 17,14";
            strokeHex = "#E3C980"; fillHex = "#00000000";
        }
        else if (lower.Contains("restore") || lower.Contains("migrate") || lower.Contains("rename"))
        {
            data = "M 5.5,11 A 6.5,6.5 0 1 0 7.8,6.8 M 5,4 V 8 H 9";
            strokeHex = "#E3C980"; fillHex = "#00000000";
        }
        else if (lower.Contains("folder") || lower.Contains("select") || lower.Contains("explorer"))
        {
            data = "M 3,7.5 C 3,6.4 3.9,5.5 5,5.5 L 9.5,5.5 L 11.4,7.8 L 19,7.8 C 20.1,7.8 21,8.7 21,9.8 L 21,17.5 C 21,18.6 20.1,19.5 19,19.5 L 5,19.5 C 3.9,19.5 3,18.6 3,17.5 Z";
            strokeHex = "#FFAD75"; fillHex = "#2AFFAD75";
        }
        else if (lower.Contains("system") || lower.Contains("desktop"))
        {
            data = "M 3.5,5 H 20.5 V 15.5 H 3.5 Z M 8.5,19.5 H 15.5 M 12,15.5 V 19.5";
            strokeHex = "#9EC8E1"; fillHex = "#249EC8E1";
        }
        else if (lower.Contains("setting") || lower.Contains("manage") || lower.Contains("apply"))
        {
            data = "M 12,8.5 A 3.5,3.5 0 1 0 12,15.5 A 3.5,3.5 0 1 0 12,8.5 M 12,3 V 5.5 M 12,18.5 V 21 M 3,12 H 5.5 M 18.5,12 H 21 M 5.6,5.6 L 7.4,7.4 M 16.6,16.6 L 18.4,18.4 M 18.4,5.6 L 16.6,7.4 M 7.4,16.6 L 5.6,18.4";
            strokeHex = "#88DDC1"; fillHex = "#00000000";
        }
        else
        {
            data = "M 12,4 A 8,8 0 1 0 12,20 A 8,8 0 1 0 12,4 M 9.5,12 L 11.2,13.7 L 14.8,10.1";
            strokeHex = "#9EC8E1"; fillHex = "#209EC8E1";
        }

        var path = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(data),
            Stroke = (System.Windows.Media.Brush)new BrushConverter().ConvertFromString(strokeHex)!,
            Fill = fillHex == "#00000000" ? System.Windows.Media.Brushes.Transparent : (System.Windows.Media.Brush)new BrushConverter().ConvertFromString(fillHex)!,
            StrokeThickness = 1.9,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(path);
        return new System.Windows.Controls.Viewbox
        {
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            Child = canvas
        };
    }

    private void AddAction(Panel panel, string label, Action action)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = MakeEmberToolIcon(label, 13);
        icon.Margin = new Thickness(0, 0, 6, 0);
        content.Children.Add(icon);
        content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });

        var button = new System.Windows.Controls.Button
        {
            Content = content, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 7, 7),
            Style = (Style)FindResource("ActionButtonStyle")
        };
        button.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) { ThemedMessageDialog.Show(ex.Message, "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Error); }
        };
        panel.Children.Add(button);
    }

    private static StackPanel MakeEmberButtonContent(string label, string? iconHint = null, double size = 13)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = MakeEmberToolIcon(iconHint ?? label, size);
        icon.Margin = new Thickness(0, 0, 6, 0);
        sp.Children.Add(icon);
        sp.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    private string? AskName()
    {
        var dialog = CreateDialog("Preset name", 420, 210);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock { Text = "Enter a unique preset name:", Margin = new Thickness(0, 0, 0, 8), Foreground = (System.Windows.Media.Brush)FindResource("TextBrush") });
        var text = new System.Windows.Controls.TextBox { MaxLength = 100, Height = 32, Style = (Style)FindResource("SearchBoxStyle") };
        panel.Children.Add(text);
        var save = new System.Windows.Controls.Button { Content = MakeEmberButtonContent("Save"), Style = (Style)FindResource("AccentButtonStyle"), Margin = new Thickness(0, 12, 0, 0), IsDefault = true, Padding = new Thickness(14, 6, 14, 6), HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        save.Click += (_, _) => { dialog.DialogResult = true; };
        panel.Children.Add(save);
        SetDialogBody(dialog, new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        return dialog.ShowDialog() == true ? text.Text.Trim() : null;
    }

    private void SavePreset()
    {
        if (!_settingsAvailable) throw new InvalidOperationException("Preferences are unavailable; presets cannot be saved.");
        string? name = AskName();
        if (name == null) return;
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("A preset name is required.");
        if (_settings.Presets.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("A preset with that name already exists.");
        byte[]? image = null;
        if (!string.IsNullOrEmpty(_selectedImage))
        {
            if (new FileInfo(_selectedImage).Length > 10 * 1024 * 1024)
                throw new InvalidOperationException("Preset images must be 10 MB or smaller.");
            image = File.ReadAllBytes(_selectedImage);
        }
        if (image == null && _selectedMonogram == null && string.IsNullOrEmpty(_selectedEmoji))
            throw new InvalidOperationException("Choose an emoji, image, or monogram first.");
        var preset = BuildCurrentPreset(name, image);
        _settings.Presets.Add(preset);
        try { _settingsService.Save(_settings); }
        catch { _settings.Presets.Remove(preset); throw; }
    }

    private IconPreset BuildCurrentPreset(string name, byte[]? image)
        => new()
        {
            Name = name,
            Emoji = image == null && _selectedMonogram == null ? _selectedEmoji : null,
            Image = image,
            Background = BackgroundSelector.SelectedIndex,
            Crop = CropSelector.SelectedIndex,
            Zoom = ZoomSlider.Value,
            CropX = CropXSlider.Value,
            CropY = CropYSlider.Value,
            Tolerance = (int)ToleranceSlider.Value,
            Rotation = _imageRotationDegrees,
            FlipHorizontal = ChkFlipHorizontal.IsChecked == true,
            Padding = (int)PaddingSlider.Value,
            Mask = MaskSelector.SelectedIndex,
            FolderBadgeEnabled = ChkFolderBadge.IsChecked == true,
            FolderBadgeColor = _customBadgeHex ?? (BadgeColorSelector.SelectedItem as ComboBoxItem)?.Tag as string ?? "#F5C242",
            MonogramText = _selectedMonogram?.Text,
            MonogramBg = _selectedMonogram?.BackgroundHex,
            MonogramFg = _selectedMonogram?.ForegroundHex,
            MonogramFont = _selectedMonogram?.FontFamily
        };

    private sealed class PresetDisplayItem
    {
        public required IconPreset Preset { get; init; }
        public string Name => Preset.Name;
        public BitmapSource? Thumbnail { get; init; }
    }

    private static CustomImageEditOptions BuildPresetImageOptions(IconPreset preset, string imagePath)
    {
        var (imgW, imgH) = EmojiConverter.GetImageDimensions(imagePath);
        bool swapAxes = preset.Rotation is 90 or 270;
        double width = Math.Max(1, swapAxes ? imgH : imgW);
        double height = Math.Max(1, swapAxes ? imgW : imgH);
        double zoom = Math.Clamp(double.IsFinite(preset.Zoom) ? preset.Zoom : 1.0, 1.0, 4.0);
        double cropWidth, cropHeight;
        if (preset.Crop == 1)
        {
            double side = Math.Min(width, height) / zoom;
            cropWidth = side / width;
            cropHeight = side / height;
        }
        else
        {
            double side = Math.Max(width, height) / zoom;
            cropWidth = Math.Min(1, side / width);
            cropHeight = Math.Min(1, side / height);
        }
        static float Position(float size, double position)
        {
            double clamped = Math.Clamp(double.IsFinite(position) ? position : 0.5, 0.0, 1.0);
            float start = (float)((1d - size) * clamped);
            return (double)start + size > 1 ? MathF.BitDecrement(start) : start;
        }
        float w = (float)cropWidth, h = (float)cropHeight;
        return new CustomImageEditOptions(
            (CustomImageBackground)preset.Background,
            preset.Tolerance,
            Position(w, preset.CropX),
            Position(h, preset.CropY),
            w,
            h,
            zoom: 1f,
            compositeKeepOnWhite: false,
            rotationDegrees: preset.Rotation,
            flipHorizontal: preset.FlipHorizontal,
            paddingPercent: preset.Padding,
            mask: (IconMaskShape)preset.Mask);
    }

    private BitmapSource? RenderPresetThumbnail(IconPreset preset)
    {
        try
        {
            var badge = preset.FolderBadgeEnabled ? new FolderBadgeOptions(true, preset.FolderBadgeColor) : null;
            if (!string.IsNullOrEmpty(preset.MonogramText))
            {
                var mono = new MonogramOptions(
                    preset.MonogramText,
                    preset.MonogramBg ?? "#5066D8",
                    preset.MonogramFg ?? "#FFFFFF",
                    (IconMaskShape)preset.Mask,
                    preset.MonogramFont ?? "Segoe UI");
                return _converter.RenderMonogramPreview(mono, 64, badge);
            }
            if (preset.Image != null)
            {
                string directory = Path.Combine(Path.GetDirectoryName(_settingsService.FilePath)!, "preset-images");
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(preset.Image)) + ".image");
                if (!File.Exists(path)) File.WriteAllBytes(path, preset.Image);
                var (w, h) = EmojiConverter.GetImageDimensions(path);
                if (w > 0 && h > 0)
                {
                    var opt = BuildPresetImageOptions(preset, path);
                    return _converter.RenderCustomImagePreview(path, opt, 64, badge);
                }
            }
            if (!string.IsNullOrEmpty(preset.Emoji))
                return _converter.RenderBitmapSource(preset.Emoji, 64, badge);
        }
        catch { }
        return null;
    }

    private void ManagePresets()
    {
        var dialog = CreateDialog("Icon presets", 600, 480);
        var panel = new DockPanel { Margin = new Thickness(14) };
        var filterBox = new System.Windows.Controls.TextBox
        {
            Margin = new Thickness(0, 0, 0, 8),
            Height = 32,
            Padding = new Thickness(8, 0, 8, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            ToolTip = "Filter presets by name"
        };
        filterBox.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "InputBackgroundBrush");
        filterBox.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextBrush");
        filterBox.SetResourceReference(System.Windows.Controls.TextBox.CaretBrushProperty, "TextBrush");
        filterBox.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "OutlineBrush");
        DockPanel.SetDock(filterBox, Dock.Top);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);

        List<PresetDisplayItem> BuildList()
        {
            string q = filterBox.Text?.Trim() ?? "";
            return _settings.Presets
                .Where(p => string.IsNullOrEmpty(q) || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Select(p => new PresetDisplayItem { Preset = p, Thumbnail = RenderPresetThumbnail(p) })
                .ToList();
        }

        var list = new System.Windows.Controls.ListBox { ItemsSource = BuildList() };
        filterBox.TextChanged += (_, _) => list.ItemsSource = BuildList();
        var factory = new FrameworkElementFactory(typeof(StackPanel));
        factory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var imgFactory = new FrameworkElementFactory(typeof(System.Windows.Controls.Image));
        imgFactory.SetBinding(System.Windows.Controls.Image.SourceProperty, new System.Windows.Data.Binding(nameof(PresetDisplayItem.Thumbnail)));
        imgFactory.SetValue(FrameworkElement.WidthProperty, 28.0);
        imgFactory.SetValue(FrameworkElement.HeightProperty, 28.0);
        imgFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 10, 2));
        var txtFactory = new FrameworkElementFactory(typeof(TextBlock));
        txtFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(PresetDisplayItem.Name)));
        txtFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        factory.AppendChild(imgFactory);
        factory.AppendChild(txtFactory);
        list.ItemTemplate = new DataTemplate { VisualTree = factory };

        AddAction(actions, "Apply preset", () =>
        {
            if (list.SelectedItem is not PresetDisplayItem item) throw new InvalidOperationException("Select a preset first.");
            ApplyPreset(item.Preset);
            dialog.Close();
        });
        AddAction(actions, "Move up", () =>
        {
            if (list.SelectedItem is not PresetDisplayItem item) throw new InvalidOperationException("Select a preset first.");
            int idx = _settings.Presets.IndexOf(item.Preset);
            if (idx <= 0) return;
            _settings.Presets.RemoveAt(idx);
            _settings.Presets.Insert(idx - 1, item.Preset);
            _settingsService.Save(_settings);
            list.ItemsSource = BuildList();
            list.SelectedIndex = Math.Min(idx - 1, list.Items.Count - 1);
        });
        AddAction(actions, "Move down", () =>
        {
            if (list.SelectedItem is not PresetDisplayItem item) throw new InvalidOperationException("Select a preset first.");
            int idx = _settings.Presets.IndexOf(item.Preset);
            if (idx < 0 || idx >= _settings.Presets.Count - 1) return;
            _settings.Presets.RemoveAt(idx);
            _settings.Presets.Insert(idx + 1, item.Preset);
            _settingsService.Save(_settings);
            list.ItemsSource = BuildList();
            list.SelectedIndex = Math.Min(idx + 1, list.Items.Count - 1);
        });
        AddAction(actions, "Sort A–Z", () =>
        {
            _settings.Presets = _settings.Presets.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            _settingsService.Save(_settings);
            list.ItemsSource = BuildList();
        });
        AddAction(actions, "Rename", () =>
        {
            if (list.SelectedItem is not PresetDisplayItem item) throw new InvalidOperationException("Select a preset first.");
            string? newName = AskName();
            if (newName == null) return;
            if (string.IsNullOrWhiteSpace(newName)) throw new InvalidOperationException("A preset name is required.");
            if (!string.Equals(item.Preset.Name, newName, StringComparison.OrdinalIgnoreCase) &&
                _settings.Presets.Any(p => string.Equals(p.Name, newName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("A preset with that name already exists.");
            string oldName = item.Preset.Name;
            item.Preset.Name = newName;
            try { _settingsService.Save(_settings); }
            catch { item.Preset.Name = oldName; throw; }
            list.ItemsSource = BuildList();
        });
        AddAction(actions, "Update with current", () =>
        {
            if (list.SelectedItem is not PresetDisplayItem item) throw new InvalidOperationException("Select a preset first.");
            byte[]? image = null;
            if (!string.IsNullOrEmpty(_selectedImage))
            {
                if (new FileInfo(_selectedImage).Length > 10 * 1024 * 1024)
                    throw new InvalidOperationException("Preset images must be 10 MB or smaller.");
                image = File.ReadAllBytes(_selectedImage);
            }
            if (image == null && _selectedMonogram == null && string.IsNullOrEmpty(_selectedEmoji))
                throw new InvalidOperationException("Choose an emoji, image, or monogram first.");
            int idx = _settings.Presets.IndexOf(item.Preset);
            var updated = BuildCurrentPreset(item.Preset.Name, image);
            _settings.Presets[idx] = updated;
            try { _settingsService.Save(_settings); }
            catch { _settings.Presets[idx] = item.Preset; throw; }
            list.ItemsSource = BuildList();
        });
        AddAction(actions, "Remove preset", () =>
        {
            if (list.SelectedItem is not PresetDisplayItem item) throw new InvalidOperationException("Select a preset first.");
            if (ThemedMessageDialog.Show($"Remove preset '{item.Preset.Name}'?", "Emoji Folder Icon", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            int index = _settings.Presets.IndexOf(item.Preset);
            _settings.Presets.RemoveAt(index);
            try { _settingsService.Save(_settings); }
            catch { _settings.Presets.Insert(index, item.Preset); throw; }
            list.ItemsSource = BuildList();
        });
        panel.Children.Add(filterBox);
        panel.Children.Add(actions);
        panel.Children.Add(list);
        SetDialogBody(dialog, panel);
        dialog.ShowDialog();
    }

    private void ApplyPreset(IconPreset preset)
    {
        _initializing = true;
        try
        {
            ChkFolderBadge.IsChecked = preset.FolderBadgeEnabled;
            SelectBadgeColor(preset.FolderBadgeColor);
            _settings.FolderBadgeEnabled = preset.FolderBadgeEnabled;
            _settings.FolderBadgeColor = preset.FolderBadgeColor;
        }
        finally { _initializing = false; }

        if (!string.IsNullOrEmpty(preset.MonogramText))
        {
            _selectedMonogram = new MonogramOptions(
                preset.MonogramText,
                preset.MonogramBg ?? "#5066D8",
                preset.MonogramFg ?? "#FFFFFF",
                (IconMaskShape)preset.Mask,
                preset.MonogramFont ?? "Segoe UI");
            _selectedImage = "";
            _selectedEmoji = "";
            EmojiGrid.SelectedItem = null;
            BackgroundSelector.IsEnabled = false;
            ImageEditor.IsEnabled = false;
            ImageEditor.IsExpanded = false;
            RefreshCurrentPreview();
        }
        else if (preset.Image != null)
        {
            string directory = Path.Combine(Path.GetDirectoryName(_settingsService.FilePath)!, "preset-images");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(preset.Image)) + ".image");
            if (!File.Exists(path)) File.WriteAllBytes(path, preset.Image);
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(preset.Image))
                throw new IOException("The cached preset image does not match the saved preset.");
            _previewTimer.Stop();
            _updatingBackground = true;
            try { BackgroundSelector.SelectedIndex = preset.Background; }
            finally { _updatingBackground = false; }
            CropSelector.SelectedIndex = preset.Crop;
            ZoomSlider.Value = preset.Zoom;
            CropXSlider.Value = preset.CropX;
            CropYSlider.Value = preset.CropY;
            ToleranceSlider.Value = preset.Tolerance;
            _imageRotationDegrees = preset.Rotation;
            ChkFlipHorizontal.IsChecked = preset.FlipHorizontal;
            PaddingSlider.Value = preset.Padding;
            MaskSelector.SelectedIndex = preset.Mask;
            _previewTimer.Stop();
            SelectImage(path, autoDetect: false);
        }
        else
        {
            var item = _allEmojiItems.FirstOrDefault(x => x.Emoji == preset.Emoji)
                ?? throw new InvalidOperationException("The preset emoji is not available in this version.");
            _selectedImage = "";
            CategoryTabs.SelectedItem = "All";
            TxtSearch.Text = "";
            EmojiGrid.SelectedItem = item;
            RefreshCurrentPreview();
        }
    }

    private void ExportData(bool presetsOnly)
    {
        using var dialog = new Forms.SaveFileDialog { Filter = "JSON files (*.json)|*.json", FileName = presetsOnly ? "emoji-icon-pack.json" : "emoji-folder-settings.json" };
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
        if (string.Equals(Path.GetFullPath(dialog.FileName), _settingsService.FilePath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose a different file from the active settings.");
        WriteTransfer(dialog.FileName, presetsOnly);
    }

    private void WriteTransfer(string path, bool presetsOnly)
    {
        var export = presetsOnly ? new UserSettings { Presets = _settings.Presets.ToList() }
            : JsonSerializer.Deserialize<UserSettings>(JsonSerializer.Serialize(_settings))!;
        export.AdditionalProperties ??= new();
        export.AdditionalProperties[TransferMarker] = JsonSerializer.SerializeToElement(presetsOnly ? "preset-pack-v1" : "settings-v1");
        new SettingsService(path).Save(export);
    }

    private static UserSettings ReadTransfer(string path, bool presetsOnly)
    {
        var imported = new SettingsService(path).Load();
        if (imported.AdditionalProperties == null ||
            !imported.AdditionalProperties.TryGetValue(TransferMarker, out var marker) ||
            marker.ValueKind != JsonValueKind.String ||
            marker.GetString() != (presetsOnly ? "preset-pack-v1" : "settings-v1"))
            throw new InvalidDataException(presetsOnly ? "This is not an Emoji Folder Icon preset pack." : "This is not an Emoji Folder Icon settings export.");
        imported.AdditionalProperties.Remove(TransferMarker);
        return imported;
    }

    private void ImportData(bool presetsOnly)
    {
        if (!_settingsAvailable) throw new InvalidOperationException("Preferences are unavailable; import is disabled.");
        using var dialog = new Forms.OpenFileDialog { Filter = "JSON files (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
        var imported = ReadTransfer(dialog.FileName, presetsOnly);
        if (presetsOnly)
        {
            var duplicates = imported.Presets
                .Where(p => _settings.Presets.Any(existing => string.Equals(existing.Name, p.Name, StringComparison.OrdinalIgnoreCase)))
                .Select(p => p.Name)
                .ToList();

            var combined = _settings.Presets.ToList();
            if (duplicates.Count > 0)
            {
                var choice = ThemedMessageDialog.Show(
                    $"{duplicates.Count} preset(s) already exist ({string.Join(", ", duplicates.Take(3))}{(duplicates.Count > 3 ? "..." : "")}).\n\n" +
                    "Yes = Overwrite existing presets\nNo = Skip duplicates\nCancel = Abort import",
                    "Import preset pack", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (choice == MessageBoxResult.Cancel) return;
                bool overwrite = choice == MessageBoxResult.Yes;
                foreach (var p in imported.Presets)
                {
                    int idx = combined.FindIndex(e => string.Equals(e.Name, p.Name, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0)
                    {
                        if (overwrite) combined[idx] = p;
                    }
                    else
                    {
                        combined.Add(p);
                    }
                }
            }
            else
            {
                combined.AddRange(imported.Presets);
            }

            var previous = _settings.Presets;
            _settings.Presets = combined;
            try { _settingsService.Save(_settings); }
            catch { _settings.Presets = previous; throw; }
        }
        else
        {
            if (ThemedMessageDialog.Show("Replace current settings and presets with the imported file?", "Import settings", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            _settingsService.Save(imported);
            _settings = imported;
            _initializing = true;
            try
            {
                PortableIcons.IsChecked = _settings.PortableMode;
                PreviewBackgroundSelector.SelectedIndex = _settings.BackgroundPreview switch { "White" => 1, "Black" => 2, _ => 0 };
                if (_settings.SelectedEmoji != null && _allEmojiItems.Any(x => x.Emoji == _settings.SelectedEmoji))
                    ApplyPreset(new IconPreset { Name = "Imported", Emoji = _settings.SelectedEmoji });
                UpdateFavoriteButton();
                LoadEmojis(TxtSearch.Text.Trim(), _selectedCategory);
            }
            finally { _initializing = false; }
        }
    }

    private void PreviewSizes()
    {
        string path = Path.Combine(Path.GetTempPath(), "EmojiFolderIcon-preview-" + Guid.NewGuid().ToString("N") + ".ico");
        try
        {
            var badge = GetFolderBadgeOptions();
            if (_selectedMonogram != null) _converter.ConvertMonogramToIcon(_selectedMonogram, path, badge);
            else if (!string.IsNullOrEmpty(_selectedImage)) _converter.ConvertImageToIcon(_selectedImage, path, GetImageOptions(_selectedImage), badge);
            else if (!string.IsNullOrEmpty(_selectedEmoji)) _converter.ConvertToIcon(_selectedEmoji, path, badge);
            else throw new InvalidOperationException("Choose an emoji, image, or monogram first.");
            var bytes = File.ReadAllBytes(path);
            using var stream = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var dialog = CreateDialog("Explorer icon sizes", 846, 383);
            var root = new StackPanel { Margin = new Thickness(20) };
            var strip = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 20) };
            foreach (var frame in decoder.Frames.OrderBy(f => f.PixelWidth))
            {
                var cell = new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Bottom };
                cell.Children.Add(new System.Windows.Controls.Image { Source = frame, Width = frame.PixelWidth, Height = frame.PixelHeight, Stretch = Stretch.None, HorizontalAlignment = System.Windows.HorizontalAlignment.Center });
                cell.Children.Add(new TextBlock { Text = $"{frame.PixelWidth} px", Margin = new Thickness(0, 10, 0, 0), Foreground = (System.Windows.Media.Brush)FindResource("SecondaryTextBrush"), HorizontalAlignment = System.Windows.HorizontalAlignment.Center });
                strip.Children.Add(cell);
            }
            root.Children.Add(new ScrollViewer { Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
            var closeBtn = new System.Windows.Controls.Button { Content = "Close", MinWidth = 110, Padding = new Thickness(16, 7, 16, 7), HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            closeBtn.Click += (_, _) => dialog.Close();
            root.Children.Add(closeBtn);
            SetDialogBody(dialog, root);
            dialog.ShowDialog();
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private List<string> FindReviewCandidates()
    {
        if (_selectedFolders.Count == 0)
            throw new InvalidOperationException("Select the folders whose icon references you want to check first.");
        var sources = new List<byte[]>();
        foreach (string folder in _selectedFolders)
        {
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
            string ini = Path.Combine(folder, "desktop.ini");
            if (File.Exists(ini)) sources.Add(File.ReadAllBytes(ini));
            string record = Path.Combine(folder, ".EmojiFolderIcon.restore.json");
            if (File.Exists(record))
            {
                using var json = JsonDocument.Parse(File.ReadAllBytes(record));
                CollectEncodedBytes(json.RootElement, sources);
            }
        }
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var directories = _selectedFolders.ToList();
        if (!string.IsNullOrEmpty(documents))
        {
            string central = Path.Combine(documents, "EmojiFolderIcon");
            if (Directory.Exists(central)) directories.Add(central);
        }
        return directories.Distinct(StringComparer.OrdinalIgnoreCase)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "EmojiFolderIcon_*.ico", SearchOption.TopDirectoryOnly))
            .Where(file => Guid.TryParseExact(Path.GetFileNameWithoutExtension(file).Substring("EmojiFolderIcon_".Length), "N", out _))
            .Where(file => !sources.Any(data => ContainsName(data, Path.GetFileName(file))))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(file => file, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void CollectEncodedBytes(JsonElement element, List<byte[]> result)
    {
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var item in element.EnumerateObject()) CollectEncodedBytes(item.Value, result);
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) CollectEncodedBytes(item, result);
        else if (element.ValueKind == JsonValueKind.String && element.TryGetBytesFromBase64(out byte[]? bytes) && bytes != null)
            result.Add(bytes);
    }

    private static bool ContainsName(byte[] data, string name) =>
        Encoding.UTF8.GetString(data).Contains(name, StringComparison.OrdinalIgnoreCase) ||
        Encoding.Unicode.GetString(data).Contains(name, StringComparison.OrdinalIgnoreCase) ||
        Encoding.BigEndianUnicode.GetString(data).Contains(name, StringComparison.OrdinalIgnoreCase);

    private void ExportIconFile()
    {
        var badge = GetFolderBadgeOptions();
        if (_selectedMonogram == null && string.IsNullOrEmpty(_selectedImage) && string.IsNullOrEmpty(_selectedEmoji))
            throw new InvalidOperationException("Choose an emoji, image, or monogram first.");

        using var dialog = new Forms.SaveFileDialog
        {
            Title = "Export icon file",
            Filter = "Windows Icon (*.ico)|*.ico|PNG Image (*.png)|*.png",
            FileName = "folder-icon"
        };
        if (dialog.ShowDialog() != Forms.DialogResult.OK) return;

        bool isPng = string.Equals(Path.GetExtension(dialog.FileName), ".png", StringComparison.OrdinalIgnoreCase);
        if (isPng)
        {
            if (_selectedMonogram != null)
                _converter.RenderMonogramPng(_selectedMonogram, dialog.FileName, 512, badge);
            else if (!string.IsNullOrEmpty(_selectedImage))
                _converter.RenderCustomImagePng(_selectedImage, dialog.FileName, GetImageOptions(_selectedImage), 512, badge);
            else
                _converter.RenderPng(_selectedEmoji, dialog.FileName, 512, badge);
        }
        else
        {
            GenerateIconFile(dialog.FileName, _selectedEmoji, _selectedImage,
                !string.IsNullOrEmpty(_selectedImage) ? GetImageOptions(_selectedImage) : null, badge, _selectedMonogram);
            // Exported files should be visible to the user (WriteIco sets Hidden for internal storage).
            File.SetAttributes(dialog.FileName, File.GetAttributes(dialog.FileName) & ~FileAttributes.Hidden);
        }
        ThemedMessageDialog.Show($"Exported icon to:\n{dialog.FileName}", "Emoji Folder Icon",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void AutoAssignByFolderName(Window? toolsDialog)
    {
        if (_selectedFolders.Count == 0)
            throw new InvalidOperationException("Select at least one folder first.");
        var targets = ExpandTargetFolders();
        var available = _allEmojiItems.Select(x => x.BaseEmoji ?? x.Emoji).Distinct().ToList();
        var matches = new List<(string Folder, string Emoji)>();
        foreach (string folder in targets)
        {
            string? suggested = EmojiSearch.SuggestEmojiForFolderName(folder, available, _settings.CustomFolderRules);
            if (suggested != null)
            {
                string toned = EmojiLibrary.ApplySkinTone(suggested, SkinToneSelector.SelectedIndex);
                matches.Add((folder, toned));
            }
        }
        if (matches.Count == 0)
        {
            ThemedMessageDialog.Show(
                $"No folder names matched known emoji keywords.\n\nSelected: {targets[0]}{(targets.Count > 1 ? $" (+{targets.Count - 1} more)" : "")}",
                "No automatic match", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string preview = string.Join(Environment.NewLine,
            matches.Take(12).Select(m => $"{Path.GetFileName(m.Folder)}  ->  {m.Emoji}"));
        if (matches.Count > 12)
            preview += $"{Environment.NewLine}...and {matches.Count - 12} more";

        if (ThemedMessageDialog.Show(
                $"Apply matched emojis to {matches.Count} of {targets.Count} folder(s)?\n\n{preview}",
                "Auto-assign by folder name", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        bool portable = PortableIcons.IsChecked == true;
        var badge = GetFolderBadgeOptions();
        int applied = 0;
        var failures = new List<string>();
        foreach (var (folder, emoji) in matches)
        {
            try
            {
                string iconPath;
                if (portable)
                {
                    iconPath = Path.Combine(folder, $"EmojiFolderIcon_{Guid.NewGuid():N}.ico");
                    _converter.ConvertToIcon(emoji, iconPath, badge);
                }
                else
                {
                    string cacheKey = BuildIconCacheKey(emoji, "", null, badge);
                    iconPath = IconStorage.CreateCachedIconPath(cacheKey);
                    if (!IconStorage.IsUsableIcon(iconPath))
                        _converter.ConvertToIcon(emoji, iconPath, badge);
                }
                _shellManager.SetFolderIcon(folder, iconPath, portable);
                applied++;
                if (_settingsAvailable) _settings.AddCustomizedFolder(folder);
            }
            catch (Exception ex) { failures.Add($"{folder}: {ex.Message}"); }
        }
        if (applied > 0 && _settingsAvailable) SaveSettings();
        UpdateFolderSummary();
        if (applied > 0) FolderIconChanged?.Invoke();
        ShowBatchResult("Auto-assigned icons", applied, failures);
        toolsDialog?.Close();
    }

    private void ExportAllPresets()
    {
        if (_settings.Presets.Count == 0)
            throw new InvalidOperationException("No saved presets to export.");
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Select folder to export all presets (.ico + .png)" };
        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName)) return;

        string outDir = dialog.FolderName;
        int count = 0;
        foreach (var preset in _settings.Presets)
        {
            string safe = string.Concat(preset.Name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
            if (string.IsNullOrEmpty(safe)) safe = $"preset_{count + 1}";
            string icoPath = Path.Combine(outDir, safe + ".ico");
            string pngPath = Path.Combine(outDir, safe + ".png");
            var badge = preset.FolderBadgeEnabled ? new FolderBadgeOptions(true, preset.FolderBadgeColor) : null;

            if (!string.IsNullOrEmpty(preset.MonogramText))
            {
                var mono = new MonogramOptions(preset.MonogramText, preset.MonogramBg ?? "#5066D8", preset.MonogramFg ?? "#FFFFFF",
                    (IconMaskShape)preset.Mask, preset.MonogramFont ?? "Segoe UI");
                _converter.ConvertMonogramToIcon(mono, icoPath, badge);
                _converter.RenderMonogramPng(mono, pngPath, 512, badge);
            }
            else if (preset.Image != null)
            {
                string directory = Path.Combine(Path.GetDirectoryName(_settingsService.FilePath)!, "preset-images");
                Directory.CreateDirectory(directory);
                string imgPath = Path.Combine(directory, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(preset.Image)) + ".image");
                if (!File.Exists(imgPath)) File.WriteAllBytes(imgPath, preset.Image);
                var opt = BuildPresetImageOptions(preset, imgPath);
                _converter.ConvertImageToIcon(imgPath, icoPath, opt, badge);
                _converter.RenderCustomImagePng(imgPath, pngPath, opt, 512, badge);
            }
            else if (!string.IsNullOrEmpty(preset.Emoji))
            {
                _converter.ConvertToIcon(preset.Emoji, icoPath, badge);
                _converter.RenderPng(preset.Emoji, pngPath, 512, badge);
            }
            else continue;

            if (File.Exists(icoPath))
                File.SetAttributes(icoPath, File.GetAttributes(icoPath) & ~FileAttributes.Hidden);
            count++;
        }
        ThemedMessageDialog.Show($"Exported {count} preset(s) (.ico and .png) to:\n{outDir}",
            "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ManageFolderRules()
    {
        var dialog = CreateDialog("Custom auto-assign rules", 480, 400);
        var panel = new DockPanel { Margin = new Thickness(14) };
        var top = new TextBlock
        {
            Text = "Map folder-name keywords (e.g. 'billing') to an emoji (e.g. 🧾). Custom rules are checked before built-in keywords.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        };
        DockPanel.SetDock(top, Dock.Top);

        var addRow = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(addRow, Dock.Bottom);
        var kwBox = new System.Windows.Controls.TextBox { Width = 140, Height = 32, Style = (Style)FindResource("SearchBoxStyle"), Margin = new Thickness(0, 0, 6, 6), ToolTip = "Keyword" };
        var emBox = new System.Windows.Controls.TextBox { Width = 70, Height = 32, Style = (Style)FindResource("SearchBoxStyle"), Margin = new Thickness(0, 0, 6, 6), Text = string.IsNullOrEmpty(_selectedEmoji) ? "📁" : _selectedEmoji, ToolTip = "Emoji" };

        string[] FormatRules() => _settings.CustomFolderRules.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => $"{kv.Key}  ->  {kv.Value}").ToArray();

        var list = new System.Windows.Controls.ListBox { ItemsSource = FormatRules() };
        AddAction(addRow, "Add / update rule", () =>
        {
            string kw = kwBox.Text.Trim();
            string em = emBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(kw) || string.IsNullOrWhiteSpace(em))
                throw new InvalidOperationException("Enter both a keyword and an emoji.");
            _settings.CustomFolderRules[kw] = em;
            SaveSettings();
            list.ItemsSource = FormatRules();
            kwBox.Clear();
        });
        AddAction(addRow, "Remove selected", () =>
        {
            if (list.SelectedItem is not string entry) throw new InvalidOperationException("Select a rule first.");
            string kw = entry.Split("  ->  ")[0];
            _settings.CustomFolderRules.Remove(kw);
            SaveSettings();
            list.ItemsSource = FormatRules();
        });
        addRow.Children.Insert(0, emBox);
        addRow.Children.Insert(0, kwBox);

        panel.Children.Add(top);
        panel.Children.Add(addRow);
        panel.Children.Add(list);
        SetDialogBody(dialog, panel);
        dialog.ShowDialog();
    }

    private void SuggestEmojiForSelectedFolder(Window? toolsDialog)
    {
        if (_selectedFolders.Count == 0)
            throw new InvalidOperationException("Select a folder first.");
        string? suggested = EmojiSearch.SuggestEmojiForFolderName(_selectedFolders[0], _allEmojiItems.Select(x => x.BaseEmoji ?? x.Emoji), _settings.CustomFolderRules);
        if (suggested == null)
        {
            var dlg = CreateDialog("Auto-assign", 520, 250);
            var st = new StackPanel { Margin = new Thickness(20) };
            st.Children.Add(new TextBlock { Text = "No matching emoji found for this folder.", FontSize = 18.75, FontWeight = FontWeights.SemiBold, Foreground = (System.Windows.Media.Brush)FindResource("TextBrush"), Margin = new Thickness(0, 0, 0, 10) });
            st.Children.Add(new System.Windows.Controls.TextBox { Text = _selectedFolders[0], IsReadOnly = true, Background = (System.Windows.Media.Brush)FindResource("InputBackgroundBrush"), Foreground = (System.Windows.Media.Brush)FindResource("SecondaryTextBrush"), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 10) });
            st.Children.Add(new TextBlock { Text = "Choose an emoji manually or add a matching rule.", FontSize = 15, Foreground = (System.Windows.Media.Brush)FindResource("SecondaryTextBrush"), Margin = new Thickness(0, 0, 0, 16) });
            var btnRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
            var btnClose = new System.Windows.Controls.Button { Content = MakeEmberButtonContent("Close", "delete"), MinWidth = 90, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
            btnClose.Click += (_, _) => dlg.Close();
            var btnChoose = new System.Windows.Controls.Button { Content = MakeEmberButtonContent("Choose emoji", "suggest"), MinWidth = 120, Padding = new Thickness(14, 6, 14, 6), Background = (System.Windows.Media.Brush)FindResource("AccentBrush"), Foreground = (System.Windows.Media.Brush)FindResource("AccentTextBrush") };
            btnChoose.Click += (_, _) => { dlg.Close(); toolsDialog?.Close(); CategoryTabs.SelectedItem = "All"; TxtSearch.Focus(); };
            btnRow.Children.Add(btnClose);
            btnRow.Children.Add(btnChoose);
            st.Children.Add(btnRow);
            SetDialogBody(dlg, st);
            dlg.ShowDialog();
            return;
        }
        var item = _allEmojiItems.FirstOrDefault(x => (x.BaseEmoji ?? x.Emoji) == suggested);
        if (item == null)
            throw new InvalidOperationException($"Suggested emoji '{suggested}' is not in the gallery.");
        _selectedMonogram = null;
        _selectedImage = "";
        CategoryTabs.SelectedItem = "All";
        TxtSearch.Text = "";
        EmojiGrid.SelectedItem = item;
        EmojiGrid.ScrollIntoView(item);
        toolsDialog?.Close();
    }

    private void CreateMonogramIcon(Window? toolsDialog)
    {
        var dialog = CreateDialog("Create text / monogram icon", 460, 460);
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = "Text (1–4 characters):", Margin = new Thickness(0, 0, 0, 4) });
        var textBox = new System.Windows.Controls.TextBox { Text = _selectedMonogram?.Text ?? "DEV", MaxLength = 4, Height = 32, Style = (Style)FindResource("SearchBoxStyle"), Margin = new Thickness(0, 0, 0, 10) };
        panel.Children.Add(textBox);

        panel.Children.Add(new TextBlock { Text = "Background hex color:", Margin = new Thickness(0, 0, 0, 4) });
        var bgRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
        var bgPick = new System.Windows.Controls.Button { Content = MakeEmberButtonContent("Pick...", "preview", 12), Style = (Style)FindResource("ActionButtonStyle"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(bgPick, Dock.Right);
        var bgBox = new System.Windows.Controls.TextBox { Text = _selectedMonogram?.BackgroundHex ?? "#5066D8", MaxLength = 9, Height = 32, Style = (Style)FindResource("SearchBoxStyle") };
        bgPick.Click += (_, _) => { string? p = PickHexColor(bgBox.Text.Trim()); if (p != null) bgBox.Text = p; };
        bgRow.Children.Add(bgPick);
        bgRow.Children.Add(bgBox);
        panel.Children.Add(bgRow);

        panel.Children.Add(new TextBlock { Text = "Text hex color:", Margin = new Thickness(0, 0, 0, 4) });
        var fgRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 10) };
        var fgPick = new System.Windows.Controls.Button { Content = MakeEmberButtonContent("Pick...", "preview", 12), Style = (Style)FindResource("ActionButtonStyle"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(fgPick, Dock.Right);
        var fgBox = new System.Windows.Controls.TextBox { Text = _selectedMonogram?.ForegroundHex ?? "#FFFFFF", MaxLength = 9, Height = 32, Style = (Style)FindResource("SearchBoxStyle") };
        fgPick.Click += (_, _) => { string? p = PickHexColor(fgBox.Text.Trim()); if (p != null) fgBox.Text = p; };
        fgRow.Children.Add(fgPick);
        fgRow.Children.Add(fgBox);
        panel.Children.Add(fgRow);

        panel.Children.Add(new TextBlock { Text = "Shape:", Margin = new Thickness(0, 0, 0, 4) });
        var shapeBox = new System.Windows.Controls.ComboBox
        {
            ItemsSource = new[] { "Rounded square", "Circle", "Square" },
            SelectedIndex = 0,
            Margin = new Thickness(0, 0, 0, 10)
        };
        panel.Children.Add(shapeBox);

        panel.Children.Add(new TextBlock { Text = "Font:", Margin = new Thickness(0, 0, 0, 4) });
        var fontBox = new System.Windows.Controls.ComboBox
        {
            ItemsSource = new[] { "Segoe UI", "Consolas", "Georgia" },
            SelectedIndex = 0,
            Margin = new Thickness(0, 0, 0, 14)
        };
        panel.Children.Add(fontBox);

        var applyBtn = new System.Windows.Controls.Button { Content = MakeEmberButtonContent("Use monogram icon", "monogram"), Style = (Style)FindResource("AccentButtonStyle"), IsDefault = true, Padding = new Thickness(14, 7, 14, 7), HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        applyBtn.Click += (_, _) =>
        {
            try
            {
                string txt = textBox.Text.Trim();
                if (string.IsNullOrWhiteSpace(txt))
                    throw new InvalidOperationException("Enter 1 to 4 characters.");
                if (!SkiaSharp.SKColor.TryParse(bgBox.Text.Trim(), out _) || !SkiaSharp.SKColor.TryParse(fgBox.Text.Trim(), out _))
                    throw new InvalidOperationException("Enter valid #RRGGBB hex colors.");
                IconMaskShape mask = shapeBox.SelectedIndex switch
                {
                    1 => IconMaskShape.Circle,
                    2 => IconMaskShape.None,
                    _ => IconMaskShape.RoundedSquare
                };
                string font = fontBox.SelectedItem as string ?? "Segoe UI";
                _selectedMonogram = new MonogramOptions(txt, bgBox.Text.Trim(), fgBox.Text.Trim(), mask, font);
                _selectedImage = "";
                _selectedEmoji = "";
                EmojiGrid.SelectedItem = null;
                BackgroundSelector.IsEnabled = false;
                ImageEditor.IsEnabled = false;
                ImageEditor.IsExpanded = false;
                RefreshCurrentPreview();
                UpdateFavoriteButton();
                dialog.Close();
                toolsDialog?.Close();
            }
            catch (Exception ex)
            {
                ThemedMessageDialog.Show(dialog, ex.Message, "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        panel.Children.Add(applyBtn);
        SetDialogBody(dialog, new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.ShowDialog();
    }

    private void MigrateFolderStorage(bool toPortable)
    {
        if (_selectedFolders.Count == 0)
            throw new InvalidOperationException("Select at least one folder first.");
        var targets = ExpandTargetFolders();
        int migrated = 0, skipped = 0;
        var failures = new List<string>();
        foreach (string folder in targets)
        {
            try
            {
                if (_shellManager.MigrateFolderIcon(folder, toPortable, IconStorage.CreateIconPath))
                    migrated++;
                else
                    skipped++;
            }
            catch (Exception ex) { failures.Add($"{folder}: {ex.Message}"); }
        }
        UpdateFolderSummary();
        string msg = $"Migrated: {migrated}. Already in target mode or no record: {skipped}.";
        if (failures.Count > 0)
            msg += $"{Environment.NewLine}{Environment.NewLine}Failed:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}";
        ThemedMessageDialog.Show(msg, "Emoji Folder Icon", MessageBoxButton.OK,
            failures.Count == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private sealed class ReviewCandidateItem
    {
        public required string Path { get; init; }
        public BitmapSource? Thumbnail { get; init; }
    }

    private static BitmapSource? LoadIcoThumbnail(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            using var ms = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
            frame?.Freeze();
            return frame;
        }
        catch { return null; }
    }

    private void ReviewIconFiles()
    {
        var dialog = CreateDialog("Review potentially unused icons", 760, 520);
        var panel = new DockPanel { Margin = new Thickness(14) };
        var warning = new TextBlock
        {
            Text = "Only selected folders and their restore records were checked. Other folders or apps may still use these files. Verify each file before deletion; this cannot be undone.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        };
        DockPanel.SetDock(warning, Dock.Top);
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);

        List<ReviewCandidateItem> BuildItems() => FindReviewCandidates()
            .Select(p => new ReviewCandidateItem { Path = p, Thumbnail = LoadIcoThumbnail(p) }).ToList();

        var list = new System.Windows.Controls.ListBox { ItemsSource = BuildItems() };
        var factory = new FrameworkElementFactory(typeof(StackPanel));
        factory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var imgFactory = new FrameworkElementFactory(typeof(System.Windows.Controls.Image));
        imgFactory.SetBinding(System.Windows.Controls.Image.SourceProperty, new System.Windows.Data.Binding(nameof(ReviewCandidateItem.Thumbnail)));
        imgFactory.SetValue(FrameworkElement.WidthProperty, 28.0);
        imgFactory.SetValue(FrameworkElement.HeightProperty, 28.0);
        imgFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 2, 10, 2));
        var txtFactory = new FrameworkElementFactory(typeof(TextBlock));
        txtFactory.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(ReviewCandidateItem.Path)));
        txtFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        factory.AppendChild(imgFactory);
        factory.AppendChild(txtFactory);
        list.ItemTemplate = new DataTemplate { VisualTree = factory };

        static void DeleteCandidateFile(string path)
        {
            FileAttributes attributes = File.GetAttributes(path);
            try
            {
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                File.Delete(path);
            }
            catch
            {
                if (File.Exists(path)) File.SetAttributes(path, attributes);
                throw;
            }
        }

        AddAction(actions, "Delete selected file", () =>
        {
            if (list.SelectedItem is not ReviewCandidateItem item) throw new InvalidOperationException("Select a file first.");
            if (ThemedMessageDialog.Show($"Permanently delete this file?\n\n{item.Path}\n\nOther folders or apps may still use it.",
                    "Confirm deletion", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            if (!FindReviewCandidates().Contains(item.Path, StringComparer.OrdinalIgnoreCase))
                throw new IOException("The file is no longer a review candidate.");
            DeleteCandidateFile(item.Path);
            list.ItemsSource = BuildItems();
        });
        AddAction(actions, "Delete all listed", () =>
        {
            var candidates = FindReviewCandidates();
            if (candidates.Count == 0) throw new InvalidOperationException("No unused icon files to delete.");
            if (ThemedMessageDialog.Show($"Permanently delete all {candidates.Count} listed files?\n\nOther folders or apps may still use them.",
                    "Confirm bulk deletion", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            foreach (string path in candidates)
                DeleteCandidateFile(path);
            list.ItemsSource = BuildItems();
        });
        panel.Children.Add(warning);
        panel.Children.Add(actions);
        panel.Children.Add(list);
        SetDialogBody(dialog, panel);
        dialog.ShowDialog();
    }

    private void ManageCustomizedFolders()
    {
        var dialog = CreateDialog("Customized folders", 620, 440);
        var panel = new DockPanel { Margin = new Thickness(14) };
        var info = new TextBlock
        {
            Text = "Folders customized in this app. Select one to load it into the main window, or restore all tracked folders.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        };
        DockPanel.SetDock(info, Dock.Top);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);

        string[] BuildList() => _settings.CustomizedFolders.Where(Directory.Exists).ToArray();
        var list = new System.Windows.Controls.ListBox { ItemsSource = BuildList() };
        AddAction(actions, "Select in main window", () =>
        {
            if (list.SelectedItem is not string folder) throw new InvalidOperationException("Select a folder first.");
            AddFolder(folder);
            dialog.Close();
        });
        AddAction(actions, "Restore all tracked", () =>
        {
            var tracked = BuildList();
            if (tracked.Length == 0) throw new InvalidOperationException("No tracked customized folders found.");
            if (ThemedMessageDialog.Show($"Restore original icons for {tracked.Length} tracked folder(s)?",
                    "Restore all tracked", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            int restored = 0;
            foreach (string folder in tracked)
            {
                try
                {
                    if (_shellManager.RemoveFolderIcon(folder))
                    {
                        _settings.RemoveCustomizedFolder(folder);
                        restored++;
                    }
                }
                catch { }
            }
            SaveSettings();
            UpdateFolderSummary();
            list.ItemsSource = BuildList();
            ThemedMessageDialog.Show($"Restored {restored} folder(s).", "Emoji Folder Icon", MessageBoxButton.OK, MessageBoxImage.Information);
        });
        panel.Children.Add(info);
        panel.Children.Add(actions);
        panel.Children.Add(list);
        SetDialogBody(dialog, panel);
        dialog.ShowDialog();
    }

    private void SetExplorerIntegration(bool enable)
    {
        const string keyPath = @"Software\Classes\Directory\shell\EmojiFolderIcon";
        const string restoreKeyPath = @"Software\Classes\Directory\shell\EmojiFolderIconRestore";
        string? exe = Environment.ProcessPath;
        if (exe == null || !string.Equals(Path.GetFileName(exe), "EmojiFolderIcon.UI.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Explorer integration requires the app executable, not dotnet.exe.");
        using var existing = Registry.CurrentUser.OpenSubKey(keyPath);
        if (enable)
        {
            if (existing != null)
                throw new InvalidOperationException("The menu entry already exists. Disable it first to change the executable path.");
            using var key = Registry.CurrentUser.CreateSubKey(keyPath);
            key.SetValue("MUIVerb", "Emoji Folder Icon");
            key.SetValue("Icon", exe);
            key.SetValue("SubCommands", "");

            static void AddSubCommand(RegistryKey root, string subName, string title, string iconExe, string cmd)
            {
                using var sub = root.CreateSubKey($@"shell\{subName}");
                sub.SetValue("", title);
                sub.SetValue("Icon", iconExe);
                using var cmdKey = sub.CreateSubKey("command");
                cmdKey.SetValue("", cmd);
            }

            AddSubCommand(key, "01Customize", "Customize...", exe, $"\"{exe}\" --folder \"%1\"");
            AddSubCommand(key, "02AutoAssign", "Auto-assign emoji", exe, $"\"{exe}\" --apply --folder \"%1\" --auto");
            AddSubCommand(key, "03Restore", "Restore original icon", exe, $"\"{exe}\" --restore --folder \"%1\"");
        }
        else
        {
            if (existing == null) { ThemedMessageDialog.Show("The Explorer menu is not enabled."); return; }
            bool isSubmenu = existing.GetValue("SubCommands") != null &&
                             string.Equals(existing.GetValue("MUIVerb") as string, "Emoji Folder Icon", StringComparison.Ordinal);
            if (!isSubmenu)
            {
                using var subkey = existing.OpenSubKey("command");
                if (subkey?.GetValue("") is not string registered ||
                    !registered.EndsWith("\" --folder \"%1\"", StringComparison.OrdinalIgnoreCase) ||
                    !registered.StartsWith("\"", StringComparison.Ordinal) ||
                    registered.Length <= 1 + "\" --folder \"%1\"".Length ||
                    !string.Equals(Path.GetFileName(registered.Substring(1, registered.Length - 1 - "\" --folder \"%1\"".Length)), "EmojiFolderIcon.UI.exe", StringComparison.OrdinalIgnoreCase) ||
                    existing.GetSubKeyNames().Except(new[] { "command" }, StringComparer.OrdinalIgnoreCase).Any() ||
                    existing.GetValueNames().Except(new[] { "", "Icon" }, StringComparer.OrdinalIgnoreCase).Any() ||
                    !string.Equals(existing.GetValue("") as string, "Customize with Emoji Folder Icon", StringComparison.Ordinal) ||
                    !string.Equals(existing.GetValue("Icon") as string,
                        registered.Substring(1, registered.Length - 1 - "\" --folder \"%1\"".Length), StringComparison.OrdinalIgnoreCase) ||
                    subkey.GetSubKeyNames().Length != 0 || subkey.GetValueNames().Except(new[] { "" }).Any())
                    throw new InvalidOperationException("The existing menu entry was modified and will not be removed.");
            }
            Registry.CurrentUser.DeleteSubKeyTree(keyPath);
            Registry.CurrentUser.DeleteSubKeyTree(restoreKeyPath, false);
        }
        ThemedMessageDialog.Show(enable ? "Explorer menu enabled for this Windows user." : "Explorer menu disabled.", "Emoji Folder Icon");
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid id,
        uint flags, IntPtr token, out IntPtr path);

    private static string GetDownloadsFolder()
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out ptr) == 0 &&
                System.Runtime.InteropServices.Marshal.PtrToStringUni(ptr) is { Length: > 0 } path)
                return path;
        }
        catch { }
        finally { if (ptr != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(ptr); }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}
