using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GrouvyaDesktop.Services;
using Microsoft.VisualBasic.FileIO;
using Clipboard = System.Windows.Clipboard;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MessageBox = System.Windows.MessageBox;

namespace GrouvyaDesktop.Views
{
    public partial class FileManagerWindow : Window
    {
        public const string ThisPcPath = "::THIS_PC::";
        public const string RecycleBinPath = "::RECYCLE_BIN::";
        public const string ZipPrefix = "::ZIP::";
        public const string TagPrefix = "::TAG::";
        public const string SmartPrefix = "::SMART::";

        private static readonly Dictionary<string, Color> TagColors = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Important"] = Color.FromRgb(198, 40, 40),
            ["Work"] = Color.FromRgb(29, 78, 216),
            ["Media"] = Color.FromRgb(126, 34, 206),
            ["Archive"] = Color.FromRgb(15, 118, 82)
        };

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int StrCmpLogicalW(string psz1, string psz2);

        private sealed class NaturalNameComparer : IComparer<string>
        {
            public static readonly NaturalNameComparer Instance = new();
            public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? "", y ?? "");
        }

        private sealed class FmTab
        {
            public string CurrentPath { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            public Stack<string> BackStack { get; } = new();
            public Stack<string> ForwardStack { get; } = new();
            public string Title => CurrentPath switch
            {
                ThisPcPath => "This PC",
                RecycleBinPath => "Recycle Bin",
                _ when CurrentPath.StartsWith(ZipPrefix, StringComparison.Ordinal) =>
                    Path.GetFileName(CurrentPath.Substring(ZipPrefix.Length).Split('|')[0]),
                _ when CurrentPath.StartsWith(TagPrefix, StringComparison.Ordinal) =>
                    CurrentPath.Substring(TagPrefix.Length),
                _ when CurrentPath.StartsWith(SmartPrefix, StringComparison.Ordinal) =>
                    CurrentPath.Substring(SmartPrefix.Length),
                _ => Path.GetFileName(CurrentPath.TrimEnd('\\')) is { Length: > 0 } n ? n : CurrentPath
            };
        }

        public sealed class FileItemEntry : INotifyPropertyChanged
        {
            private string _name = "";
            private string _sizeText = "";
            private long _sizeBytes;
            private ImageSource? _thumbnail;
            private bool _isRenaming;
            private bool _isItemSelected;
            private string _renameDraft = "";
            private double _iconSize = 48;
            private string _tagName = "";
            private Brush? _tagBrush;
            private string _gitStatusText = "";
            private Brush? _gitStatusBrush;
            private string _folderEmoji = "";

            public string Name { get => _name; set { _name = value; OnPropertyChanged(); } }
            public string FullPath { get; set; } = "";
            public string OriginalPath { get; set; } = ""; // Used in Recycle Bin or Zip inner path
            public bool IsDirectory { get; set; }
            public bool IsDrive { get; set; }
            public bool IsRecycleItem { get; set; }
            public bool IsZipEntry { get; set; }
            public string TagName { get => _tagName; set { _tagName = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasTag)); } }
            public Brush? TagBrush { get => _tagBrush; set { _tagBrush = value; OnPropertyChanged(); } }
            public bool HasTag => !string.IsNullOrEmpty(_tagName);
            public string GitStatusText { get => _gitStatusText; set { _gitStatusText = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasGitStatus)); } }
            public Brush? GitStatusBrush { get => _gitStatusBrush; set { _gitStatusBrush = value; OnPropertyChanged(); } }
            public bool HasGitStatus => !string.IsNullOrEmpty(_gitStatusText);
            public string FolderEmoji { get => _folderEmoji; set { _folderEmoji = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasFolderEmoji)); } }
            public bool HasFolderEmoji => !string.IsNullOrEmpty(_folderEmoji);
            public long SizeBytes { get => _sizeBytes; set { _sizeBytes = value; OnPropertyChanged(); } }
            public DateTime DateModified { get; set; }
            public string TypeText { get; set; } = "";
            public string SizeText { get => _sizeText; set { _sizeText = value; OnPropertyChanged(); } }
            public string DateModifiedText { get; set; } = "";
            public ImageSource? Icon { get; set; }

            public ImageSource? Thumbnail { get => _thumbnail; set { _thumbnail = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayImage)); } }
            public ImageSource? DisplayImage => Thumbnail ?? Icon;

            public bool IsRenaming { get => _isRenaming; set { _isRenaming = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsNotRenaming)); } }
            public bool IsItemSelected { get => _isItemSelected; set { _isItemSelected = value; OnPropertyChanged(); } }
            public bool IsNotRenaming => !_isRenaming;
            public string RenameDraft { get => _renameDraft; set { _renameDraft = value; OnPropertyChanged(); } }

            public double IconSize { get => _iconSize; set { _iconSize = value; OnPropertyChanged(); OnPropertyChanged(nameof(TileWidth)); } }
            public double TileWidth => Math.Max(78, IconSize + 44);

            public event PropertyChangedEventHandler? PropertyChanged;
            private void OnPropertyChanged([CallerMemberName] string? prop = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
        }

        private enum ConflictChoice { Replace, Skip, KeepBoth }

        private static readonly Dictionary<string, ImageSource?> _extIconCache = new(StringComparer.OrdinalIgnoreCase);
        private static readonly TreeViewItem _dummyTreeNode = new() { Header = "Loading..." };

        private static ImageSource? LoadFmIcon(string fileName)
        {
            try
            {
                return ColorfulIconHelper.GetPackIcon($"pack://application:,,,/Assets/FileManager/{fileName}");
            }
            catch
            {
                return null;
            }
        }

        private readonly List<FmTab> _tabs = new();
        private int _activeTabIndex = -1;
        private List<FileItemEntry> _allEntries = new();
        private bool _isGridView;
        private bool _showHidden;
        private bool _showPreview;
        private bool _showSplitPane;
        private bool _isSoftMaximized;

        private void SetSoftMaximized(bool maximized)
        {
            _isSoftMaximized = maximized;
            ResizeCorners.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
            if (chrome == null) return;
            var updated = (System.Windows.Shell.WindowChrome)chrome.Clone();
            updated.ResizeBorderThickness = new Thickness(maximized ? 0 : 8);
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, updated);
        }
        private Rect _restoreBounds;
        private bool _deepSearch;
        private bool _contentSearch;
        private double _gridIconSize = 48;
        private string _secondaryPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        private CancellationTokenSource? _searchCts;
        private CancellationTokenSource? _thumbCts;
        private CancellationTokenSource? _opCts;
        private readonly object _undoLock = new();
        private readonly Stack<(string Kind, string Src, string Dest)> _undoStack = new();
        private string _sortMode = "NameAsc";
        private bool _syncingSelection;
        private bool _dragStartedOnItem;
        private Point _dragStartPoint;
        private FileSystemWatcher? _watcher;
        private readonly DispatcherTimer _watcherDebounce;
        private readonly bool _isStandalone;
        private bool _isClampingBounds;
        private Action? _themeChangedHandler;
        private System.Windows.Interop.HwndSource? _hwndSource;
        private System.Windows.Interop.HwndSourceHook? _hwndHook;
        private QuickLookWindow? _standaloneQuickLook;
        private BatchRenameWindow? _standaloneBatchRename;
        private FileItemEntry? _renamingEntry;
        private string _typeAheadBuffer = "";
        private DateTime _typeAheadLastUtc = DateTime.MinValue;

        public FileManagerWindow(string? initialPath = null, bool standalone = false)
        {
            _isStandalone = standalone;
            InitializeComponent();
            ContentAwareWindowHelper.Attach(this, preferredWidth: 1220, preferredHeight: 740);

            _watcherDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            _watcherDebounce.Tick += (_, _) =>
            {
                _watcherDebounce.Stop();
                RefreshCurrentFolder(keepSelection: true);
            };

            Closing += (_, e) =>
            {
                try { PreviewMedia.Stop(); PreviewMedia.Source = null; } catch { }
                SaveSessionState();
                if (!_isStandalone && !App.IsShuttingDown)
                {
                    e.Cancel = true;
                    Hide();
                }
            };
            Closed += (_, _) =>
            {
                StopWatcher();
                try { _watcherDebounce.Stop(); } catch { }
                foreach (var cts in new[]
                {
                    System.Threading.Interlocked.Exchange(ref _searchCts, null),
                    System.Threading.Interlocked.Exchange(ref _thumbCts, null),
                    System.Threading.Interlocked.Exchange(ref _opCts, null)
                })
                {
                    if (cts == null) continue;
                    try { cts.Cancel(); } catch { }
                    try { cts.Dispose(); } catch { }
                }
                if (_hwndSource != null && _hwndHook != null)
                {
                    try { _hwndSource.RemoveHook(_hwndHook); } catch { }
                    _hwndSource = null;
                    _hwndHook = null;
                }
                if (_standaloneQuickLook != null)
                {
                    try { _standaloneQuickLook.Close(); } catch { }
                    _standaloneQuickLook = null;
                }
                if (_standaloneBatchRename != null)
                {
                    try { _standaloneBatchRename.Close(); } catch { }
                    _standaloneBatchRename = null;
                }
                if (_themeChangedHandler != null)
                {
                    ThemeEngine.ThemeChanged -= _themeChangedHandler;
                    _themeChangedHandler = null;
                }
            };

            SourceInitialized += (_, _) =>
            {
                if (!_isStandalone) Win32ShellService.PinToAllWorkspaces(this);
                ThemeEngine.ApplyGlassBackdrop(this, rounded: true);
                if (System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle) is { } src)
                {
                    _hwndSource = src;
                    _hwndHook = (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                    {
                        if (msg == 0x0232 /* WM_EXITSIZEMOVE */ && WindowState == WindowState.Normal && !_isSoftMaximized)
                            Dispatcher.BeginInvoke(ClampWindowToSafeBounds);
                        return IntPtr.Zero;
                    };
                    src.AddHook(_hwndHook);
                }
            };
            StateChanged += (_, _) => ApplySafeBoundsForState();
            LocationChanged += (_, _) =>
            {
                if (IsLoaded && WindowState == WindowState.Normal && Mouse.LeftButton != MouseButtonState.Pressed)
                    ClampWindowToSafeBounds();
            };
            SizeChanged += (_, _) =>
            {
                if (IsLoaded && WindowState == WindowState.Normal && Mouse.LeftButton != MouseButtonState.Pressed)
                    ClampWindowToSafeBounds();
                SidebarCol.Width = new GridLength(ActualWidth < 980 ? 72 : 225);
            };
            Loaded += (_, _) => ClampWindowToSafeBounds();

            _themeChangedHandler = ThemeEngine.QueueRefresh(this, ApplyTheme);
            ThemeEngine.ThemeChanged += _themeChangedHandler;
            KeyDown += FileManagerWindow_KeyDown;

            var cfg = ConfigService.Current;
            _gridIconSize = Math.Clamp(cfg.FileManagerGridIconSize, 32, 96);
            SliderIconSize.Value = _gridIconSize;
            _sortMode = string.IsNullOrWhiteSpace(cfg.FileManagerSortMode) ? "NameAsc" : cfg.FileManagerSortMode;

            ApplyTheme();

            BuildFolderTree();


            if (string.IsNullOrWhiteSpace(initialPath) && cfg.FileManagerSessionTabs.Count > 0)
            {
                foreach (var t in cfg.FileManagerSessionTabs)
                    AddNewTab(ResolveInitialPath(t), selectAfter: false);
                _activeTabIndex = 0;
                LoadDirectory(CurrentTab.CurrentPath);
                RenderTabs();
            }
            else
            {
                AddNewTab(ResolveInitialPath(initialPath), selectAfter: true);
            }

            if (string.Equals(cfg.FileManagerViewMode, "Grid", StringComparison.OrdinalIgnoreCase))
                BtnViewMode_Click(this, new RoutedEventArgs());

            SetSortMode(_sortMode);
        }

        private void SaveSessionState()
        {
            try
            {
                var cfg = ConfigService.Current;
                cfg.FileManagerSessionTabs = _tabs.Select(t => t.CurrentPath).Take(10).ToList();
                cfg.FileManagerViewMode = _isGridView ? "Grid" : "Details";
                cfg.FileManagerSortMode = _sortMode;
                cfg.FileManagerGridIconSize = (int)Math.Round(_gridIconSize);
                ConfigService.SaveFileManagerState();
            }
            catch { }
        }

        private static string ResolveInitialPath(string? initialPath)
        {
            if (string.IsNullOrWhiteSpace(initialPath))
                return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            initialPath = initialPath.Trim().Trim('"');
            if (initialPath.Length == 2 && initialPath[1] == ':')
                initialPath += "\\";
            if (initialPath.EndsWith("\\.", StringComparison.Ordinal) && initialPath.Length >= 4)
                initialPath = initialPath.Substring(0, initialPath.Length - 1);
            if (string.Equals(initialPath, ThisPcPath, StringComparison.Ordinal))
                return ThisPcPath;
            if (string.Equals(initialPath, RecycleBinPath, StringComparison.Ordinal))
                return RecycleBinPath;
            if (initialPath.StartsWith(ZipPrefix, StringComparison.Ordinal) ||
                initialPath.StartsWith(TagPrefix, StringComparison.Ordinal) ||
                initialPath.StartsWith(SmartPrefix, StringComparison.Ordinal))
                return initialPath;
            if (File.Exists(initialPath))
                return Path.GetDirectoryName(initialPath) ?? ThisPcPath;
            if (Directory.Exists(initialPath))
                return initialPath;
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        public void OpenPath(string? path, bool newTab = false, string? selectItemPath = null)
        {
            string target = ResolveInitialPath(path);
            if (File.Exists(path)) selectItemPath ??= path;

            if (newTab || _tabs.Count == 0)
                AddNewTab(target, selectAfter: true);
            else
                NavigateTo(target, recordHistory: true);

            if (!string.IsNullOrWhiteSpace(selectItemPath))
                SelectItemByPath(selectItemPath);

            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        public void ApplyTheme()
        {
            bool classic = ThemeEngine.IsClassicRetroMode;

            // Populate window-scoped DynamicResource keys so every XAML control,
            // ContextMenu, MenuItem, ListView, and button tracks ThemeEngine live
            // whenever the user changes themes, transparency, accent, or Classic mode.
            Resources["BlendedBgBrush"] = ThemeEngine.BlendedBgBrush;
            Resources["SurfaceBrush"] = ThemeEngine.SurfaceBrush;
            Resources["TextBrush"] = ThemeEngine.TextBrush;
            Resources["TextSecondaryBrush"] = ThemeEngine.TextSecondaryBrush;
            Resources["BorderBrush"] = ThemeEngine.BorderBrush;
            Resources["AccentBrush"] = ThemeEngine.AccentBrush;
            Resources["ContrastOnAccentBrush"] = ThemeEngine.ContrastOnAccentBrush;

            OuterShell.Background = ThemeEngine.BlendedBgBrush;
            OuterShell.BorderBrush = ThemeEngine.BorderBrush;
            OuterShell.CornerRadius = new CornerRadius(classic ? 6 : 14);
            TitleBar.Background = ThemeEngine.SurfaceBrush;
            TitleBar.BorderBrush = ThemeEngine.BorderBrush;
            TitleBar.CornerRadius = new CornerRadius(classic ? 6 : 14, classic ? 6 : 14, 0, 0);
            OuterShell.BorderThickness = new Thickness(classic ? 2 : 1.2);
            OuterShell.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 22,
                    ShadowDepth = 5,
                    Opacity = 0.45
                };
            SelectionBar.Background = ThemeEngine.SurfaceBrush;
            SelectionBar.BorderBrush = ThemeEngine.AccentBrush;
            SelectionBar.Effect = classic
                ? ThemeEngine.CreateClassicShadowEffect()
                : new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 16,
                    ShadowDepth = 4,
                    Opacity = 0.4
                };

            ThemeEngine.ApplyGlassBackdrop(this, rounded: !classic);
            RenderTabs();
            BuildSidebar();
            UpdateExplorerBadge();
        }

        private void UpdateExplorerBadge()
        {
            bool enabled = ConfigService.Current.ReplaceWindowsExplorer;
            TxtExplorerBadge.Text = enabled ? "Default Explorer: On ✓" : "Default Explorer: Off";
            ExplorerBadge.Background = enabled ? ThemeEngine.AccentBrush : ThemeEngine.BlendedBgBrush;
            TxtExplorerBadge.Foreground = enabled ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextSecondaryBrush;
        }

        private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
        {
            while (current != null)
            {
                if (current is T match) return match;
                current = current is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return null;
        }

        private static ImageSource? GetFastIcon(string fullPath, bool isDirectory)
        {
            if (isDirectory)
                return IconHelper.GetDesktopIniFolderIcon(fullPath)
                       ?? IconHelper.GetIconForPath(fullPath, isDirectory: true)
                       ?? LoadFmIcon("fm-folder.png");

            string ext = Path.GetExtension(fullPath).ToLowerInvariant();
            if (ext is ".exe" or ".lnk" or ".ico" or ".url")
                return IconHelper.GetIconForPath(fullPath, isDirectory: false);

            string? asset = ext switch
            {
                ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "fm-zip.png",
                ".sde" => "fm-lock.png",
                ".mp3" or ".wav" or ".flac" or ".aac" or ".ogg" or ".m4a" => "fm-music.png",
                ".mp4" or ".mkv" or ".avi" or ".mov" or ".webm" => "fm-videos.png",
                ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg" => "fm-pictures.png",
                ".txt" or ".md" or ".pdf" or ".doc" or ".docx" or ".rtf" or ".json" or ".xml" or ".cs" or ".py" or ".js" or ".ts" or ".ps1" or ".bat" or ".log" => "fm-documents.png",
                _ => "fm-file.png"
            };
            return LoadFmIcon(asset) ?? IconHelper.GetIconForPath(fullPath, isDirectory: false);
        }

        #region Tabs & Navigation

        private FmTab CurrentTab => _tabs[Math.Clamp(_activeTabIndex, 0, _tabs.Count - 1)];

        private void AddNewTab(string path, bool selectAfter = true)
        {
            var tab = new FmTab { CurrentPath = path };
            _tabs.Add(tab);
            if (selectAfter)
            {
                _activeTabIndex = _tabs.Count - 1;
                LoadDirectory(tab.CurrentPath);
            }
            RenderTabs();
            TabStripScroll.ScrollToRightEnd();
        }

        private void SwitchTab(int index)
        {
            if (index < 0 || index >= _tabs.Count) return;
            _activeTabIndex = index;
            LoadDirectory(CurrentTab.CurrentPath);
            RenderTabs();
        }

        private void CloseTab(int index)
        {
            if (_tabs.Count <= 1)
            {
                Close();
                return;
            }
            _tabs.RemoveAt(index);
            if (_activeTabIndex >= _tabs.Count) _activeTabIndex = _tabs.Count - 1;
            LoadDirectory(CurrentTab.CurrentPath);
            RenderTabs();
        }

        private void RenderTabs()
        {
            TabStripPanel.Children.Clear();
            for (int i = 0; i < _tabs.Count; i++)
            {
                int idx = i;
                var tab = _tabs[i];
                bool active = i == _activeTabIndex;

                var bd = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(10, 3, 6, 3),
                    Margin = new Thickness(0, 0, 5, 0),
                    Background = active ? ThemeEngine.AccentBrush : ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(active ? 0 : 1),
                    Cursor = Cursors.Hand
                };
                var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                string tabIconFile = tab.CurrentPath switch
                {
                    ThisPcPath => "fm-pc.png",
                    RecycleBinPath => "fm-trash.png",
                    _ when tab.CurrentPath.StartsWith(ZipPrefix, StringComparison.Ordinal) => "fm-zip.png",
                    _ when tab.CurrentPath.StartsWith(TagPrefix, StringComparison.Ordinal) => "fm-tag.png",
                    _ when tab.CurrentPath.StartsWith(SmartPrefix, StringComparison.Ordinal) => "fm-search.png",
                    _ => "fm-folder.png"
                };
                var tabImg = EmptyStateCard.MakeIcon(tabIconFile, 12);
                tabImg.Margin = new Thickness(0, 0, 5, 0);
                sp.Children.Add(tabImg);
                sp.Children.Add(new TextBlock
                {
                    Text = tab.Title,
                    FontSize = 14.375,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = active ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush,
                    MaxWidth = 145,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var closeBtn = new Button
                {
                    Content = EmptyStateCard.MakeIcon("fm-close.png", 9),
                    Padding = new Thickness(4, 2, 4, 2),
                    Margin = new Thickness(6, 0, 0, 0),
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Foreground = active ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextSecondaryBrush,
                    Cursor = Cursors.Hand
                };
                closeBtn.Click += (_, e) => { e.Handled = true; CloseTab(idx); };
                sp.Children.Add(closeBtn);
                bd.Child = sp;
                bd.MouseLeftButtonUp += (_, _) => SwitchTab(idx);
                bd.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; CloseTab(idx); } };
                TabStripPanel.Children.Add(bd);
            }
        }

        private void NavigateTo(string path, bool recordHistory = true)
        {
            if (_tabs.Count == 0) return;
            var tab = CurrentTab;
            if (string.Equals(tab.CurrentPath, path, StringComparison.OrdinalIgnoreCase))
            {
                RefreshCurrentFolder(keepSelection: false);
                return;
            }
            if (recordHistory)
            {
                tab.BackStack.Push(tab.CurrentPath);
                tab.ForwardStack.Clear();
            }
            tab.CurrentPath = path;
            LoadDirectory(path);
            RenderTabs();
        }

        private void LoadDirectory(string path)
        {
            StopWatcher();
            _thumbCts?.Cancel();
            _searchCts?.Cancel();
            TxtSearch.Text = string.Empty;
            TxtSearchHint.Visibility = Visibility.Visible;
            BtnClearSearch.Visibility = Visibility.Collapsed;

            _allEntries = new List<FileItemEntry>();

            if (path != RecycleBinPath)
            {
                StandardOpsPanel.Visibility = Visibility.Visible;
                RecycleOpsPanel.Visibility = Visibility.Collapsed;
            }
            if (path == ThisPcPath)
            {
                TxtTitle.Text = "Smart DE Files — This PC";
                foreach (var drv in DriveInfo.GetDrives())
                {
                    try
                    {
                        DriveType driveType = drv.DriveType;
                        bool isNetworkDrive = driveType == DriveType.Network;
                        bool isReady = !isNetworkDrive && drv.IsReady;
                        string label = isNetworkDrive
                            ? $"Network ({drv.Name.TrimEnd('\\')})"
                            : isReady && !string.IsNullOrWhiteSpace(drv.VolumeLabel)
                            ? $"{drv.VolumeLabel} ({drv.Name.TrimEnd('\\')})"
                            : $"Local Disk ({drv.Name.TrimEnd('\\')})";
                        string sizeText = isNetworkDrive
                            ? "Network share"
                            : isReady
                            ? $"{FormatSize(drv.AvailableFreeSpace)} free / {FormatSize(drv.TotalSize)}"
                            : "Not ready";
                        _allEntries.Add(new FileItemEntry
                        {
                            Name = label,
                            FullPath = drv.Name,
                            IsDirectory = true,
                            IsDrive = true,
                            SizeBytes = isReady ? drv.TotalSize : 0,
                            TypeText = driveType.ToString(),
                            SizeText = sizeText,
                            IconSize = _gridIconSize,
                            Icon = LoadFmIcon("fm-drive.png") ?? IconHelper.GetIconForPath(drv.Name, isDirectory: true)
                        });
                    }
                    catch { }
                }
                TxtStatusRight.Text = "This PC";
            }
            else if (path == RecycleBinPath)
            {
                TxtTitle.Text = "Smart DE Files — Recycle Bin";
                StandardOpsPanel.Visibility = Visibility.Collapsed;
                RecycleOpsPanel.Visibility = Visibility.Visible;
                LoadRecycleBinEntries();
                TxtStatusRight.Text = "Recycle Bin";
            }
            else if (path.StartsWith(ZipPrefix, StringComparison.Ordinal))
            {
                TxtTitle.Text = $"Smart DE Files — {CurrentTab.Title}";
                LoadZipEntries(path);
                TxtStatusRight.Text = "Archive View";
            }
            else if (path.StartsWith(TagPrefix, StringComparison.Ordinal))
            {
                TxtTitle.Text = $"Smart DE Files — {CurrentTab.Title}";
                LoadTaggedEntries(path.Substring(TagPrefix.Length));
                TxtStatusRight.Text = "Tagged Files";
            }
            else if (path.StartsWith(SmartPrefix, StringComparison.Ordinal))
            {
                TxtTitle.Text = $"Smart DE Files — {CurrentTab.Title}";
                _ = LoadSmartFilterEntriesAsync(path.Substring(SmartPrefix.Length));
                TxtStatusRight.Text = "Smart Filter";
            }
            else
            {
                if (!Directory.Exists(path))
                {
                    if (path.StartsWith(@"\\", StringComparison.Ordinal))
                        NotificationService.AddToast("Network Share", "Unreachable", $"{path} is currently offline or unreachable.");
                    string? fallback = Directory.GetParent(path.TrimEnd('\\'))?.FullName;
                    while (!string.IsNullOrEmpty(fallback) && !Directory.Exists(fallback))
                        fallback = Directory.GetParent(fallback.TrimEnd('\\'))?.FullName;
                    path = string.IsNullOrEmpty(fallback) ? ThisPcPath : fallback;
                    CurrentTab.CurrentPath = path;
                    if (path != RecycleBinPath)
            {
                StandardOpsPanel.Visibility = Visibility.Visible;
                RecycleOpsPanel.Visibility = Visibility.Collapsed;
            }
            if (path == ThisPcPath) { LoadDirectory(ThisPcPath); return; }
                }

                TxtTitle.Text = $"Smart DE Files — {CurrentTab.Title}";
                try
                {
                    var opts = new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        ReturnSpecialDirectories = false,
                        AttributesToSkip = _showHidden ? FileAttributes.None : (FileAttributes.Hidden | FileAttributes.System)
                    };
                    var di = new DirectoryInfo(path);
                    foreach (var dir in di.EnumerateDirectories("*", opts))
                    {
                        try
                        {
                            _allEntries.Add(new FileItemEntry
                            {
                                Name = dir.Name,
                                FullPath = dir.FullName,
                                IsDirectory = true,
                                DateModified = dir.LastWriteTime,
                                DateModifiedText = dir.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                                TypeText = "File folder",
                                SizeText = "",
                                IconSize = _gridIconSize,
                                Icon = GetFastIcon(dir.FullName, isDirectory: true)
                            });
                        }
                        catch { }
                    }
                    foreach (var file in di.EnumerateFiles("*", opts))
                    {
                        try
                        {
                            string ext = file.Extension.TrimStart('.').ToUpperInvariant();
                            _allEntries.Add(new FileItemEntry
                            {
                                Name = file.Name,
                                FullPath = file.FullName,
                                IsDirectory = false,
                                SizeBytes = file.Length,
                                DateModified = file.LastWriteTime,
                                DateModifiedText = file.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                                TypeText = string.IsNullOrEmpty(ext) ? "File" : $"{ext} File",
                                SizeText = FormatSize(file.Length),
                                IconSize = _gridIconSize,
                                Icon = GetFastIcon(file.FullName, isDirectory: false)
                            });
                        }
                        catch { }
                    }
                    StartWatcher(path);
                    UpdateDriveFreeStatus(path);
                }
                catch (Exception ex)
                {
                    TxtStatusLeft.Text = $"Cannot open folder: {ex.Message}";
                }
            }

            foreach (var entry in _allEntries) ApplyTagDisplay(entry);

            ApplySortAndFilter();
            RenderBreadcrumbs(path);
            UpdateNavButtons();
            UpdateBookmarkStar();
            UpdateToolbarStates();
            ClearPreview();

            if (_isGridView) _ = LoadGridThumbnailsAsync();
            _ = DetectGitRepoAsync(path);
        }

        private void BtnRecycleRestore_Click(object sender, RoutedEventArgs e)
        {
            foreach (var item in GetSelectedEntries().Where(s => s.IsRecycleItem).ToList())
                RestoreRecycleItem(item);
        }

        private void BtnRecycleEmpty_Click(object sender, RoutedEventArgs e) => EmptyRecycleBin();

        private void LoadRecycleBinEntries()
        {
            string? sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
            if (string.IsNullOrEmpty(sid)) return;

            foreach (var drv in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                string binDir = Path.Combine(drv.Name, "$Recycle.Bin", sid);
                if (!Directory.Exists(binDir)) continue;
                try
                {
                    foreach (var infoPath in Directory.EnumerateFiles(binDir, "$I*"))
                    {
                        try
                        {
                            byte[] raw = File.ReadAllBytes(infoPath);
                            if (raw.Length < 28) continue;
                            long ver = BitConverter.ToInt64(raw, 0);
                            long size = BitConverter.ToInt64(raw, 8);
                            long ft = BitConverter.ToInt64(raw, 16);
                            DateTime deletedAt = DateTime.FromFileTime(ft);
                            string origPath;
                            if (ver == 2 && raw.Length >= 28)
                            {
                                int chars = Math.Max(0, BitConverter.ToInt32(raw, 24));
                                origPath = Encoding.Unicode.GetString(raw, 28, Math.Max(0, Math.Min(chars * 2, raw.Length - 28))).TrimEnd('\0');
                            }
                            else
                            {
                                origPath = Encoding.Unicode.GetString(raw, 24, raw.Length - 24).TrimEnd('\0');
                            }
                            string dataPath = Path.Combine(binDir, "$R" + Path.GetFileName(infoPath).Substring(2));
                            if (!File.Exists(dataPath) && !Directory.Exists(dataPath)) continue;
                            bool isDir = Directory.Exists(dataPath);
                            _allEntries.Add(new FileItemEntry
                            {
                                Name = Path.GetFileName(origPath),
                                FullPath = dataPath,
                                OriginalPath = origPath,
                                IsDirectory = isDir,
                                IsRecycleItem = true,
                                SizeBytes = size,
                                DateModified = deletedAt,
                                DateModifiedText = deletedAt.ToString("yyyy-MM-dd HH:mm"),
                                TypeText = isDir ? "Deleted Folder" : "Deleted File",
                                SizeText = FormatSize(size),
                                IconSize = _gridIconSize,
                                Icon = GetFastIcon(dataPath, isDir)
                            });
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        private async Task LoadGridThumbnailsAsync()
        {
            _thumbCts?.Cancel();
            _thumbCts = new CancellationTokenSource();
            var ct = _thumbCts.Token;

            var imageItems = _allEntries
                .Where(e => !e.IsDirectory && !e.IsDrive && !e.IsRecycleItem && e.Thumbnail == null &&
                            Path.GetExtension(e.FullPath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp")
                .Take(160)
                .ToList();

            foreach (var item in imageItems)
            {
                if (ct.IsCancellationRequested) return;
                var bmp = await Task.Run(() =>
                {
                    try
                    {
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.UriSource = new Uri(item.FullPath);
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.DecodePixelWidth = 110;
                        bi.EndInit();
                        bi.Freeze();
                        return (ImageSource)bi;
                    }
                    catch { return null; }
                }, ct);
                if (ct.IsCancellationRequested) return;
                if (bmp != null) item.Thumbnail = bmp;
            }
        }

        public void RefreshCurrentFolder(bool keepSelection = true)
        {
            if (_tabs.Count == 0) return;
            var selected = keepSelection ? GetSelectedEntries().Select(x => x.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
            LoadDirectory(CurrentTab.CurrentPath);
            if (selected != null && selected.Count > 0)
            {
                _syncingSelection = true;
                foreach (var item in _allEntries.Where(e => selected.Contains(e.FullPath)))
                {
                    DetailsList.SelectedItems.Add(item);
                    GridIconsList.SelectedItems.Add(item);
                }
                _syncingSelection = false;
                UpdateSelectionStatus();
                UpdateToolbarStates();
            }
        }

        private void StartWatcher(string path)
        {
            StopWatcher();
            try
            {
                if (string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\wsl", StringComparison.OrdinalIgnoreCase))
                    return;
                if (!Directory.Exists(path)) return;
                _watcher = new FileSystemWatcher(path)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    IncludeSubdirectories = false,
                    InternalBufferSize = 32768,
                    EnableRaisingEvents = true
                };
                void ScheduleRefresh() => Dispatcher.BeginInvoke(() =>
                {
                    _watcherDebounce.Stop();
                    _watcherDebounce.Start();
                });
                FileSystemEventHandler handler = (_, _) => ScheduleRefresh();
                RenamedEventHandler rHandler = (_, _) => ScheduleRefresh();
                _watcher.Created += handler;
                _watcher.Deleted += handler;
                _watcher.Renamed += rHandler;
                _watcher.Error += (_, _) => ScheduleRefresh();
            }
            catch { }
        }

        private void StopWatcher()
        {
            if (_watcher == null) return;
            try { _watcher.EnableRaisingEvents = false; _watcher.Dispose(); } catch { }
            _watcher = null;
        }

        private async void UpdateDriveFreeStatus(string path)
        {
            try
            {
                TxtStatusRight.Text = "";
                string? text = await System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        string? root = Path.GetPathRoot(path);
                        if (!string.IsNullOrEmpty(root))
                        {
                            var drv = new DriveInfo(root);
                            if (drv.IsReady)
                                return $"{drv.Name.TrimEnd('\\')} {FormatSize(drv.AvailableFreeSpace)} free of {FormatSize(drv.TotalSize)}";
                        }
                    }
                    catch { }
                    return (string?)null;
                });
                if (_tabs.Count > 0 && string.Equals(CurrentTab.CurrentPath, path, StringComparison.OrdinalIgnoreCase))
                    TxtStatusRight.Text = text ?? "";
            }
            catch { }
        }

        private void RenderBreadcrumbs(string path)
        {
            BreadcrumbPanel.Children.Clear();
            TxtAddress.Text = path switch
            {
                ThisPcPath => "This PC",
                RecycleBinPath => "Recycle Bin",
                _ => path
            };

            if (path != RecycleBinPath)
            {
                StandardOpsPanel.Visibility = Visibility.Visible;
                RecycleOpsPanel.Visibility = Visibility.Collapsed;
            }
            if (path == ThisPcPath)
            {
                BreadcrumbPanel.Children.Add(MakeCrumb("This PC", ThisPcPath, "fm-pc.png"));
                return;
            }
            if (path == RecycleBinPath)
            {
                BreadcrumbPanel.Children.Add(MakeCrumb("Recycle Bin", RecycleBinPath, "fm-trash.png"));
                return;
            }
            if (path.StartsWith(ZipPrefix, StringComparison.Ordinal))
            {
                BreadcrumbPanel.Children.Add(MakeCrumb(CurrentTab.Title, path, "fm-zip.png"));
                return;
            }
            if (path.StartsWith(TagPrefix, StringComparison.Ordinal))
            {
                BreadcrumbPanel.Children.Add(MakeCrumb($"Tag: {path.Substring(TagPrefix.Length)}", path, "fm-star.png"));
                return;
            }
            if (path.StartsWith(SmartPrefix, StringComparison.Ordinal))
            {
                BreadcrumbPanel.Children.Add(MakeCrumb($"Filter: {path.Substring(SmartPrefix.Length)}", path, "fm-search.png"));
                return;
            }

            BreadcrumbPanel.Children.Add(MakeCrumb("", ThisPcPath, "fm-pc.png"));
            bool isUnc = path.StartsWith(@"\\", StringComparison.Ordinal);
            var parts = path.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            string accum = "";
            for (int i = 0; i < parts.Length; i++)
            {
                if (i == 0)
                    accum = isUnc ? @"\\" + parts[0] : parts[0] + "\\";
                else
                    accum = Path.Combine(accum, parts[i]);
                BreadcrumbPanel.Children.Add(new TextBlock
                {
                    Text = "›",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 0, 2, 0),
                    FontSize = 15
                });
                BreadcrumbPanel.Children.Add(MakeCrumb(parts[i], accum));
            }
            BreadcrumbScroll.ScrollToRightEnd();
        }

        private Button MakeCrumb(string label, string targetPath, string? iconFile = null)
        {
            object content = label;
            if (!string.IsNullOrEmpty(iconFile))
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(new Image
                {
                    Source = LoadFmIcon(iconFile),
                    Width = 14,
                    Height = 14,
                    Margin = string.IsNullOrEmpty(label) ? new Thickness(0) : new Thickness(0, 0, 5, 0)
                });
                if (!string.IsNullOrEmpty(label))
                    sp.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                content = sp;
            }
            var btn = new Button
            {
                Content = content,
                Style = (Style)FindResource("FmBtn"),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(6, 3, 6, 3),
                FontSize = 15
            };
            btn.Click += (_, _) => NavigateTo(targetPath);
            return btn;
        }

        private void UpdateNavButtons()
        {
            var tab = CurrentTab;
            BtnBack.IsEnabled = tab.BackStack.Count > 0;
            BtnForward.IsEnabled = tab.ForwardStack.Count > 0;
            BtnUp.IsEnabled = tab.CurrentPath != ThisPcPath;
        }

        private void UpdateBookmarkStar()
        {
            var path = CurrentTab.CurrentPath;
            if (path == ThisPcPath || path == RecycleBinPath)
            {
                IconBookmark.Source = LoadFmIcon("fm-star-outline.png");
                BtnBookmark.IsEnabled = false;
                return;
            }
            BtnBookmark.IsEnabled = true;
            var cfg = ConfigService.Current;
            string normPath = NormalizeBookmarkPath(path);
            bool pinned = cfg.FileManagerBookmarks.Any(b => string.Equals(NormalizeBookmarkPath(b), normPath, StringComparison.OrdinalIgnoreCase));
            IconBookmark.Source = LoadFmIcon(pinned ? "fm-star.png" : "fm-star-outline.png");
        }

        private void UpdateToolbarStates()
        {
            bool isVirtual = CurrentTab.CurrentPath == ThisPcPath ||
                             CurrentTab.CurrentPath == RecycleBinPath ||
                             CurrentTab.CurrentPath.StartsWith(ZipPrefix, StringComparison.Ordinal) ||
                             CurrentTab.CurrentPath.StartsWith(TagPrefix, StringComparison.Ordinal) ||
                             CurrentTab.CurrentPath.StartsWith(SmartPrefix, StringComparison.Ordinal);
            bool canWriteFolder = !isVirtual;
            var sel = GetSelectedEntries();
            bool hasSel = sel.Count > 0;
            bool hasNonDriveSel = sel.Any(s => !s.IsDrive && !s.IsRecycleItem && !s.IsZipEntry);
            bool hasFileSel = sel.Any(s => !s.IsDirectory && !s.IsDrive && !s.IsRecycleItem && !s.IsZipEntry);

            BtnNewFolder.IsEnabled = canWriteFolder;
            BtnNewFile.IsEnabled = canWriteFolder;
            BtnPaste.IsEnabled = canWriteFolder;
            BtnCut.IsEnabled = hasNonDriveSel;
            BtnCopy.IsEnabled = hasNonDriveSel;
            BtnRename.IsEnabled = sel.Count == 1 && !sel[0].IsDrive && !sel[0].IsRecycleItem;
            BtnDelete.IsEnabled = sel.Any(s => !s.IsDrive);
            BtnZip.IsEnabled = canWriteFolder && hasNonDriveSel;
            BtnEncrypt.IsEnabled = hasFileSel;
            BtnQuickLook.IsEnabled = sel.Any(s => !s.IsDrive);
            BtnProps.IsEnabled = hasSel || canWriteFolder;

            if (hasSel)
            {
                long selBytes = sel.Where(s => !s.IsDirectory).Sum(s => s.SizeBytes);
                TxtSelectionBarCount.Text = selBytes > 0
                    ? $"{sel.Count} selected ({FormatSize(selBytes)})"
                    : $"{sel.Count} selected";
                bool hasRecycle = sel.Any(s => s.IsRecycleItem);
                IconSelOpen.Source = LoadFmIcon(hasRecycle ? "fm-restore.png" : "fm-folder.png");
                TxtSelOpen.Text = hasRecycle ? "Restore" : "Open";
                BtnSelCut.IsEnabled = hasNonDriveSel;
                BtnSelCopy.IsEnabled = hasNonDriveSel;
                BtnSelDup.IsEnabled = canWriteFolder && hasNonDriveSel;
                BtnSelRename.IsEnabled = sel.Count == 1 && !sel[0].IsDrive && !sel[0].IsRecycleItem;
                BtnSelZip.IsEnabled = canWriteFolder && hasNonDriveSel;
                BtnSelQuickLook.IsEnabled = sel.Any(s => !s.IsDrive);
                BtnSelDelete.IsEnabled = sel.Any(s => !s.IsDrive);
                SelectionBar.Visibility = Visibility.Visible;
                DetailsList.Padding = new Thickness(0, 0, 0, 58);
                GridIconsList.Padding = new Thickness(0, 0, 0, 58);
            }
            else
            {
                SelectionBar.Visibility = Visibility.Collapsed;
                DetailsList.Padding = new Thickness(0);
                GridIconsList.Padding = new Thickness(0);
            }
        }

        #endregion

        #region Sidebar & Collapsible Folder Tree

        private int _sidebarGeneration;
        private void BuildSidebar()
        {
            int generation = ++_sidebarGeneration;
            ConfigService.ReloadFileManagerStateIfChanged();
            QuickAccessPanel.Children.Clear();
            AddSidebarLink("Home", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), iconFile: "fm-home.png");
            AddSidebarLink("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), iconFile: "fm-desktop.png");
            AddSidebarLink("Downloads", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), iconFile: "fm-downloads.png");
            AddSidebarLink("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), iconFile: "fm-documents.png");
            AddSidebarLink("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), iconFile: "fm-pictures.png");
            AddSidebarLink("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), iconFile: "fm-music.png");
            AddSidebarLink("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), iconFile: "fm-videos.png");
            AddSidebarLink("Recycle Bin", RecycleBinPath, iconFile: "fm-trash.png");

            BookmarksPanel.Children.Clear();
            var bookmarks = ConfigService.Current.FileManagerBookmarks;
            BookmarksHeader.Visibility = bookmarks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var bm in bookmarks)
            {
                bool isDir = Directory.Exists(bm);
                bool isFile = !isDir && File.Exists(bm);
                if (!isDir && !isFile) continue;
                string name = Path.GetFileName(bm.TrimEnd('\\'));
                if (string.IsNullOrEmpty(name)) name = bm;
                var btn = MakeSidebarButton(name, isDir ? "fm-star.png" : null);
                if (isFile)
                {
                    if (btn.Content is StackPanel sp)
                    {
                        sp.Children.Insert(0, new Image
                        {
                            Source = GetFastIcon(bm, false),
                            Width = 16,
                            Height = 16,
                            Margin = new Thickness(0, 0, 8, 0),
                            VerticalAlignment = VerticalAlignment.Center
                        });
                    }
                }
                string target = bm;
                btn.Click += (_, _) =>
                {
                    if (Directory.Exists(target)) NavigateTo(target);
                    else if (File.Exists(target)) Win32ShellService.Launch(target);
                };
                var bmMenu = new ContextMenu();
                bmMenu.Items.Add(MakeMenuItem("Unpin from Quick Access", (_, _) => TogglePinFolder(target), "fm-pin.png"));
                if (isFile)
                {
                    bmMenu.Items.Add(MakeMenuItem("Open Containing Folder", (_, _) =>
                    {
                        NavigateTo(Path.GetDirectoryName(target) ?? ThisPcPath);
                        SelectItemByPath(target);
                    }, "fm-folder.png"));
                }
                btn.ContextMenu = bmMenu;
                BookmarksPanel.Children.Add(btn);
            }
            BookmarksHeader.Visibility = BookmarksPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            DrivesPanel.Children.Clear();
            AddSidebarLink("This PC", ThisPcPath, DrivesPanel, "fm-pc.png");
            foreach (var drv in DriveInfo.GetDrives())
            {
                try
                {
                    // Mapped drives are shown in NetworkPanel below; querying IsReady,
                    // volume labels, or free space here can block on disconnected shares.
                    if (drv.DriveType == DriveType.Network) continue;
                    bool isReady = drv.IsReady;
                    string volume = isReady ? drv.VolumeLabel : "";
                    string lbl = !string.IsNullOrWhiteSpace(volume)
                        ? $"{volume} ({drv.Name.TrimEnd('\\')})"
                        : $"Disk ({drv.Name.TrimEnd('\\')})";
                    var btn = MakeSidebarButton(lbl, "fm-drive.png");
                    string dPath = drv.Name;
                    btn.Click += (_, _) => NavigateTo(dPath);
                    DrivesPanel.Children.Add(btn);

                    if (isReady && drv.TotalSize > 0)
                    {
                        double pct = (double)(drv.TotalSize - drv.AvailableFreeSpace) / drv.TotalSize;
                        var bar = new ProgressBar
                        {
                            Value = pct * 100,
                            Maximum = 100,
                            Height = 4,
                            Margin = new Thickness(10, 0, 10, 6),
                            Foreground = pct > 0.9 ? Brushes.IndianRed : ThemeEngine.AccentBrush,
                            Background = ThemeEngine.BlendedBgBrush,
                            BorderThickness = new Thickness(0)
                        };
                        DrivesPanel.Children.Add(bar);
                    }
                }
                catch { }
            }

            TagsPanel.Children.Clear();
            foreach (var kv in TagColors)
            {
                string tagName = kv.Key;
                Color col = kv.Value;
                var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = 10,
                    Height = 10,
                    Fill = new SolidColorBrush(col),
                    Margin = new Thickness(2, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                int count = ConfigService.Current.FileManagerTags.Values.Count(v => string.Equals(v, tagName, StringComparison.OrdinalIgnoreCase));
                sp.Children.Add(new TextBlock { Text = $"{tagName} ({count})", VerticalAlignment = VerticalAlignment.Center });
                var btn = new Button
                {
                    Content = sp,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Style = (Style)FindResource("FmBtn"),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(10, 4, 8, 4),
                    Margin = new Thickness(0, 1, 0, 1),
                    FontSize = 15
                };
                btn.Click += (_, _) => NavigateTo(TagPrefix + tagName);
                TagsPanel.Children.Add(btn);
            }

            SmartFiltersPanel.Children.Clear();
            foreach (var kv in ConfigService.Current.FileManagerSmartSearches)
            {
                string fName = kv.Key;
                var btn = MakeSidebarButton(fName, "fm-search.png");
                btn.Click += (_, _) => NavigateTo(SmartPrefix + fName);
                SmartFiltersPanel.Children.Add(btn);
            }

            NetworkPanel.Children.Clear();
            foreach (var drv in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Network))
                AddSidebarLink(drv.Name.TrimEnd('\\'), drv.Name, NetworkPanel, "fm-network.png");
            foreach (var net in ConfigService.Current.FileManagerNetworkPaths)
                AddSidebarLink(net, net, NetworkPanel, "fm-network.png");

            if (ConfigService.Current.EnableWslDesktopIntegration)
            {
                _ = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        var distros = WslService.GetDistros()
                            .Where(d => !d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
                            .Select(d => (d.Name, Root: $@"\\wsl.localhost\{d.Name}"))
                            .ToList();
                        if (distros.Count == 0) return;
                        Dispatcher.InvokeAsync(() =>
                        {
                            if (generation != _sidebarGeneration || App.IsShuttingDown) return;
                            foreach (var d in distros)
                                AddSidebarLink($"WSL: {d.Name}", d.Root, NetworkPanel, "fm-wsl.png");
                        });
                    }
                    catch { }
                });
            }
        }

        private static StackPanel MakeTreeHeader(string text, string iconFile)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new Image { Source = LoadFmIcon(iconFile), Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0) });
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }

        private void BuildFolderTree()
        {
            FolderTree.Items.Clear();
            foreach (var drv in DriveInfo.GetDrives())
            {
                // Avoid readiness probes on mapped shares during synchronous window setup.
                if (drv.DriveType == DriveType.Network) continue;
                var node = new TreeViewItem
                {
                    Header = MakeTreeHeader(drv.Name.TrimEnd('\\'), "fm-drive.png"),
                    Tag = drv.Name
                };
                node.Items.Add(new TreeViewItem { Header = "...", Tag = _dummyTreeNode });
                FolderTree.Items.Add(node);
            }
        }

        private void FolderTree_Expanded(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is not TreeViewItem item || item.Tag is not string dirPath) return;
            if (item.Items.Count == 1 && item.Items[0] is TreeViewItem tvi && ReferenceEquals(tvi.Tag, _dummyTreeNode))
            {
                item.Items.Clear();
                try
                {
                    var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
                    foreach (var sub in Directory.EnumerateDirectories(dirPath, "*", opts).OrderBy(p => p, NaturalNameComparer.Instance).Take(120))
                    {
                        var child = new TreeViewItem
                        {
                            Header = MakeTreeHeader(Path.GetFileName(sub), "fm-folder.png"),
                            Tag = sub
                        };
                        child.Items.Add(new TreeViewItem { Header = "...", Tag = _dummyTreeNode });
                        item.Items.Add(child);
                    }
                }
                catch { }
            }
        }

        private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is TreeViewItem item && item.Tag is string path && Directory.Exists(path))
                NavigateTo(path);
        }

        private void FolderTree_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (FindAncestor<System.Windows.Controls.Primitives.ToggleButton>(e.OriginalSource as DependencyObject) != null)
                return;
            var tvi = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
            if (tvi != null && tvi.IsSelected && tvi.Tag is string path && Directory.Exists(path) &&
                !string.Equals(CurrentTab.CurrentPath, path, StringComparison.OrdinalIgnoreCase))
            {
                NavigateTo(path);
            }
        }

        private void AddSidebarLink(string label, string path, Panel? host = null, string? iconFile = null)
        {
            var btn = MakeSidebarButton(label, iconFile);
            btn.Click += (_, _) => NavigateTo(path);
            (host ?? QuickAccessPanel).Children.Add(btn);
        }

        private Button MakeSidebarButton(string label, string? iconFile = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (!string.IsNullOrEmpty(iconFile))
            {
                sp.Children.Add(new Image
                {
                    Source = LoadFmIcon(iconFile),
                    Width = 16,
                    Height = 16,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            sp.Children.Add(new TextBlock
            {
                Text = label,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            return new Button
            {
                Content = sp,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Style = (Style)FindResource("FmBtn"),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 5, 8, 5),
                Margin = new Thickness(0, 1, 0, 1),
                FontSize = 15
            };
        }

        #endregion

        #region Filtering, Natural Sorting & View Mode

        private void ApplySortAndFilter()
        {
            string q = (TxtSearch.Text ?? "").Trim();
            IEnumerable<FileItemEntry> items = _allEntries;

            if (!string.IsNullOrEmpty(q))
                items = items.Where(x => x.Name.Contains(q, StringComparison.OrdinalIgnoreCase));

            items = _sortMode switch
            {
                "NameDesc" => items.OrderByDescending(x => x.IsDirectory).ThenByDescending(x => x.Name, NaturalNameComparer.Instance),
                "DateDesc" => items.OrderByDescending(x => x.IsDirectory).ThenByDescending(x => x.DateModified),
                "DateAsc" => items.OrderByDescending(x => x.IsDirectory).ThenBy(x => x.DateModified),
                "SizeDesc" => items.OrderByDescending(x => x.IsDirectory).ThenByDescending(x => x.SizeBytes),
                "SizeAsc" => items.OrderByDescending(x => x.IsDirectory).ThenBy(x => x.SizeBytes),
                "TypeAsc" => items.OrderByDescending(x => x.IsDirectory).ThenBy(x => x.TypeText, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Name, NaturalNameComparer.Instance),
                _ => items.OrderByDescending(x => x.IsDirectory).ThenBy(x => x.Name, NaturalNameComparer.Instance)
            };

            var list = items.ToList();
            DetailsList.ItemsSource = list;
            GridIconsList.ItemsSource = list;
            EmptyStatePanel.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateSelectionStatus();
            UpdateToolbarStates();
        }

        private List<FileItemEntry> GetSelectedEntries()
        {
            var src = _isGridView ? GridIconsList.SelectedItems : DetailsList.SelectedItems;
            return src.OfType<FileItemEntry>().ToList();
        }

        private void SelectItemByPath(string path)
        {
            var match = _allEntries.FirstOrDefault(e => string.Equals(e.FullPath, path, StringComparison.OrdinalIgnoreCase));
            if (match == null) return;
            _syncingSelection = true;
            DetailsList.SelectedItem = match;
            GridIconsList.SelectedItem = match;
            DetailsList.ScrollIntoView(match);
            GridIconsList.ScrollIntoView(match);
            _syncingSelection = false;
            UpdateSelectionStatus();
            UpdateToolbarStates();
            UpdatePreview(match);
        }

        private void SyncSelectionBetweenViews(bool toGrid)
        {
            _syncingSelection = true;
            var sel = (toGrid ? DetailsList.SelectedItems : GridIconsList.SelectedItems).OfType<FileItemEntry>().ToList();
            var targetList = toGrid ? GridIconsList.SelectedItems : DetailsList.SelectedItems;
            targetList.Clear();
            foreach (var item in sel) targetList.Add(item);
            if (sel.Count > 0)
            {
                if (toGrid) GridIconsList.ScrollIntoView(sel[0]);
                else DetailsList.ScrollIntoView(sel[0]);
            }
            _syncingSelection = false;
        }

        private void UpdateSelectionStatus()
        {
            int total = (DetailsList.ItemsSource as ICollection<FileItemEntry>)?.Count ?? 0;
            var sel = GetSelectedEntries();
            if (sel.Count == 0)
            {
                TxtStatusLeft.Text = $"{total} items";
            }
            else
            {
                long selBytes = sel.Where(s => !s.IsDirectory).Sum(s => s.SizeBytes);
                TxtStatusLeft.Text = selBytes > 0
                    ? $"{total} items  |  {sel.Count} selected ({FormatSize(selBytes)})"
                    : $"{total} items  |  {sel.Count} selected";
            }
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return $"{kb:0.#} KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return $"{mb:0.#} MB";
            double gb = mb / 1024.0;
            if (gb < 1024) return $"{gb:0.##} GB";
            return $"{gb / 1024.0:0.##} TB";
        }

        #endregion

        #region Preview Pane & Dual-Pane Split View

        private void ClearPreview()
        {
            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewImage.Source = null;
            PreviewMediaPanel.Visibility = Visibility.Collapsed;
            try { PreviewMedia.Stop(); PreviewMedia.Source = null; } catch { }
            PreviewIconImg.Visibility = Visibility.Visible;
            PreviewIconImg.Source = LoadFmIcon("fm-file.png");
            PreviewName.Text = "No item selected";
            PreviewMeta.Text = "";
            PreviewTextBoxBorder.Visibility = Visibility.Collapsed;
            PreviewTextSnippet.Text = "";
        }

        private void BtnPreviewPlay_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (TxtPreviewPlay.Text == "Pause")
                {
                    PreviewMedia.Pause();
                    IconPreviewPlay.Source = LoadFmIcon("fm-play.png");
                    TxtPreviewPlay.Text = "Play";
                }
                else
                {
                    PreviewMedia.Play();
                    IconPreviewPlay.Source = LoadFmIcon("fm-pause.png");
                    TxtPreviewPlay.Text = "Pause";
                }
            }
            catch { }
        }

        private void BtnPreviewStop_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                PreviewMedia.Stop();
                IconPreviewPlay.Source = LoadFmIcon("fm-play.png");
                TxtPreviewPlay.Text = "Play";
            }
            catch { }
        }

        private void UpdatePreview(FileItemEntry? item)
        {
            if (!_showPreview || item == null)
            {
                ClearPreview();
                return;
            }
            PreviewName.Text = item.Name;
            PreviewMeta.Text = item.IsDrive
                ? $"{item.TypeText}\n{item.SizeText}"
                : item.IsDirectory
                    ? $"Folder\nModified: {item.DateModifiedText}"
                    : $"{item.TypeText}\nSize: {item.SizeText}\nModified: {item.DateModifiedText}";

            PreviewImage.Visibility = Visibility.Collapsed;
            PreviewImage.Source = null;
            PreviewMediaPanel.Visibility = Visibility.Collapsed;
            try { PreviewMedia.Stop(); PreviewMedia.Source = null; } catch { }
            PreviewTextBoxBorder.Visibility = Visibility.Collapsed;
            PreviewIconImg.Visibility = Visibility.Visible;
            PreviewIconImg.Source = item.DisplayImage ?? LoadFmIcon(item.IsDrive ? "fm-drive.png" : item.IsDirectory ? "fm-folder.png" : "fm-file.png");

            if (item.IsDirectory || !File.Exists(item.FullPath)) return;

            string ext = Path.GetExtension(item.FullPath).ToLowerInvariant();
            if (ext is ".mp3" or ".wav" or ".m4a" or ".aac" or ".mp4" or ".mkv" or ".mov" or ".webm")
            {
                try
                {
                    PreviewMedia.Source = new Uri(item.FullPath);
                    PreviewMediaPanel.Visibility = Visibility.Visible;
                    IconPreviewPlay.Source = LoadFmIcon("fm-play.png");
                    TxtPreviewPlay.Text = "Play";
                    if (ext is ".mp4" or ".mkv" or ".mov" or ".webm")
                        PreviewIconImg.Visibility = Visibility.Collapsed;
                }
                catch { }
            }
            else if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".ico")
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(item.FullPath);
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 360;
                    bmp.EndInit();
                    bmp.Freeze();
                    PreviewImage.Source = bmp;
                    PreviewImage.Visibility = Visibility.Visible;
                    PreviewIconImg.Visibility = Visibility.Collapsed;
                }
                catch { }
            }
            else if (ext is ".txt" or ".md" or ".json" or ".xml" or ".xaml" or ".cs" or ".py" or ".js" or ".ts" or ".log" or ".ini" or ".csv" or ".ps1" or ".bat" or ".yml" or ".yaml" or ".css" or ".html")
            {
                try
                {
                    using var sr = new StreamReader(item.FullPath);
                    char[] buf = new char[1400];
                    int read = sr.Read(buf, 0, buf.Length);
                    PreviewTextSnippet.Text = new string(buf, 0, read);
                    PreviewTextBoxBorder.Visibility = Visibility.Visible;
                }
                catch { }
            }
        }

        private void BtnSplitPane_Click(object sender, RoutedEventArgs e)
        {
            _showSplitPane = !_showSplitPane;
            SecondaryCol.Width = _showSplitPane ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            BtnSplitPane.BorderBrush = _showSplitPane ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
            if (_showSplitPane) LoadSecondaryDirectory(_secondaryPath);
        }

        private void LoadSecondaryDirectory(string path)
        {
            if (!Directory.Exists(path))
                path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            _secondaryPath = path;
            TxtSecondaryPath.Text = path;
            var entries = new List<FileItemEntry>();
            try
            {
                var opts = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = _showHidden ? FileAttributes.None : (FileAttributes.Hidden | FileAttributes.System) };
                foreach (var d in new DirectoryInfo(path).EnumerateDirectories("*", opts).OrderBy(x => x.Name, NaturalNameComparer.Instance))
                {
                    entries.Add(new FileItemEntry { Name = d.Name, FullPath = d.FullName, IsDirectory = true, Icon = GetFastIcon(d.FullName, true) });
                }
                foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", opts).OrderBy(x => x.Name, NaturalNameComparer.Instance))
                {
                    entries.Add(new FileItemEntry { Name = f.Name, FullPath = f.FullName, IsDirectory = false, SizeText = FormatSize(f.Length), Icon = GetFastIcon(f.FullName, false) });
                }
            }
            catch { }
            SecondaryList.ItemsSource = entries;
        }

        private void BtnSecUp_Click(object sender, RoutedEventArgs e)
        {
            var parent = Directory.GetParent(_secondaryPath.TrimEnd('\\'));
            if (parent != null) LoadSecondaryDirectory(parent.FullName);
        }

        private void TxtSecondaryPath_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                string p = (TxtSecondaryPath.Text ?? "").Trim().Trim('"');
                if (Directory.Exists(p)) LoadSecondaryDirectory(p);
            }
        }

        private void SecondaryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (SecondaryList.SelectedItem is FileItemEntry entry)
            {
                if (entry.IsDirectory) LoadSecondaryDirectory(entry.FullPath);
                else NativeShellContextMenuService.InvokeDefaultVerb(this, entry.FullPath, entry.Name);
            }
        }

        private void BtnCopyToSecondary_Click(object sender, RoutedEventArgs e) =>
            _ = TransferToFolderAsync(GetSelectedEntries().Where(s => !s.IsDrive && !s.IsRecycleItem).Select(s => s.FullPath).ToList(), _secondaryPath, isMove: false);

        private void BtnMoveToSecondary_Click(object sender, RoutedEventArgs e) =>
            _ = TransferToFolderAsync(GetSelectedEntries().Where(s => !s.IsDrive && !s.IsRecycleItem).Select(s => s.FullPath).ToList(), _secondaryPath, isMove: true);

        #endregion

        #region File Operations (Async Progress, Inline Rename, Conflict Dialog, Recycle Bin)

        private void OpenSelectedItems(bool inNewTab = false)
        {
            var sel = GetSelectedEntries();
            if (sel.Count == 0) return;

            var first = sel[0];
            if (first.IsRecycleItem)
            {
                RestoreRecycleItem(first);
                return;
            }
            if (first.IsZipEntry)
            {
                if (first.IsDirectory) NavigateTo(first.FullPath);
                else OpenZipEntry(first);
                return;
            }
            if (!first.IsDirectory && !first.IsDrive && first.FullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                string zipVirtual = $"{ZipPrefix}{first.FullPath}|";
                if (inNewTab) AddNewTab(zipVirtual, selectAfter: true);
                else NavigateTo(zipVirtual);
                return;
            }
            if (first.IsDirectory || first.IsDrive)
            {
                if (inNewTab) AddNewTab(first.FullPath, selectAfter: true);
                else NavigateTo(first.FullPath);
                return;
            }

            foreach (var item in sel.Where(s => !s.IsDirectory && !s.IsDrive))
                NativeShellContextMenuService.InvokeDefaultVerb(this, item.FullPath, item.Name);
        }

        private static bool IsValidSingleSegmentName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            string trimmed = name.Trim();
            if (trimmed is "." or ".." || trimmed.Contains('\\') || trimmed.Contains('/') || trimmed.Contains(':'))
                return false;
            return trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        }

        private static bool SafeClipboardContainsFileDrop()
        {
            try { return Clipboard.ContainsFileDropList(); } catch { return false; }
        }

        private static bool SafeClipboardContainsImage()
        {
            try { return Clipboard.ContainsImage(); } catch { return false; }
        }

        private static bool SafeClipboardContainsText()
        {
            try { return Clipboard.ContainsText(); } catch { return false; }
        }

        private static string SafeClipboardGetText()
        {
            try { return Clipboard.ContainsText() ? (Clipboard.GetText() ?? "") : ""; } catch { return ""; }
        }

        private void PushUndo(string kind, string src, string dest)
        {
            lock (_undoLock) _undoStack.Push((kind, src, dest));
        }

        private bool HasUndo()
        {
            lock (_undoLock) return _undoStack.Count > 0;
        }

        private void CreateNewFolder()
        {
            if (CurrentTab.CurrentPath == ThisPcPath || CurrentTab.CurrentPath == RecycleBinPath) return;
            string? name = PromptText("New Folder", "Folder name:", "New Folder");
            if (string.IsNullOrWhiteSpace(name)) return;
            if (!IsValidSingleSegmentName(name))
            {
                NotificationService.AddToast("Smart DE Files", "Invalid Folder Name", "Folder names cannot contain path separators or invalid characters.");
                return;
            }
            try
            {
                string target = Path.Combine(CurrentTab.CurrentPath, name.Trim());
                Directory.CreateDirectory(target);
                RefreshCurrentFolder(keepSelection: false);
                SelectItemByPath(target);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Smart DE Files", "New Folder Failed", ex.Message);
            }
        }

        private void CreateNewTextFile() => CreateNewFileWithExt("New Text Document.txt", "");

        private void CreateNewFileWithExt(string defaultName, string initialContent)
        {
            if (CurrentTab.CurrentPath == ThisPcPath || CurrentTab.CurrentPath == RecycleBinPath) return;
            string? name = PromptText("New File", "File name:", defaultName);
            if (string.IsNullOrWhiteSpace(name)) return;
            if (!IsValidSingleSegmentName(name))
            {
                NotificationService.AddToast("Smart DE Files", "Invalid File Name", "File names cannot contain path separators or invalid characters.");
                return;
            }
            try
            {
                string target = Path.Combine(CurrentTab.CurrentPath, name.Trim());
                using (var writer = new StreamWriter(new FileStream(target, FileMode.CreateNew, FileAccess.Write)))
                    writer.Write(initialContent);
                RefreshCurrentFolder(keepSelection: false);
                SelectItemByPath(target);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Smart DE Files", "New File Failed", ex.Message);
            }
        }

        private void CopySelectionToClipboard(bool cut)
        {
            var sel = GetSelectedEntries().Where(s => !s.IsDrive && !s.IsRecycleItem).ToList();
            if (sel.Count == 0) return;

            var col = new StringCollection();
            foreach (var s in sel) col.Add(s.FullPath);

            try
            {
                var data = new DataObject();
                data.SetFileDropList(col);
                var dropEffect = new MemoryStream(BitConverter.GetBytes(cut ? 2 : 5));
                data.SetData("Preferred DropEffect", dropEffect);
                Clipboard.SetDataObject(data, true);
                TxtStatusLeft.Text = cut ? $"Cut {sel.Count} item(s)" : $"Copied {sel.Count} item(s)";
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Smart DE Files", "Clipboard Error", ex.Message);
            }
        }

        private void PasteFromClipboard()
        {
            if (CurrentTab.CurrentPath == ThisPcPath || CurrentTab.CurrentPath == RecycleBinPath || !Directory.Exists(CurrentTab.CurrentPath)) return;
            try
            {
                if (FileClipboard.TryRead(out var list, out var isMove))
                {
                    _ = TransferToFolderAsync(list, CurrentTab.CurrentPath, isMove);
                    return;
                }

                if (SafeClipboardContainsImage())
                {
                    var img = Clipboard.GetImage();
                    if (img != null)
                    {
                        var enc = new PngBitmapEncoder();
                        enc.Frames.Add(BitmapFrame.Create(img));
                        string dest = FileClipboard.SaveNew(CurrentTab.CurrentPath, $"Clipboard_{DateTime.Now:yyyyMMdd_HHmmss}.png", enc.Save);
                        RefreshCurrentFolder(false);
                        SelectItemByPath(dest);
                        NotificationService.AddToast("Clipboard Pasted", "Saved Image", Path.GetFileName(dest));
                    }
                    return;
                }

                if (SafeClipboardContainsText())
                {
                    string txt = SafeClipboardGetText();
                    if (!string.IsNullOrEmpty(txt))
                    {
                        string dest = FileClipboard.SaveText(CurrentTab.CurrentPath, $"Clipboard_{DateTime.Now:yyyyMMdd_HHmmss}.txt", txt);
                        RefreshCurrentFolder(false);
                        SelectItemByPath(dest);
                        NotificationService.AddToast("Clipboard Pasted", "Saved Text", Path.GetFileName(dest));
                    }
                }
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Paste Failed", ex.Message, "");
            }
        }

        private readonly System.Threading.ManualResetEventSlim _opPauseGate = new(true);
        private string _transferActiveTitle = "Copying files";
        private string _transferSubSummary = "";
        private int _transferDoneCount;
        private int _transferTotalCount;

        private void BtnTransferClose_Click(object sender, RoutedEventArgs e)
            => TransferDrawer.Visibility = Visibility.Collapsed;

        private void BtnInlineCopyTo_Click(object sender, RoutedEventArgs e) => InlineTransferToTarget(isMove: false);
        private void BtnInlineMoveTo_Click(object sender, RoutedEventArgs e) => InlineTransferToTarget(isMove: true);

        private void InlineTransferToTarget(bool isMove)
        {
            var items = GetSelectedEntries().Where(s => !s.IsDrive && !s.IsRecycleItem).Select(s => s.FullPath).ToList();
            if (items.Count == 0)
            {
                TxtStatusLeft.Text = "Select one or more items first.";
                return;
            }
            string dest = _showSplitPane && Directory.Exists(_secondaryPath) ? _secondaryPath : "";
            if (string.IsNullOrEmpty(dest))
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = isMove ? "Move selected items to folder" : "Copy selected items to folder",
                    InitialDirectory = Directory.Exists(CurrentTab.CurrentPath) ? CurrentTab.CurrentPath : ""
                };
                if (dlg.ShowDialog(this) != true || !Directory.Exists(dlg.FolderName)) return;
                dest = dlg.FolderName;
            }
            _ = TransferToFolderAsync(items, dest, isMove);
        }

        private void BtnPauseOp_Click(object sender, RoutedEventArgs e)
        {
            if (_opPauseGate.IsSet)
            {
                _opPauseGate.Reset();
                IconPauseOp.Source = LoadFmIcon("fm-play.png");
                TxtPauseOp.Text = "Resume";
                IconTransferPause.Source = LoadFmIcon("fm-play.png");
                TxtTransferPause.Text = "Resume";
                TxtProgress.Text = "Paused";
                TxtTransferTitle.Text = "Transfer paused";
                TxtTransferTitle.Foreground = ThemeEngine.TextSecondaryBrush;
                TxtTransferPct.Foreground = ThemeEngine.TextSecondaryBrush;
                TransferProgressBar.Foreground = ThemeEngine.TextSecondaryBrush;
                TxtTransferMeta.Text = $"{_transferDoneCount} of {_transferTotalCount} items  ·  Paused";
            }
            else
            {
                _opPauseGate.Set();
                IconPauseOp.Source = LoadFmIcon("fm-pause.png");
                TxtPauseOp.Text = "Pause";
                IconTransferPause.Source = LoadFmIcon("fm-pause.png");
                TxtTransferPause.Text = "Pause";
                TxtTransferTitle.Text = _transferActiveTitle;
                TxtTransferTitle.Foreground = ThemeEngine.AccentBrush;
                TxtTransferPct.Foreground = ThemeEngine.AccentBrush;
                TransferProgressBar.Foreground = ThemeEngine.AccentBrush;
            }
        }

        private async Task TransferToFolderAsync(List<string> sources, string destDir, bool isMove)
        {
            sources = sources.Where(FileClipboard.IsTransferItem).ToList();
            if (sources.Count == 0 || !Directory.Exists(destDir)) return;

            _opPauseGate.Set();
            IconPauseOp.Source = LoadFmIcon("fm-pause.png");
            TxtPauseOp.Text = "Pause";
            IconTransferPause.Source = LoadFmIcon("fm-pause.png");
            TxtTransferPause.Text = "Pause";
            _opCts?.Cancel();
            var operation = new CancellationTokenSource();
            _opCts = operation;
            var ct = operation.Token;

            string srcLabel = Path.GetFileName((Path.GetDirectoryName(sources[0]) ?? sources[0]).TrimEnd('\\'));
            string dstLabel = Path.GetFileName(destDir.TrimEnd('\\'));
            if (string.IsNullOrEmpty(srcLabel)) srcLabel = sources[0];
            if (string.IsNullOrEmpty(dstLabel)) dstLabel = destDir;

            _transferActiveTitle = isMove ? "Moving files" : "Copying files";
            _transferSubSummary = $"{sources.Count} item{(sources.Count == 1 ? "" : "s")} from {srcLabel} to {dstLabel}";
            _transferDoneCount = 0;
            _transferTotalCount = sources.Count;

            ProgressPanel.Visibility = Visibility.Visible;
            OpProgressBar.Value = 0;
            TxtProgress.Text = isMove ? "Moving..." : "Copying...";

            TransferDrawer.Visibility = Visibility.Visible;
            TxtTransferTitle.Text = _transferActiveTitle;
            TxtTransferTitle.Foreground = ThemeEngine.AccentBrush;
            TxtTransferSub.Text = _transferSubSummary;
            TxtTransferPct.Text = "0%";
            TxtTransferPct.Foreground = ThemeEngine.AccentBrush;
            TransferProgressBar.Value = 0;
            TransferProgressBar.Foreground = ThemeEngine.AccentBrush;
            TxtTransferMeta.Text = $"0 of {sources.Count} items";
            BtnTransferCancel.Visibility = Visibility.Visible;
            BtnTransferPause.Visibility = Visibility.Visible;
            BtnTransferClose.Visibility = Visibility.Collapsed;

            ConflictChoice? applyAllChoice = null;
            int processed = 0;
            int completed = 0;
            int skipped = 0;
            int failed = 0;
            int replaced = 0;
            long bytesTransferred = 0;
            string? lastError = null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            void UpdateProgress()
            {
                _transferDoneCount = processed;
                double pct = Math.Round(processed * 100.0 / sources.Count);
                double secs = Math.Max(0.15, sw.Elapsed.TotalSeconds);
                double mbps = bytesTransferred / (1024.0 * 1024.0) / secs;
                OpProgressBar.Value = pct;
                TxtProgress.Text = $"{(isMove ? "Moving" : "Copying")} {processed}/{sources.Count}";
                TransferProgressBar.Value = pct;
                TxtTransferPct.Text = $"{pct:0}%";
                TxtTransferMeta.Text = _opPauseGate.IsSet
                    ? (bytesTransferred > 0 ? $"{processed} of {sources.Count} items  ·  {mbps:F1} MB/s" : $"{processed} of {sources.Count} items")
                    : $"{processed} of {sources.Count} items  ·  Paused";
            }

            try
            {
                foreach (var src in sources)
                {
                    if (ct.IsCancellationRequested || !ReferenceEquals(_opCts, operation)) break;
                    if (!_opPauseGate.IsSet)
                    {
                        await Task.Run(() => _opPauseGate.Wait(ct));
                        if (ct.IsCancellationRequested || !ReferenceEquals(_opCts, operation)) break;
                    }
                    string name = Path.GetFileName(src.TrimEnd('\\', '/'));
                    string dest = Path.Combine(destDir, name);

                    // Copying a folder into itself (or one of its descendants)
                    // makes the copy recursively discover its own output until
                    // the disk fills or Windows rejects the path. Reject it for
                    // both copy and move before prompting about destination names.
                    if (Directory.Exists(src) && IsSameOrDescendantPath(src, destDir))
                    {
                        NotificationService.AddToast("Smart DE Files", "Transfer Skipped", $"'{name}' cannot be copied or moved into itself.");
                        skipped++;
                        processed++;
                        UpdateProgress();
                        continue;
                    }

                    if (!Directory.Exists(src) && !File.Exists(src))
                    {
                        skipped++;
                        processed++;
                        UpdateProgress();
                        continue;
                    }

                    bool replaceExisting = false;
                    if ((File.Exists(dest) || Directory.Exists(dest)) && !string.Equals(src, dest, StringComparison.OrdinalIgnoreCase))
                    {
                        bool applyAll = false;
                        var choice = applyAllChoice ?? PromptConflict(name, src, dest, out applyAll);
                        if (applyAllChoice == null && applyAll) applyAllChoice = choice;
                        if (choice == ConflictChoice.Skip)
                        {
                            skipped++;
                            processed++;
                            UpdateProgress();
                            continue;
                        }
                        if (choice == ConflictChoice.KeepBoth) dest = GetUniqueDestinationPath(destDir, name);
                        else replaceExisting = true;
                    }
                    else if (string.Equals(src, dest, StringComparison.OrdinalIgnoreCase))
                    {
                        if (isMove)
                        {
                            skipped++;
                            processed++;
                            UpdateProgress();
                            continue;
                        }
                        dest = GetUniqueDestinationPath(destDir, name);
                    }

                    string finalDest = dest;
                    string? retainedBackup = null;
                    string? error = await Task.Run(() =>
                    {
                        try
                        {
                            ct.ThrowIfCancellationRequested();
                            if (replaceExisting)
                            {
                                if (!File.Exists(src) && !Directory.Exists(src))
                                    return "The source disappeared before replacement.";
                                if (IsSameOrDescendantPath(finalDest, src))
                                    return "Cannot replace a folder containing the source item. Choose Keep Both.";
                                string backup = TransferReplacement.Run(finalDest, TransferItem);
                                try
                                {
                                    if (Directory.Exists(backup))
                                        FileSystem.DeleteDirectory(backup, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                                    else
                                        FileSystem.DeleteFile(backup, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                                }
                                catch (Exception) { retainedBackup = backup; }
                            }
                            else TransferItem();
                            PushUndo(isMove ? "Move" : "Copy", src, finalDest);
                            return null;

                            void TransferItem()
                            {
                                if (Directory.Exists(finalDest) || File.Exists(finalDest))
                                    throw new IOException("The destination is occupied. Retry the transfer or choose Keep Both.");
                                if (Directory.Exists(src))
                                {
                                    if (isMove) FileSystem.MoveDirectory(src, finalDest, UIOption.OnlyErrorDialogs, UICancelOption.ThrowException);
                                    else FileSystem.CopyDirectory(src, finalDest, false);
                                }
                                else if (File.Exists(src))
                                {
                                    long fLen = 0;
                                    try { fLen = new FileInfo(src).Length; } catch { }
                                    if (isMove) FileSystem.MoveFile(src, finalDest, UIOption.OnlyErrorDialogs, UICancelOption.ThrowException);
                                    else File.Copy(src, finalDest, overwrite: false);
                                    System.Threading.Interlocked.Add(ref bytesTransferred, fLen);
                                }
                                else throw new IOException("The source item no longer exists.");
                            }
                        }
                        catch (Exception ex)
                        {
                            return ex.Message;
                        }
                    });

                    if (retainedBackup != null)
                        NotificationService.AddToast("Smart DE Files", "Original kept on disk", retainedBackup);
                    if (!ReferenceEquals(_opCts, operation)) return;
                    processed++;
                    if (error == null)
                    {
                        completed++;
                        if (replaceExisting && retainedBackup == null) replaced++;
                    }
                    else
                    {
                        failed++;
                        lastError = error;
                        NotificationService.AddToast("Smart DE Files", "Transfer Error", $"{name}: {error}");
                    }
                    UpdateProgress();
                }

                if (!ReferenceEquals(_opCts, operation)) return;
                RefreshCurrentFolder(keepSelection: false);
                if (_showSplitPane) LoadSecondaryDirectory(_secondaryPath);
                string result = $"{(isMove ? "Moved" : "Copied")} {completed} item(s)";
                if (skipped > 0) result += $", skipped {skipped}";
                if (failed > 0) result += $", failed {failed}";
                if (replaced > 0) result += $", sent {replaced} replaced item(s) to Recycle Bin";
                if (ct.IsCancellationRequested) result = $"Transfer cancelled after {completed} completed item(s)";
                TxtStatusLeft.Text = result;

                // Persistent Complete / Failed Close card (#323–#324)
                BtnTransferCancel.Visibility = Visibility.Collapsed;
                BtnTransferPause.Visibility = Visibility.Collapsed;
                BtnTransferClose.Visibility = Visibility.Visible;
                if (failed > 0 || ct.IsCancellationRequested)
                {
                    TxtTransferTitle.Text = ct.IsCancellationRequested ? "Transfer cancelled" : "Transfer failed";
                    TxtTransferTitle.Foreground = ThemeEngine.DangerBrush;
                    TxtTransferPct.Foreground = ThemeEngine.DangerBrush;
                    TransferProgressBar.Foreground = ThemeEngine.DangerBrush;
                    TxtTransferSub.Text = ct.IsCancellationRequested
                        ? $"Cancelled after {completed} of {sources.Count} item(s)."
                        : (string.IsNullOrWhiteSpace(lastError) ? "One or more items could not be transferred." : lastError);
                    TxtTransferMeta.Text = $"{completed} transferred, {failed} failed, {skipped} skipped";
                }
                else
                {
                    TxtTransferTitle.Text = "Transfer complete";
                    TxtTransferTitle.Foreground = ThemeEngine.SuccessBrush;
                    TxtTransferPct.Text = "100%";
                    TxtTransferPct.Foreground = ThemeEngine.SuccessBrush;
                    TransferProgressBar.Value = 100;
                    TransferProgressBar.Foreground = ThemeEngine.SuccessBrush;
                    TxtTransferSub.Text = $"{completed} item{(completed == 1 ? "" : "s")} {(isMove ? "moved" : "copied")} to {dstLabel}";
                    TxtTransferMeta.Text = bytesTransferred > 0
                        ? $"{completed} of {sources.Count} items  ·  {FormatSize(bytesTransferred)}"
                        : $"{completed} of {sources.Count} items";
                }
            }
            catch (Exception ex)
            {
                if (ReferenceEquals(_opCts, operation))
                {
                    AppLog.Write($"File transfer failed: {ex.GetType().Name}: {ex.Message}");
                    NotificationService.AddToast("Smart DE Files", "Transfer Failed", ex.Message);
                    BtnTransferCancel.Visibility = Visibility.Collapsed;
                    BtnTransferPause.Visibility = Visibility.Collapsed;
                    BtnTransferClose.Visibility = Visibility.Visible;
                    TxtTransferTitle.Text = "Transfer failed";
                    TxtTransferTitle.Foreground = ThemeEngine.DangerBrush;
                    TxtTransferPct.Foreground = ThemeEngine.DangerBrush;
                    TransferProgressBar.Foreground = ThemeEngine.DangerBrush;
                    TxtTransferSub.Text = ex.Message;
                    TxtTransferMeta.Text = $"{completed} item(s) transferred before stopping";
                }
            }
            finally
            {
                if (ReferenceEquals(_opCts, operation))
                {
                    _opCts = null;
                    ProgressPanel.Visibility = Visibility.Collapsed;
                }
                operation.Dispose();
            }
        }

        private void BtnCancelOp_Click(object sender, RoutedEventArgs e) => _opCts?.Cancel();

        private static string GetUniqueDestinationPath(string destDir, string name)
        {
            string candidate = Path.Combine(destDir, name);
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;

            string stem = Path.GetFileNameWithoutExtension(name);
            string ext = Path.GetExtension(name);
            int i = 1;
            while (true)
            {
                string alt = Path.Combine(destDir, $"{stem} ({i}){ext}");
                if (!File.Exists(alt) && !Directory.Exists(alt)) return alt;
                i++;
            }
        }

        private static bool IsSameOrDescendantPath(string parentPath, string candidatePath)
        {
            try
            {
                string parent = Path.GetFullPath(parentPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string candidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(parent, candidate, StringComparison.OrdinalIgnoreCase)) return true;
                string parentPrefix = parent + Path.DirectorySeparatorChar;
                return candidate.StartsWith(parentPrefix, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        #region Inline Rename

        private void RenameSelected()
        {
            var sel = GetSelectedEntries().Where(s => !s.IsDrive && !s.IsRecycleItem).ToList();
            if (sel.Count == 0) return;
            BeginInlineRename(sel[0]);
        }

        private void BeginInlineRename(FileItemEntry entry)
        {
            CancelInlineRename();
            _renamingEntry = entry;
            entry.RenameDraft = entry.Name;
            entry.IsRenaming = true;
        }

        private void CancelInlineRename()
        {
            if (_renamingEntry == null) return;
            _renamingEntry.IsRenaming = false;
            _renamingEntry = null;
        }

        private bool CommitInlineRename(FileItemEntry entry)
        {
            string newName = (entry.RenameDraft ?? "").Trim();
            entry.IsRenaming = false;
            _renamingEntry = null;
            if (string.IsNullOrWhiteSpace(newName) || newName == entry.Name) return false;
            if (!IsValidSingleSegmentName(newName))
            {
                NotificationService.AddToast("Smart DE Files", "Invalid Name", "Names cannot contain path separators or invalid characters.");
                return false;
            }

            try
            {
                string parent = Path.GetDirectoryName(entry.FullPath) ?? "";
                string dest = Path.Combine(parent, newName);
                if (entry.IsDirectory) Directory.Move(entry.FullPath, dest);
                else File.Move(entry.FullPath, dest);
                PushUndo("Rename", entry.FullPath, dest);
                RefreshCurrentFolder(keepSelection: false);
                SelectItemByPath(dest);
                return true;
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Smart DE Files", "Rename Failed", ex.Message);
                return false;
            }
        }

        private void InlineRenameBox_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb && tb.IsVisible)
            {
                tb.Focus();
                string txt = tb.Text ?? "";
                int dot = txt.LastIndexOf('.');
                if (dot > 0 && _renamingEntry != null && !_renamingEntry.IsDirectory)
                    tb.Select(0, dot);
                else
                    tb.SelectAll();
            }
        }

        private void InlineRenameBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (sender is not TextBox tb || tb.DataContext is not FileItemEntry entry) return;
            if (e.Key == Key.Enter)
            {
                CommitInlineRename(entry);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CancelInlineRename();
                e.Handled = true;
            }
            else if (e.Key == Key.Tab)
            {
                var list = (DetailsList.ItemsSource as List<FileItemEntry>) ?? _allEntries;
                int idx = list.IndexOf(entry);
                CommitInlineRename(entry);
                if (idx >= 0 && idx + 1 < list.Count)
                {
                    var next = list[idx + 1];
                    SelectItemByPath(next.FullPath);
                    BeginInlineRename(next);
                }
                e.Handled = true;
            }
        }

        private void InlineRenameBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb && tb.DataContext is FileItemEntry entry && entry.IsRenaming)
                CommitInlineRename(entry);
        }

        #endregion

        private void DuplicateSelected() => _ = DuplicateSelectedAsync();

        private async Task DuplicateSelectedAsync()
        {
            if (CurrentTab.CurrentPath == ThisPcPath || CurrentTab.CurrentPath == RecycleBinPath) return;
            var sel = GetSelectedEntries().Where(s => !s.IsDrive && !s.IsRecycleItem).ToList();
            if (sel.Count == 0) return;

            string curDir = CurrentTab.CurrentPath;
            ProgressPanel.Visibility = Visibility.Visible;
            TxtProgress.Text = "Duplicating...";
            string? lastCreated = null;
            try
            {
                lastCreated = await Task.Run(() =>
                {
                    string? last = null;
                    foreach (var item in sel)
                    {
                        try
                        {
                            string parent = Path.GetDirectoryName(item.FullPath) ?? curDir;
                            string stem = item.IsDirectory ? item.Name : Path.GetFileNameWithoutExtension(item.Name);
                            string ext = item.IsDirectory ? "" : Path.GetExtension(item.Name);
                            string dest = GetUniqueDestinationPath(parent, $"{stem} - Copy{ext}");
                            if (item.IsDirectory) FileSystem.CopyDirectory(item.FullPath, dest, UIOption.OnlyErrorDialogs);
                            else FileSystem.CopyFile(item.FullPath, dest, UIOption.OnlyErrorDialogs);
                            PushUndo("Copy", item.FullPath, dest);
                            last = dest;
                        }
                        catch (Exception ex)
                        {
                            Dispatcher.BeginInvoke(() => NotificationService.AddToast("Smart DE Files", "Duplicate Failed", ex.Message));
                        }
                    }
                    return last;
                });
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Smart DE Files", "Duplicate Failed", ex.Message);
            }
            finally
            {
                ProgressPanel.Visibility = Visibility.Collapsed;
            }
            RefreshCurrentFolder(keepSelection: false);
            if (lastCreated != null) SelectItemByPath(lastCreated);
        }

        private void CopyAsPath(bool forceCurrentFolder = false)
        {
            var sel = forceCurrentFolder ? new List<FileItemEntry>() : GetSelectedEntries();
            string text = sel.Count > 0
                ? string.Join(Environment.NewLine, sel.Select(s => $"\"{(s.IsRecycleItem ? s.OriginalPath : s.FullPath)}\""))
                : (CurrentTab.CurrentPath is ThisPcPath or RecycleBinPath ? CurrentTab.Title : $"\"{CurrentTab.CurrentPath}\"");
            ClipboardService.CopyToClipboard(text);
            TxtStatusLeft.Text = "Copied path to clipboard";
        }

        private void UndoLastAction()
        {
            (string kind, string src, string dest) op;
            lock (_undoLock)
            {
                if (_undoStack.Count == 0)
                {
                    TxtStatusLeft.Text = "Nothing to undo";
                    return;
                }
                op = _undoStack.Pop();
            }
            var (kind, src, dest) = op;
            try
            {
                if (!File.Exists(dest) && !Directory.Exists(dest))
                    throw new IOException("The item to undo is no longer at its original destination.");
                if (kind == "Rename" || kind == "Move")
                {
                    if (!string.Equals(src, dest, StringComparison.OrdinalIgnoreCase) &&
                        (File.Exists(src) || Directory.Exists(src)))
                    {
                        PushUndo(kind, src, dest);
                        throw new IOException("The original location is occupied. Free it and retry Undo.");
                    }
                    if (Directory.Exists(dest)) FileSystem.MoveDirectory(dest, src, UIOption.OnlyErrorDialogs);
                    else if (File.Exists(dest)) FileSystem.MoveFile(dest, src, UIOption.OnlyErrorDialogs);
                }
                else if (kind == "Copy")
                {
                    if (Directory.Exists(dest)) FileSystem.DeleteDirectory(dest, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                    else if (File.Exists(dest)) FileSystem.DeleteFile(dest, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                }
                RefreshCurrentFolder(keepSelection: false);
                TxtStatusLeft.Text = $"Undid {kind.ToLowerInvariant()}";
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Smart DE Files", "Undo Failed", ex.Message);
            }
        }

        private void RestoreRecycleItem(FileItemEntry item)
        {
            if (!item.IsRecycleItem || string.IsNullOrEmpty(item.OriginalPath)) return;
            try
            {
                string? destDir = Path.GetDirectoryName(item.OriginalPath);
                if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);
                string dest = GetUniqueDestinationPath(destDir ?? "", Path.GetFileName(item.OriginalPath));
                if (item.IsDirectory) Directory.Move(item.FullPath, dest);
                else File.Move(item.FullPath, dest);
                string infoFile = Path.Combine(Path.GetDirectoryName(item.FullPath) ?? "", "$I" + Path.GetFileName(item.FullPath).Substring(2));
                try { if (File.Exists(infoFile)) File.Delete(infoFile); } catch { }
                RefreshCurrentFolder(keepSelection: false);
                NotificationService.AddToast("Recycle Bin", "Restored", item.Name);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Recycle Bin", "Restore Failed", ex.Message);
            }
        }

        private void CreateShortcut(string targetPath, string destFolder)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    string name = Path.GetFileNameWithoutExtension(targetPath.TrimEnd('\\'));
                    if (string.IsNullOrEmpty(name)) name = "Drive";
                    string lnkPath = GetUniqueDestinationPath(destFolder, $"{name} - Shortcut.lnk");
                    var shortcutStart = new ProcessStartInfo("powershell.exe")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    shortcutStart.ArgumentList.Add("-NoProfile");
                    shortcutStart.ArgumentList.Add("-NonInteractive");
                    shortcutStart.ArgumentList.Add("-WindowStyle");
                    shortcutStart.ArgumentList.Add("Hidden");
                    shortcutStart.ArgumentList.Add("-Command");
                    shortcutStart.ArgumentList.Add("$s=(New-Object -ComObject WScript.Shell).CreateShortcut($env:SMARTDE_SHORTCUT_PATH);$s.TargetPath=$env:SMARTDE_SHORTCUT_TARGET;$s.Save()");
                    shortcutStart.Environment["SMARTDE_SHORTCUT_PATH"] = lnkPath;
                    shortcutStart.Environment["SMARTDE_SHORTCUT_TARGET"] = targetPath;
                    using (var p = Process.Start(shortcutStart))
                    {
                        if (p == null) throw new IOException("Windows could not start the shortcut helper.");
                        if (!p.WaitForExit(5000))
                        {
                            try { p.Kill(entireProcessTree: true); } catch { }
                            throw new TimeoutException("Shortcut creation timed out.");
                        }
                        if (p.ExitCode != 0 || !File.Exists(lnkPath))
                            throw new IOException("Windows did not create the shortcut file.");
                    }
                    Dispatcher.BeginInvoke(() =>
                    {
                        RefreshCurrentFolder(keepSelection: true);
                        SelectItemByPath(lnkPath);
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(() => NotificationService.AddToast("Smart DE Files", "Create Shortcut Failed", ex.Message));
                }
            });
        }

        private static void OpenWithDialog(string path)
        {
            try { using var _ = Process.Start(new ProcessStartInfo("rundll32.exe", $"shell32.dll,OpenAs_RunDLL \"{path}\"") { UseShellExecute = true }); }
            catch { }
        }

        private static void ComputeSha256(string filePath)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    using var fs = File.OpenRead(filePath);
                    string hex = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
                    Application.Current?.Dispatcher?.BeginInvoke(() =>
                    {
                        ClipboardService.CopyToClipboard(hex);
                        NotificationService.AddToast("SHA-256 Copied", Path.GetFileName(filePath), hex);
                    });
                }
                catch (Exception ex)
                {
                    Application.Current?.Dispatcher?.BeginInvoke(() => NotificationService.AddToast("SHA-256 Failed", Path.GetFileName(filePath), ex.Message));
                }
            });
        }

        private void CalculateFolderSizeAsync(FileItemEntry entry)
        {
            if (!entry.IsDirectory || entry.IsDrive) return;
            entry.SizeText = "Calculating...";
            _ = Task.Run(() =>
            {
                long total = 0;
                try
                {
                    var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true };
                    foreach (var f in new DirectoryInfo(entry.FullPath).EnumerateFiles("*", opts))
                        total += f.Length;
                }
                catch { }
                Dispatcher.BeginInvoke(() =>
                {
                    entry.SizeBytes = total;
                    entry.SizeText = FormatSize(total);
                });
            });
        }

        private async void EmptyRecycleBin()
        {
            var res = EmberMessageDialog.Show(this, "Empty the Windows Recycle Bin permanently?", "Empty Recycle Bin",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "Smart DE Files", isDanger: true);
            if (res != MessageBoxResult.Yes) return;
            ProgressPanel.Visibility = Visibility.Visible;
            TxtProgress.Text = "Emptying Recycle Bin...";
            try
            {
                bool emptied = await Task.Run(StorageCleanupService.EmptyRecycleBin);
                if (CurrentTab.CurrentPath == RecycleBinPath) RefreshCurrentFolder(false);
                NotificationService.AddToast("Recycle Bin", emptied ? "Emptied" : "Could not empty",
                    emptied ? "Recycle Bin has been emptied." : "Windows could not confirm that the Recycle Bin was emptied.");
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Recycle Bin", "Error", ex.Message);
            }
            finally
            {
                ProgressPanel.Visibility = Visibility.Collapsed;
            }
        }

        private static string NormalizeBookmarkPath(string path)
        {
            string trimmed = path.Trim();
            if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
                return trimmed + "\\";
            if (trimmed.Length == 3 && char.IsLetter(trimmed[0]) && trimmed[1] == ':' && trimmed[2] == '\\')
                return trimmed;
            return trimmed.TrimEnd('\\');
        }

        private void TogglePinFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || folderPath is ThisPcPath or RecycleBinPath) return;
            folderPath = NormalizeBookmarkPath(folderPath);
            ConfigService.ReloadFileManagerStateIfChanged();
            var cfg = ConfigService.Current;
            int idx = cfg.FileManagerBookmarks.FindIndex(b => string.Equals(NormalizeBookmarkPath(b), folderPath, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) cfg.FileManagerBookmarks.RemoveAt(idx);
            else cfg.FileManagerBookmarks.Add(folderPath);
            if (!ConfigService.SaveFileManagerState())
                NotificationService.AddToast("Quick Access", "Could not save pin", ConfigService.LastSaveError ?? "Write failed.");
            UpdateBookmarkStar();
            BuildSidebar();
        }

        private void SelectAllItems()
        {
            if (_isGridView) GridIconsList.SelectAll();
            else DetailsList.SelectAll();
        }

        private void InvertSelection()
        {
            var active = _isGridView ? GridIconsList : (ListBox)DetailsList;
            var current = active.SelectedItems.OfType<object>().ToHashSet();
            _syncingSelection = true;
            active.SelectedItems.Clear();
            foreach (var item in active.Items)
            {
                if (!current.Contains(item)) active.SelectedItems.Add(item);
            }
            _syncingSelection = false;
            UpdateSelectionStatus();
            UpdateToolbarStates();
        }

        private async void DeleteSelected(bool permanent)
        {
            var sel = GetSelectedEntries().Where(s => !s.IsDrive).ToList();
            if (sel.Count == 0) return;

            if (permanent || sel.Any(s => s.IsRecycleItem))
            {
                var res = EmberMessageDialog.Show(
                    this,
                    $"Permanently delete {sel.Count} item(s)? This cannot be undone.",
                    "Permanent Delete",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    origin: "Smart DE Files",
                    isDanger: true);
                if (res != MessageBoxResult.Yes) return;
                permanent = true;
            }

            bool isPerm = permanent;
            ProgressPanel.Visibility = Visibility.Visible;
            TxtProgress.Text = isPerm ? "Deleting permanently..." : "Moving to Recycle Bin...";
            try
            {
                await Task.Run(() =>
                {
                    foreach (var item in sel)
                    {
                        try
                        {
                            if (item.IsDirectory)
                            {
                                FileSystem.DeleteDirectory(
                                    item.FullPath,
                                    UIOption.OnlyErrorDialogs,
                                    isPerm ? RecycleOption.DeletePermanently : RecycleOption.SendToRecycleBin);
                            }
                            else
                            {
                                FileSystem.DeleteFile(
                                    item.FullPath,
                                    UIOption.OnlyErrorDialogs,
                                    isPerm ? RecycleOption.DeletePermanently : RecycleOption.SendToRecycleBin);
                            }
                            if (item.IsRecycleItem)
                            {
                                string infoFile = Path.Combine(Path.GetDirectoryName(item.FullPath) ?? "", "$I" + Path.GetFileName(item.FullPath).Substring(2));
                                try { if (File.Exists(infoFile)) File.Delete(infoFile); } catch { }
                            }
                        }
                        catch (Exception ex)
                        {
                            Dispatcher.BeginInvoke(() => NotificationService.AddToast("Smart DE Files", "Delete Failed", $"{item.Name}: {ex.Message}"));
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Smart DE Files", "Delete Failed", ex.Message);
            }
            finally
            {
                ProgressPanel.Visibility = Visibility.Collapsed;
            }
            RefreshCurrentFolder(keepSelection: false);
        }

        private void ZipOrExtractSelected() => _ = ZipOrExtractSelectedAsync();

        private async Task ZipOrExtractSelectedAsync()
        {
            var sel = GetSelectedEntries().Where(s => !s.IsDrive && !s.IsRecycleItem).ToList();
            if (sel.Count == 0 || CurrentTab.CurrentPath is ThisPcPath or RecycleBinPath) return;

            string curDir = CurrentTab.CurrentPath;
            if (sel.Count == 1 && !sel[0].IsDirectory && sel[0].FullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                string srcZip = sel[0].FullPath;
                string outDir = GetUniqueDestinationPath(curDir, Path.GetFileNameWithoutExtension(sel[0].Name));
                ProgressPanel.Visibility = Visibility.Visible;
                TxtProgress.Text = "Extracting ZIP...";
                try
                {
                    await Task.Run(() => SafeArchiveHelper.SafeExtractToDirectory(srcZip, outDir));
                    RefreshCurrentFolder(keepSelection: false);
                    SelectItemByPath(outDir);
                    NotificationService.AddToast("Smart DE Files", "Extracted ZIP", Path.GetFileName(outDir));
                }
                catch (Exception ex)
                {
                    NotificationService.AddToast("Smart DE Files", "Extract Failed", ex.Message);
                }
                finally
                {
                    ProgressPanel.Visibility = Visibility.Collapsed;
                }
                return;
            }

            string zipName = sel.Count == 1
                ? Path.GetFileNameWithoutExtension(sel[0].Name) + ".zip"
                : "Archive.zip";
            string zipPath = GetUniqueDestinationPath(curDir, zipName);
            ProgressPanel.Visibility = Visibility.Visible;
            TxtProgress.Text = "Creating ZIP...";
            bool ownsIncompleteZip = false;
            try
            {
                await Task.Run(() =>
                {
                    using var output = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    ownsIncompleteZip = true;
                    using var archive = new ZipArchive(output, ZipArchiveMode.Create);
                    foreach (var item in sel)
                    {
                        if (item.IsDirectory)
                        {
                            string baseLen = Path.GetDirectoryName(item.FullPath) ?? curDir;
                            foreach (var file in Directory.EnumerateFiles(item.FullPath, "*", System.IO.SearchOption.AllDirectories))
                            {
                                string entryName = Path.GetRelativePath(baseLen, file);
                                archive.CreateEntryFromFile(file, entryName);
                            }
                        }
                        else if (File.Exists(item.FullPath))
                        {
                            archive.CreateEntryFromFile(item.FullPath, item.Name);
                        }
                    }
                });
                ownsIncompleteZip = false;
                RefreshCurrentFolder(keepSelection: false);
                SelectItemByPath(zipPath);
                NotificationService.AddToast("Smart DE Files", "Created ZIP", Path.GetFileName(zipPath));
            }
            catch (Exception ex)
            {
                try { if (ownsIncompleteZip) File.Delete(zipPath); } catch { }
                NotificationService.AddToast("Smart DE Files", "ZIP Failed", ex.Message);
            }
            finally
            {
                ProgressPanel.Visibility = Visibility.Collapsed;
            }
        }

        private async void EncryptOrDecryptSelected()
        {
            var sel = GetSelectedEntries().Where(s => !s.IsDirectory && !s.IsDrive && !s.IsRecycleItem).ToList();
            if (sel.Count == 0) return;

            var target = sel[0];
            bool isDecrypt = target.FullPath.EndsWith(".sde", StringComparison.OrdinalIgnoreCase);
            string? pwd = PromptPassword(isDecrypt ? "AES Decrypt (.sde)" : "AES Encrypt File",
                isDecrypt ? $"Enter password to decrypt {target.Name}:" : $"Enter password to encrypt {target.Name}:");
            if (string.IsNullOrEmpty(pwd)) return;

            ProgressPanel.Visibility = Visibility.Visible;
            TxtProgress.Text = isDecrypt ? "Decrypting..." : "Encrypting...";
            try
            {
                string outFile = await Task.Run(() => isDecrypt
                    ? FileCryptoService.DecryptFile(target.FullPath, pwd)
                    : FileCryptoService.EncryptFile(target.FullPath, pwd));
                RefreshCurrentFolder(keepSelection: false);
                SelectItemByPath(outFile);
                NotificationService.AddToast("Smart DE Files", isDecrypt ? "Decrypted" : "Encrypted", Path.GetFileName(outFile));
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Smart DE Files", isDecrypt ? "Decrypt Failed" : "Encrypt Failed", ex.Message);
            }
            finally
            {
                ProgressPanel.Visibility = Visibility.Collapsed;
            }
        }

        private string? PromptPassword(string title, string label)
        {
            var dlg = new Window
            {
                Title = title,
                Width = 390,
                Height = 165,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this
            };

            var root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 6 : 12),
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(ThemeEngine.IsClassicRetroMode ? 2 : 1.2),
                Padding = new Thickness(16),
                Effect = ThemeEngine.IsClassicRetroMode ? ThemeEngine.CreateClassicShadowEffect() : null
            };

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, FontSize = 17.5, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(0, 0, 0, 6) });
            sp.Children.Add(new TextBlock { Text = label, FontSize = 15, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(0, 0, 0, 6) });

            var pb = new PasswordBox
            {
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                CaretBrush = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5),
                FontSize = 15.625
            };
            sp.Children.Add(pb);

            string? result = null;
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var btnCancel = new Button { Content = EmptyStateCard.MakeIconText("Cancel", "fm-exit.png", 12, 5), Style = (Style)FindResource("FmBtn"), Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(14, 5, 14, 5) };
            btnCancel.Click += (_, _) => dlg.Close();
            var btnOk = new Button { Content = EmptyStateCard.MakeIconText("OK", "fm-run.png", 12, 5), Style = (Style)FindResource("FmAccentBtn"), Padding = new Thickness(16, 5, 16, 5) };
            btnOk.Click += (_, _) => { result = pb.Password; dlg.Close(); };

            pb.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { result = pb.Password; dlg.Close(); }
                else if (e.Key == Key.Escape) dlg.Close();
            };

            btnRow.Children.Add(btnCancel);
            btnRow.Children.Add(btnOk);
            sp.Children.Add(btnRow);
            root.Child = sp;
            dlg.Content = root;
            dlg.Loaded += (_, _) => pb.Focus();
            dlg.ShowDialog();
            return result;
        }

        #endregion

        #region Prompt & Conflict Dialogs

        private ConflictChoice PromptConflict(string fileName, string srcPath, string destPath, out bool applyAll)
        {
            bool all = false;
            ConflictChoice choice = ConflictChoice.Skip;

            bool classic = ThemeEngine.IsClassicRetroMode;
            var dlg = new Window
            {
                Title = "File conflict",
                Width = 540,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this
            };

            var root = new Border
            {
                CornerRadius = new CornerRadius(classic ? 0 : 14),
                Background = ThemeEngine.PanelBgBrush,
                BorderBrush = classic ? ThemeEngine.TextBrush : ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(classic ? 2 : 1),
                Padding = new Thickness(22),
                Margin = new Thickness(12),
                Effect = classic ? ThemeEngine.CreateClassicShadowEffect() : new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 8, Opacity = 0.42 }
            };

            var sp = new StackPanel();
            var hdr = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            hdr.Children.Add(new TextBlock { Text = "File conflict", FontSize = 22.5, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush });
            var closeX = EmptyStateCard.MakeIcon("fm-close.png", 12);
            closeX.HorizontalAlignment = HorizontalAlignment.Right;
            closeX.VerticalAlignment = VerticalAlignment.Center;
            closeX.Cursor = Cursors.Hand;
            closeX.ToolTip = "Close";
            closeX.MouseLeftButtonUp += (_, _) => { choice = ConflictChoice.Skip; dlg.Close(); };
            hdr.Children.Add(closeX);
            sp.Children.Add(hdr);
            sp.Children.Add(new TextBlock
            {
                Text = $"The destination already contains {fileName}.",
                FontSize = 16.25,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 0, 0, 14)
            });

            Border MakeInfoCard(string label, string path)
            {
                string sz = "Folder";
                string mod = "—";
                try
                {
                    if (File.Exists(path))
                    {
                        var fi = new FileInfo(path);
                        sz = FormatSize(fi.Length);
                        mod = fi.LastWriteTime.ToString("g");
                    }
                    else if (Directory.Exists(path))
                    {
                        mod = new DirectoryInfo(path).LastWriteTime.ToString("g");
                    }
                }
                catch { }
                return new Border
                {
                    Background = ThemeEngine.SurfaceBrush,
                    BorderBrush = ThemeEngine.BorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(classic ? 0 : 8),
                    Padding = new Thickness(14, 12, 14, 12),
                    Child = new StackPanel
                    {
                        Children =
                        {
                            new TextBlock { Text = label, FontSize = 14.375, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextSecondaryBrush },
                            new TextBlock { Text = sz, FontSize = 21.25, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, Margin = new Thickness(0, 4, 0, 4) },
                            new TextBlock { Text = mod, FontSize = 14.375, Foreground = ThemeEngine.TextSecondaryBrush }
                        }
                    }
                };
            }

            var compareGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 14) };
            var incomingCard = MakeInfoCard("Incoming file", srcPath);
            incomingCard.Margin = new Thickness(0, 0, 6, 0);
            var existingCard = MakeInfoCard("Existing file", destPath);
            existingCard.Margin = new Thickness(6, 0, 0, 0);
            compareGrid.Children.Add(incomingCard);
            compareGrid.Children.Add(existingCard);
            sp.Children.Add(compareGrid);

            var chkAll = new CheckBox
            {
                Content = "Apply to all remaining conflicts",
                Foreground = ThemeEngine.TextBrush,
                FontSize = 15,
                Margin = new Thickness(0, 0, 0, 16)
            };
            sp.Children.Add(chkAll);

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            Button MakeAction(string lbl, ConflictChoice c, bool accent = false)
            {
                var b = new Button
                {
                    Content = lbl,
                    Style = (Style)FindResource(accent ? "FmAccentBtn" : "FmBtn"),
                    MinWidth = 100,
                    Padding = new Thickness(14, 7, 14, 7),
                    Margin = new Thickness(8, 0, 0, 0)
                };
                b.Click += (_, _) => { choice = c; all = chkAll.IsChecked == true; dlg.Close(); };
                return b;
            }
            row.Children.Add(MakeAction("Skip", ConflictChoice.Skip));
            row.Children.Add(MakeAction("Keep both", ConflictChoice.KeepBoth));
            row.Children.Add(MakeAction("Replace", ConflictChoice.Replace, accent: true));

            sp.Children.Add(row);
            root.Child = sp;
            dlg.Content = root;
            dlg.ShowDialog();
            applyAll = all;
            return choice;
        }

        private string? PromptText(string title, string label, string defaultValue)
        {
            var dlg = new Window
            {
                Title = title,
                Width = 390,
                Height = 165,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this
            };

            var root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 6 : 12),
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(ThemeEngine.IsClassicRetroMode ? 2 : 1.2),
                Padding = new Thickness(16),
                Effect = ThemeEngine.IsClassicRetroMode ? ThemeEngine.CreateClassicShadowEffect() : null
            };

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 17.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextBrush,
                Margin = new Thickness(0, 0, 0, 6)
            });
            sp.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 15,
                Foreground = ThemeEngine.TextSecondaryBrush,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var tb = new TextBox
            {
                Text = defaultValue,
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                CaretBrush = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5),
                FontSize = 15.625
            };
            sp.Children.Add(tb);

            string? result = null;
            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var btnCancel = new Button
            {
                Content = "Cancel",
                Style = (Style)FindResource("FmBtn"),
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(14, 5, 14, 5)
            };
            btnCancel.Click += (_, _) => dlg.Close();
            var btnOk = new Button
            {
                Content = "OK",
                Style = (Style)FindResource("FmAccentBtn"),
                Padding = new Thickness(16, 5, 16, 5)
            };
            btnOk.Click += (_, _) => { result = tb.Text; dlg.Close(); };

            tb.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { result = tb.Text; dlg.Close(); }
                else if (e.Key == Key.Escape) dlg.Close();
            };

            btnRow.Children.Add(btnCancel);
            btnRow.Children.Add(btnOk);
            sp.Children.Add(btnRow);
            root.Child = sp;
            dlg.Content = root;
            dlg.Loaded += (_, _) => { tb.Focus(); tb.SelectAll(); };
            dlg.ShowDialog();
            return result;
        }

        #endregion

        #region UI Events & Context Menu

        private Rect GetSafeShellBounds()
        {
            var wa = ContentAwareWindowHelper.GetWorkAreaDip(this);
            var cfg = ConfigService.Current;
            bool onPrimary = true;
            try
            {
                IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                    onPrimary = System.Windows.Forms.Screen.FromHandle(hwnd).Primary;
            }
            catch { }

            double topBarH = onPrimary
                ? (Win32ShellService.CurrentTopBarHeightDip > 0 ? Win32ShellService.CurrentTopBarHeightDip : (cfg.CompactTopBar ? 68 : 80))
                : 34;
            double safeTop = onPrimary ? Math.Max(wa.Top + 4, topBarH + 6) : wa.Top + topBarH + 6;
            double dockReserve = (onPrimary && !cfg.AutoHideDock) ? (cfg.DockIconSize + 38) : 8;
            double safeBottom = Math.Max(safeTop + 360, wa.Bottom - dockReserve);
            return new Rect(wa.Left + 4, safeTop, Math.Max(600, wa.Width - 8), Math.Max(360, safeBottom - safeTop));
        }

        private void ClampWindowToSafeBounds()
        {
            if (_isClampingBounds) return;
            _isClampingBounds = true;
            try
            {
                var safe = GetSafeShellBounds();
                if (Width > safe.Width) Width = safe.Width;
                if (Height > safe.Height) Height = safe.Height;
                if (Left < safe.Left) Left = safe.Left;
                if (Left + Width > safe.Right) Left = Math.Max(safe.Left, safe.Right - Width);
                if (Top < safe.Top) Top = safe.Top;
                if (Top + Height > safe.Bottom) Top = Math.Max(safe.Top, safe.Bottom - Height);
            }
            finally
            {
                _isClampingBounds = false;
            }
        }

        private void ToggleMaximize()
        {
            var safe = GetSafeShellBounds();
            if (_isSoftMaximized)
            {
                SetSoftMaximized(false);
                if (_restoreBounds.Width >= MinWidth && _restoreBounds.Height >= MinHeight)
                {
                    Left = _restoreBounds.Left;
                    Top = _restoreBounds.Top;
                    Width = _restoreBounds.Width;
                    Height = _restoreBounds.Height;
                }
                OuterShell.Margin = new Thickness(4);
                IconMax.Source = LoadFmIcon("fm-maximize.png");
                ClampWindowToSafeBounds();
            }
            else
            {
                _restoreBounds = new Rect(Left, Top, Width, Height);
                SetSoftMaximized(true);
                WindowState = WindowState.Normal;
                Left = safe.Left;
                Top = safe.Top;
                Width = safe.Width;
                Height = safe.Height;
                OuterShell.Margin = new Thickness(0);
                IconMax.Source = LoadFmIcon("fm-restore-win.png");
            }
        }

        private void ApplySafeBoundsForState()
        {
            if (WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
                if (!_isSoftMaximized) ToggleMaximize();
                return;
            }
            var safe = GetSafeShellBounds();
            MaxWidth = safe.Width;
            MaxHeight = safe.Height;
            if (!_isSoftMaximized)
            {
                OuterShell.Margin = new Thickness(4);
                IconMax.Source = LoadFmIcon("fm-maximize.png");
                ClampWindowToSafeBounds();
            }
        }

        private Point? _pendingTitleDrag;

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ExplorerBadge.IsMouseOver || TabStripPanel.IsMouseOver ||
                FindAncestor<System.Windows.Controls.Primitives.ButtonBase>(e.OriginalSource as DependencyObject) != null ||
                FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(e.OriginalSource as DependencyObject) != null) return;
            e.Handled = true;
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                return;
            }
            if (e.ButtonState == MouseButtonState.Pressed && TitleBar.CaptureMouse())
                _pendingTitleDrag = e.GetPosition(this);
        }

        private void TitleBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _pendingTitleDrag = null;
            if (TitleBar.IsMouseCaptured) TitleBar.ReleaseMouseCapture();
        }

        private void TitleBar_MouseMove(object sender, MouseEventArgs e)
        {
            if (!TitleBar.IsMouseCaptured || _pendingTitleDrag is not Point start) return;
            Point position = e.GetPosition(this);
            if (e.LeftButton == MouseButtonState.Pressed &&
                Math.Abs(position.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(position.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _pendingTitleDrag = null;
            TitleBar.ReleaseMouseCapture();
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                if (WindowState == WindowState.Maximized || _isSoftMaximized)
                {
                    var src = PresentationSource.FromVisual(this);
                    double sx = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                    double sy = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
                    Point clickPos = e.GetPosition(this);
                    Point mouseScreenPx = PointToScreen(clickPos);
                    double mouseDipX = mouseScreenPx.X / sx;
                    double mouseDipY = mouseScreenPx.Y / sy;
                    double ratioX = Math.Clamp(clickPos.X / Math.Max(1, ActualWidth), 0.1, 0.9);

                    SetSoftMaximized(false);
                    WindowState = WindowState.Normal;
                    OuterShell.Margin = new Thickness(4);
                    IconMax.Source = LoadFmIcon("fm-maximize.png");
                    if (_restoreBounds.Width >= MinWidth && _restoreBounds.Height >= MinHeight)
                    {
                        Width = _restoreBounds.Width;
                        Height = _restoreBounds.Height;
                    }
                    Left = mouseDipX - (Width * ratioX);
                    Top = Math.Max(GetSafeShellBounds().Top, mouseDipY - clickPos.Y);
                }
                try { DragMove(); } catch { }
            }
        }

        private void BtnMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void BtnMax_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        private void ToggleMaximizePlaceholder() { }

        private void BtnReplaceExplorer_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var cfg = ConfigService.Current;
            cfg.ReplaceWindowsExplorer = !cfg.ReplaceWindowsExplorer;
            ConfigService.Save();
            Win32ShellService.SetAsDefaultFileManager(cfg.ReplaceWindowsExplorer);
            UpdateExplorerBadge();
            NotificationService.AddToast("Smart DE Files",
                cfg.ReplaceWindowsExplorer ? "Windows Explorer Replaced" : "Windows Explorer Restored",
                cfg.ReplaceWindowsExplorer
                    ? "Smart DE Files is now the default folder & drive manager."
                    : "Standard Windows Explorer has been restored.");
        }

        private void BtnNewTab_Click(object sender, RoutedEventArgs e) =>
            AddNewTab(CurrentTab.CurrentPath, selectAfter: true);

        private void BtnBack_Click(object sender, RoutedEventArgs e)
        {
            var tab = CurrentTab;
            if (tab.BackStack.Count == 0) return;
            tab.ForwardStack.Push(tab.CurrentPath);
            tab.CurrentPath = tab.BackStack.Pop();
            LoadDirectory(tab.CurrentPath);
            RenderTabs();
        }

        private void BtnForward_Click(object sender, RoutedEventArgs e)
        {
            var tab = CurrentTab;
            if (tab.ForwardStack.Count == 0) return;
            tab.BackStack.Push(tab.CurrentPath);
            tab.CurrentPath = tab.ForwardStack.Pop();
            LoadDirectory(tab.CurrentPath);
            RenderTabs();
        }

        private void BtnBack_RightClick(object sender, MouseButtonEventArgs e) => ShowHistoryMenu(BtnBack, isBack: true, e);
        private void BtnForward_RightClick(object sender, MouseButtonEventArgs e) => ShowHistoryMenu(BtnForward, isBack: false, e);

        private void ShowHistoryMenu(Button anchor, bool isBack, MouseButtonEventArgs e)
        {
            var tab = CurrentTab;
            var stack = isBack ? tab.BackStack : tab.ForwardStack;
            if (stack.Count == 0) return;

            var menu = new ContextMenu();
            int steps = 0;
            foreach (var p in stack.Take(12))
            {
                steps++;
                int jump = steps;
                menu.Items.Add(MakeMenuItem(p, (_, _) =>
                {
                    for (int i = 0; i < jump; i++)
                    {
                        if (isBack)
                        {
                            tab.ForwardStack.Push(tab.CurrentPath);
                            tab.CurrentPath = tab.BackStack.Pop();
                        }
                        else
                        {
                            tab.BackStack.Push(tab.CurrentPath);
                            tab.CurrentPath = tab.ForwardStack.Pop();
                        }
                    }
                    LoadDirectory(tab.CurrentPath);
                    RenderTabs();
                }, "fm-folder.png"));
            }
            menu.PlacementTarget = anchor;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void BtnUp_Click(object sender, RoutedEventArgs e)
        {
            string cur = CurrentTab.CurrentPath;
            if (cur == ThisPcPath) return;
            if (cur == RecycleBinPath || cur.StartsWith(TagPrefix, StringComparison.Ordinal) || cur.StartsWith(SmartPrefix, StringComparison.Ordinal)) { NavigateTo(ThisPcPath); return; }
            if (cur.StartsWith(ZipPrefix, StringComparison.Ordinal))
            {
                var split = cur.Substring(ZipPrefix.Length).Split('|');
                string zipPath = split[0];
                string inner = split.Length > 1 ? split[1].TrimEnd('/') : "";
                if (string.IsNullOrEmpty(inner))
                {
                    NavigateTo(Path.GetDirectoryName(zipPath) ?? ThisPcPath);
                }
                else
                {
                    int slash = inner.LastIndexOf('/');
                    string parentInner = slash > 0 ? inner.Substring(0, slash + 1) : "";
                    NavigateTo($"{ZipPrefix}{zipPath}|{parentInner}");
                }
                return;
            }
            var parent = Directory.GetParent(cur.TrimEnd('\\'));
            NavigateTo(parent != null ? parent.FullName : ThisPcPath);
        }

        private void BtnRefresh_Click(object sender, RoutedEventArgs e) => RefreshCurrentFolder(keepSelection: true);

        private void BreadcrumbArea_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (FindAncestor<Button>(e.OriginalSource as DependencyObject) == null)
                EnterAddressEditMode();
        }

        private void BreadcrumbArea_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            var menu = new ContextMenu();
            string cur = CurrentTab.CurrentPath switch
            {
                ThisPcPath => "This PC",
                RecycleBinPath => "Recycle Bin",
                _ => CurrentTab.CurrentPath
            };

            menu.Items.Add(MakeMenuItem("Copy address", (_, _) => ClipboardService.CopyToClipboard(cur), "fm-copy.png"));
            menu.Items.Add(MakeMenuItem("Copy address as quoted path (Ctrl+Shift+C)", (_, _) => CopyAsPath(true), "fm-copy.png"));
            menu.Items.Add(MakeMenuItem("Edit address (Ctrl+L)", (_, _) => EnterAddressEditMode(), "fm-rename.png"));

            if (SafeClipboardContainsText())
            {
                string clip = SafeClipboardGetText().Trim().Trim('"');
                if (!string.IsNullOrEmpty(clip))
                {
                    menu.Items.Add(MakeMenuItem("Paste and go", (_, _) =>
                    {
                        if (Directory.Exists(clip)) NavigateTo(clip);
                        else if (File.Exists(clip)) Win32ShellService.Launch(clip);
                        else NotificationService.AddToast("Smart DE Files", "Path Not Found", clip);
                    }, "fm-paste.png"));
                }
            }

            menu.PlacementTarget = BreadcrumbScroll;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void BtnCopyPath_Click(object sender, RoutedEventArgs e)
        {
            string cur = CurrentTab.CurrentPath switch
            {
                ThisPcPath => "This PC",
                RecycleBinPath => "Recycle Bin",
                _ => CurrentTab.CurrentPath
            };
            ClipboardService.CopyToClipboard(cur);
            TxtStatusLeft.Text = $"Copied: {cur}";
        }

        private void BtnEditPath_Click(object sender, RoutedEventArgs e) => EnterAddressEditMode();

        private void EnterAddressEditMode()
        {
            BreadcrumbScroll.Visibility = Visibility.Collapsed;
            TxtAddress.Visibility = Visibility.Visible;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                TxtAddress.Focus();
                TxtAddress.SelectAll();
            }));
        }

        private void ExitAddressEditMode()
        {
            TxtAddress.Visibility = Visibility.Collapsed;
            BreadcrumbScroll.Visibility = Visibility.Visible;
        }

        private void TxtAddress_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                string input = (TxtAddress.Text ?? "").Trim().Trim('"');
                ExitAddressEditMode();
                if (string.Equals(input, "This PC", StringComparison.OrdinalIgnoreCase))
                    NavigateTo(ThisPcPath);
                else if (string.Equals(input, "Recycle Bin", StringComparison.OrdinalIgnoreCase))
                    NavigateTo(RecycleBinPath);
                else if (Directory.Exists(input))
                    NavigateTo(input);
                else if (File.Exists(input))
                    Win32ShellService.Launch(input);
                else
                    NotificationService.AddToast("Smart DE Files", "Path Not Found", input);
            }
            else if (e.Key == Key.Escape)
            {
                ExitAddressEditMode();
            }
        }

        private void TxtAddress_LostFocus(object sender, RoutedEventArgs e) => ExitAddressEditMode();

        private void BtnBookmark_Click(object sender, RoutedEventArgs e) => TogglePinFolder(CurrentTab.CurrentPath);

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            bool empty = string.IsNullOrEmpty(TxtSearch.Text);
            TxtSearchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            BtnClearSearch.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;

            if (_contentSearch && !empty && CurrentTab.CurrentPath is not (ThisPcPath or RecycleBinPath) &&
                !CurrentTab.CurrentPath.StartsWith(ZipPrefix) && !CurrentTab.CurrentPath.StartsWith(TagPrefix))
            {
                _ = RunContentSearchAsync(CurrentTab.CurrentPath, TxtSearch.Text.Trim());
                return;
            }
            if (_deepSearch && !empty && CurrentTab.CurrentPath is not (ThisPcPath or RecycleBinPath))
            {
                _ = RunDeepSearchAsync(CurrentTab.CurrentPath, TxtSearch.Text.Trim());
                return;
            }
            _searchCts?.Cancel();
            foreach (var entry in _allEntries) ApplyTagDisplay(entry);

            ApplySortAndFilter();
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            _searchCts?.Cancel();
            TxtSearch.Text = string.Empty;
            if (_deepSearch || _contentSearch) LoadDirectory(CurrentTab.CurrentPath);
        }

        private void BtnDeepSearch_Click(object sender, RoutedEventArgs e)
        {
            _deepSearch = !_deepSearch;
            if (_deepSearch && _contentSearch)
            {
                _contentSearch = false;
                BtnContentSearch.BorderBrush = ThemeEngine.BorderBrush;
                BtnContentSearch.Background = Brushes.Transparent;
                BtnContentSearch.Foreground = ThemeEngine.TextBrush;
            }
            BtnDeepSearch.BorderBrush = _deepSearch ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
            BtnDeepSearch.Background = _deepSearch ? ThemeEngine.AccentBrush : Brushes.Transparent;
            BtnDeepSearch.Foreground = _deepSearch ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;

            string q = (TxtSearch.Text ?? "").Trim();
            bool isRealDir = CurrentTab.CurrentPath is not (ThisPcPath or RecycleBinPath) &&
                             !CurrentTab.CurrentPath.StartsWith(ZipPrefix) &&
                             !CurrentTab.CurrentPath.StartsWith(TagPrefix) &&
                             !CurrentTab.CurrentPath.StartsWith(SmartPrefix);
            if (_deepSearch && !string.IsNullOrEmpty(q) && isRealDir)
                _ = RunDeepSearchAsync(CurrentTab.CurrentPath, q);
            else
                LoadDirectory(CurrentTab.CurrentPath);
        }

        private void BtnContentSearch_Click(object sender, RoutedEventArgs e)
        {
            _contentSearch = !_contentSearch;
            if (_contentSearch && _deepSearch)
            {
                _deepSearch = false;
                BtnDeepSearch.BorderBrush = ThemeEngine.BorderBrush;
                BtnDeepSearch.Background = Brushes.Transparent;
                BtnDeepSearch.Foreground = ThemeEngine.TextBrush;
            }
            BtnContentSearch.BorderBrush = _contentSearch ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
            BtnContentSearch.Background = _contentSearch ? ThemeEngine.AccentBrush : Brushes.Transparent;
            BtnContentSearch.Foreground = _contentSearch ? ThemeEngine.ContrastOnAccentBrush : ThemeEngine.TextBrush;

            string q = (TxtSearch.Text ?? "").Trim();
            bool isRealDir = CurrentTab.CurrentPath is not (ThisPcPath or RecycleBinPath) &&
                             !CurrentTab.CurrentPath.StartsWith(ZipPrefix) &&
                             !CurrentTab.CurrentPath.StartsWith(TagPrefix) &&
                             !CurrentTab.CurrentPath.StartsWith(SmartPrefix);
            if (_contentSearch && !string.IsNullOrEmpty(q) && isRealDir)
                _ = RunContentSearchAsync(CurrentTab.CurrentPath, q);
            else
                LoadDirectory(CurrentTab.CurrentPath);
        }

        private CancellationToken ResetSearchCts()
        {
            var next = new CancellationTokenSource();
            var prev = System.Threading.Interlocked.Exchange(ref _searchCts, next);
            if (prev != null)
            {
                try { prev.Cancel(); } catch { }
                try { prev.Dispose(); } catch { }
            }
            return next.Token;
        }

        private async Task RunContentSearchAsync(string rootPath, string query)
        {
            var ct = ResetSearchCts();
            TxtStatusLeft.Text = $"Searching inside files for \"{query}\"...";

            try
            {
                var found = await Task.Run(() =>
                {
                    var results = new List<FileItemEntry>();
                    var opts = new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        RecurseSubdirectories = true,
                        AttributesToSkip = _showHidden ? FileAttributes.None : (FileAttributes.Hidden | FileAttributes.System)
                    };
                    foreach (var file in new DirectoryInfo(rootPath).EnumerateFiles("*", opts))
                    {
                        if (ct.IsCancellationRequested) break;
                        string ext = file.Extension.ToLowerInvariant();
                        if (file.Length > 2 * 1024 * 1024 ||
                            ext is not (".txt" or ".md" or ".json" or ".xml" or ".xaml" or ".cs" or ".py" or ".js" or ".ts" or ".css" or ".html" or ".log" or ".ini" or ".csv" or ".ps1" or ".bat" or ".yml" or ".yaml"))
                            continue;

                        try
                        {
                            int lineNo = 0;
                            foreach (var line in File.ReadLines(file.FullName))
                            {
                                lineNo++;
                                if (line.Contains(query, StringComparison.OrdinalIgnoreCase))
                                {
                                    string snippet = line.Trim();
                                    if (snippet.Length > 48) snippet = snippet.Substring(0, 48) + "…";
                                    results.Add(new FileItemEntry
                                    {
                                        Name = $"{file.Name}  ({Path.GetRelativePath(rootPath, file.DirectoryName ?? rootPath)})",
                                        FullPath = file.FullName,
                                        IsDirectory = false,
                                        SizeBytes = file.Length,
                                        DateModified = file.LastWriteTime,
                                        DateModifiedText = file.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                                        TypeText = $"Line {lineNo}: {snippet}",
                                        SizeText = FormatSize(file.Length),
                                        IconSize = _gridIconSize,
                                        Icon = GetFastIcon(file.FullName, isDirectory: false)
                                    });
                                    break;
                                }
                            }
                        }
                        catch { }
                        if (results.Count >= 250) break;
                    }
                    return results;
                }, ct);

                if (ct.IsCancellationRequested) return;
                DetailsList.ItemsSource = found;
                GridIconsList.ItemsSource = found;
                EmptyStatePanel.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                TxtStatusLeft.Text = $"Content matches: {found.Count}" + (found.Count >= 250 ? " (capped at 250)" : "");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { TxtStatusLeft.Text = $"Content search error: {ex.Message}"; }
        }

        private async Task RunDeepSearchAsync(string rootPath, string query)
        {
            var ct = ResetSearchCts();
            TxtStatusLeft.Text = $"Searching subfolders for \"{query}\"...";

            try
            {
                var found = await Task.Run(() =>
                {
                    var results = new List<FileItemEntry>();
                    var opts = new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        RecurseSubdirectories = true,
                        AttributesToSkip = _showHidden ? FileAttributes.None : (FileAttributes.Hidden | FileAttributes.System)
                    };
                    foreach (var file in new DirectoryInfo(rootPath).EnumerateFiles("*", opts))
                    {
                        if (ct.IsCancellationRequested) break;
                        if (!file.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                        string ext = file.Extension.TrimStart('.').ToUpperInvariant();
                        results.Add(new FileItemEntry
                        {
                            Name = $"{file.Name}  ({Path.GetRelativePath(rootPath, file.DirectoryName ?? rootPath)})",
                            FullPath = file.FullName,
                            IsDirectory = false,
                            SizeBytes = file.Length,
                            DateModified = file.LastWriteTime,
                            DateModifiedText = file.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                            TypeText = string.IsNullOrEmpty(ext) ? "File" : $"{ext} File",
                            SizeText = FormatSize(file.Length),
                            IconSize = _gridIconSize,
                            Icon = GetFastIcon(file.FullName, isDirectory: false)
                        });
                        if (results.Count >= 500) break;
                    }
                    return results;
                }, ct);

                if (ct.IsCancellationRequested) return;
                DetailsList.ItemsSource = found;
                GridIconsList.ItemsSource = found;
                EmptyStatePanel.Visibility = found.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                TxtStatusLeft.Text = $"Search: {found.Count} match(es)" + (found.Count >= 500 ? " (capped at 500)" : "");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                TxtStatusLeft.Text = $"Search error: {ex.Message}";
            }
        }

        private void SetSortMode(string mode)
        {
            _sortMode = mode;
            TxtSortBtn.Text = mode switch
            {
                "NameDesc" => "Sort: Name ↓",
                "DateDesc" => "Sort: Date ↓",
                "DateAsc" => "Sort: Date ↑",
                "SizeDesc" => "Sort: Size ↓",
                "SizeAsc" => "Sort: Size ↑",
                "TypeAsc" => "Sort: Type ↑",
                _ => "Sort: Name ↑"
            };
            foreach (var entry in _allEntries) ApplyTagDisplay(entry);

            ApplySortAndFilter();
        }

        private void BtnSort_Click(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu();
            menu.Items.Add(MakeMenuItem("Name (A → Z)", (_, _) => SetSortMode("NameAsc"), "fm-arrow-up.png"));
            menu.Items.Add(MakeMenuItem("Name (Z → A)", (_, _) => SetSortMode("NameDesc"), "fm-arrow-down.png"));
            menu.Items.Add(MakeMenuItem("Date Modified (Newest)", (_, _) => SetSortMode("DateDesc"), "fm-clock.png"));
            menu.Items.Add(MakeMenuItem("Date Modified (Oldest)", (_, _) => SetSortMode("DateAsc"), "fm-clock.png"));
            menu.Items.Add(MakeMenuItem("Size (Largest)", (_, _) => SetSortMode("SizeDesc"), "fm-layers.png"));
            menu.Items.Add(MakeMenuItem("Type", (_, _) => SetSortMode("TypeAsc"), "fm-props.png"));
            menu.PlacementTarget = BtnSort;
            menu.IsOpen = true;
        }

        private void DetailsList_HeaderClick(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is not GridViewColumnHeader hdr || hdr.Content == null) return;
            string col = hdr.Content.ToString() ?? "";
            string next = col switch
            {
                "Name" => _sortMode == "NameAsc" ? "NameDesc" : "NameAsc",
                "Date Modified" => _sortMode == "DateDesc" ? "DateAsc" : "DateDesc",
                "Type" => "TypeAsc",
                "Size" => _sortMode == "SizeDesc" ? "SizeAsc" : "SizeDesc",
                _ => _sortMode
            };
            SetSortMode(next);
        }

        private void SliderIconSize_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsLoaded) return;
            _gridIconSize = Math.Round(e.NewValue);
            var list = (GridIconsList.ItemsSource as IEnumerable<FileItemEntry>) ?? _allEntries;
            foreach (var item in list) item.IconSize = _gridIconSize;
        }

        private void BtnViewMode_Click(object sender, RoutedEventArgs e)
        {
            bool toGrid = !_isGridView;
            SyncSelectionBetweenViews(toGrid);
            _isGridView = toGrid;
            DetailsList.Visibility = _isGridView ? Visibility.Collapsed : Visibility.Visible;
            GridIconsList.Visibility = _isGridView ? Visibility.Visible : Visibility.Collapsed;
            SliderIconSize.Visibility = _isGridView ? Visibility.Visible : Visibility.Collapsed;
            IconViewMode.Source = LoadFmIcon(_isGridView ? "fm-grid.png" : "fm-list.png");
            TxtViewModeBtn.Text = _isGridView ? "Grid" : "Details";
            if (_isGridView) _ = LoadGridThumbnailsAsync();
        }

        private void BtnHidden_Click(object sender, RoutedEventArgs e)
        {
            _showHidden = !_showHidden;
            BtnHidden.BorderBrush = _showHidden ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
            RefreshCurrentFolder(keepSelection: true);
        }

        private void BtnPreviewToggle_Click(object sender, RoutedEventArgs e)
        {
            _showPreview = !_showPreview;
            PreviewCol.Width = _showPreview ? new GridLength(250) : new GridLength(0);
            BtnPreviewToggle.BorderBrush = _showPreview ? ThemeEngine.AccentBrush : ThemeEngine.BorderBrush;
            UpdatePreview(GetSelectedEntries().FirstOrDefault());
        }

        private void BtnNewFolder_Click(object sender, RoutedEventArgs e) => CreateNewFolder();
        private void BtnNewFile_Click(object sender, RoutedEventArgs e) => CreateNewTextFile();
        private void BtnCut_Click(object sender, RoutedEventArgs e) => CopySelectionToClipboard(cut: true);
        private void BtnCopy_Click(object sender, RoutedEventArgs e) => CopySelectionToClipboard(cut: false);
        private void BtnPaste_Click(object sender, RoutedEventArgs e) => PasteFromClipboard();
        private void BtnRename_Click(object sender, RoutedEventArgs e) => RenameSelected();
        private void BtnDelete_Click(object sender, RoutedEventArgs e) =>
            DeleteSelected((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift);
        private void BtnZip_Click(object sender, RoutedEventArgs e) => ZipOrExtractSelected();
        private void BtnEncrypt_Click(object sender, RoutedEventArgs e) => EncryptOrDecryptSelected();

        private void OpenQuickLookForPath(string path)
        {
            if (Application.Current is App app && !_isStandalone)
            {
                app.OpenQuickLook(path);
                return;
            }
            if (_standaloneQuickLook == null || !_standaloneQuickLook.IsLoaded)
            {
                _standaloneQuickLook = new QuickLookWindow(isSingleton: false);
                _standaloneQuickLook.Closed += (_, _) => _standaloneQuickLook = null;
            }
            _standaloneQuickLook.PreviewPath(path);
        }

        private void BtnQuickLook_Click(object sender, RoutedEventArgs e)
        {
            var sel = GetSelectedEntries().FirstOrDefault(s => !s.IsDrive);
            if (sel == null) return;
            OpenQuickLookForPath(sel.FullPath);
        }

        private void BtnBatchRename_Click(object sender, RoutedEventArgs e)
        {
            if (Application.Current is App app && !_isStandalone)
            {
                app.OpenBatchRename();
                return;
            }
            if (_standaloneBatchRename == null || !_standaloneBatchRename.IsLoaded)
            {
                _standaloneBatchRename = new BatchRenameWindow(isSingleton: false);
                _standaloneBatchRename.Closed += (_, _) => _standaloneBatchRename = null;
            }
            _standaloneBatchRename.OpenWindow();
        }

        private void BtnTerminal_Click(object sender, RoutedEventArgs e)
        {
            string dir = CurrentTab.CurrentPath is ThisPcPath or RecycleBinPath
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : CurrentTab.CurrentPath;
            try { using var _ = Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{dir}\"") { UseShellExecute = true }); }
            catch { Win32ShellService.Launch("powershell.exe", $"-NoExit -Command \"Set-Location -LiteralPath '{dir.Replace("'", "''")}'\""); }
        }

        private void BtnProps_Click(object sender, RoutedEventArgs e)
        {
            var sel = GetSelectedEntries().FirstOrDefault();
            string target = sel != null ? sel.FullPath : CurrentTab.CurrentPath;
            if (target is not (ThisPcPath or RecycleBinPath)) Win32ShellService.ShowFileProperties(target);
        }

        private void BtnSelOpen_Click(object sender, RoutedEventArgs e) => OpenSelectedItems(false);
        private void BtnSelCopyPath_Click(object sender, RoutedEventArgs e) => CopyAsPath(false);
        private void BtnSelDup_Click(object sender, RoutedEventArgs e) => DuplicateSelected();
        private void BtnClearSelection_Click(object sender, RoutedEventArgs e)
        {
            DetailsList.SelectedItems.Clear();
            GridIconsList.SelectedItems.Clear();
            foreach (var entry in _allEntries) entry.IsItemSelected = false;
            UpdateSelectionStatus();
            UpdateToolbarStates();
        }

        private void FileView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_renamingEntry != null) return;
            var src = e.OriginalSource as DependencyObject;
            if (FindAncestor<ListViewItem>(src) == null && FindAncestor<ListBoxItem>(src) == null)
                return;
            OpenSelectedItems(inNewTab: false);
        }

        private void FileView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingSelection) return;
            var selSet = GetSelectedEntries().ToHashSet();
            foreach (var entry in _allEntries)
                entry.IsItemSelected = selSet.Contains(entry);
            UpdateSelectionStatus();
            UpdateToolbarStates();
            UpdatePreview(GetSelectedEntries().FirstOrDefault());
        }

        private void ItemCheckBox_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not CheckBox cb || cb.DataContext is not FileItemEntry entry) return;
            e.Handled = true;
            _syncingSelection = true;
            var active = _isGridView ? (System.Collections.IList)GridIconsList.SelectedItems : DetailsList.SelectedItems;
            if (cb.IsChecked == true)
            {
                if (!active.Contains(entry)) active.Add(entry);
                entry.IsItemSelected = true;
            }
            else
            {
                active.Remove(entry);
                entry.IsItemSelected = false;
            }
            _syncingSelection = false;
            UpdateSelectionStatus();
            UpdateToolbarStates();
            UpdatePreview(GetSelectedEntries().FirstOrDefault());
        }

        private FileItemEntry? _lastTextClickItem;
        private DateTime _lastTextClickUtc = DateTime.MinValue;

        private void FileText_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_renamingEntry != null) return;
            if (sender is not FrameworkElement fe || fe.DataContext is not FileItemEntry entry) return;
            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;

            var sel = GetSelectedEntries();
            if (sel.Count == 1 && ReferenceEquals(sel[0], entry) &&
                ReferenceEquals(_lastTextClickItem, entry) &&
                (DateTime.UtcNow - _lastTextClickUtc).TotalMilliseconds is >= 380 and <= 2000 &&
                !entry.IsDrive && !entry.IsRecycleItem)
            {
                _lastTextClickItem = null;
                BeginInlineRename(entry);
                e.Handled = true;
                return;
            }

            _lastTextClickItem = entry;
            _lastTextClickUtc = DateTime.UtcNow;
        }

        private void FileView_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (_renamingEntry != null || TxtSearch.IsFocused || TxtAddress.IsFocused) return;
            if (string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;

            if ((DateTime.UtcNow - _typeAheadLastUtc).TotalMilliseconds > 800)
                _typeAheadBuffer = "";
            _typeAheadLastUtc = DateTime.UtcNow;
            _typeAheadBuffer += e.Text;

            var list = (_isGridView ? GridIconsList.ItemsSource : DetailsList.ItemsSource) as IEnumerable<FileItemEntry>;
            var match = list?.FirstOrDefault(x => x.Name.StartsWith(_typeAheadBuffer, StringComparison.OrdinalIgnoreCase));
            if (match != null) SelectItemByPath(match.FullPath);
        }

        private void SecondaryList_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var src = e.OriginalSource as DependencyObject;
            var lvi = FindAncestor<ListViewItem>(src);
            if (lvi != null) lvi.IsSelected = true;
            else SecondaryList.SelectedItem = null;

            var clickPt = NativeShellContextMenuService.GetCurrentCursorPos();
            if (SecondaryList.SelectedItem is FileItemEntry entry && !entry.IsRecycleItem && !entry.IsZipEntry && !string.IsNullOrWhiteSpace(entry.FullPath))
            {
                Dispatcher.BeginInvoke(() =>
                {
                    var extras = new List<NativeMenuExtraItem>();
                    if (entry.IsDirectory)
                        extras.Add(NativeMenuExtraItem.Item("Open in Left Pane", () => NavigateTo(entry.FullPath)));
                    extras.Add(NativeMenuExtraItem.Item("QuickLook Preview", () => OpenQuickLookForPath(entry.FullPath)));
                    extras.Add(NativeMenuExtraItem.Item("Copy Path", () => ClipboardService.CopyToClipboard($"\"{entry.FullPath}\"")));
                    extras.Add(NativeMenuExtraItem.Item("Refresh Right Pane", () => LoadSecondaryDirectory(_secondaryPath)));
                    if (NativeShellContextMenuService.ShowForItems(this, new[] { entry.FullPath }, extras, clickPt))
                    {
                        LoadSecondaryDirectory(_secondaryPath);
                        return;
                    }
                    ShowFallbackSecondaryMenu();
                });
                return;
            }

            if (Directory.Exists(_secondaryPath))
            {
                Dispatcher.BeginInvoke(() =>
                {
                    var extras = new List<NativeMenuExtraItem>
                    {
                        NativeMenuExtraItem.Item("Refresh Right Pane", () => LoadSecondaryDirectory(_secondaryPath)),
                        NativeMenuExtraItem.Item("Open Right Folder in Left Pane", () => NavigateTo(_secondaryPath))
                    };
                    if (NativeShellContextMenuService.ShowForFolderBackground(this, _secondaryPath, extras, isTrueDesktop: false, screenPt: clickPt))
                    {
                        LoadSecondaryDirectory(_secondaryPath);
                        return;
                    }
                    ShowFallbackSecondaryMenu();
                });
                return;
            }

            ShowFallbackSecondaryMenu();
        }

        private void ShowFallbackSecondaryMenu()
        {
            var menu = new ContextMenu();
            if (SecondaryList.SelectedItem is FileItemEntry entry)
            {
                menu.Items.Add(MakeMenuItem("Open", (_, _) =>
                {
                    if (entry.IsDirectory) LoadSecondaryDirectory(entry.FullPath);
                    else Win32ShellService.Launch(entry.FullPath);
                }, "fm-folder.png"));
                if (entry.IsDirectory)
                    menu.Items.Add(MakeMenuItem("Open in Left Pane", (_, _) => NavigateTo(entry.FullPath), "fm-swap-panes.png"));
                menu.Items.Add(MakeMenuItem("Copy Path", (_, _) => ClipboardService.CopyToClipboard($"\"{entry.FullPath}\""), "fm-copy.png"));
                menu.Items.Add(new Separator());
            }
            menu.Items.Add(MakeMenuItem("Refresh Right Pane", (_, _) => LoadSecondaryDirectory(_secondaryPath), "fm-sync.png"));
            menu.Items.Add(MakeMenuItem("Open Right Folder in Left Pane", (_, _) => NavigateTo(_secondaryPath), "fm-swap-panes.png"));
            menu.PlacementTarget = SecondaryList;
            menu.IsOpen = true;
        }

        private void SecondaryList_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && Directory.Exists(_secondaryPath)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void SecondaryList_Drop(object sender, DragEventArgs e)
        {
            if (!Directory.Exists(_secondaryPath) || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped) return;
            bool move = (e.KeyStates & DragDropKeyStates.ShiftKey) == DragDropKeyStates.ShiftKey;
            _ = TransferToFolderAsync(dropped.ToList(), _secondaryPath, move);
        }

        private void FileView_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragStartPoint = e.GetPosition(this);
            var src = e.OriginalSource as DependencyObject;
            if (FindAncestor<CheckBox>(src) != null)
            {
                _dragStartedOnItem = false;
                return;
            }
            var lvi = FindAncestor<ListViewItem>(src);
            var lbi = FindAncestor<ListBoxItem>(src);
            _dragStartedOnItem = lvi != null || lbi != null;

            if (!_dragStartedOnItem &&
                FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(src) == null &&
                FindAncestor<GridViewColumnHeader>(src) == null &&
                (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0)
            {
                DetailsList.SelectedItems.Clear();
                GridIconsList.SelectedItems.Clear();
            }
        }

        private void FileView_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || !_dragStartedOnItem || _renamingEntry != null)
            {
                if (e.LeftButton != MouseButtonState.Pressed) _dragStartedOnItem = false;
                return;
            }

            Point pos = e.GetPosition(this);
            if (Math.Abs(pos.X - _dragStartPoint.X) < 10 && Math.Abs(pos.Y - _dragStartPoint.Y) < 10) return;

            var sel = GetSelectedEntries().Where(s => !s.IsDrive && !s.IsRecycleItem).Select(s => s.FullPath).ToArray();
            if (sel.Length == 0) return;
            _dragStartedOnItem = false;
            try
            {
                var data = new DataObject(DataFormats.FileDrop, sel);
                DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy | DragDropEffects.Move);
            }
            catch { }
        }

        private void FileArea_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && CurrentTab.CurrentPath is not (ThisPcPath or RecycleBinPath)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void FileArea_Drop(object sender, DragEventArgs e)
        {
            if (CurrentTab.CurrentPath is ThisPcPath or RecycleBinPath || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped) return;

            bool move = (e.KeyStates & DragDropKeyStates.ShiftKey) == DragDropKeyStates.ShiftKey;
            var valid = dropped.Where(src =>
            {
                string? p = Path.GetDirectoryName(src.TrimEnd('\\'));
                return move || !string.Equals(p, CurrentTab.CurrentPath, StringComparison.OrdinalIgnoreCase);
            }).ToList();
            _ = TransferToFolderAsync(valid, CurrentTab.CurrentPath, move);
        }

        private void FileView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var src = e.OriginalSource as DependencyObject;
            var lvi = FindAncestor<ListViewItem>(src);
            var lbi = FindAncestor<ListBoxItem>(src);
            if (lvi != null && !lvi.IsSelected)
            {
                DetailsList.SelectedItems.Clear();
                lvi.IsSelected = true;
            }
            else if (lbi != null && !lbi.IsSelected)
            {
                GridIconsList.SelectedItems.Clear();
                lbi.IsSelected = true;
            }
            else if (lvi == null && lbi == null)
            {
                DetailsList.SelectedItems.Clear();
                GridIconsList.SelectedItems.Clear();
            }
        }

        private void FileView_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe)
            {
                e.Handled = true;
                var sel = GetSelectedEntries();
                var selPaths = sel
                    .Where(s => !s.IsRecycleItem && !s.IsZipEntry && !string.IsNullOrWhiteSpace(s.FullPath))
                    .Select(s => s.FullPath)
                    .ToList();
                string curFolder = CurrentTab.CurrentPath;
                bool isVirtualView = curFolder is ThisPcPath or RecycleBinPath
                    || curFolder.StartsWith("::TAG::", StringComparison.OrdinalIgnoreCase)
                    || curFolder.StartsWith("::SMART::", StringComparison.OrdinalIgnoreCase);

                if (selPaths.Count > 0 || (!isVirtualView && Directory.Exists(curFolder)))
                {
                    var clickPt = NativeShellContextMenuService.GetCurrentCursorPos();
                    Dispatcher.BeginInvoke(() =>
                    {
                        bool shown;
                        if (selPaths.Count > 0)
                        {
                            var extras = BuildSmartDeFileNativeExtras(sel);
                            shown = NativeShellContextMenuService.ShowForItems(this, selPaths, extras, clickPt);
                        }
                        else
                        {
                            var extras = BuildSmartDeFolderBgNativeExtras(curFolder);
                            shown = NativeShellContextMenuService.ShowForFolderBackground(this, curFolder, extras, isTrueDesktop: false, screenPt: clickPt);
                        }

                        if (shown)
                        {
                            RefreshCurrentFolder(keepSelection: true);
                            return;
                        }

                        var fallback = BuildContextMenu();
                        fallback.PlacementTarget = fe;
                        fallback.IsOpen = true;
                    });
                    return;
                }

                var menu = BuildContextMenu();
                menu.PlacementTarget = fe;
                menu.IsOpen = true;
            }
        }

        private List<NativeMenuExtraItem> BuildSmartDeFileNativeExtras(List<FileItemEntry> sel)
        {
            var top = new List<NativeMenuExtraItem>();
            var tools = new List<NativeMenuExtraItem>();
            var first = sel.FirstOrDefault();
            if (first == null) return top;

            if (first.IsDirectory)
            {
                top.Add(NativeMenuExtraItem.Item("Open in New Tab", () => OpenSelectedItems(true)));
                top.Add(NativeMenuExtraItem.Item("Open in New Window", () => new FileManagerWindow(first.FullPath, standalone: true).Show()));
                if (!first.IsDrive)
                {
                    bool isPinned = ConfigService.Current.FileManagerBookmarks.Any(b => string.Equals(b, first.FullPath, StringComparison.OrdinalIgnoreCase));
                    top.Add(NativeMenuExtraItem.Item(isPinned ? "Unpin from Quick Access" : "Pin to Quick Access", () => TogglePinFolder(first.FullPath)));
                    if (ConfigService.Current.EnableWslDesktopIntegration)
                        top.Add(NativeMenuExtraItem.Item("Open in WSL Terminal", () => WslService.LaunchWslTerminalInFolder(first.FullPath)));
                }
            }
            else
            {
                top.Add(NativeMenuExtraItem.Item("QuickLook Preview (Space)", () => BtnQuickLook_Click(this, new RoutedEventArgs())));
                if (!first.IsDrive)
                {
                    bool isFilePinned = ConfigService.Current.FileManagerBookmarks.Any(b => string.Equals(b, first.FullPath, StringComparison.OrdinalIgnoreCase));
                    top.Add(NativeMenuExtraItem.Item(isFilePinned ? "Unpin from Quick Access" : "Pin to Quick Access", () => TogglePinFolder(first.FullPath)));
                }
            }

            if (!first.IsDrive)
            {
                if (first.IsDirectory)
                {
                    tools.Add(NativeMenuExtraItem.Item("Calculate Folder Size", () => CalculateFolderSizeAsync(first)));
                    if (ConfigService.Current.EnableWslDesktopIntegration)
                    {
                        tools.Add(NativeMenuExtraItem.Item("Link Folder into WSL (~)", async () =>
                        {
                            try
                            {
                                var (ok, msg) = await System.Threading.Tasks.Task.Run(() =>
                                {
                                    var distros = WslService.GetDistros().Where(d => !d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)).ToList();
                                    string? target = distros.FirstOrDefault(d => d.IsDefault)?.Name ?? distros.FirstOrDefault()?.Name;
                                    if (string.IsNullOrWhiteSpace(target)) return (false, "No WSL distro found.");
                                    return WslService.CreateWslSymlink(target, first.FullPath);
                                });
                                NotificationService.AddToast("WSL Symlink", ok ? "Folder Linked" : "Link Failed", msg);
                            }
                            catch (Exception ex) { NotificationService.AddToast("WSL Symlink", "Link Failed", ex.Message); }
                        }));
                    }

                    var emojiSub = new[] { "🎵", "🚀", "💼", "🎮", "📸", "🔒", "⭐", "📁" }
                        .Select(em => { string ev = em; return NativeMenuExtraItem.Item(ev, () => SetFolderEmoji(first, ev)); })
                        .ToList();
                    emojiSub.Add(NativeMenuExtraItem.Separator());
                    emojiSub.Add(NativeMenuExtraItem.Item("Clear Emoji", () => SetFolderEmoji(first, null)));
                    tools.Add(NativeMenuExtraItem.Submenu("Folder Emoji Badge", emojiSub));
                    tools.Add(NativeMenuExtraItem.Item("Customize Folder Icon (Emoji Folder Icon)...", () =>
                    {
                        if (Application.Current is App appHost)
                            appHost.OpenEmojiFolderIcon(first.FullPath);
                    }));
                }
                else
                {
                    if (ConfigService.Current.EnableWslDesktopIntegration)
                    {
                        var wslApps = WslService.GetCachedWslAppsNonBlocking().Where(a => !a.IsTerminal).Take(12).ToList();
                        if (wslApps.Count > 0)
                        {
                            var wslSub = wslApps.Select(wa =>
                            {
                                var cap = wa;
                                return NativeMenuExtraItem.Item($"{cap.Name} ({cap.Distro})", () =>
                                {
                                    var (_, wslFile) = WslService.WindowsPathToWsl(first.FullPath);
                                    WslService.LaunchWslApp(cap.Distro, $"{cap.Exec} \"{wslFile}\"", isTerminal: false);
                                });
                            }).ToList();
                            tools.Add(NativeMenuExtraItem.Submenu("Open in WSL Linux App", wslSub));
                        }
                    }

                    tools.Add(NativeMenuExtraItem.Item(
                        first.FullPath.EndsWith(".sde", StringComparison.OrdinalIgnoreCase) ? "Decrypt (.sde)" : "Encrypt (AES .sde)",
                        () => EncryptOrDecryptSelected()));
                    tools.Add(NativeMenuExtraItem.Item("Compute SHA-256 Hash", () => ComputeSha256(first.FullPath)));
                    tools.Add(NativeMenuExtraItem.Item("Verify SHA-256 Checksum...", () => _ = VerifyFileChecksumAsync(first.FullPath)));
                    tools.Add(NativeMenuExtraItem.Item("Share via Local Wi-Fi QR...", () => ShareFileViaQr(first.FullPath)));
                    if (sel.Count == 2 && !sel[1].IsDirectory && !sel[1].IsDrive)
                        tools.Add(NativeMenuExtraItem.Item("Compare Files (Line Diff)...", () => CompareTextFiles(sel[0].FullPath, sel[1].FullPath)));
                    if (first.FullPath.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                    {
                        tools.Add(NativeMenuExtraItem.Item("Mount ISO", () => MountOrUnmountIso(first.FullPath, mount: true)));
                        tools.Add(NativeMenuExtraItem.Item("Unmount ISO", () => MountOrUnmountIso(first.FullPath, mount: false)));
                    }
                    else if (first.FullPath.EndsWith(".part001", StringComparison.OrdinalIgnoreCase))
                        tools.Add(NativeMenuExtraItem.Item("Merge Split Parts", () => _ = MergeSplitPartsAsync(first.FullPath)));
                    else
                        tools.Add(NativeMenuExtraItem.Item("Split File (Chunks)...", () => _ = SplitFileAsync(first.FullPath)));

                    var selectedImages = sel.Where(s => !s.IsDirectory && !s.IsDrive &&
                        Path.GetExtension(s.FullPath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp").ToList();
                    if (selectedImages.Count > 0)
                    {
                        var imgSub = new List<NativeMenuExtraItem>
                        {
                            NativeMenuExtraItem.Item("Convert to PNG", () => _ = BatchTransformImagesAsync(selectedImages.Select(x => x.FullPath).ToList(), "png")),
                            NativeMenuExtraItem.Item("Convert to JPG", () => _ = BatchTransformImagesAsync(selectedImages.Select(x => x.FullPath).ToList(), "jpg")),
                            NativeMenuExtraItem.Item("Rotate 90° CW", () => _ = BatchTransformImagesAsync(selectedImages.Select(x => x.FullPath).ToList(), "rotate90")),
                            NativeMenuExtraItem.Item("Resize 50%", () => _ = BatchTransformImagesAsync(selectedImages.Select(x => x.FullPath).ToList(), "resize50")),
                            NativeMenuExtraItem.Separator(),
                            NativeMenuExtraItem.Item("Strip EXIF Metadata", () => _ = StripExifForSelectionAsync(sel))
                        };
                        tools.Add(NativeMenuExtraItem.Submenu(selectedImages.Count > 1 ? $"Image Tools ({selectedImages.Count} files)" : "Image Tools", imgSub));
                    }
                }

                var tagSub = TagColors.Keys
                    .Select(t => { string tn = t; return NativeMenuExtraItem.Item(tn, () => { foreach (var s in sel) SetItemTag(s, tn); }); })
                    .ToList();
                tagSub.Add(NativeMenuExtraItem.Separator());
                tagSub.Add(NativeMenuExtraItem.Item("Clear Tag", () => { foreach (var s in sel) SetItemTag(s, null); }));
                tools.Add(NativeMenuExtraItem.Submenu("Tag", tagSub));

                tools.Add(NativeMenuExtraItem.Separator());
                tools.Add(NativeMenuExtraItem.Item("Duplicate (Ctrl+D)", () => DuplicateSelected()));
                tools.Add(NativeMenuExtraItem.Item("Batch Rename...", () => BtnBatchRename_Click(this, new RoutedEventArgs())));
                tools.Add(NativeMenuExtraItem.Item(
                    !first.IsDirectory && first.FullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "Extract Here (ZIP)" : "Compress to ZIP",
                    () => ZipOrExtractSelected()));
                tools.Add(NativeMenuExtraItem.Item("Set Modified Date...", () => SetModifiedDateForSelection(sel)));
                tools.Add(NativeMenuExtraItem.Item("Copy as Path (Ctrl+Shift+C)", () => CopyAsPath(false)));
                tools.Add(NativeMenuExtraItem.Item("Open in VS Code", () =>
                {
                    try { using var _ = Process.Start(new ProcessStartInfo("code", $"\"{first.FullPath}\"") { UseShellExecute = true }); }
                    catch (Exception ex) { NotificationService.AddToast("VS Code", "Launch Failed", ex.Message); }
                }));
                if (!first.IsDirectory)
                {
                    tools.Add(NativeMenuExtraItem.Separator());
                    tools.Add(NativeMenuExtraItem.Item("Secure Shred (3-Pass Wipe)", () => _ = SecureShredSelectedAsync(sel)));
                }
            }

            if (tools.Count > 0)
                top.Add(NativeMenuExtraItem.Submenu("Smart DE Tools", tools));
            return top;
        }

        private List<NativeMenuExtraItem> BuildSmartDeFolderBgNativeExtras(string curFolder)
        {
            var top = new List<NativeMenuExtraItem>();
            bool isPinned = ConfigService.Current.FileManagerBookmarks.Any(b => string.Equals(b, curFolder, StringComparison.OrdinalIgnoreCase));
            top.Add(NativeMenuExtraItem.Item(isPinned ? "Unpin Folder from Quick Access" : "Pin Folder to Quick Access", () => TogglePinFolder(curFolder)));
            if (ConfigService.Current.EnableWslDesktopIntegration)
                top.Add(NativeMenuExtraItem.Item("Open in WSL Terminal", () => WslService.LaunchWslTerminalInFolder(curFolder)));

            var viewSub = new List<NativeMenuExtraItem>
            {
                NativeMenuExtraItem.Item("Details List", () => { if (_isGridView) BtnViewMode_Click(this, new RoutedEventArgs()); }, isChecked: !_isGridView),
                NativeMenuExtraItem.Item("Large Icons", () => { if (!_isGridView) BtnViewMode_Click(this, new RoutedEventArgs()); }, isChecked: _isGridView),
                NativeMenuExtraItem.Separator(),
                NativeMenuExtraItem.Item("Show Hidden & System Files", () => BtnHidden_Click(this, new RoutedEventArgs()), isChecked: _showHidden),
                NativeMenuExtraItem.Item("Dual-Pane Split View (F3)", () => BtnSplitPane_Click(this, new RoutedEventArgs()), isChecked: _showSplitPane),
                NativeMenuExtraItem.Item("Preview Pane", () => BtnPreviewToggle_Click(this, new RoutedEventArgs()), isChecked: _showPreview)
            };

            var sortSub = new List<NativeMenuExtraItem>
            {
                NativeMenuExtraItem.Item("Name (A → Z)", () => SetSortMode("NameAsc")),
                NativeMenuExtraItem.Item("Name (Z → A)", () => SetSortMode("NameDesc")),
                NativeMenuExtraItem.Item("Date Modified (Newest)", () => SetSortMode("DateDesc")),
                NativeMenuExtraItem.Item("Type", () => SetSortMode("TypeAsc")),
                NativeMenuExtraItem.Item("Size (Largest)", () => SetSortMode("SizeDesc"))
            };

            var quickNewSub = new List<NativeMenuExtraItem>
            {
                NativeMenuExtraItem.Item("Markdown Document (.md)", () => CreateNewFileWithExt("New Note.md", "# Title\n\n")),
                NativeMenuExtraItem.Item("JSON File (.json)", () => CreateNewFileWithExt("data.json", "{\n  \n}\n")),
                NativeMenuExtraItem.Item("PowerShell Script (.ps1)", () => CreateNewFileWithExt("script.ps1", "# PowerShell script\n")),
                NativeMenuExtraItem.Item("Batch Script (.bat)", () => CreateNewFileWithExt("script.bat", "@echo off\n")),
                NativeMenuExtraItem.Separator(),
                NativeMenuExtraItem.Item("Symbolic Link / Junction...", () => CreateSymlinkOrJunction())
            };

            var smartSub = new List<NativeMenuExtraItem>
            {
                NativeMenuExtraItem.Submenu("View", viewSub),
                NativeMenuExtraItem.Submenu("Sort by", sortSub),
                NativeMenuExtraItem.Submenu("New (Smart DE Templates)", quickNewSub),
                NativeMenuExtraItem.Item("Refresh (F5)", () => RefreshCurrentFolder(true)),
                NativeMenuExtraItem.Separator(),
                NativeMenuExtraItem.Item("Select All (Ctrl+A)", () => SelectAllItems()),
                NativeMenuExtraItem.Item("Invert Selection", () => InvertSelection()),
                NativeMenuExtraItem.Item("Copy Folder Path (Ctrl+Shift+C)", () => CopyAsPath(true)),
                NativeMenuExtraItem.Item("Open in Terminal", () => BtnTerminal_Click(this, new RoutedEventArgs())),
                NativeMenuExtraItem.Item("Open in Windows Explorer", () => Win32ShellService.Launch("explorer.exe", $"\"{curFolder}\""))
            };

            if (HasUndo())
                smartSub.Insert(4, NativeMenuExtraItem.Item("Undo (Ctrl+Z)", () => UndoLastAction()));
            if (SafeClipboardContainsImage())
                smartSub.Insert(4, NativeMenuExtraItem.Item("Paste Image as PNG (Ctrl+V)", () => PasteFromClipboard()));
            else if (SafeClipboardContainsText())
                smartSub.Insert(4, NativeMenuExtraItem.Item("Paste Text as .txt (Ctrl+V)", () => PasteFromClipboard()));

            top.Add(NativeMenuExtraItem.Submenu("Smart DE Files", smartSub));
            return top;
        }

        private static MenuItem MakeMenuItem(string header, RoutedEventHandler onClick, string? iconFile = null)
        {
            var mi = new MenuItem { Header = header };
            if (!string.IsNullOrEmpty(iconFile))
                mi.Icon = EmptyStateCard.MakeIcon(iconFile);
            mi.Click += onClick;
            return mi;
        }

        private ContextMenu BuildContextMenu()
        {
            var menu = new ContextMenu();
            var sel = GetSelectedEntries();
            var first = sel.FirstOrDefault();

            if (first != null && first.IsRecycleItem)
            {
                menu.Items.Add(MakeMenuItem("Restore", (_, _) => { foreach (var s in sel) RestoreRecycleItem(s); }, "fm-restore.png"));
                menu.Items.Add(MakeMenuItem("Delete Permanently", (_, _) => DeleteSelected(true), "fm-delete-perm.png"));
                menu.Items.Add(new Separator());
                menu.Items.Add(MakeMenuItem("Empty Recycle Bin", (_, _) => EmptyRecycleBin(), "fm-trash.png"));
                return menu;
            }

            if (first != null && first.IsZipEntry)
            {
                menu.Items.Add(MakeMenuItem(first.IsDirectory ? "Open Folder" : "Preview / Open", (_, _) => OpenSelectedItems(false), first.IsDirectory ? "fm-folder.png" : "fm-quicklook.png"));
                menu.Items.Add(MakeMenuItem("Extract to Archive Folder", (_, _) => ExtractZipEntryToHost(first), "fm-zip.png"));
                return menu;
            }

            if (first != null)
            {
                menu.Items.Add(MakeMenuItem("Open", (_, _) => OpenSelectedItems(false), "fm-run.png"));

                if (first.IsDirectory || first.IsDrive)
                {
                    menu.Items.Add(MakeMenuItem("Open in New Tab", (_, _) => OpenSelectedItems(true), "fm-plus.png"));
                    menu.Items.Add(MakeMenuItem("Open in New Window", (_, _) => new FileManagerWindow(first.FullPath, standalone: true).Show(), "fm-windows.png"));
                    if (!first.IsDrive)
                    {
                        bool isPinned = ConfigService.Current.FileManagerBookmarks.Any(b => string.Equals(b, first.FullPath, StringComparison.OrdinalIgnoreCase));
                        menu.Items.Add(MakeMenuItem(isPinned ? "Unpin from Quick Access" : "Pin to Quick Access", (_, _) => TogglePinFolder(first.FullPath), "fm-pin.png"));
                        menu.Items.Add(MakeMenuItem("Calculate Folder Size", (_, _) => CalculateFolderSizeAsync(first), "fm-chart.png"));
                        menu.Items.Add(MakeMenuItem("Open in Terminal", (_, _) =>
                        {
                            try { using var _ = Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{first.FullPath}\"") { UseShellExecute = true }); }
                            catch { Win32ShellService.Launch("powershell.exe", $"-NoExit -Command \"Set-Location -LiteralPath '{first.FullPath.Replace("'", "''")}'\""); }
                        }, "fm-terminal.png"));
                        if (ConfigService.Current.EnableWslDesktopIntegration)
                        {
                            menu.Items.Add(MakeMenuItem("Open in WSL Terminal", (_, _) =>
                                WslService.LaunchWslTerminalInFolder(first.FullPath), "fm-wsl.png"));
                            menu.Items.Add(MakeMenuItem("Link Folder into WSL (~)", async (_, _) =>
                            {
                                try
                                {
                                    var (ok, msg) = await System.Threading.Tasks.Task.Run(() =>
                                    {
                                        var distros = WslService.GetDistros().Where(d => !d.Name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)).ToList();
                                        string? target = distros.FirstOrDefault(d => d.IsDefault)?.Name ?? distros.FirstOrDefault()?.Name;
                                        if (string.IsNullOrWhiteSpace(target))
                                            return (false, "No WSL distro found.");
                                        return WslService.CreateWslSymlink(target, first.FullPath);
                                    });
                                    NotificationService.AddToast("WSL Symlink", ok ? "Folder Linked" : "Link Failed", msg);
                                }
                                catch (Exception ex)
                                {
                                    NotificationService.AddToast("WSL Symlink", "Link Failed", ex.Message);
                                }
                            }, "fm-wsl.png"));
                        }
                    }
                }
                else
                {
                    menu.Items.Add(MakeMenuItem("Open With...", (_, _) => OpenWithDialog(first.FullPath), "fm-app.png"));
                    menu.Items.Add(MakeMenuItem("Run as Administrator", (_, _) => Win32ShellService.Launch(first.FullPath, asAdmin: true), "fm-sudo.png"));
                    menu.Items.Add(MakeMenuItem("Edit in Notepad", (_, _) => Win32ShellService.Launch("notepad.exe", $"\"{first.FullPath}\""), "fm-rename.png"));
                    if (ConfigService.Current.EnableWslDesktopIntegration)
                    {
                        var wslOpenMenu = new MenuItem { Header = "Open in WSL Linux App", Icon = EmptyStateCard.MakeIcon("fm-wsl.png") };
                        wslOpenMenu.Items.Add(new MenuItem { Header = "Loading WSL apps...", IsEnabled = false });
                        bool wslAppsLoaded = false;
                        wslOpenMenu.SubmenuOpened += async (_, _) =>
                        {
                            if (wslAppsLoaded) return;
                            wslAppsLoaded = true;
                            try
                            {
                                var wslApps = await System.Threading.Tasks.Task.Run(() =>
                                    WslService.GetAllWslApps().Where(a => !a.IsTerminal).Take(12).ToList());
                                wslOpenMenu.Items.Clear();
                                if (wslApps.Count == 0)
                                {
                                    wslOpenMenu.Items.Add(new MenuItem { Header = "(No WSL GUI apps found)", IsEnabled = false });
                                }
                                else
                                {
                                    foreach (var wa in wslApps)
                                    {
                                        var captured = wa;
                                        wslOpenMenu.Items.Add(MakeMenuItem($"{captured.Name} ({captured.Distro})", (_, _) =>
                                        {
                                            var (_, wslFile) = WslService.WindowsPathToWsl(first.FullPath);
                                            WslService.LaunchWslApp(captured.Distro, $"{captured.Exec} \"{wslFile}\"", isTerminal: false);
                                        }, "fm-wsl.png"));
                                    }
                                }
                            }
                            catch
                            {
                                wslOpenMenu.Items.Clear();
                                wslOpenMenu.Items.Add(new MenuItem { Header = "(Failed to load WSL apps)", IsEnabled = false });
                            }
                        };
                        menu.Items.Add(wslOpenMenu);
                    }
                    menu.Items.Add(MakeMenuItem("QuickLook Preview (Space)", BtnQuickLook_Click, "fm-quicklook.png"));
                }

                if (!first.IsDrive)
                {
                    menu.Items.Add(MakeMenuItem("Open in VS Code", (_, _) =>
                    {
                        try { using var _ = Process.Start(new ProcessStartInfo("code", $"\"{first.FullPath}\"") { UseShellExecute = true }); }
                        catch (Exception ex) { NotificationService.AddToast("VS Code", "Launch Failed", ex.Message); }
                    }, "fm-code.png"));

                    var tagMenu = new MenuItem { Header = "Tag", Icon = EmptyStateCard.MakeIcon("fm-tag.png") };
                    foreach (var kv in TagColors)
                    {
                        string tName = kv.Key;
                        var tMi = MakeMenuItem(tName, (_, _) => { foreach (var s in sel) SetItemTag(s, tName); });
                        tMi.Icon = new System.Windows.Shapes.Ellipse
                        {
                            Width = 10,
                            Height = 10,
                            Fill = new SolidColorBrush(kv.Value),
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        tagMenu.Items.Add(tMi);
                    }
                    tagMenu.Items.Add(new Separator());
                    tagMenu.Items.Add(MakeMenuItem("Clear Tag", (_, _) => { foreach (var s in sel) SetItemTag(s, null); }, "fm-restore.png"));
                    menu.Items.Add(tagMenu);

                    if (first.IsDirectory)
                    {
                        var emojiMenu = new MenuItem { Header = "Folder Emoji Badge", Icon = EmptyStateCard.MakeIcon("fm-star.png") };
                        foreach (var em in new[] { "🎵", "🚀", "💼", "🎮", "📸", "🔒", "⭐", "📁" })
                        {
                            string eVal = em;
                            emojiMenu.Items.Add(MakeMenuItem(eVal, (_, _) => SetFolderEmoji(first, eVal)));
                        }
                        emojiMenu.Items.Add(new Separator());
                        emojiMenu.Items.Add(MakeMenuItem("Clear Emoji", (_, _) => SetFolderEmoji(first, null), "fm-restore.png"));
                        menu.Items.Add(emojiMenu);
                    }
                    else
                    {
                        bool isFilePinned = ConfigService.Current.FileManagerBookmarks.Any(b => string.Equals(b, first.FullPath, StringComparison.OrdinalIgnoreCase));
                        menu.Items.Add(MakeMenuItem(isFilePinned ? "Unpin from Quick Access" : "Pin to Quick Access", (_, _) => TogglePinFolder(first.FullPath), "fm-pin.png"));
                        menu.Items.Add(MakeMenuItem("Share via Local Wi-Fi QR...", (_, _) => ShareFileViaQr(first.FullPath), "fm-qr.png"));
                        menu.Items.Add(MakeMenuItem("Verify SHA-256 Checksum...", (_, _) => _ = VerifyFileChecksumAsync(first.FullPath), "fm-hash.png"));

                        if (sel.Count == 2 && !sel[1].IsDirectory && !sel[1].IsDrive)
                            menu.Items.Add(MakeMenuItem("Compare Files (Line Diff)...", (_, _) => CompareTextFiles(sel[0].FullPath, sel[1].FullPath), "fm-split.png"));

                        if (first.FullPath.EndsWith(".iso", StringComparison.OrdinalIgnoreCase))
                        {
                            menu.Items.Add(MakeMenuItem("Mount ISO", (_, _) => MountOrUnmountIso(first.FullPath, mount: true), "fm-disc.png"));
                            menu.Items.Add(MakeMenuItem("Unmount ISO", (_, _) => MountOrUnmountIso(first.FullPath, mount: false), "fm-eject.png"));
                        }
                        else if (first.FullPath.EndsWith(".part001", StringComparison.OrdinalIgnoreCase))
                        {
                            menu.Items.Add(MakeMenuItem("Merge Split Parts", (_, _) => _ = MergeSplitPartsAsync(first.FullPath), "fm-sync.png"));
                        }
                        else
                        {
                            menu.Items.Add(MakeMenuItem("Split File (Chunks)...", (_, _) => _ = SplitFileAsync(first.FullPath), "fm-split.png"));
                        }
                    }

                    var selectedImages = sel.Where(s => !s.IsDirectory && !s.IsDrive &&
                        Path.GetExtension(s.FullPath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp").ToList();
                    if (selectedImages.Count > 0)
                    {
                        var imgMenu = new MenuItem { Header = selectedImages.Count > 1 ? $"Image Tools ({selectedImages.Count} files)" : "Image Tools", Icon = EmptyStateCard.MakeIcon("fm-pictures.png") };
                        imgMenu.Items.Add(MakeMenuItem("Convert to PNG", (_, _) => _ = BatchTransformImagesAsync(selectedImages.Select(x => x.FullPath).ToList(), "png"), "fm-pictures.png"));
                        imgMenu.Items.Add(MakeMenuItem("Convert to JPG", (_, _) => _ = BatchTransformImagesAsync(selectedImages.Select(x => x.FullPath).ToList(), "jpg"), "fm-pictures.png"));
                        imgMenu.Items.Add(MakeMenuItem("Rotate 90° CW", (_, _) => _ = BatchTransformImagesAsync(selectedImages.Select(x => x.FullPath).ToList(), "rotate90"), "fm-rotate.png"));
                        imgMenu.Items.Add(MakeMenuItem("Resize 50%", (_, _) => _ = BatchTransformImagesAsync(selectedImages.Select(x => x.FullPath).ToList(), "resize50"), "fm-crop.png"));
                        imgMenu.Items.Add(new Separator());
                        imgMenu.Items.Add(MakeMenuItem("Strip EXIF Metadata", (_, _) => _ = StripExifForSelectionAsync(sel), "fm-shred.png"));
                        menu.Items.Add(imgMenu);
                    }
                    menu.Items.Add(MakeMenuItem("Set Modified Date...", (_, _) => SetModifiedDateForSelection(sel), "fm-calendar.png"));
                }

                menu.Items.Add(new Separator());
                menu.Items.Add(MakeMenuItem("Cut (Ctrl+X)", (_, _) => CopySelectionToClipboard(true), "fm-cut.png"));
                menu.Items.Add(MakeMenuItem("Copy (Ctrl+C)", (_, _) => CopySelectionToClipboard(false), "fm-copy.png"));
                menu.Items.Add(MakeMenuItem("Copy as Path (Ctrl+Shift+C)", (_, _) => CopyAsPath(false), "fm-copy.png"));

                if (!first.IsDrive && CurrentTab.CurrentPath is not (ThisPcPath or RecycleBinPath))
                {
                    menu.Items.Add(MakeMenuItem("Duplicate (Ctrl+D)", (_, _) => DuplicateSelected(), "fm-dupes.png"));
                    menu.Items.Add(MakeMenuItem("Create Shortcut", (_, _) => CreateShortcut(first.FullPath, CurrentTab.CurrentPath), "fm-move.png"));

                    var sendTo = new MenuItem { Header = "Send to", Icon = EmptyStateCard.MakeIcon("fm-move.png") };
                    sendTo.Items.Add(MakeMenuItem("Desktop (create shortcut)", (_, _) =>
                        CreateShortcut(first.FullPath, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)), "fm-desktop.png"));
                    sendTo.Items.Add(MakeMenuItem("Documents", (_, _) =>
                        _ = TransferToFolderAsync(sel.Select(s => s.FullPath).ToList(), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), isMove: false), "fm-documents.png"));
                    sendTo.Items.Add(MakeMenuItem("Compressed (zipped) folder", (_, _) => ZipOrExtractSelected(), "fm-zip.png"));
                    sendTo.Items.Add(MakeMenuItem("Clipboard (as path)", (_, _) => CopyAsPath(false), "fm-copy.png"));
                    menu.Items.Add(sendTo);
                }

                if (!first.IsDrive)
                {
                    menu.Items.Add(new Separator());
                    menu.Items.Add(MakeMenuItem("Rename (F2)", (_, _) => RenameSelected(), "fm-rename.png"));
                    menu.Items.Add(MakeMenuItem("Batch Rename...", BtnBatchRename_Click, "fm-batch.png"));
                    menu.Items.Add(MakeMenuItem(
                        !first.IsDirectory && first.FullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                            ? "Extract Here"
                            : "Compress to ZIP",
                        (_, _) => ZipOrExtractSelected(), "fm-zip.png"));

                    if (!first.IsDirectory)
                    {
                        menu.Items.Add(MakeMenuItem(
                            first.FullPath.EndsWith(".sde", StringComparison.OrdinalIgnoreCase)
                                ? "Decrypt (.sde)"
                                : "Encrypt (AES .sde)",
                            (_, _) => EncryptOrDecryptSelected(), "fm-lock.png"));
                        menu.Items.Add(MakeMenuItem("Compute SHA-256 Hash", (_, _) => ComputeSha256(first.FullPath), "fm-hash.png"));
                    }

                    menu.Items.Add(MakeMenuItem("Reveal in Windows Explorer", (_, _) =>
                        Win32ShellService.Launch("explorer.exe", $"/select,\"{first.FullPath}\""), "fm-folder.png"));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(MakeMenuItem("Delete to Recycle Bin (Del)", (_, _) => DeleteSelected(false), "fm-trash.png"));
                    menu.Items.Add(MakeMenuItem("Delete Permanently (Shift+Del)", (_, _) => DeleteSelected(true), "fm-delete-perm.png"));
                    if (!first.IsDirectory)
                        menu.Items.Add(MakeMenuItem("Secure Shred (3-Pass Wipe)", (_, _) => _ = SecureShredSelectedAsync(sel), "fm-shred.png"));
                }

                menu.Items.Add(new Separator());
                var nativePaths = sel.Where(s => !s.IsRecycleItem && !s.IsZipEntry && !string.IsNullOrWhiteSpace(s.FullPath))
                    .Select(s => s.FullPath).ToList();
                if (nativePaths.Count > 0)
                {
                    menu.Items.Add(MakeMenuItem("Windows Native Menu (Shift+Right-Click)...", (_, _) =>
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (NativeShellContextMenuService.ShowForItems(this, nativePaths))
                                RefreshCurrentFolder(keepSelection: true);
                        });
                    }, "fm-windows.png"));
                }
                menu.Items.Add(MakeMenuItem("Properties (Alt+Enter)", (_, _) => Win32ShellService.ShowFileProperties(first.FullPath), "fm-props.png"));
            }
            else
            {
                var viewMenu = new MenuItem { Header = "View", Icon = EmptyStateCard.MakeIcon("fm-preview.png") };
                viewMenu.Items.Add(MakeMenuItem(_isGridView ? "Details List" : "✓ Details List", (_, _) => { if (_isGridView) BtnViewMode_Click(this, new RoutedEventArgs()); }, "fm-logs.png"));
                viewMenu.Items.Add(MakeMenuItem(_isGridView ? "✓ Large Icons" : "Large Icons", (_, _) => { if (!_isGridView) BtnViewMode_Click(this, new RoutedEventArgs()); }, "fm-grid.png"));
                viewMenu.Items.Add(new Separator());
                viewMenu.Items.Add(MakeMenuItem(_showHidden ? "✓ Show Hidden & System Files" : "Show Hidden & System Files", (_, _) => BtnHidden_Click(this, new RoutedEventArgs()), _showHidden ? "fm-preview.png" : "fm-eye-off.png"));
                viewMenu.Items.Add(MakeMenuItem(_showSplitPane ? "✓ Dual-Pane Split View (F3)" : "Dual-Pane Split View (F3)", (_, _) => BtnSplitPane_Click(this, new RoutedEventArgs()), "fm-split.png"));
                viewMenu.Items.Add(MakeMenuItem(_showPreview ? "✓ Preview Pane" : "Preview Pane", (_, _) => BtnPreviewToggle_Click(this, new RoutedEventArgs()), "fm-quicklook.png"));
                menu.Items.Add(viewMenu);

                var sortMenu = new MenuItem { Header = "Sort by", Icon = EmptyStateCard.MakeIcon("fm-filter.png") };
                sortMenu.Items.Add(MakeMenuItem("Name (A → Z)", (_, _) => SetSortMode("NameAsc"), "fm-filter.png"));
                sortMenu.Items.Add(MakeMenuItem("Name (Z → A)", (_, _) => SetSortMode("NameDesc"), "fm-filter.png"));
                sortMenu.Items.Add(MakeMenuItem("Date Modified (Newest)", (_, _) => SetSortMode("DateDesc"), "fm-calendar.png"));
                sortMenu.Items.Add(MakeMenuItem("Type", (_, _) => SetSortMode("TypeAsc"), "fm-tag.png"));
                sortMenu.Items.Add(MakeMenuItem("Size (Largest)", (_, _) => SetSortMode("SizeDesc"), "fm-chart.png"));
                menu.Items.Add(sortMenu);

                menu.Items.Add(MakeMenuItem("Refresh (F5)", (_, _) => RefreshCurrentFolder(true), "fm-sync.png"));

                if (CurrentTab.CurrentPath == RecycleBinPath)
                {
                    menu.Items.Add(new Separator());
                    menu.Items.Add(MakeMenuItem("Empty Recycle Bin", (_, _) => EmptyRecycleBin(), "fm-delete-perm.png"));
                    return menu;
                }

                if (CurrentTab.CurrentPath != ThisPcPath)
                {
                    menu.Items.Add(new Separator());
                    var newMenu = new MenuItem { Header = "New", Icon = EmptyStateCard.MakeIcon("fm-plus.png") };
                    newMenu.Items.Add(MakeMenuItem("Folder (Ctrl+Shift+N)", (_, _) => CreateNewFolder(), "fm-folder.png"));
                    newMenu.Items.Add(MakeMenuItem("Text Document (.txt)", (_, _) => CreateNewFileWithExt("New Text Document.txt", ""), "fm-file.png"));
                    newMenu.Items.Add(MakeMenuItem("Markdown Document (.md)", (_, _) => CreateNewFileWithExt("New Note.md", "# Title\n\n"), "fm-rename.png"));
                    newMenu.Items.Add(MakeMenuItem("JSON File (.json)", (_, _) => CreateNewFileWithExt("data.json", "{\n  \n}\n"), "fm-code.png"));
                    newMenu.Items.Add(MakeMenuItem("PowerShell Script (.ps1)", (_, _) => CreateNewFileWithExt("script.ps1", "# PowerShell script\n"), "fm-terminal.png"));
                    newMenu.Items.Add(MakeMenuItem("Batch Script (.bat)", (_, _) => CreateNewFileWithExt("script.bat", "@echo off\n"), "fm-terminal.png"));
                    newMenu.Items.Add(new Separator());
                    newMenu.Items.Add(MakeMenuItem("Symbolic Link / Junction...", (_, _) => CreateSymlinkOrJunction(), "fm-move.png"));
                    menu.Items.Add(newMenu);

                    if (SafeClipboardContainsFileDrop())
                        menu.Items.Add(MakeMenuItem("Paste (Ctrl+V)", (_, _) => PasteFromClipboard(), "fm-paste.png"));
                    else if (SafeClipboardContainsImage())
                        menu.Items.Add(MakeMenuItem("Paste Image as PNG (Ctrl+V)", (_, _) => PasteFromClipboard(), "fm-pictures.png"));
                    else if (SafeClipboardContainsText())
                        menu.Items.Add(MakeMenuItem("Paste Text as .txt (Ctrl+V)", (_, _) => PasteFromClipboard(), "fm-paste.png"));
                    if (HasUndo())
                        menu.Items.Add(MakeMenuItem("Undo (Ctrl+Z)", (_, _) => UndoLastAction(), "fm-restore.png"));

                    menu.Items.Add(new Separator());
                    menu.Items.Add(MakeMenuItem("Select All (Ctrl+A)", (_, _) => SelectAllItems(), "fm-grid.png"));
                    menu.Items.Add(MakeMenuItem("Invert Selection", (_, _) => InvertSelection(), "fm-sync.png"));
                    menu.Items.Add(MakeMenuItem("Copy Folder Path (Ctrl+Shift+C)", (_, _) => CopyAsPath(true), "fm-copy.png"));
                    bool isPinned = ConfigService.Current.FileManagerBookmarks.Any(b => string.Equals(b, CurrentTab.CurrentPath, StringComparison.OrdinalIgnoreCase));
                    menu.Items.Add(MakeMenuItem(isPinned ? "Unpin Folder from Quick Access" : "Pin Folder to Quick Access", (_, _) => TogglePinFolder(CurrentTab.CurrentPath), "fm-pin.png"));

                    menu.Items.Add(new Separator());
                    menu.Items.Add(MakeMenuItem("Open in Terminal", BtnTerminal_Click, "fm-terminal.png"));
                    if (ConfigService.Current.EnableWslDesktopIntegration)
                    {
                        menu.Items.Add(MakeMenuItem("Open in WSL Terminal", (_, _) =>
                            WslService.LaunchWslTerminalInFolder(CurrentTab.CurrentPath), "fm-wsl.png"));
                    }
                    menu.Items.Add(MakeMenuItem("Open in Windows Explorer", (_, _) =>
                        Win32ShellService.Launch("explorer.exe", $"\"{CurrentTab.CurrentPath}\""), "fm-folder.png"));
                    menu.Items.Add(MakeMenuItem("Empty Recycle Bin", (_, _) => EmptyRecycleBin(), "fm-trash.png"));
                    menu.Items.Add(new Separator());
                    if (Directory.Exists(CurrentTab.CurrentPath))
                    {
                        string curFolder = CurrentTab.CurrentPath;
                        menu.Items.Add(MakeMenuItem("Windows Native Folder Menu (Shift+Right-Click)...", (_, _) =>
                        {
                            Dispatcher.BeginInvoke(() =>
                            {
                                if (NativeShellContextMenuService.ShowForFolderBackground(this, curFolder))
                                    RefreshCurrentFolder(keepSelection: true);
                            });
                        }, "fm-windows.png"));
                    }
                    menu.Items.Add(MakeMenuItem("Properties (Alt+Enter)", (_, _) => Win32ShellService.ShowFileProperties(CurrentTab.CurrentPath), "fm-props.png"));
                }
            }

            return menu;
        }

        private void FileView_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_renamingEntry != null) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Enter)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
                {
                    BtnProps_Click(sender, e);
                    e.Handled = true;
                }
                else
                {
                    OpenSelectedItems(false);
                    e.Handled = true;
                }
            }
            else if (key == Key.Space && !TxtSearch.IsFocused && !TxtAddress.IsFocused)
            {
                BtnQuickLook_Click(sender, e);
                e.Handled = true;
            }
            else if (key == Key.Back && !TxtSearch.IsFocused && !TxtAddress.IsFocused)
            {
                BtnUp_Click(sender, e);
                e.Handled = true;
            }
        }

        private void FileManagerWindow_KeyDown(object sender, KeyEventArgs e)
        {
            if (_renamingEntry != null) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;

            if (ctrl && key == Key.T) { AddNewTab(CurrentTab.CurrentPath, true); e.Handled = true; }
            else if (ctrl && key == Key.N && !shift) { new FileManagerWindow(CurrentTab.CurrentPath, standalone: true).Show(); e.Handled = true; }
            else if (ctrl && key == Key.W) { CloseTab(_activeTabIndex); e.Handled = true; }
            else if ((ctrl && key == Key.L) || (alt && key == Key.D)) { EnterAddressEditMode(); e.Handled = true; }
            else if (ctrl && key == Key.F) { TxtSearch.Focus(); TxtSearch.SelectAll(); e.Handled = true; }
            else if (ctrl && shift && key == Key.N) { CreateNewFolder(); e.Handled = true; }
            else if (ctrl && shift && key == Key.C) { CopyAsPath(false); e.Handled = true; }
            else if (ctrl && key == Key.A && !TxtSearch.IsFocused && !TxtAddress.IsFocused && !TxtSecondaryPath.IsFocused) { SelectAllItems(); e.Handled = true; }
            else if (ctrl && key == Key.D && !TxtSearch.IsFocused && !TxtAddress.IsFocused && !TxtSecondaryPath.IsFocused) { DuplicateSelected(); e.Handled = true; }
            else if (ctrl && key == Key.Z && !TxtSearch.IsFocused && !TxtAddress.IsFocused && !TxtSecondaryPath.IsFocused) { UndoLastAction(); e.Handled = true; }
            else if (ctrl && key == Key.X && !TxtSearch.IsFocused && !TxtAddress.IsFocused && !TxtSecondaryPath.IsFocused) { CopySelectionToClipboard(true); e.Handled = true; }
            else if (ctrl && key == Key.C && !TxtSearch.IsFocused && !TxtAddress.IsFocused && !TxtSecondaryPath.IsFocused) { CopySelectionToClipboard(false); e.Handled = true; }
            else if (ctrl && key == Key.V && !TxtSearch.IsFocused && !TxtAddress.IsFocused && !TxtSecondaryPath.IsFocused) { PasteFromClipboard(); e.Handled = true; }
            else if (key == Key.F2 && !TxtSearch.IsFocused && !TxtAddress.IsFocused && !TxtSecondaryPath.IsFocused) { RenameSelected(); e.Handled = true; }
            else if (key == Key.F3) { BtnSplitPane_Click(sender, e); e.Handled = true; }
            else if (key == Key.F5) { RefreshCurrentFolder(true); e.Handled = true; }
            else if (key == Key.Escape && TxtSearch.IsFocused) { BtnClearSearch_Click(sender, e); DetailsList.Focus(); e.Handled = true; }
            else if (key == Key.Delete && !TxtSearch.IsFocused && !TxtAddress.IsFocused && !TxtSecondaryPath.IsFocused) { DeleteSelected(shift); e.Handled = true; }
            else if (alt && key == Key.Left) { BtnBack_Click(sender, e); e.Handled = true; }
            else if (alt && key == Key.Right) { BtnForward_Click(sender, e); e.Handled = true; }
            else if (alt && key == Key.Up) { BtnUp_Click(sender, e); e.Handled = true; }
        }

        public async Task RunSelfTestAsync()
        {
            string tempRoot = Directory.CreateTempSubdirectory("smartde_fm_test_").FullName;
            try
            {
                NavigateTo(tempRoot);
                if (!string.Equals(CurrentTab.CurrentPath, tempRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("FileManager NavigateTo failed.");

                string sub = Path.Combine(tempRoot, "SubA");
                Directory.CreateDirectory(sub);
                string f2 = Path.Combine(tempRoot, "item2.txt");
                string f10 = Path.Combine(tempRoot, "item10.txt");
                File.WriteAllText(f2, "two");
                File.WriteAllText(f10, "ten");
                RefreshCurrentFolder(keepSelection: false);
                if (_allEntries.Count != 3)
                    throw new InvalidOperationException($"Expected 3 entries, got {_allEntries.Count}.");

                // Natural sort check: item2.txt must precede item10.txt
                SetSortMode("NameAsc");
                var sorted = DetailsList.ItemsSource as List<FileItemEntry>;
                if (sorted == null || sorted.FindIndex(x => x.Name == "item2.txt") > sorted.FindIndex(x => x.Name == "item10.txt"))
                    throw new InvalidOperationException("Natural sort order failed.");

                SelectItemByPath(f2);
                if (GetSelectedEntries().Count != 1)
                    throw new InvalidOperationException("SelectItemByPath failed.");

                // Inline rename commit check
                var entry = GetSelectedEntries()[0];
                BeginInlineRename(entry);
                entry.RenameDraft = "item2_renamed.txt";
                if (!CommitInlineRename(entry) || !File.Exists(Path.Combine(tempRoot, "item2_renamed.txt")))
                    throw new InvalidOperationException("Inline rename failed.");
                UndoLastAction();
                if (!File.Exists(f2))
                    throw new InvalidOperationException("UndoLastAction (Rename) failed.");

                SelectItemByPath(f2);
                await DuplicateSelectedAsync();
                if (_allEntries.Count != 4)
                    throw new InvalidOperationException("DuplicateSelected failed.");
                UndoLastAction();
                if (_allEntries.Count != 3)
                    throw new InvalidOperationException("UndoLastAction (Duplicate) failed.");

                SelectItemByPath(f2);
                await ZipOrExtractSelectedAsync();
                string zipFile = Path.Combine(tempRoot, "item2.zip");
                if (!File.Exists(zipFile))
                    throw new InvalidOperationException("ZipOrExtractSelected (Zip) failed.");

                // Archive Browser (::ZIP::) test
                NavigateTo($"{ZipPrefix}{zipFile}|");
                if (_allEntries.Count == 0 || !_allEntries.Any(e => e.Name == "item2.txt" && e.IsZipEntry))
                    throw new InvalidOperationException("Zip archive browsing failed.");
                BtnUp_Click(this, new RoutedEventArgs());
                if (!string.Equals(CurrentTab.CurrentPath, tempRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Zip Up navigation failed.");

                // Smart Tag test
                SelectItemByPath(f2);
                var tagTarget = GetSelectedEntries()[0];
                SetItemTag(tagTarget, "Important");
                if (!tagTarget.HasTag || tagTarget.TagName != "Important")
                    throw new InvalidOperationException("SetItemTag failed.");
                SetItemTag(tagTarget, null);
                if (tagTarget.HasTag)
                    throw new InvalidOperationException("Clear Tag failed.");

                // Split pane toggle check
                BtnSplitPane_Click(this, new RoutedEventArgs());
                if (!_showSplitPane) throw new InvalidOperationException("Split pane enable failed.");
                BtnSplitPane_Click(this, new RoutedEventArgs());

                AddNewTab(ThisPcPath, selectAfter: true);
                if (CurrentTab.CurrentPath != ThisPcPath || _allEntries.Count == 0)
                    throw new InvalidOperationException("This PC tab navigation failed.");
                CloseTab(_activeTabIndex);

                SetSortMode("DateDesc");
                SetSortMode("NameAsc");
                BtnViewMode_Click(this, new RoutedEventArgs());
                BtnViewMode_Click(this, new RoutedEventArgs());
                if (OuterShell.Background == null || Resources["BlendedBgBrush"] == null || Resources["TextBrush"] == null)
                    throw new InvalidOperationException("FileManager theme brushes not applied.");
                if (!string.Equals(ResolveInitialPath("C:\""), @"C:\", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(ResolveInitialPath(@"C:\."), @"C:\", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("ResolveInitialPath drive-root sanitization failed.");

                // Git .git/HEAD detection test
                string gitDir = Path.Combine(tempRoot, ".git");
                Directory.CreateDirectory(gitDir);
                File.WriteAllText(Path.Combine(gitDir, "HEAD"), "ref: refs/heads/test-branch");
                if (ReadGitBranch(tempRoot) != "test-branch")
                    throw new InvalidOperationException("Git branch detection failed.");

                // Tab Preset save/delete test
                ConfigService.Current.FileManagerTabWorkspaces["__stress__"] = new List<string> { tempRoot };
                if (!ConfigService.Current.FileManagerTabWorkspaces.ContainsKey("__stress__"))
                    throw new InvalidOperationException("Tab workspace save failed.");
                ConfigService.Current.FileManagerTabWorkspaces.Remove("__stress__");

                // Secure Shred test
                string shredTarget = Path.Combine(tempRoot, "shred_me.txt");
                File.WriteAllText(shredTarget, "sensitive-secret-data");
                ShredFileCore(shredTarget);
                if (File.Exists(shredTarget))
                    throw new InvalidOperationException("SecureShredFile failed.");

                // Smart Filter rule & Folder Emoji test
                if (!MatchesSmartRule(new FileInfo(f2), "ext:txt,md") || MatchesSmartRule(new FileInfo(f2), "size>100mb"))
                    throw new InvalidOperationException("MatchesSmartRule failed.");
                var subEntry = _allEntries.FirstOrDefault(e => e.IsDirectory && e.Name == "SubA");
                if (subEntry != null)
                {
                    SetFolderEmoji(subEntry, "🚀");
                    if (!subEntry.HasFolderEmoji || subEntry.FolderEmoji != "🚀")
                        throw new InvalidOperationException("SetFolderEmoji failed.");
                    SetFolderEmoji(subEntry, null);
                }

                // File Pinning to Quick Access test
                TogglePinFolder(f2);
                if (!ConfigService.Current.FileManagerBookmarks.Contains(f2))
                    throw new InvalidOperationException("File pinning to Quick Access failed.");
                TogglePinFolder(f2);

                // Split & Merge test
                string splitSrc = Path.Combine(tempRoot, "split_src.bin");
                byte[] payload = new byte[2500];
                Random.Shared.NextBytes(payload);
                File.WriteAllBytes(splitSrc, payload);
                int parts = SplitFileCore(splitSrc, splitSrc, 1024);
                if (parts != 3 || !File.Exists(splitSrc + ".part001"))
                    throw new InvalidOperationException("SplitFileCore failed.");
                File.Delete(splitSrc);
                MergeSplitPartsCore(splitSrc + ".part001", splitSrc);
                if (!File.ReadAllBytes(splitSrc).SequenceEqual(payload))
                    throw new InvalidOperationException("MergeSplitPartsCore roundtrip mismatch.");

                SaveSessionState();
                NavigateTo(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
            }
        }

        #region Archive Browser, Tags, Network, Storage Analyzer, Duplicates & Sync

        private void ApplyTagDisplay(FileItemEntry entry)
        {
            if (entry.IsDrive || entry.IsRecycleItem || entry.IsZipEntry) return;
            if (ConfigService.Current.FileManagerTags.TryGetValue(entry.FullPath, out var tag) &&
                TagColors.TryGetValue(tag, out var col))
            {
                entry.TagName = tag;
                entry.TagBrush = new SolidColorBrush(col);
            }
            else
            {
                entry.TagName = "";
                entry.TagBrush = null;
            }
            if (entry.IsDirectory && ConfigService.Current.FileManagerFolderEmojis.TryGetValue(entry.FullPath, out var emoji))
                entry.FolderEmoji = emoji;
            else
                entry.FolderEmoji = "";
        }

        private void SetFolderEmoji(FileItemEntry entry, string? emoji)
        {
            if (!entry.IsDirectory || entry.IsDrive || entry.IsRecycleItem || entry.IsZipEntry) return;
            ConfigService.ReloadFileManagerStateIfChanged();
            var map = ConfigService.Current.FileManagerFolderEmojis;
            if (string.IsNullOrEmpty(emoji)) map.Remove(entry.FullPath);
            else map[entry.FullPath] = emoji;
            if (!ConfigService.SaveFileManagerState())
                NotificationService.AddToast("Folder Icon", "Could not save emoji", ConfigService.LastSaveError ?? "Write failed.");
            ApplyTagDisplay(entry);
        }

        private void BtnAddSmartFilter_Click(object sender, RoutedEventArgs e)
        {
            string? name = PromptText("New Smart Filter", "Filter name (e.g. Audio):", "Audio");
            if (string.IsNullOrWhiteSpace(name)) return;
            string? rule = PromptText("Smart Filter Rule", "Rule (e.g. ext:mp3,wav,flac | size>50mb | days<=3):", "ext:mp3,wav,flac");
            if (string.IsNullOrWhiteSpace(rule)) return;
            ConfigService.ReloadFileManagerStateIfChanged();
            ConfigService.Current.FileManagerSmartSearches[name.Trim()] = rule.Trim();
            if (!ConfigService.SaveFileManagerState())
                NotificationService.AddToast("Smart Filter", "Could not save filter", ConfigService.LastSaveError ?? "Write failed.");
            BuildSidebar();
            NavigateTo(SmartPrefix + name.Trim());
        }

        private static bool MatchesSmartRule(FileInfo fi, string rule)
        {
            rule = rule.Trim().ToLowerInvariant();
            if (rule.StartsWith("ext:"))
            {
                var exts = rule.Substring(4).Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => "." + x.Trim().TrimStart('.')).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return exts.Contains(fi.Extension);
            }
            if (rule.StartsWith("size>"))
            {
                string s = rule.Substring(5).Trim();
                long mult = s.EndsWith("gb") ? 1024L * 1024 * 1024 : s.EndsWith("mb") ? 1024L * 1024 : 1024L;
                string num = new string(s.TakeWhile(char.IsDigit).ToArray());
                return long.TryParse(num, out long val) && fi.Length > val * mult;
            }
            if (rule.StartsWith("days<="))
            {
                if (int.TryParse(rule.Substring(6).Trim(), out int days))
                    return (DateTime.Now - fi.LastWriteTime).TotalDays <= days;
            }
            return fi.Name.Contains(rule, StringComparison.OrdinalIgnoreCase);
        }

        private async Task LoadSmartFilterEntriesAsync(string filterName)
        {
            if (!ConfigService.Current.FileManagerSmartSearches.TryGetValue(filterName, out var rule)) return;
            TxtStatusLeft.Text = $"Running Smart Filter \"{filterName}\"...";
            var results = await Task.Run(() =>
            {
                var list = new List<FileItemEntry>();
                var roots = new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                    Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
                };
                var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
                foreach (var root in roots.Where(Directory.Exists))
                {
                    foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", opts))
                    {
                        if (!MatchesSmartRule(f, rule)) continue;
                        string ext = f.Extension.TrimStart('.').ToUpperInvariant();
                        list.Add(new FileItemEntry
                        {
                            Name = f.Name,
                            FullPath = f.FullName,
                            IsDirectory = false,
                            SizeBytes = f.Length,
                            DateModified = f.LastWriteTime,
                            DateModifiedText = f.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                            TypeText = string.IsNullOrEmpty(ext) ? "File" : $"{ext} File",
                            SizeText = FormatSize(f.Length),
                            IconSize = _gridIconSize,
                            Icon = GetFastIcon(f.FullName, false)
                        });
                        if (list.Count >= 300) return list;
                    }
                }
                return list;
            });

            if (!string.Equals(CurrentTab.CurrentPath, SmartPrefix + filterName, StringComparison.OrdinalIgnoreCase)) return;
            _allEntries = results;
            foreach (var entry in _allEntries) ApplyTagDisplay(entry);
            ApplySortAndFilter();
        }

        private void ShareFileViaQr(string filePath)
        {
            if (!File.Exists(filePath)) return;
            string ip = "127.0.0.1";
            try
            {
                var host = System.Net.Dns.GetHostEntry(System.Net.Dns.GetHostName());
                var lan = host.AddressList.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a));
                if (lan != null) ip = lan.ToString();
            }
            catch { }

            var tcp = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, 0);
            try
            {
                tcp.Start();
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Wi-Fi QR Share", "Share Failed", ex.Message);
                return;
            }
            int port = ((System.Net.IPEndPoint)tcp.LocalEndpoint).Port;
            string fileName = Path.GetFileName(filePath);
            string safeHeaderFileName = new string(fileName.Where(c => c >= 32 && c != '"' && c != '\r' && c != '\n').ToArray());
            if (string.IsNullOrWhiteSpace(safeHeaderFileName)) safeHeaderFileName = "download.bin";
            string shareToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
            string expectedPath = $"/{shareToken}/download";
            string url = $"http://{ip}:{port}{expectedPath}";

            var cts = new CancellationTokenSource();
            var token = cts.Token;
            var dlg = CreateThemedToolWindow($"Wi-Fi QR Share — {fileName}", 390, 490, out var bodyPanel);
            string sizeLabel = "";
            try { sizeLabel = $"{FormatSize(new FileInfo(filePath).Length)}  /  {Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant()} file"; } catch { }
            bodyPanel.Children.Add(new TextBlock { Text = fileName, FontSize = 18.75, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            if (!string.IsNullOrEmpty(sizeLabel))
                bodyPanel.Children.Add(new TextBlock { Text = sizeLabel, FontSize = 14.375, Foreground = ThemeEngine.TextSecondaryBrush, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 8) });
            var qrFrame = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(9), Padding = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10), Child = new Image { Source = QrCodeHelper.GenerateQr(url, 200), Width = 200, Height = 200 } };
            var txtUrl = new TextBox { Text = url, IsReadOnly = true, Background = ThemeEngine.InputBrush, Foreground = ThemeEngine.TextBrush, BorderBrush = ThemeEngine.BorderBrush, Padding = new Thickness(8, 6, 8, 6), FontSize = 14.375 };
            var txtHits = new TextBlock { Text = "Scan with your phone on the same Wi-Fi to download.\nDownloads: 0", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 14.375, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 8, 0, 10) };
            var stopBtn = new Button { Content = EmptyStateCard.MakeIconText("Stop sharing", "fm-stop.png", 12, 6), Style = (Style)FindResource("FmBtn"), Padding = new Thickness(16, 7, 16, 7), HorizontalAlignment = HorizontalAlignment.Center };
            stopBtn.Click += (_, _) => dlg.Close();
            bodyPanel.Children.Add(qrFrame);
            bodyPanel.Children.Add(txtUrl);
            bodyPanel.Children.Add(txtHits);
            bodyPanel.Children.Add(stopBtn);

            int hits = 0;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        try
                        {
                            using var client = await tcp.AcceptTcpClientAsync(token);
                            client.ReceiveTimeout = 5000;
                            client.SendTimeout = 30000;
                            using var stream = client.GetStream();
                            byte[] reqBuf = new byte[2048];
                            int read = await stream.ReadAtLeastAsync(reqBuf, 1, throwOnEndOfStream: false, token);
                            if (read <= 0) continue;
                            string req = Encoding.ASCII.GetString(reqBuf, 0, read);
                            string firstLine = req.Split('\r', '\n')[0];
                            string[] parts = firstLine.Split(' ');
                            if (parts.Length < 2 || !parts[0].Equals("GET", StringComparison.Ordinal) ||
                                !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                                    Encoding.UTF8.GetBytes(parts[1]),
                                    Encoding.UTF8.GetBytes(expectedPath)))
                            {
                                byte[] deny = Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                                await stream.WriteAsync(deny, token);
                                continue;
                            }

                            using var fs = File.OpenRead(filePath);
                            string hdr = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\nContent-Disposition: attachment; filename=\"{safeHeaderFileName}\"\r\nContent-Length: {fs.Length}\r\nConnection: close\r\n\r\n";
                            byte[] hdrBytes = Encoding.UTF8.GetBytes(hdr);
                            await stream.WriteAsync(hdrBytes, token);
                            await fs.CopyToAsync(stream, token);
                            await stream.FlushAsync(token);
                            hits++;
                            _ = Dispatcher.BeginInvoke(() => txtHits.Text = $"Scan with your phone on the same Wi-Fi to download.\nDownloads: {hits}");
                        }
                        catch { if (token.IsCancellationRequested) break; }
                    }
                }
                finally
                {
                    try { tcp.Stop(); } catch { }
                    try { cts.Dispose(); } catch { }
                }
            });

            dlg.Closed += (_, _) => { try { cts.Cancel(); } catch { } try { tcp.Stop(); } catch { } };
            dlg.ShowDialog();
        }

        private async Task VerifyFileChecksumAsync(string filePath)
        {
            if (!File.Exists(filePath)) return;
            var dlg = CreateThemedToolWindow($"SHA-256 Verifier — {Path.GetFileName(filePath)}", 700, 360, out var bodyPanel);
            bodyPanel.Children.Add(new TextBlock
            {
                Text = Path.GetFileName(filePath),
                Foreground = ThemeEngine.TextBrush,
                FontSize = 18.75,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 12)
            });

            var mono = new FontFamily("IBM Plex Mono, Cascadia Mono, Consolas");
            var txtActual = new TextBox
            {
                Text = "Computing SHA-256…",
                IsReadOnly = true,
                Background = ThemeEngine.SurfaceBrush,
                Foreground = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                FontFamily = mono,
                FontSize = 15.625
            };
            var txtExpected = new TextBox
            {
                Background = ThemeEngine.InputBrush,
                Foreground = ThemeEngine.TextBrush,
                CaretBrush = ThemeEngine.TextBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                FontFamily = mono,
                FontSize = 15.625
            };

            var txtVerdict = new TextBlock
            {
                Text = "Waiting for the file checksum…",
                FontSize = 16.875,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeEngine.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            var statusCard = new Border
            {
                Background = ThemeEngine.SurfaceBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 16, 0, 0),
                Child = txtVerdict
            };

            bodyPanel.Children.Add(new TextBlock { Text = "Actual SHA-256", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 15, Margin = new Thickness(2, 0, 0, 5) });
            bodyPanel.Children.Add(txtActual);
            bodyPanel.Children.Add(new TextBlock { Text = "Expected SHA-256", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 15, Margin = new Thickness(2, 14, 0, 5) });
            bodyPanel.Children.Add(txtExpected);
            bodyPanel.Children.Add(statusCard);

            string actualHash = "";
            bool readFailed = false;
            void UpdateMatch()
            {
                if (readFailed)
                {
                    txtVerdict.Text = "Verification unavailable. Check file access.";
                    txtVerdict.Foreground = ThemeEngine.DangerBrush;
                    return;
                }
                string exp = (txtExpected.Text ?? "").Trim();
                if (string.IsNullOrEmpty(actualHash))
                {
                    txtVerdict.Text = "Waiting for the file checksum…";
                    txtVerdict.Foreground = ThemeEngine.TextSecondaryBrush;
                    return;
                }
                if (string.IsNullOrEmpty(exp))
                {
                    txtVerdict.Text = "Paste expected SHA-256 hash above to verify.";
                    txtVerdict.Foreground = ThemeEngine.TextSecondaryBrush;
                    return;
                }
                bool match = string.Equals(actualHash, exp, StringComparison.OrdinalIgnoreCase);
                txtVerdict.Text = match ? "✓   Match — file checksum verified" : "×   Mismatch — checksums differ";
                txtVerdict.Foreground = match ? ThemeEngine.SuccessBrush : ThemeEngine.DangerBrush;
            }
            txtExpected.TextChanged += (_, _) => UpdateMatch();

            _ = Task.Run(() =>
            {
                try
                {
                    using var fs = File.OpenRead(filePath);
                    actualHash = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
                    Dispatcher.BeginInvoke(() => { txtActual.Text = actualHash; txtActual.Foreground = ThemeEngine.TextBrush; UpdateMatch(); });
                }
                catch (Exception ex)
                {
                    readFailed = true;
                    Dispatcher.BeginInvoke(() => { txtActual.Text = $"Error: {ex.Message}"; txtActual.Foreground = ThemeEngine.DangerBrush; UpdateMatch(); });
                }
            });

            dlg.ShowDialog();
        }

        private void SetItemTag(FileItemEntry entry, string? tag)
        {
            if (entry.IsDrive || entry.IsRecycleItem || entry.IsZipEntry) return;
            ConfigService.ReloadFileManagerStateIfChanged();
            var tags = ConfigService.Current.FileManagerTags;
            if (string.IsNullOrEmpty(tag)) tags.Remove(entry.FullPath);
            else tags[entry.FullPath] = tag;
            if (!ConfigService.SaveFileManagerState())
                NotificationService.AddToast("Tags", "Could not save tag", ConfigService.LastSaveError ?? "Write failed.");
            ApplyTagDisplay(entry);
            BuildSidebar();
        }

        private void LoadTaggedEntries(string tagName)
        {
            ConfigService.ReloadFileManagerStateIfChanged();
            foreach (var kv in ConfigService.Current.FileManagerTags)
            {
                if (!string.Equals(kv.Value, tagName, StringComparison.OrdinalIgnoreCase)) continue;
                string p = kv.Key;
                try
                {
                    bool isDir = Directory.Exists(p);
                    if (!isDir && !File.Exists(p)) continue;
                    long size = isDir ? 0 : new FileInfo(p).Length;
                    DateTime modified = isDir ? Directory.GetLastWriteTime(p) : File.GetLastWriteTime(p);
                    _allEntries.Add(new FileItemEntry
                    {
                        Name = Path.GetFileName(p.TrimEnd('\\')),
                        FullPath = p,
                        IsDirectory = isDir,
                        SizeBytes = size,
                        SizeText = isDir ? "" : FormatSize(size),
                        TypeText = isDir ? "Tagged Folder" : "Tagged File",
                        DateModifiedText = modified.ToString("yyyy-MM-dd HH:mm"),
                        IconSize = _gridIconSize,
                        Icon = GetFastIcon(p, isDir)
                    });
                }
                catch { }
            }
        }

        private void LoadZipEntries(string virtualZipPath)
        {
            var split = virtualZipPath.Substring(ZipPrefix.Length).Split('|');
            string zipPath = split[0];
            string prefix = split.Length > 1 ? split[1].Replace('\\', '/').TrimStart('/') : "";
            if (!File.Exists(zipPath)) { NavigateTo(Path.GetDirectoryName(zipPath) ?? ThisPcPath); return; }

            try
            {
                using var archive = ZipFile.OpenRead(zipPath);
                var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var entry in archive.Entries)
                {
                    string norm = entry.FullName.Replace('\\', '/');
                    if (!string.IsNullOrEmpty(prefix) && !norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string rel = norm.Substring(prefix.Length).TrimStart('/');
                    if (string.IsNullOrEmpty(rel)) continue;

                    int slash = rel.IndexOf('/');
                    if (slash >= 0)
                    {
                        string dirName = rel.Substring(0, slash);
                        if (!seenDirs.Add(dirName)) continue;
                        string innerDir = prefix + dirName + "/";
                        _allEntries.Add(new FileItemEntry
                        {
                            Name = dirName,
                            FullPath = $"{ZipPrefix}{zipPath}|{innerDir}",
                            OriginalPath = innerDir,
                            IsDirectory = true,
                            IsZipEntry = true,
                            TypeText = "Archive Folder",
                            IconSize = _gridIconSize,
                            Icon = LoadFmIcon("fm-folder.png")
                        });
                    }
                    else
                    {
                        _allEntries.Add(new FileItemEntry
                        {
                            Name = rel,
                            FullPath = $"{ZipPrefix}{zipPath}|{norm}",
                            OriginalPath = norm,
                            IsDirectory = false,
                            IsZipEntry = true,
                            SizeBytes = entry.Length,
                            SizeText = FormatSize(entry.Length),
                            DateModifiedText = entry.LastWriteTime.DateTime.ToString("yyyy-MM-dd HH:mm"),
                            TypeText = "Archived File",
                            IconSize = _gridIconSize,
                            Icon = GetFastIcon(rel, false)
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Archive Browser", "Cannot Read ZIP", ex.Message);
            }
        }

        private void OpenZipEntry(FileItemEntry item)
        {
            try
            {
                string zipPath = item.FullPath.Substring(ZipPrefix.Length).Split('|')[0];
                using var archive = ZipFile.OpenRead(zipPath);
                var entry = archive.GetEntry(item.OriginalPath);
                if (entry == null) return;
                string tmpDir = Directory.CreateTempSubdirectory("SmartDE_ZipPreview_").FullName;
                SafeArchiveHelper.EnsureSafeDirectoryTree(tmpDir, tmpDir);
                string safeName = Path.GetFileName(item.Name);
                if (string.IsNullOrWhiteSpace(safeName) || safeName is "." or "..")
                    throw new InvalidDataException("Invalid archive entry filename.");
                string dest = SafeArchiveHelper.ValidateDestinationInsideRoot(tmpDir, safeName);
                SafeArchiveHelper.EnsureSafeFileDestination(dest);
                SafeArchiveHelper.ExtractNewFile(entry, dest);
                Win32ShellService.Launch(dest);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Archive Browser", "Open Failed", ex.Message);
            }
        }

        private void ExtractZipEntryToHost(FileItemEntry item)
        {
            try
            {
                string zipPath = item.FullPath.Substring(ZipPrefix.Length).Split('|')[0];
                string hostDir = Path.GetDirectoryName(zipPath) ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                SafeArchiveHelper.EnsureSafeDirectoryTree(hostDir, hostDir);
                using var archive = ZipFile.OpenRead(zipPath);
                if (!item.IsDirectory)
                {
                    var entry = archive.GetEntry(item.OriginalPath);
                    if (entry == null) return;
                    string requested = SafeArchiveHelper.ValidateDestinationInsideRoot(hostDir, item.Name);
                    string dest = GetUniqueDestinationPath(hostDir, Path.GetFileName(requested));
                    SafeArchiveHelper.EnsureSafeFileDestination(dest);
                    SafeArchiveHelper.ExtractNewFile(entry, dest);
                    NotificationService.AddToast("Archive Browser", "Extracted", Path.GetFileName(dest));
                }
                else
                {
                    string requestedFolder = SafeArchiveHelper.ValidateDestinationInsideRoot(hostDir, item.Name);
                    string outFolder = GetUniqueDestinationPath(hostDir, Path.GetFileName(requestedFolder));
                    string relativeOutput = Path.GetRelativePath(hostDir, outFolder);
                    outFolder = SafeArchiveHelper.ValidateDestinationInsideRoot(hostDir, relativeOutput);
                    var filesToExtract = new List<(ZipArchiveEntry Entry, string Destination)>();
                    long remainingBytes = SafeArchiveHelper.DefaultMaxTotalUncompressedBytes;
                    var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var e in archive.Entries)
                    {
                        string norm = e.FullName.Replace('\\', '/');
                        if (!norm.StartsWith(item.OriginalPath, StringComparison.OrdinalIgnoreCase) || norm.EndsWith("/")) continue;
                        string rel = norm.Substring(item.OriginalPath.Length);
                        string destFile = SafeArchiveHelper.ValidateDestinationInsideRoot(outFolder, rel);
                        if (!destinations.Add(destFile))
                            throw new InvalidDataException($"Archive contains duplicate output paths: {e.FullName}");
                        if (filesToExtract.Count >= SafeArchiveHelper.DefaultMaxEntryCount ||
                            e.Length < 0 || e.Length > remainingBytes)
                            throw new InvalidDataException("Archive selection exceeds the extraction limits.");
                        remainingBytes -= e.Length;
                        filesToExtract.Add((e, destFile));
                    }

                    SafeArchiveHelper.EnsureSafeDirectoryTree(outFolder, outFolder);
                    foreach (var (entry, destFile) in filesToExtract)
                    {
                        SafeArchiveHelper.EnsureSafeDirectoryTree(outFolder, Path.GetDirectoryName(destFile) ?? outFolder);
                        SafeArchiveHelper.EnsureSafeFileDestination(destFile);
                        SafeArchiveHelper.ExtractNewFile(entry, destFile);
                    }
                    NotificationService.AddToast("Archive Browser", "Extracted Folder", Path.GetFileName(outFolder));
                }
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Archive Browser", "Extract Failed", ex.Message);
            }
        }

        private void BtnConnectNetwork_Click(object sender, RoutedEventArgs e)
        {
            string? unc = PromptText("Connect Network Share", "UNC Path (e.g. \\\\server\\share):", @"\\");
            if (string.IsNullOrWhiteSpace(unc) || unc.Trim() == @"\\") return;
            unc = unc.Trim();
            if (!ConfigService.Current.FileManagerNetworkPaths.Contains(unc, StringComparer.OrdinalIgnoreCase))
            {
                ConfigService.ReloadFileManagerStateIfChanged();
                ConfigService.Current.FileManagerNetworkPaths.Add(unc);
                ConfigService.SaveFileManagerState();
                BuildSidebar();
            }
            if (Directory.Exists(unc)) NavigateTo(unc);
            else NotificationService.AddToast("Network Share", "Saved Share", $"Saved {unc} (currently unreachable).");
        }

        private async void BtnStorageMap_Click(object sender, RoutedEventArgs e)
        {
            string dir = CurrentTab.CurrentPath;
            if (dir is ThisPcPath or RecycleBinPath || dir.StartsWith(ZipPrefix) || dir.StartsWith(TagPrefix) || !Directory.Exists(dir))
            {
                NotificationService.AddToast("Storage Analyzer", "Select a Folder", "Open a folder or drive first.");
                return;
            }
            try
            {
                TxtStatusLeft.Text = "Analyzing folder storage...";
                var rows = await Task.Run(() =>
                {
                    var list = new List<(string Name, string Path, bool IsDir, long Bytes)>();
                    var opts = new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        RecurseSubdirectories = true,
                        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
                    };
                    try
                    {
                        foreach (var sub in Directory.EnumerateDirectories(dir))
                        {
                            long sz = 0;
                            try
                            {
                                var subAttr = File.GetAttributes(sub);
                                if ((subAttr & FileAttributes.ReparsePoint) != 0) continue;
                                foreach (var f in new DirectoryInfo(sub).EnumerateFiles("*", opts)) sz += f.Length;
                            }
                            catch { }
                            list.Add((Path.GetFileName(sub), sub, true, sz));
                        }
                        foreach (var f in new DirectoryInfo(dir).EnumerateFiles())
                            list.Add((f.Name, f.FullName, false, f.Length));
                    }
                    catch { }
                    return list.OrderByDescending(x => x.Bytes).Take(30).ToList();
                });

                long total = Math.Max(1, rows.Sum(r => r.Bytes));
                TxtStatusLeft.Text = $"Storage analyzed: {FormatSize(total)}";

                var dlg = CreateThemedToolWindow($"Storage Map — {Path.GetFileName(dir)}", 520, 440, out var bodyPanel);
                var scroll = new ScrollViewer { MaxHeight = 350, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                var stack = new StackPanel();
                foreach (var r in rows)
                {
                    double pct = r.Bytes * 100.0 / total;
                    var rowBtn = new Button
                    {
                        Style = (Style)FindResource("FmBtn"),
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Margin = new Thickness(0, 2, 0, 2),
                        Padding = new Thickness(8, 5, 8, 5)
                    };
                    var sp = new StackPanel();
                    var top = new DockPanel();
                    top.Children.Add(new TextBlock { Text = $"{FormatSize(r.Bytes)} ({pct:0.0}%)", FontSize = 14.375, Foreground = ThemeEngine.TextSecondaryBrush }.ApplyDockRight());
                    var nameRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var nameIcon = EmptyStateCard.MakeIcon(r.IsDir ? "fm-folder.png" : "fm-file.png", 14);
                    nameIcon.Margin = new Thickness(0, 0, 6, 0);
                    nameRow.Children.Add(nameIcon);
                    nameRow.Children.Add(new TextBlock { Text = r.Name, FontSize = 15, Foreground = ThemeEngine.TextBrush, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                    top.Children.Add(nameRow);
                    sp.Children.Add(top);
                    sp.Children.Add(new ProgressBar { Value = pct, Maximum = 100, Height = 5, Margin = new Thickness(0, 4, 0, 0), Foreground = ThemeEngine.AccentBrush, Background = ThemeEngine.BlendedBgBrush, BorderThickness = new Thickness(0) });
                    rowBtn.Content = sp;
                    if (r.IsDir)
                    {
                        string target = r.Path;
                        rowBtn.Click += (_, _) => { dlg.Close(); NavigateTo(target); };
                    }
                    stack.Children.Add(rowBtn);
                }
                scroll.Content = stack;
                bodyPanel.Children.Add(scroll);
                dlg.ShowDialog();
            }
            catch (Exception ex)
            {
                TxtStatusLeft.Text = $"Storage analysis failed: {ex.Message}";
            }
        }

        private async void BtnFindDupes_Click(object sender, RoutedEventArgs e)
        {
            string dir = CurrentTab.CurrentPath;
            if (dir is ThisPcPath or RecycleBinPath || dir.StartsWith(ZipPrefix) || dir.StartsWith(TagPrefix) || !Directory.Exists(dir))
            {
                NotificationService.AddToast("Duplicate Finder", "Select a Folder", "Open a folder first.");
                return;
            }
            try
            {
                TxtStatusLeft.Text = "Scanning for duplicate files...";
                var (groups, scanWasLimited) = await Task.Run(() =>
                {
                    const int maxFilesToInspect = 25000;
                    const long maxBytesToHash = 512L * 1024 * 1024;
                    var opts = new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        RecurseSubdirectories = true,
                        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
                    };
                    var bySize = new Dictionary<long, List<FileInfo>>();
                    bool limited = false;
                    int inspected = 0;
                    try
                    {
                        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", opts))
                        {
                            if (inspected >= maxFilesToInspect)
                            {
                                limited = true;
                                break;
                            }
                            inspected++;
                            try
                            {
                                if (f.Length == 0) continue;
                                if (!bySize.TryGetValue(f.Length, out var list)) bySize[f.Length] = list = new();
                                list.Add(f);
                            }
                            catch { limited = true; }
                        }
                    }
                    catch { limited = true; }

                    var byHash = new Dictionary<string, List<string>>();
                    long bytesHashed = 0;
                    foreach (var kv in bySize.Where(x => x.Value.Count > 1))
                    {
                        foreach (var f in kv.Value)
                        {
                            try
                            {
                                long fileLength = f.Length;
                                if (fileLength > maxBytesToHash - bytesHashed)
                                {
                                    limited = true;
                                    continue;
                                }
                                using var fs = f.OpenRead();
                                string h = Convert.ToHexString(SHA256.HashData(fs));
                                bytesHashed += fileLength;
                                if (!byHash.TryGetValue(h, out var paths)) byHash[h] = paths = new();
                                paths.Add(f.FullName);
                            }
                            catch { limited = true; }
                        }
                    }
                    var found = byHash.Values.Where(v => v.Count > 1).Take(25).ToList();
                    if (byHash.Values.Count(v => v.Count > 1) > found.Count) limited = true;
                    return (found, limited);
                });

                if (groups.Count == 0)
                {
                    TxtStatusLeft.Text = scanWasLimited ? "No duplicates found within the scan limits" : "No duplicate files found";
                    NotificationService.AddToast("Duplicate Finder", scanWasLimited ? "Partial scan" : "Clean",
                        scanWasLimited ? "No duplicates found in the files scanned. The scan limit was reached, so the whole folder may not have been checked." : "No duplicate files found in this folder.");
                    return;
                }

                var dlg = CreateThemedToolWindow($"Duplicate Files ({groups.Count} groups)", 560, 440, out var bodyPanel);
                if (scanWasLimited)
                    bodyPanel.Children.Add(new TextBlock
                    {
                        Text = "Partial scan: the file-count, data-size, or results limit was reached.",
                        Foreground = ThemeEngine.WarningBrush,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 0, 0, 8)
                    });
                var checks = new List<(CheckBox Cb, string Path)>();
                var scroll = new ScrollViewer { MaxHeight = 315, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                var stack = new StackPanel();
                foreach (var grp in groups)
                {
                    stack.Children.Add(new TextBlock { Text = $"Duplicate Group ({grp.Count} copies)", FontSize = 14.375, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.AccentBrush, Margin = new Thickness(0, 6, 0, 2) });
                    for (int i = 0; i < grp.Count; i++)
                    {
                        var cb = new CheckBox
                        {
                            Content = grp[i],
                            IsChecked = i > 0,
                            Foreground = ThemeEngine.TextBrush,
                            FontSize = 14.375,
                            Margin = new Thickness(8, 1, 0, 1)
                        };
                        checks.Add((cb, grp[i]));
                        stack.Children.Add(cb);
                    }
                }
                scroll.Content = stack;
                bodyPanel.Children.Add(scroll);

                var btnDel = new Button { Content = EmptyStateCard.MakeIconText("Move Checked to Recycle Bin", "fm-trash.png", 12, 6), Style = (Style)FindResource("FmAccentBtn"), Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
                btnDel.Click += (_, _) =>
                {
                    int count = 0;
                    foreach (var (cb, p) in checks.Where(c => c.Cb.IsChecked == true))
                    {
                        try { FileSystem.DeleteFile(p, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); count++; } catch { }
                    }
                    dlg.Close();
                    RefreshCurrentFolder(false);
                    NotificationService.AddToast("Duplicate Finder", "Cleaned", $"Moved {count} duplicate(s) to Recycle Bin.");
                };
                bodyPanel.Children.Add(btnDel);
                dlg.ShowDialog();
            }
            catch (Exception ex)
            {
                TxtStatusLeft.Text = $"Duplicate scan failed: {ex.Message}";
            }
        }

        private void BtnCompareSplit_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string leftDir = CurrentTab.CurrentPath;
                string rightDir = _secondaryPath;
                if (!Directory.Exists(leftDir) || !Directory.Exists(rightDir))
                {
                    NotificationService.AddToast("Folder Compare", "Invalid Folders", "Both panes must point to real folders.");
                    return;
                }

                var leftFiles = new DirectoryInfo(leftDir).EnumerateFiles().ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
                var rightFiles = new DirectoryInfo(rightDir).EnumerateFiles().ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
                var diffs = new List<(string Name, string Status, string Src)>();

                foreach (var kv in leftFiles)
                {
                    if (!rightFiles.TryGetValue(kv.Key, out var rf))
                        diffs.Add((kv.Key, "Missing in Right", kv.Value.FullName));
                    else if (kv.Value.LastWriteTimeUtc > rf.LastWriteTimeUtc.AddSeconds(2) || kv.Value.Length != rf.Length)
                        diffs.Add((kv.Key, "Newer / Different in Left", kv.Value.FullName));
                }

                var dlg = CreateThemedToolWindow($"Compare: {Path.GetFileName(leftDir)} ↔ {Path.GetFileName(rightDir)}", 540, 420, out var bodyPanel);
                if (diffs.Count == 0)
                {
                    bodyPanel.Children.Add(EmptyStateCard.Create(
                        "Nothing to sync",
                        $"All top-level files match. Subfolders and files only in {Path.GetFileName(rightDir)} were excluded.",
                        "✓",
                        new Thickness(0, 8, 0, 14)));
                    var closeCmp = new Button { Content = EmptyStateCard.MakeIconText("Close", "fm-exit.png", 12, 5), Style = (Style)FindResource("FmAccentBtn"), Padding = new Thickness(16, 6, 16, 6), HorizontalAlignment = HorizontalAlignment.Right };
                    closeCmp.Click += (_, _) => dlg.Close();
                    bodyPanel.Children.Add(closeCmp);
                    dlg.ShowDialog();
                    return;
                }

                var scroll = new ScrollViewer { MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                var stack = new StackPanel();
                foreach (var d in diffs)
                    stack.Children.Add(new TextBlock { Text = $"• {d.Name}  —  {d.Status}", Foreground = ThemeEngine.TextBrush, FontSize = 15, Margin = new Thickness(0, 2, 0, 2) });
                scroll.Content = stack;
                bodyPanel.Children.Add(scroll);

                var syncBtn = new Button { Content = $"Sync {diffs.Count} File(s) Left → Right", Style = (Style)FindResource("FmAccentBtn"), Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
                syncBtn.Click += (_, _) =>
                {
                    dlg.Close();
                    _ = TransferToFolderAsync(diffs.Select(d => d.Src).ToList(), rightDir, isMove: false);
                };
                bodyPanel.Children.Add(syncBtn);
                dlg.ShowDialog();
            }
            catch (Exception ex)
            {
                TxtStatusLeft.Text = $"Folder comparison failed: {ex.Message}";
                NotificationService.AddToast("Folder Compare", "Could not compare folders", ex.Message);
            }
        }

        private async Task TransformImageAsync(string filePath, string op)
        {
            await Task.Run(() =>
            {
                try
                {
                    using var bmp = new System.Drawing.Bitmap(filePath);
                    string dir = Path.GetDirectoryName(filePath) ?? "";
                    string stem = Path.GetFileNameWithoutExtension(filePath);
                    string origExt = Path.GetExtension(filePath).ToLowerInvariant();
                    var safeFmt = origExt is ".jpg" or ".jpeg" ? System.Drawing.Imaging.ImageFormat.Jpeg
                                : origExt == ".bmp" ? System.Drawing.Imaging.ImageFormat.Bmp
                                : System.Drawing.Imaging.ImageFormat.Png;
                    string safeExt = origExt is ".jpg" or ".jpeg" ? ".jpg" : origExt == ".bmp" ? ".bmp" : ".png";

                    if (op == "png" || op == "jpg")
                    {
                        string outPath = GetUniqueDestinationPath(dir, $"{stem}.{op}");
                        var fmt = op == "png" ? System.Drawing.Imaging.ImageFormat.Png : System.Drawing.Imaging.ImageFormat.Jpeg;
                        bmp.Save(outPath, fmt);
                    }
                    else if (op == "rotate90")
                    {
                        bmp.RotateFlip(System.Drawing.RotateFlipType.Rotate90FlipNone);
                        string outPath = GetUniqueDestinationPath(dir, $"{stem}_rot90{safeExt}");
                        bmp.Save(outPath, safeFmt);
                    }
                    else if (op == "resize50")
                    {
                        int nw = Math.Max(1, bmp.Width / 2), nh = Math.Max(1, bmp.Height / 2);
                        using var resized = new System.Drawing.Bitmap(nw, nh);
                        using (var g = System.Drawing.Graphics.FromImage(resized))
                        {
                            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            g.DrawImage(bmp, 0, 0, nw, nh);
                        }
                        string outPath = GetUniqueDestinationPath(dir, $"{stem}_50pct{safeExt}");
                        resized.Save(outPath, safeFmt);
                    }
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(() => NotificationService.AddToast("Image Tools", "Failed", ex.Message));
                }
            });
            RefreshCurrentFolder(true);
        }

        private Window CreateThemedToolWindow(string title, double w, double h, out StackPanel bodyPanel)
        {
            var dlg = new Window
            {
                Title = title,
                Width = w,
                Height = h,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this
            };
            var root = new Border
            {
                CornerRadius = new CornerRadius(ThemeEngine.IsClassicRetroMode ? 6 : 12),
                Background = ThemeEngine.BlendedBgBrush,
                BorderBrush = ThemeEngine.BorderBrush,
                BorderThickness = new Thickness(ThemeEngine.IsClassicRetroMode ? 2 : 1.2),
                Padding = new Thickness(16),
                Effect = ThemeEngine.IsClassicRetroMode ? ThemeEngine.CreateClassicShadowEffect() : null
            };
            bodyPanel = new StackPanel();
            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var closeBtn = new Button { Content = EmptyStateCard.MakeIcon("fm-close.png", 11), Style = (Style)FindResource("FmBtn"), Padding = new Thickness(7, 4, 7, 4), ToolTip = "Close" };
            closeBtn.Click += (_, _) => dlg.Close();
            DockPanel.SetDock(closeBtn, Dock.Right);
            hdr.Children.Add(closeBtn);
            hdr.Children.Add(new TextBlock { Text = title, FontSize = 18.125, FontWeight = FontWeights.SemiBold, Foreground = ThemeEngine.TextBrush, VerticalAlignment = VerticalAlignment.Center });
            bodyPanel.Children.Add(hdr);
            root.Child = bodyPanel;
            dlg.Content = root;
            return dlg;
        }

        #region Tab Presets, Git Status, Bulk Timestamp/EXIF, Symlinks & Shredder

        private void BtnTabPresets_Click(object sender, RoutedEventArgs e)
        {
            ConfigService.ReloadFileManagerStateIfChanged();
            var menu = new ContextMenu();
            menu.Items.Add(MakeMenuItem("Save Current Tabs as Preset...", (_, _) =>
            {
                string? name = PromptText("Save Tab Preset", "Preset name:", "Workspace");
                if (string.IsNullOrWhiteSpace(name)) return;
                ConfigService.ReloadFileManagerStateIfChanged();
                ConfigService.Current.FileManagerTabWorkspaces[name.Trim()] = _tabs.Select(t => t.CurrentPath).ToList();
                if (ConfigService.SaveFileManagerState())
                    NotificationService.AddToast("Tab Presets", "Saved", $"Saved {_tabs.Count} tab(s) as \"{name.Trim()}\".");
                else
                    NotificationService.AddToast("Tab Presets", "Could not save preset", ConfigService.LastSaveError ?? "Write failed.");
            }, "fm-bookmark.png"));

            var presets = ConfigService.Current.FileManagerTabWorkspaces;
            if (presets.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (var kv in presets)
                {
                    string presetName = kv.Key;
                    var paths = kv.Value;
                    menu.Items.Add(MakeMenuItem($"Open: {presetName} ({paths.Count} tabs)", (_, _) =>
                    {
                        if (paths.Count == 0) return;
                        _tabs.Clear();
                        foreach (var p in paths) AddNewTab(ResolveInitialPath(p), selectAfter: false);
                        if (_tabs.Count == 0) AddNewTab(ThisPcPath, selectAfter: false);
                        _activeTabIndex = 0;
                        LoadDirectory(CurrentTab.CurrentPath);
                        RenderTabs();
                    }, "fm-tab.png"));
                }

                var delMenu = new MenuItem { Header = "Delete Preset", Icon = EmptyStateCard.MakeIcon("fm-trash.png") };
                foreach (var key in presets.Keys.ToList())
                {
                    string k = key;
                    delMenu.Items.Add(MakeMenuItem(k, (_, _) =>
                    {
                        ConfigService.ReloadFileManagerStateIfChanged();
                        ConfigService.Current.FileManagerTabWorkspaces.Remove(k);
                        if (!ConfigService.SaveFileManagerState())
                            NotificationService.AddToast("Tab Presets", "Could not delete preset", ConfigService.LastSaveError ?? "Write failed.");
                    }, "fm-trash.png"));
                }
                menu.Items.Add(new Separator());
                menu.Items.Add(delMenu);
            }

            menu.PlacementTarget = BtnTabPresets;
            menu.IsOpen = true;
        }

        private static string? FindGitRoot(string path)
        {
            try
            {
                var dir = new DirectoryInfo(path);
                while (dir != null)
                {
                    if (Directory.Exists(Path.Combine(dir.FullName, ".git")))
                        return dir.FullName;
                    dir = dir.Parent;
                }
            }
            catch { }
            return null;
        }

        private static string? ReadGitBranch(string path)
        {
            string? root = FindGitRoot(path);
            if (root == null) return null;
            try
            {
                string headPath = Path.Combine(root, ".git", "HEAD");
                if (!File.Exists(headPath)) return null;
                string head = File.ReadAllText(headPath).Trim();
                if (head.StartsWith("ref: refs/heads/", StringComparison.OrdinalIgnoreCase))
                    return head.Substring("ref: refs/heads/".Length);
                return head.Length >= 7 ? head.Substring(0, 7) : head;
            }
            catch { return null; }
        }

        private async Task DetectGitRepoAsync(string path)
        {
            if (path is ThisPcPath or RecycleBinPath || path.StartsWith(ZipPrefix) || path.StartsWith(TagPrefix) || !Directory.Exists(path))
            {
                GitBranchBadge.Visibility = Visibility.Collapsed;
                return;
            }

            var (branch, statusMap) = await Task.Run(async () =>
            {
                string? br = ReadGitBranch(path);
                if (br == null) return ((string?)null, (Dictionary<string, string>?)null);

                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    var psi = new ProcessStartInfo("git", "status --porcelain")
                    {
                        WorkingDirectory = path,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
                        var outputTask = proc.StandardOutput.ReadToEndAsync();
                        var errorTask = proc.StandardError.ReadToEndAsync();
                        try
                        {
                            await proc.WaitForExitAsync(timeout.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            try { proc.Kill(entireProcessTree: true); } catch { }
                            try { await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
                            try { await Task.WhenAll(outputTask, errorTask).WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
                            return (br, map);
                        }

                        string output = await outputTask;
                        _ = await errorTask;
                        string? root = FindGitRoot(path);
                        if (root == null) return (br, map);
                        foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (line.Length < 4) continue;
                            string code = line.Substring(0, 2).Trim();
                            string rel = line.Substring(3).Trim();
                            int arrowIdx = rel.IndexOf(" -> ", StringComparison.Ordinal);
                            if (arrowIdx >= 0) rel = rel.Substring(arrowIdx + 4).Trim();
                            rel = rel.Trim('"').Replace('/', Path.DirectorySeparatorChar);
                            string full = Path.GetFullPath(Path.Combine(root, rel));
                            map[full] = code == "??" ? "?" : code;
                        }
                    }
                }
                catch { }
                return (br, map);
            });

            if (!string.Equals(CurrentTab.CurrentPath, path, StringComparison.OrdinalIgnoreCase)) return;
            if (string.IsNullOrEmpty(branch))
            {
                GitBranchBadge.Visibility = Visibility.Collapsed;
                return;
            }

            TxtGitBranch.Text = branch;
            GitBranchBadge.Visibility = Visibility.Visible;

            if (statusMap != null && statusMap.Count > 0)
            {
                foreach (var entry in _allEntries)
                {
                    if (statusMap.TryGetValue(entry.FullPath, out var st))
                    {
                        entry.GitStatusText = st;
                        entry.GitStatusBrush = st == "?"
                            ? new SolidColorBrush(Color.FromRgb(15, 118, 82))
                            : st.Contains('A')
                                ? new SolidColorBrush(Color.FromRgb(29, 78, 216))
                                : new SolidColorBrush(Color.FromRgb(161, 98, 7));
                    }
                }
            }
        }

        private void SetModifiedDateForSelection(List<FileItemEntry> sel)
        {
            var items = sel.Where(s => !s.IsDrive && !s.IsRecycleItem && !s.IsZipEntry).ToList();
            if (items.Count == 0) return;
            string? input = PromptText("Set Modified Date", "Date/time (yyyy-MM-dd HH:mm):", DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            if (string.IsNullOrWhiteSpace(input) || !DateTime.TryParse(input, out var dt))
            {
                if (!string.IsNullOrWhiteSpace(input))
                    NotificationService.AddToast("Set Modified Date", "Invalid Date", "Use format yyyy-MM-dd HH:mm.");
                return;
            }
            foreach (var item in items)
            {
                try
                {
                    if (item.IsDirectory) Directory.SetLastWriteTime(item.FullPath, dt);
                    else File.SetLastWriteTime(item.FullPath, dt);
                }
                catch { }
            }
            RefreshCurrentFolder(true);
            NotificationService.AddToast("Timestamps Updated", $"{items.Count} item(s)", dt.ToString("yyyy-MM-dd HH:mm"));
        }

        private async Task StripExifForSelectionAsync(List<FileItemEntry> sel)
        {
            var imgs = sel.Where(s => !s.IsDirectory && !s.IsDrive &&
                Path.GetExtension(s.FullPath).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png").ToList();
            if (imgs.Count == 0) return;

            int count = await Task.Run(() =>
            {
                int done = 0;
                foreach (var img in imgs)
                {
                    try
                    {
                        byte[] bytes = File.ReadAllBytes(img.FullPath);
                        using var ms = new MemoryStream(bytes);
                        using var src = new System.Drawing.Bitmap(ms);
                        using var clean = new System.Drawing.Bitmap(src.Width, src.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        using (var g = System.Drawing.Graphics.FromImage(clean))
                            g.DrawImage(src, 0, 0, src.Width, src.Height);
                        string ext = Path.GetExtension(img.FullPath).ToLowerInvariant();
                        var fmt = ext is ".jpg" or ".jpeg" ? System.Drawing.Imaging.ImageFormat.Jpeg : System.Drawing.Imaging.ImageFormat.Png;
                        clean.Save(img.FullPath, fmt);
                        done++;
                    }
                    catch { }
                }
                return done;
            });
            RefreshCurrentFolder(true);
            NotificationService.AddToast("EXIF Stripped", $"{count} image(s)", "Camera & GPS metadata removed.");
        }

        private void CreateSymlinkOrJunction()
        {
            if (CurrentTab.CurrentPath is ThisPcPath or RecycleBinPath ||
                CurrentTab.CurrentPath.StartsWith(ZipPrefix) || CurrentTab.CurrentPath.StartsWith(TagPrefix)) return;

            string defTarget = SafeClipboardGetText().Trim().Trim('"');
            string? target = PromptText("Create Symlink / Junction", "Target folder or file path:", defTarget);
            if (string.IsNullOrWhiteSpace(target) || (!Directory.Exists(target) && !File.Exists(target)))
            {
                if (!string.IsNullOrWhiteSpace(target))
                    NotificationService.AddToast("Symlink Failed", "Target Not Found", target);
                return;
            }
            string linkName = Path.GetFileName(target.TrimEnd('\\'));
            if (string.IsNullOrEmpty(linkName)) linkName = "Link";
            string destinationFolder = CurrentTab.CurrentPath;

            _ = Task.Run(() =>
            {
                string linkPath = "";
                try
                {
                    linkPath = GetUniqueDestinationPath(destinationFolder, linkName);
                    if (Directory.Exists(target))
                    {
                        var junctionStart = new ProcessStartInfo("powershell.exe")
                        {
                            CreateNoWindow = true,
                            UseShellExecute = false
                        };
                        junctionStart.ArgumentList.Add("-NoProfile");
                        junctionStart.ArgumentList.Add("-NonInteractive");
                        junctionStart.ArgumentList.Add("-Command");
                        junctionStart.ArgumentList.Add("New-Item -ItemType Junction -Path $env:SMARTDE_JUNCTION_PATH -Target $env:SMARTDE_JUNCTION_TARGET -ErrorAction Stop | Out-Null");
                        junctionStart.Environment["SMARTDE_JUNCTION_PATH"] = linkPath;
                        junctionStart.Environment["SMARTDE_JUNCTION_TARGET"] = target;
                        using var p = Process.Start(junctionStart);
                        if (p == null || !p.WaitForExit(3000) || p.ExitCode != 0)
                        {
                            try { if (p is { HasExited: false }) p.Kill(entireProcessTree: true); } catch { }
                            throw new IOException("Windows could not create the junction.");
                        }
                    }
                    else
                    {
                        File.CreateSymbolicLink(linkPath, target);
                    }

                    if (!Directory.Exists(linkPath) && !File.Exists(linkPath))
                        throw new IOException("Verify permissions or NTFS volume support.");

                    Dispatcher.BeginInvoke(() =>
                    {
                        if (App.IsShuttingDown) return;
                        RefreshCurrentFolder(false);
                        SelectItemByPath(linkPath);
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!App.IsShuttingDown)
                            NotificationService.AddToast("Symlink Failed", ex.GetType().Name, ex.Message);
                    });
                }
            });
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(
            string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [StructLayout(LayoutKind.Sequential)]
        private struct FileStandardInfo
        {
            public long AllocationSize, EndOfFile;
            public uint NumberOfLinks;
            public byte DeletePending, Directory;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
            int infoClass, out FileStandardInfo info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
            int infoClass, ref int delete, uint size);

        private static void ShredFileCore(string path)
        {
            // Open the entry itself and keep exclusive access through deletion.
            const uint writeAndDelete = 0x40000000 | 0x10000 | 0x80;
            const uint openExisting = 3, openReparsePoint = 0x00200000;
            using var handle = CreateFileW(path, writeAndDelete, 0, IntPtr.Zero, openExisting, openReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            if ((File.GetAttributes(handle) & (FileAttributes.ReparsePoint | FileAttributes.ReadOnly | FileAttributes.Directory)) != 0 ||
                !GetFileInformationByHandleEx(handle, 1, out var info, (uint)Marshal.SizeOf<FileStandardInfo>()) ||
                info.NumberOfLinks != 1 || info.DeletePending != 0)
                throw new IOException("Shredding requires a writable, unlinked regular file.");
            long len = info.EndOfFile;
            byte[] buf = new byte[(int)Math.Min(65536L, Math.Max(1L, len))];
            using (var fs = new FileStream(handle, FileAccess.Write))
            {
                for (int pass = 0; pass < 3; pass++)
                {
                    fs.Position = 0;
                    long remaining = len;
                    while (remaining > 0)
                    {
                        int chunk = (int)Math.Min(buf.Length, remaining);
                        if (pass == 1) Array.Clear(buf, 0, chunk);
                        else RandomNumberGenerator.Fill(buf.AsSpan(0, chunk));
                        fs.Write(buf, 0, chunk);
                        remaining -= chunk;
                    }
                    fs.Flush(true);
                }
                int delete = 1;
                if (!SetFileInformationByHandle(handle, 4 /* FileDispositionInfo */, ref delete, sizeof(int)))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        private async Task SecureShredSelectedAsync(List<FileItemEntry> sel)
        {
            var files = sel.Where(s => !s.IsDirectory && !s.IsDrive && !s.IsRecycleItem && !s.IsZipEntry).ToList();
            if (files.Count == 0) return;

            var res = EmberMessageDialog.Show(
                this,
                $"Overwrite {files.Count} file(s) three times and delete them? This cannot be undone. Linked and read-only files will be skipped.",
                "Secure File Shredder",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                origin: "Smart DE Files",
                isDanger: true);
            if (res != MessageBoxResult.Yes) return;

            ProgressPanel.Visibility = Visibility.Visible;
            TxtProgress.Text = "Shredding...";
            int shredded = await Task.Run(() =>
            {
                int done = 0;
                foreach (var f in files)
                {
                    try { ShredFileCore(f.FullPath); done++; } catch { }
                }
                return done;
            });
            ProgressPanel.Visibility = Visibility.Collapsed;
            RefreshCurrentFolder(false);
            NotificationService.AddToast("Secure Shredder", shredded == files.Count ? "Complete" : "Some files could not be shredded",
                $"Shredded {shredded} of {files.Count} file(s).");
        }

        private async Task BatchTransformImagesAsync(List<string> paths, string op)
        {
            foreach (var p in paths)
                await TransformImageAsync(p, op);
            NotificationService.AddToast("Image Tools", "Batch Complete", $"Processed {paths.Count} image(s).");
        }

        private void CompareTextFiles(string fileA, string fileB)
        {
            try
            {
                if (new FileInfo(fileA).Length > 5 * 1024 * 1024 || new FileInfo(fileB).Length > 5 * 1024 * 1024)
                {
                    NotificationService.AddToast("File Diff", "File Too Large", "Line diff supports files up to 5 MB.");
                    return;
                }
                string[] linesA = File.ReadAllLines(fileA);
                string[] linesB = File.ReadAllLines(fileB);
                var dlg = CreateThemedToolWindow($"Diff: {Path.GetFileName(fileA)} ↔ {Path.GetFileName(fileB)}", 640, 480, out var bodyPanel);
                var scroll = new ScrollViewer { MaxHeight = 390, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                var stack = new StackPanel();
                int max = Math.Min(600, Math.Max(linesA.Length, linesB.Length));
                for (int i = 0; i < max; i++)
                {
                    string a = i < linesA.Length ? linesA[i] : "";
                    string b = i < linesB.Length ? linesB[i] : "";
                    if (string.Equals(a, b, StringComparison.Ordinal))
                    {
                        stack.Children.Add(new TextBlock { Text = $"  {i + 1,4}: {a}", FontFamily = new FontFamily("Consolas"), FontSize = 14.375, Foreground = ThemeEngine.TextSecondaryBrush });
                    }
                    else
                    {
                        if (i < linesA.Length)
                            stack.Children.Add(new TextBlock { Text = $"- {i + 1,4}: {a}", FontFamily = new FontFamily("Consolas"), FontSize = 14.375, Foreground = new SolidColorBrush(Color.FromRgb(239, 68, 68)) });
                        if (i < linesB.Length)
                            stack.Children.Add(new TextBlock { Text = $"+ {i + 1,4}: {b}", FontFamily = new FontFamily("Consolas"), FontSize = 14.375, Foreground = new SolidColorBrush(Color.FromRgb(16, 185, 129)) });
                    }
                }
                scroll.Content = stack;
                bodyPanel.Children.Add(scroll);
                dlg.ShowDialog();
            }
            catch (Exception ex) { NotificationService.AddToast("File Diff", "Failed", ex.Message); }
        }

        private static int SplitFileCore(string sourceFilePath, string outputBasePath, long chunkBytes)
        {
            if (chunkBytes < 1024)
                throw new ArgumentOutOfRangeException(nameof(chunkBytes), "Chunk size must be at least 1 KB.");

            int part = 0;
            byte[] buf = new byte[(int)Math.Min(65536L, Math.Max(1024L, chunkBytes))];
            var createdParts = new List<string>();
            try
            {
                using var src = File.OpenRead(sourceFilePath);
                if (src.Length == 0) throw new InvalidDataException("An empty file cannot be split.");
                while (src.Position < src.Length)
                {
                    part++;
                    string outPath = $"{outputBasePath}.part{part:D3}";
                    using var dst = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    createdParts.Add(outPath);
                    long remaining = Math.Min(chunkBytes, src.Length - src.Position);
                    while (remaining > 0)
                    {
                        int read = src.Read(buf, 0, (int)Math.Min(buf.Length, remaining));
                        if (read <= 0) throw new EndOfStreamException("The source ended before the split part was complete.");
                        dst.Write(buf, 0, read);
                        remaining -= read;
                    }
                }
                return part;
            }
            catch
            {
                foreach (string created in createdParts)
                {
                    try { File.Delete(created); } catch { }
                }
                throw;
            }
        }

        private static string GetUniqueSplitBasePath(string filePath)
        {
            string directory = Path.GetDirectoryName(filePath) ?? "";
            string name = Path.GetFileName(filePath);
            bool HasParts(string candidate)
            {
                string prefix = Path.GetFileName(candidate) + ".part";
                return Directory.EnumerateFiles(directory)
                    .Any(path => Path.GetFileName(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            }

            if (!HasParts(filePath)) return filePath;
            string stem = Path.GetFileNameWithoutExtension(name);
            string extension = Path.GetExtension(name);
            for (int index = 1; ; index++)
            {
                string candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
                if (!HasParts(candidate)) return candidate;
            }
        }

        private async Task SplitFileAsync(string filePath)
        {
            string? mbStr = PromptText("Split File", "Chunk size in MB (min 0.01 MB):", "10");
            if (!double.TryParse(mbStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double mb) &&
                !double.TryParse(mbStr, out mb))
                return;
            if (!double.IsFinite(mb) || mb <= 0) return;
            long chunkBytes = (long)Math.Round(mb * 1024.0 * 1024.0);
            if (chunkBytes < 1024)
            {
                NotificationService.AddToast("Split File", "Chunk Too Small", "Minimum chunk size is 0.001 MB (1 KB).");
                return;
            }

            ProgressPanel.Visibility = Visibility.Visible;
            TxtProgress.Text = "Splitting...";
            try
            {
                string splitBasePath = GetUniqueSplitBasePath(filePath);
                int parts = await Task.Run(() => SplitFileCore(filePath, splitBasePath, chunkBytes));
                RefreshCurrentFolder(false);
                NotificationService.AddToast("Split File", "Complete", $"Created {parts} part(s) for {Path.GetFileName(splitBasePath)}.");
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Split File Failed", Path.GetFileName(filePath), ex.Message);
            }
            finally
            {
                ProgressPanel.Visibility = Visibility.Collapsed;
            }
        }

        private static void MergeSplitPartsCore(string firstPartPath, string outPath)
        {
            string stem = firstPartPath.Substring(0, firstPartPath.Length - ".part001".Length);
            bool createdOutput = false;
            try
            {
                using (var dst = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    createdOutput = true;
                    int part = 1;
                    while (true)
                    {
                        string p = $"{stem}.part{part:D3}";
                        if (!File.Exists(p)) break;
                        using var src = File.OpenRead(p);
                        src.CopyTo(dst);
                        part++;
                    }
                    if (part == 1) throw new InvalidDataException("The first split part is missing.");

                    string directory = Path.GetDirectoryName(stem) ?? "";
                    string prefix = Path.GetFileName(stem) + ".part";
                    bool laterPartExists = Directory.EnumerateFiles(directory).Any(path =>
                    {
                        string name = Path.GetFileName(path);
                        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                               int.TryParse(name.Substring(prefix.Length), out int number) && number >= part;
                    });
                    if (laterPartExists)
                        throw new InvalidDataException($"Split part {part:D3} is missing; the output was not completed.");
                }
            }
            catch
            {
                if (createdOutput)
                {
                    try { File.Delete(outPath); } catch { }
                }
                throw;
            }
        }

        private async Task MergeSplitPartsAsync(string firstPartPath)
        {
            string stem = firstPartPath.Substring(0, firstPartPath.Length - ".part001".Length);
            string outPath = GetUniqueDestinationPath(Path.GetDirectoryName(firstPartPath) ?? "", Path.GetFileName(stem));
            ProgressPanel.Visibility = Visibility.Visible;
            TxtProgress.Text = "Merging...";
            try
            {
                await Task.Run(() => MergeSplitPartsCore(firstPartPath, outPath));
                RefreshCurrentFolder(false);
                SelectItemByPath(outPath);
                NotificationService.AddToast("Merge Parts", "Complete", Path.GetFileName(outPath));
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Merge Parts Failed", Path.GetFileName(firstPartPath), ex.Message);
            }
            finally
            {
                ProgressPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void MountOrUnmountIso(string isoPath, bool mount)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var isoStart = new ProcessStartInfo("powershell.exe")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    isoStart.ArgumentList.Add("-NoProfile");
                    isoStart.ArgumentList.Add("-NonInteractive");
                    isoStart.ArgumentList.Add("-WindowStyle");
                    isoStart.ArgumentList.Add("Hidden");
                    isoStart.ArgumentList.Add("-Command");
                    isoStart.ArgumentList.Add("$ErrorActionPreference='Stop';$expected=$env:SMARTDE_ISO_MOUNT -eq '1';if($expected){Mount-DiskImage -ImagePath $env:SMARTDE_ISO_PATH -ErrorAction Stop | Out-Null}else{Dismount-DiskImage -ImagePath $env:SMARTDE_ISO_PATH -ErrorAction Stop};$attached=[bool](Get-DiskImage -ImagePath $env:SMARTDE_ISO_PATH -ErrorAction Stop).Attached;if($attached -ne $expected){throw 'The disk image did not reach the requested mount state.'}");
                    isoStart.Environment["SMARTDE_ISO_PATH"] = isoPath;
                    isoStart.Environment["SMARTDE_ISO_MOUNT"] = mount ? "1" : "0";
                    using (var p = Process.Start(isoStart))
                    {
                        if (p == null) throw new IOException("Windows could not start the ISO helper.");
                        var stdoutTask = p.StandardOutput.ReadToEndAsync();
                        var stderrTask = p.StandardError.ReadToEndAsync();
                        if (!p.WaitForExit(15000))
                        {
                            try { p.Kill(entireProcessTree: true); } catch { }
                            throw new TimeoutException("The ISO operation timed out.");
                        }
                        string output = stdoutTask.GetAwaiter().GetResult().Trim();
                        string error = stderrTask.GetAwaiter().GetResult().Trim();
                        if (p.ExitCode != 0)
                        {
                            string details = string.IsNullOrWhiteSpace(error) ? output : error;
                            throw new IOException(string.IsNullOrWhiteSpace(details)
                                ? $"PowerShell failed with exit code {p.ExitCode}."
                                : details);
                        }
                    }
                    Dispatcher.BeginInvoke(() =>
                    {
                        BuildSidebar();
                        NotificationService.AddToast("ISO Image", mount ? "Mounted" : "Unmounted", Path.GetFileName(isoPath));
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(() => NotificationService.AddToast("ISO Image", "Failed", ex.Message));
                }
            });
        }

        #endregion

        #endregion

        #endregion
    }

    internal static class DockPanelExt
    {
        public static T ApplyDockRight<T>(this T el) where T : UIElement
        {
            DockPanel.SetDock(el, Dock.Right);
            return el;
        }
    }
}
