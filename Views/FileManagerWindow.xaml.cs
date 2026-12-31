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
                    Path.GetFileName(SplitZipVirtualPath(CurrentPath).ZipPath),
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
            public bool IsFileSystemItem => !IsDrive && !IsRecycleItem && !IsZipEntry;
            // Search results decorate Name with the relative folder, so file
            // operations must use the name on disk.
            public string RealName => IsFileSystemItem && Path.GetFileName(FullPath.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : Name;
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
            private ImageSource? _icon;
            public ImageSource? Icon { get => _icon; set { _icon = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayImage)); } }

            public ImageSource? Thumbnail { get => _thumbnail; set { _thumbnail = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayImage)); } }
            public ImageSource? DisplayImage => Thumbnail ?? Icon;

            public bool IsRenaming { get => _isRenaming; set { _isRenaming = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsNotRenaming)); } }
            public bool IsItemSelected { get => _isItemSelected; set { if (_isItemSelected == value) return; _isItemSelected = value; OnPropertyChanged(); } }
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
        private readonly List<string> _zipPreviewDirs = new();
        private int _activeTabIndex = -1;
        private List<FileItemEntry> _allEntries = new();
        private List<FileItemEntry>? _searchResults;
        private string _searchStatus = "";
        private bool _searchPending;
        private bool _suppressSearchChanged;
        private HashSet<string>? _pendingSelection;
        private bool _refreshAfterRename;
        private CancellationTokenSource? _smartFilterCts;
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
        private readonly Stack<(string Kind, string Src, string Dest, FileStamp? Stamp)> _undoStack = new();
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
            ContentAwareWindowHelper.Attach(this, preferredWidth: 1220, preferredHeight: 740,
                managesOwnBounds: () => _isSoftMaximized, onDisplayChanged: () => { if (IsLoaded) ApplySafeBoundsForState(); });

            _watcherDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            _watcherDebounce.Tick += (_, _) =>
            {
                _watcherDebounce.Stop();
                // Rebuilding the list now would discard the name being typed.
                if (_renamingEntry != null) { _refreshAfterRename = true; return; }
                // A closed (hidden) window catches up the next time it opens.
                if (IsLoaded && !IsVisible) { _refreshWhenShown = true; return; }
                RefreshCurrentFolder(keepSelection: true);
            };
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible && _refreshWhenShown) RefreshCurrentFolder(keepSelection: true);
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
                foreach (string dir in _zipPreviewDirs)
                {
                    try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
                }
                _zipPreviewDirs.Clear();
                StopWatcher();
                _iconCts?.Cancel();
                try { _watcherDebounce.Stop(); } catch { }
                foreach (var cts in new[]
                {
                    System.Threading.Interlocked.Exchange(ref _searchCts, null),
                    System.Threading.Interlocked.Exchange(ref _smartFilterCts, null),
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

            // Set the view and sort label first so the first folder is only listed once.
            if (string.Equals(cfg.FileManagerViewMode, "Grid", StringComparison.OrdinalIgnoreCase))
                BtnViewMode_Click(this, new RoutedEventArgs());
            UpdateSortLabel(_sortMode);

            if (string.IsNullOrWhiteSpace(initialPath) && cfg.FileManagerSessionTabs.Count > 0)
            {
                foreach (var t in cfg.FileManagerSessionTabs)
                    _tabs.Add(new FmTab { CurrentPath = ResolveInitialPath(t) });
                _activeTabIndex = 0;
                LoadDirectory(CurrentTab.CurrentPath);
                RenderTabs();
            }
            else
            {
                AddNewTab(ResolveInitialPath(initialPath), selectAfter: true);
            }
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

            // Navigating reloads the folder, so skip the catch-up refresh on show.
            if (_refreshWhenShown && !newTab && _tabs.Count > 0)
            {
                _refreshWhenShown = false;
                if (string.Equals(CurrentTab.CurrentPath, target, StringComparison.OrdinalIgnoreCase))
                    LoadDirectory(CurrentTab.CurrentPath);
            }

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
            {
                FileAttributes attrs;
                try { attrs = File.GetAttributes(fullPath); } catch { attrs = FileAttributes.System; }
                if (Path.GetPathRoot(fullPath)?.Length >= fullPath.TrimEnd('\\').Length) attrs = FileAttributes.System;
                return GetFolderIcon(fullPath, attrs);
            }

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

        private static ImageSource? GetFolderIcon(string fullPath, FileAttributes attrs) =>
            IconHelper.GetListedFolderIcon(fullPath, attrs) ?? LoadFmIcon("fm-folder.png");

        private static bool HasOwnIcon(string ext) =>
            ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) || ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".ico", StringComparison.OrdinalIgnoreCase) || ext.Equals(".url", StringComparison.OrdinalIgnoreCase);

        private CancellationTokenSource? _iconCts;
        private bool _refreshWhenShown;

        /// <summary>Fills in per-file shell icons after the listing is on screen.</summary>
        private void LoadDeferredIcons(List<FileItemEntry> entries)
        {
            var cts = _iconCts = new CancellationTokenSource();
            var token = cts.Token;
            var ordered = entries.OrderBy(e => e.Name, NaturalNameComparer.Instance).ToList();
            // Shell icon handlers expect an STA thread.
            var worker = new Thread(() =>
            {
                var batch = new List<(FileItemEntry Entry, ImageSource? Icon)>();
                var clock = Stopwatch.StartNew();
                void Flush()
                {
                    var ready = batch.ToArray();
                    batch.Clear();
                    clock.Restart();
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                    {
                        if (token.IsCancellationRequested) return;
                        foreach (var (entry, icon) in ready) if (icon != null) entry.Icon = icon;
                    });
                }
                foreach (var entry in ordered)
                {
                    if (token.IsCancellationRequested) return;
                    try { batch.Add((entry, IconHelper.GetIconForPath(entry.FullPath, isDirectory: false))); } catch { }
                    if (clock.ElapsedMilliseconds > 80) Flush();
                }
                if (batch.Count > 0) Flush();
            }) { IsBackground = true, Name = "Files icons" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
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
            if (index < 0 || index >= _tabs.Count) return;
            _tabs.RemoveAt(index);
            if (index < _activeTabIndex) _activeTabIndex--;
            else if (index == _activeTabIndex)
            {
                _activeTabIndex = Math.Min(index, _tabs.Count - 1);
                LoadDirectory(CurrentTab.CurrentPath);
            }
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
                if (!string.IsNullOrEmpty(TxtSearch.Text)) LoadDirectory(tab.CurrentPath);
                else RefreshCurrentFolder(keepSelection: false);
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

        private static bool IsVirtualPath(string path) => path.StartsWith("::", StringComparison.Ordinal);

        private static string? GetParentFolder(string path)
        {
            // Trimming "C:\" to "C:" would resolve against the process working directory.
            try { return Directory.GetParent(Path.TrimEndingDirectorySeparator(NormalizeBookmarkPath(path)))?.FullName; }
            catch { return null; }
        }

        private static string NormalizeUserPath(string? input)
        {
            string p = (input ?? "").Trim().Trim('"').Trim();
            if (p.Length == 0 || IsVirtualPath(p)) return p;
            try
            {
                if (p.Contains('%') && !Path.Exists(p)) p = Environment.ExpandEnvironmentVariables(p);
                if (p == "~" || p.StartsWith("~\\") || p.StartsWith("~/"))
                    p = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + p.Substring(1);
                p = NormalizeBookmarkPath(p.Replace('/', '\\'));
                return Path.IsPathFullyQualified(p) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)) : p;
            }
            catch { return p; }
        }

        private void LoadDirectory(string path, string keepQuery = "")
        {
            StopWatcher();
            _watcherDebounce.Stop();
            _refreshWhenShown = false;
            _iconCts?.Cancel();
            _iconCts = null;
            _thumbCts?.Cancel();
            _searchCts?.Cancel();
            _smartFilterCts?.Cancel();
            _smartFilterCts = null;
            _refreshAfterRename = false;
            CancelInlineRename();
            _searchResults = null;
            _searchPending = false;
            _pendingSelection = null;

            if (path.StartsWith(ZipPrefix, StringComparison.Ordinal))
            {
                string zipPath = SplitZipVirtualPath(path).ZipPath;
                if (!File.Exists(zipPath))
                {
                    path = Path.GetDirectoryName(zipPath) ?? ThisPcPath;
                    CurrentTab.CurrentPath = path;
                    keepQuery = "";
                }
            }

            SetSearchTextSilently(keepQuery);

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
                    string? fallback = GetParentFolder(path);
                    while (!string.IsNullOrEmpty(fallback) && !Directory.Exists(fallback))
                        fallback = GetParentFolder(fallback);
                    path = string.IsNullOrEmpty(fallback) ? ThisPcPath : fallback;
                    CurrentTab.CurrentPath = path;
                    SetSearchTextSilently("");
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
                    var deferred = new List<FileItemEntry>();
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
                                DateModifiedText = FormatStamp(dir.LastWriteTime),
                                TypeText = "File folder",
                                SizeText = "",
                                IconSize = _gridIconSize,
                                Icon = GetFolderIcon(dir.FullName, dir.Attributes)
                            });
                        }
                        catch { }
                    }
                    foreach (var file in di.EnumerateFiles("*", opts))
                    {
                        try
                        {
                            string ext = file.Extension.TrimStart('.').ToUpperInvariant();
                            ImageSource? icon;
                            bool defer = false;
                            if (!HasOwnIcon(file.Extension)) icon = GetFastIcon(file.FullName, isDirectory: false);
                            else if (!IconHelper.TryGetCachedFileIcon(file.FullName, out icon))
                            {
                                icon = LoadFmIcon("fm-file.png");
                                defer = true;
                            }
                            _allEntries.Add(new FileItemEntry
                            {
                                Name = file.Name,
                                FullPath = file.FullName,
                                IsDirectory = false,
                                SizeBytes = file.Length,
                                DateModified = file.LastWriteTime,
                                DateModifiedText = FormatStamp(file.LastWriteTime),
                                TypeText = string.IsNullOrEmpty(ext) ? "File" : $"{ext} File",
                                SizeText = FormatSize(file.Length),
                                IconSize = _gridIconSize,
                                Icon = icon
                            });
                            if (defer) deferred.Add(_allEntries[^1]);
                        }
                        catch { }
                    }
                    if (deferred.Count > 0) LoadDeferredIcons(deferred);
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
            if (IsRecursiveSearchActive()) StartSearch();
            else if (_smartFilterCts != null) TxtStatusLeft.Text = $"Running Smart Filter \"{CurrentTab.Title}\"...";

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
                                DateModifiedText = FormatStamp(deletedAt),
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

            var imageItems = (_searchResults ?? _allEntries)
                .Where(e => !e.IsDirectory && e.IsFileSystemItem && e.Thumbnail == null &&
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
                });
                if (ct.IsCancellationRequested) return;
                if (bmp != null) item.Thumbnail = bmp;
            }
        }

        public void RefreshCurrentFolder(bool keepSelection = true)
        {
            if (_tabs.Count == 0) return;
            var selected = keepSelection ? GetSelectedEntries().Select(x => x.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
            if (selected is { Count: 0 }) selected = _pendingSelection;
            LoadDirectory(CurrentTab.CurrentPath, TxtSearch.Text ?? "");
            if (selected == null || selected.Count == 0) return;
            if (IsListLoading()) _pendingSelection = selected;
            else RestoreSelection(selected);
        }

        private bool IsListLoading() => _searchPending || _smartFilterCts != null;

        private void RestoreSelection(HashSet<string> paths)
        {
            _syncingSelection = true;
            foreach (var item in VisibleEntries.Where(e => paths.Contains(e.FullPath)))
            {
                DetailsList.SelectedItems.Add(item);
                GridIconsList.SelectedItems.Add(item);
            }
            _syncingSelection = false;
            OnSelectionUpdated();
        }

        private void ApplyPendingSelection()
        {
            var pending = _pendingSelection;
            _pendingSelection = null;
            if (pending != null) RestoreSelection(pending);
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

        private static string GetAddressText(string path) => path switch
        {
            ThisPcPath => "This PC",
            RecycleBinPath => "Recycle Bin",
            _ => path
        };

        private void RenderBreadcrumbs(string path)
        {
            BreadcrumbPanel.Children.Clear();
            TxtAddress.Text = GetAddressText(path);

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
            int start = 0;
            if (isUnc && parts.Length >= 2)
            {
                accum = @"\\" + parts[0] + @"\" + parts[1];
                BreadcrumbPanel.Children.Add(new TextBlock
                {
                    Text = "›",
                    Foreground = ThemeEngine.TextSecondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 0, 2, 0),
                    FontSize = 15
                });
                BreadcrumbPanel.Children.Add(MakeCrumb(parts[0] + @"\" + parts[1], accum));
                start = 2;
            }
            for (int i = start; i < parts.Length; i++)
            {
                if (i == 0)
                    accum = parts[0] + "\\";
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
            if (IsVirtualPath(path))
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
            bool canWriteFolder = !IsVirtualPath(CurrentTab.CurrentPath);
            var sel = GetSelectedEntries();
            bool hasSel = sel.Count > 0;
            bool hasNonDriveSel = sel.Any(s => s.IsFileSystemItem);
            bool hasFileSel = sel.Any(s => !s.IsDirectory && s.IsFileSystemItem);
            bool canRename = sel.Count == 1 && sel[0].IsFileSystemItem;
            bool canDelete = sel.Any(s => !s.IsDrive && !s.IsZipEntry);
            bool canQuickLook = sel.Any(s => !s.IsDrive && !s.IsZipEntry);

            BtnNewFolder.IsEnabled = canWriteFolder;
            BtnNewFile.IsEnabled = canWriteFolder;
            BtnPaste.IsEnabled = canWriteFolder;
            BtnCut.IsEnabled = hasNonDriveSel;
            BtnCopy.IsEnabled = hasNonDriveSel;
            BtnRename.IsEnabled = canRename;
            BtnDelete.IsEnabled = canDelete;
            BtnZip.IsEnabled = hasNonDriveSel;
            BtnEncrypt.IsEnabled = hasFileSel;
            BtnQuickLook.IsEnabled = canQuickLook;
            BtnProps.IsEnabled = hasSel ? !sel[0].IsZipEntry : canWriteFolder;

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
                BtnSelDup.IsEnabled = hasNonDriveSel;
                BtnSelRename.IsEnabled = canRename;
                BtnSelZip.IsEnabled = hasNonDriveSel;
                BtnSelQuickLook.IsEnabled = canQuickLook;
                BtnSelDelete.IsEnabled = canDelete;
                BtnSelProps.IsEnabled = !sel[0].IsZipEntry;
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
            AddSidebarLink("Downloads", SearchActionService.GetDownloadsFolder(), iconFile: "fm-downloads.png");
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
            IEnumerable<FileItemEntry> items = _searchResults ?? _allEntries;

            if (_searchResults == null && !string.IsNullOrEmpty(q))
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
            UpdateEmptyState(list.Count);
            OnSelectionUpdated();
        }

        private void UpdateEmptyState(int count)
        {
            EmptyStatePanel.Visibility = count == 0 && !IsListLoading() ? Visibility.Visible : Visibility.Collapsed;
            bool searching = !string.IsNullOrWhiteSpace(TxtSearch.Text);
            bool isVirtual = _tabs.Count > 0 && IsVirtualPath(CurrentTab.CurrentPath);
            TxtEmptyState.Text = searching ? "No matching items" : isVirtual ? "Nothing here" : "This folder is empty";
            var actions = searching || isVirtual ? Visibility.Collapsed : Visibility.Visible;
            TxtEmptyHint.Visibility = actions;
            BtnEmptyNewFolder.Visibility = actions;
        }

        private List<FileItemEntry> VisibleEntries => (DetailsList.ItemsSource as List<FileItemEntry>) ?? _allEntries;
        private ListBox ActiveFileView => _isGridView ? GridIconsList : DetailsList;

        private void FocusActiveFileView()
        {
            var view = ActiveFileView;
            if (view.SelectedItem != null && view.ItemContainerGenerator.ContainerFromItem(view.SelectedItem) is ListBoxItem item && item.Focus())
                return;
            view.Focus();
        }

        private List<FileItemEntry> GetSelectedEntries()
        {
            var src = _isGridView ? GridIconsList.SelectedItems : DetailsList.SelectedItems;
            return src.OfType<FileItemEntry>().ToList();
        }

        private void SelectItemByPath(string path)
        {
            if (IsListLoading())
            {
                _pendingSelection = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { path };
                return;
            }
            var match = VisibleEntries.FirstOrDefault(e => string.Equals(e.FullPath, path, StringComparison.OrdinalIgnoreCase));
            if (match == null) return;
            _syncingSelection = true;
            DetailsList.SelectedItems.Clear();
            GridIconsList.SelectedItems.Clear();
            DetailsList.SelectedItem = match;
            GridIconsList.SelectedItem = match;
            DetailsList.ScrollIntoView(match);
            GridIconsList.ScrollIntoView(match);
            _syncingSelection = false;
            OnSelectionUpdated();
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
            string summary = _searchResults != null ? _searchStatus : $"{total} items";
            if (sel.Count == 0)
            {
                TxtStatusLeft.Text = summary;
            }
            else
            {
                long selBytes = sel.Where(s => !s.IsDirectory).Sum(s => s.SizeBytes);
                TxtStatusLeft.Text = selBytes > 0
                    ? $"{summary}  |  {sel.Count} selected ({FormatSize(selBytes)})"
                    : $"{summary}  |  {sel.Count} selected";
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
            bool hadFocus = SecondaryList.IsKeyboardFocusWithin;
            SecondaryList.ItemsSource = entries;
            if (hadFocus) SecondaryList.Focus();
        }

        private void BtnSecUp_Click(object sender, RoutedEventArgs e)
        {
            var parent = GetParentFolder(_secondaryPath);
            if (parent != null) LoadSecondaryDirectory(parent);
        }

        private void TxtSecondaryPath_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                string p = NormalizeUserPath(TxtSecondaryPath.Text);
                if (Directory.Exists(p)) LoadSecondaryDirectory(p);
            }
        }

        private void SecondaryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is FileItemEntry entry)
                OpenSecondaryItem(entry);
        }

        private void OpenSecondaryItem(FileItemEntry entry)
        {
            if (entry.IsDirectory) LoadSecondaryDirectory(entry.FullPath);
            else NativeShellContextMenuService.InvokeDefaultVerb(this, entry.FullPath, entry.Name);
        }

        private void BtnCopyToSecondary_Click(object sender, RoutedEventArgs e) =>
            _ = TransferToFolderAsync(GetSelectedEntries().Where(s => s.IsFileSystemItem).Select(s => s.FullPath).ToList(), _secondaryPath, isMove: false);

        private void BtnMoveToSecondary_Click(object sender, RoutedEventArgs e) =>
            _ = TransferToFolderAsync(GetSelectedEntries().Where(s => s.IsFileSystemItem).Select(s => s.FullPath).ToList(), _secondaryPath, isMove: true);

        #endregion

        #region File Operations (Async Progress, Inline Rename, Conflict Dialog, Recycle Bin)

        private void OpenSelectedItems(bool inNewTab = false)
        {
            var sel = GetSelectedEntries();
            if (sel.Count == 0) return;

            var first = sel[0];
            if (first.IsRecycleItem)
            {
                foreach (var item in sel.Where(s => s.IsRecycleItem)) RestoreRecycleItem(item);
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

        private static bool IsValidSingleSegmentName(string name) => FileOperationSafety.ValidName(name);

        private static void MovePathAllowingCaseChange(string source, string dest, bool isDirectory)
        {
            bool caseOnly = string.Equals(source, dest, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(source, dest, StringComparison.Ordinal);
            if (!caseOnly)
            {
                if (isDirectory) Directory.Move(source, dest);
                else File.Move(source, dest);
                return;
            }
            string temp = Path.Combine(Path.GetDirectoryName(source) ?? "", $".smartde-rename-{Guid.NewGuid():N}");
            if (isDirectory)
            {
                Directory.Move(source, temp);
                try { Directory.Move(temp, dest); }
                catch
                {
                    try { Directory.Move(temp, source); } catch { }
                    throw;
                }
            }
            else
            {
                File.Move(source, temp);
                try { File.Move(temp, dest); }
                catch
                {
                    try { File.Move(temp, source); } catch { }
                    throw;
                }
            }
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
            var stamp = FileStamp.Read(dest);
            lock (_undoLock) _undoStack.Push((kind, src, dest, stamp));
        }

        private bool HasUndo()
        {
            lock (_undoLock) return _undoStack.Count > 0;
        }

        private void CreateNewFolder()
        {
            if (IsVirtualPath(CurrentTab.CurrentPath)) return;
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
                if (Directory.Exists(target) || File.Exists(target))
                {
                    NotificationService.AddToast("Smart DE Files", "New Folder Failed", $"\"{name.Trim()}\" already exists.");
                    return;
                }
                Directory.CreateDirectory(target);
                LoadDirectory(CurrentTab.CurrentPath);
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
            if (IsVirtualPath(CurrentTab.CurrentPath)) return;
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
                LoadDirectory(CurrentTab.CurrentPath);
                SelectItemByPath(target);
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Smart DE Files", "New File Failed", ex.Message);
            }
        }

        private void CopySelectionToClipboard(bool cut) => CopyEntriesToClipboard(GetSelectedEntries(), cut);

        private void CopyEntriesToClipboard(IEnumerable<FileItemEntry> entries, bool cut)
        {
            var sel = entries.Where(s => s.IsFileSystemItem).ToList();
            if (sel.Count == 0) return;

            if (ClipboardService.CopyFilesToClipboard(sel.Select(s => s.FullPath), cut))
                TxtStatusLeft.Text = cut ? $"Cut {sel.Count} item(s)" : $"Copied {sel.Count} item(s)";
            else
            {
                TxtStatusLeft.Text = "Clipboard is in use by another app. Try again.";
                NotificationService.AddToast("Smart DE Files", "Clipboard Error", "The clipboard is in use by another app. Try again.");
            }
        }

        private void PasteFromClipboard() => PasteInto(CurrentTab.CurrentPath);

        private void ShowPastedFile(string folder, string dest)
        {
            if (string.Equals(folder, CurrentTab.CurrentPath, StringComparison.OrdinalIgnoreCase))
            {
                LoadDirectory(CurrentTab.CurrentPath);
                SelectItemByPath(dest);
            }
            if (_showSplitPane) LoadSecondaryDirectory(_secondaryPath);
        }

        private void PasteInto(string folder)
        {
            if (IsVirtualPath(folder) || !Directory.Exists(folder)) return;
            try
            {
                if (FileClipboard.TryRead(out var list, out var isMove))
                {
                    _ = TransferToFolderAsync(list, folder, isMove, clearClipboardOnMove: isMove);
                    return;
                }

                if (SafeClipboardContainsImage())
                {
                    var img = Clipboard.GetImage();
                    if (img != null)
                    {
                        var enc = new PngBitmapEncoder();
                        enc.Frames.Add(BitmapFrame.Create(img));
                        string dest = FileClipboard.SaveNew(folder, $"Clipboard_{DateTime.Now:yyyyMMdd_HHmmss}.png", enc.Save);
                        ShowPastedFile(folder, dest);
                        NotificationService.AddToast("Clipboard Pasted", "Saved Image", Path.GetFileName(dest));
                    }
                    return;
                }

                if (SafeClipboardContainsText())
                {
                    string txt = SafeClipboardGetText();
                    if (!string.IsNullOrEmpty(txt))
                    {
                        string dest = FileClipboard.SaveText(folder, $"Clipboard_{DateTime.Now:yyyyMMdd_HHmmss}.txt", txt);
                        ShowPastedFile(folder, dest);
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
            var items = GetSelectedEntries().Where(s => s.IsFileSystemItem).Select(s => s.FullPath).ToList();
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

        private async Task TransferToFolderAsync(List<string> sources, string destDir, bool isMove, bool clearClipboardOnMove = false)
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
                var placedThisBatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var src in sources)
                {
                    if (ct.IsCancellationRequested || !ReferenceEquals(_opCts, operation)) break;
                    if (!_opPauseGate.IsSet)
                    {
                        try { await Task.Run(() => _opPauseGate.Wait(ct)); }
                        catch (OperationCanceledException) { }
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
                    if (placedThisBatch.Contains(dest))
                    {
                        // Same-named items from different folders: never replace one just transferred.
                        dest = GetUniqueDestinationPath(destDir, name);
                    }
                    else if ((File.Exists(dest) || Directory.Exists(dest)) && !string.Equals(src, dest, StringComparison.OrdinalIgnoreCase))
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
                                    if (RecycleBinHelper.HasRecycleBin(backup)) RecycleBinHelper.Recycle(backup);
                                    else retainedBackup = backup;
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
                                    else
                                    {
                                        SafeArchiveHelper.PublishNewFolder(finalDest,
                                            stage => FileSystem.CopyDirectory(src, stage, false));
                                    }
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
                    if (error == null && isMove) MoveItemMetadata(src, finalDest);
                    if (!ReferenceEquals(_opCts, operation)) return;
                    processed++;
                    if (error == null)
                    {
                        placedThisBatch.Add(finalDest);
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
                    if (clearClipboardOnMove && completed > 0) FileClipboard.Clear();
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
                    _opPauseGate.Set();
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
            var sel = GetSelectedEntries().Where(s => s.IsFileSystemItem).ToList();
            if (sel.Count == 0) return;
            BeginInlineRename(sel[0]);
        }

        private void BeginInlineRename(FileItemEntry entry)
        {
            if (!entry.IsFileSystemItem) return;
            if (_renamingEntry != null) _renamingEntry.IsRenaming = false;
            _renamingEntry = entry;
            entry.RenameDraft = entry.RealName;
            entry.IsRenaming = true;
            ActiveFileView.ScrollIntoView(entry);
        }

        private void CancelInlineRename()
        {
            if (_renamingEntry == null) return;
            _renamingEntry.IsRenaming = false;
            _renamingEntry = null;
            FlushDeferredRefresh();
        }

        private void FlushDeferredRefresh()
        {
            if (!_refreshAfterRename) return;
            _refreshAfterRename = false;
            _watcherDebounce.Start();
        }

        private bool CommitInlineRename(FileItemEntry entry)
        {
            string newName = (entry.RenameDraft ?? "").Trim();
            entry.IsRenaming = false;
            _renamingEntry = null;
            try { return ApplyRename(entry.FullPath, entry.IsDirectory, entry.RealName, newName, selectResult: true); }
            finally { FlushDeferredRefresh(); }
        }

        private bool ApplyRename(string source, bool isDirectory, string oldName, string newName, bool selectResult)
        {
            if (string.IsNullOrWhiteSpace(newName) || newName == oldName) return false;
            if (!IsValidSingleSegmentName(newName))
            {
                NotificationService.AddToast("Smart DE Files", "Invalid Name", "Names cannot contain path separators or invalid characters.");
                return false;
            }

            try
            {
                string parent = Path.GetDirectoryName(source) ?? "";
                string dest = Path.Combine(parent, newName);
                MovePathAllowingCaseChange(source, dest, isDirectory);
                PushUndo("Rename", source, dest);
                MoveItemMetadata(source, dest);
                _refreshAfterRename = false;
                RefreshCurrentFolder(keepSelection: !selectResult);
                if (selectResult) SelectItemByPath(dest);
                if (_showSplitPane) LoadSecondaryDirectory(_secondaryPath);
                return true;
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Smart DE Files", "Rename Failed", ex.Message);
                return false;
            }
        }

        private void InlineRenameBox_Loaded(object sender, RoutedEventArgs e) => FocusInlineRenameBox(sender as TextBox);

        // The box is usually loaded while collapsed, so focus follows visibility.
        private void InlineRenameBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is true) FocusInlineRenameBox(sender as TextBox);
        }

        private void FocusInlineRenameBox(TextBox? tb)
        {
            if (tb == null || !tb.IsVisible) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (!tb.IsVisible || _renamingEntry == null || !ReferenceEquals(tb.DataContext, _renamingEntry) || tb.IsKeyboardFocused) return;
                tb.Focus();
                Keyboard.Focus(tb);
                string txt = tb.Text ?? "";
                int dot = txt.LastIndexOf('.');
                if (dot > 0 && !_renamingEntry.IsDirectory)
                    tb.Select(0, dot);
                else
                    tb.SelectAll();
            }));
        }

        private void InlineRenameBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Handled || sender is not TextBox tb || tb.DataContext is not FileItemEntry entry || !entry.IsRenaming) return;
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CommitInlineRename(entry);
                FocusActiveFileView();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelInlineRename();
                FocusActiveFileView();
            }
            else if (e.Key == Key.Tab)
            {
                e.Handled = true;
                var list = VisibleEntries;
                int idx = list.IndexOf(entry);
                int step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1;
                string? nextPath = idx >= 0 && idx + step >= 0 && idx + step < list.Count ? list[idx + step].FullPath : null;
                CommitInlineRename(entry);
                // Committing reloads the list, so look the neighbour up again.
                var next = nextPath == null ? null
                    : VisibleEntries.FirstOrDefault(x => string.Equals(x.FullPath, nextPath, StringComparison.OrdinalIgnoreCase));
                if (next != null && next.IsFileSystemItem && !IsListLoading())
                {
                    SelectItemByPath(next.FullPath);
                    BeginInlineRename(next);
                }
                else FocusActiveFileView();
            }
        }

        private void InlineRenameBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb && tb.DataContext is FileItemEntry entry && entry.IsRenaming && ReferenceEquals(entry, _renamingEntry))
                CommitInlineRename(entry);
        }
        #endregion

        private void DuplicateSelected() => _ = DuplicateSelectedAsync();

        private async Task DuplicateSelectedAsync()
        {
            if (CurrentTab.CurrentPath == ThisPcPath || CurrentTab.CurrentPath == RecycleBinPath) return;
            var sel = GetSelectedEntries().Where(s => s.IsFileSystemItem).ToList();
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
                            string realName = item.RealName;
                            string stem = item.IsDirectory ? realName : Path.GetFileNameWithoutExtension(realName);
                            string ext = item.IsDirectory ? "" : Path.GetExtension(realName);
                            string dest = GetUniqueDestinationPath(parent, $"{stem} - Copy{ext}");
                            if (item.IsDirectory) SafeArchiveHelper.PublishNewFolder(dest,
                                stage => FileSystem.CopyDirectory(item.FullPath, stage, false));
                            else File.Copy(item.FullPath, dest, overwrite: false);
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
            TxtStatusLeft.Text = ClipboardService.CopyToClipboard(text)
                ? "Copied path to clipboard"
                : "Clipboard is in use by another app. Try again.";
        }

        private void UndoLastAction()
        {
            (string kind, string src, string dest, FileStamp? stamp) op;
            lock (_undoLock)
            {
                if (_undoStack.Count == 0)
                {
                    TxtStatusLeft.Text = "Nothing to undo";
                    return;
                }
                op = _undoStack.Pop();
            }
            var (kind, src, dest, stamp) = op;
            bool retry = false;
            try
            {
                if (stamp is not FileStamp original || !original.Matches(dest, kind == "Copy" && !original.Folder))
                    throw new IOException("Undo skipped. The item was changed, replaced, removed or could not be verified.");
                retry = true;
                if (kind == "Rename" || kind == "Move")
                {
                    if (!string.Equals(src, dest, StringComparison.OrdinalIgnoreCase) &&
                        (File.Exists(src) || Directory.Exists(src)))
                    {
                        throw new IOException("The original location is occupied. Free it and retry Undo.");
                    }
                    bool caseOnly = string.Equals(src, dest, StringComparison.OrdinalIgnoreCase);
                    if (caseOnly && original.Folder) Directory.Move(dest, src);
                    else if (caseOnly) File.Move(dest, src);
                    else if (original.Folder) FileSystem.MoveDirectory(dest, src, UIOption.OnlyErrorDialogs, UICancelOption.ThrowException);
                    else FileSystem.MoveFile(dest, src, UIOption.OnlyErrorDialogs, UICancelOption.ThrowException);
                    MoveItemMetadata(dest, src);
                }
                else if (kind == "Copy")
                {
                    if (original.Folder)
                    {
                        var choice = EmberMessageDialog.Show(this,
                            $"Move this copied folder and all its current contents to the Recycle Bin?\n\n{dest}\n\nThis includes files added since the copy.",
                            "Undo Folder Copy", MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "Smart DE Files", isDanger: true);
                        if (choice != MessageBoxResult.Yes) return;
                        if (!original.Matches(dest, false)) throw new IOException("The folder changed during confirmation.");
                    }
                    RecycleBinHelper.Recycle(dest);
                }
                retry = false;
                RefreshCurrentFolder(keepSelection: false);
                if (_showSplitPane) LoadSecondaryDirectory(_secondaryPath);
                TxtStatusLeft.Text = $"Undid {kind.ToLowerInvariant()}";
            }
            catch (Exception ex)
            {
                NotificationService.AddToast("Smart DE Files", "Undo Failed", ex.Message);
            }
            finally
            {
                if (retry) lock (_undoLock) _undoStack.Push(op);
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

        private string GetOutputFolder(string itemPath) =>
            IsVirtualPath(CurrentTab.CurrentPath)
                ? Path.GetDirectoryName(itemPath.TrimEnd('\\')) ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                : CurrentTab.CurrentPath;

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
                        if (ClipboardService.CopyToClipboard(hex))
                            NotificationService.AddToast("SHA-256 Copied", Path.GetFileName(filePath), hex);
                        else
                            NotificationService.AddToast("SHA-256", "Copy Failed", "The clipboard is in use by another app. Try again.");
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
            if (!entry.IsDirectory || !entry.IsFileSystemItem) return;
            entry.SizeText = "Calculating...";
            _ = Task.Run(() =>
            {
                long total = 0;
                try
                {
                    var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = 0 };
                    // Skip junctions and folder links, but keep cloud-synced files, which are reparse points too.
                    var sizes = new System.IO.Enumeration.FileSystemEnumerable<long>(entry.FullPath, (ref System.IO.Enumeration.FileSystemEntry f) => f.Length, opts)
                    {
                        ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry f) => !f.IsDirectory,
                        ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry f) =>
                            (f.Attributes & FileAttributes.ReparsePoint) == 0 || new DirectoryInfo(f.ToFullPath()).LinkTarget == null
                    };
                    foreach (long len in sizes) total += len;
                }
                catch { }
                Dispatcher.BeginInvoke(() =>
                {
                    var live = VisibleEntries.FirstOrDefault(x => string.Equals(x.FullPath, entry.FullPath, StringComparison.OrdinalIgnoreCase)) ?? entry;
                    live.SizeBytes = total;
                    live.SizeText = FormatSize(total);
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
            if (string.IsNullOrWhiteSpace(folderPath) || IsVirtualPath(folderPath)) return;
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
            OnSelectionUpdated();
        }

        private void DeleteSelected(bool permanent) => DeleteEntries(GetSelectedEntries(), permanent);

        private async void DeleteEntries(IEnumerable<FileItemEntry> entries, bool permanent)
        {
            var sel = entries.Where(s => !s.IsDrive && !s.IsZipEntry).ToList();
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

            int noBin = sel.Count(s => !RecycleBinHelper.HasRecycleBin(s.FullPath));
            if (!permanent && noBin > 0)
            {
                var res = EmberMessageDialog.Show(this,
                    noBin == sel.Count
                        ? $"This location has no Recycle Bin. Permanently delete {sel.Count} item(s)? This cannot be undone."
                        : $"{noBin} of {sel.Count} item(s) have no Recycle Bin and will be permanently deleted. The rest will go to the Recycle Bin.",
                    "Permanent Delete", MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "Smart DE Files", isDanger: true);
                if (res != MessageBoxResult.Yes) return;
            }

            bool isPerm = permanent || (noBin > 0 && noBin == sel.Count);
            try { PreviewMedia.Stop(); PreviewMedia.Source = null; } catch { }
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
                            bool itemPermanent = isPerm || item.IsRecycleItem || !RecycleBinHelper.HasRecycleBin(item.FullPath);
                            if (!itemPermanent) RecycleBinHelper.Recycle(item.FullPath);
                            else if (item.IsDirectory)
                                FileSystem.DeleteDirectory(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.DeletePermanently, UICancelOption.ThrowException);
                            else
                                FileSystem.DeleteFile(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.DeletePermanently, UICancelOption.ThrowException);
                            if (item.IsRecycleItem)
                            {
                                string infoFile = Path.Combine(Path.GetDirectoryName(item.FullPath) ?? "", "$I" + Path.GetFileName(item.FullPath).Substring(2));
                                try { if (File.Exists(infoFile)) File.Delete(infoFile); } catch { }
                            }
                        }
                        catch (OperationCanceledException) { break; }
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
            if (_showSplitPane) LoadSecondaryDirectory(_secondaryPath);
        }

        private void ZipOrExtractSelected() => _ = ZipOrExtractSelectedAsync();

        private async Task ZipOrExtractSelectedAsync()
        {
            var sel = GetSelectedEntries().Where(s => s.IsFileSystemItem).ToList();
            if (sel.Count == 0 || CurrentTab.CurrentPath is ThisPcPath or RecycleBinPath) return;

            string curDir = GetOutputFolder(sel[0].FullPath);
            if (sel.Count == 1 && !sel[0].IsDirectory && sel[0].FullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                string srcZip = sel[0].FullPath;
                string outDir = GetUniqueDestinationPath(curDir, Path.GetFileNameWithoutExtension(srcZip));
                ProgressPanel.Visibility = Visibility.Visible;
                TxtProgress.Text = "Extracting ZIP...";
                try
                {
                    var (entries, bytes) = await Task.Run(() => SafeArchiveHelper.Measure(srcZip));
                    if (SafeArchiveHelper.ExceedsDefaultLimits(entries, bytes) &&
                        EmberMessageDialog.Show(this,
                            $"This archive expands to {StorageCleanupService.FormatBytes(bytes)} in {entries:N0} items. Extract it only if you trust its source.",
                            "Large Archive", MessageBoxButton.YesNo, MessageBoxImage.Warning, origin: "Smart DE Files") != MessageBoxResult.Yes)
                        return;
                    await Task.Run(() => SafeArchiveHelper.SafeExtractToDirectory(srcZip, outDir, false,
                        Math.Max(bytes, SafeArchiveHelper.DefaultMaxTotalUncompressedBytes),
                        Math.Max(entries, SafeArchiveHelper.DefaultMaxEntryCount)));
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
                ? (sel[0].IsDirectory ? sel[0].RealName : Path.GetFileNameWithoutExtension(sel[0].RealName)) + ".zip"
                : "Archive.zip";
            string zipPath = GetUniqueDestinationPath(curDir, zipName);
            ProgressPanel.Visibility = Visibility.Visible;
            TxtProgress.Text = "Creating ZIP...";
            try
            {
                await Task.Run(() => SafeArchiveHelper.CreateZip(zipPath, sel.Select(item => item.FullPath)));
                RefreshCurrentFolder(keepSelection: false);
                SelectItemByPath(zipPath);
                NotificationService.AddToast("Smart DE Files", "Created ZIP", Path.GetFileName(zipPath));
            }
            catch (Exception ex)
            {

                NotificationService.AddToast("Smart DE Files", "ZIP Failed", ex.Message);
            }
            finally
            {
                ProgressPanel.Visibility = Visibility.Collapsed;
            }
        }

        private async void EncryptOrDecryptSelected()
        {
            var sel = GetSelectedEntries().Where(s => !s.IsDirectory && s.IsFileSystemItem).ToList();
            if (sel.Count == 0) return;

            var target = sel[0];
            bool isDecrypt = target.FullPath.EndsWith(".sde", StringComparison.OrdinalIgnoreCase);
            var targets = sel.Where(s => s.FullPath.EndsWith(".sde", StringComparison.OrdinalIgnoreCase) == isDecrypt)
                .Select(s => s.FullPath).ToList();
            if (targets.Count < sel.Count)
                NotificationService.AddToast("Smart DE Files", isDecrypt ? "Decrypt" : "Encrypt",
                    $"Skipping {sel.Count - targets.Count} file(s) that are {(isDecrypt ? "not" : "already")} .sde files.");
            string what = targets.Count == 1 ? target.Name : $"{targets.Count} files";
            string? pwd = PromptPassword(isDecrypt ? "AES Decrypt (.sde)" : "AES Encrypt File",
                isDecrypt ? $"Enter password to decrypt {what}:" : $"Enter password to encrypt {what}:");
            if (string.IsNullOrEmpty(pwd)) return;

            ProgressPanel.Visibility = Visibility.Visible;
            TxtProgress.Text = isDecrypt ? "Decrypting..." : "Encrypting...";
            var done = new List<string>();
            try
            {
                await Task.Run(() =>
                {
                    foreach (var path in targets)
                        done.Add(isDecrypt ? FileCryptoService.DecryptFile(path, pwd) : FileCryptoService.EncryptFile(path, pwd));
                });
                RefreshCurrentFolder(keepSelection: false);
                SelectItemByPath(done[0]);
                NotificationService.AddToast("Smart DE Files", isDecrypt ? "Decrypted" : "Encrypted",
                    done.Count == 1 ? Path.GetFileName(done[0]) : $"{done.Count} files");
            }
            catch (Exception ex)
            {
                if (done.Count > 0) RefreshCurrentFolder(keepSelection: false);
                NotificationService.AddToast("Smart DE Files", isDecrypt ? "Decrypt Failed" : "Encrypt Failed",
                    done.Count > 0 ? $"{done.Count} of {targets.Count} finished. {ex.Message}" : ex.Message);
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
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this
            };
            ContentAwareWindowHelper.Attach(dlg);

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
            sp.Children.Add(new TextBlock { Text = label, FontSize = 15, TextWrapping = TextWrapping.Wrap, Foreground = ThemeEngine.TextSecondaryBrush, Margin = new Thickness(0, 0, 0, 6) });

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
            ContentAwareWindowHelper.Attach(dlg);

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
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this
            };
            ContentAwareWindowHelper.Attach(dlg);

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
                TextWrapping = TextWrapping.Wrap,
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
            // The work area already excludes registered bars. Only reserve a bar that is floating over it.
            var wa = ContentAwareWindowHelper.GetWorkAreaDip(this);
            var cfg = ConfigService.Current;
            var screen = System.Windows.Forms.Screen.PrimaryScreen;
            try
            {
                IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) screen = System.Windows.Forms.Screen.FromHandle(hwnd);
            }
            catch { }

            double scale = screen == null ? 1 : MonitorPlacement.GetScale(screen.Bounds);
            double screenTop = screen == null ? wa.Top : screen.Bounds.Top / scale;
            double screenBottom = screen == null ? wa.Bottom : screen.Bounds.Bottom / scale;
            bool onPrimary = screen?.Primary ?? true;
            double topReserve = onPrimary ? Win32ShellService.EffectiveTopBarHeightDip : 48;
            double bottomReserve = onPrimary ? (cfg.AutoHideDock ? 0 : 82) : 80;
            double safeTop = Math.Max(wa.Top, screenTop + topReserve) + 4;
            double safeBottom = Math.Min(wa.Bottom, screenBottom - bottomReserve) - 4;
            double width = Math.Max(1, wa.Width - 8);
            double height = Math.Max(1, safeBottom - safeTop);
            return new Rect(wa.Left + 4, safeTop, width, height);
        }

        private void ClampWindowToSafeBounds()
        {
            if (_isClampingBounds || _isSoftMaximized || WindowState != WindowState.Normal) return;
            _isClampingBounds = true;
            try
            {
                var safe = GetSafeShellBounds();
                // Limits from a smaller monitor must not carry over to a larger one.
                if (MaxWidth < safe.Width) MaxWidth = safe.Width;
                if (MaxHeight < safe.Height) MaxHeight = safe.Height;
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
                    // Resize first: moving at the maximized size would be clamped straight back.
                    Width = _restoreBounds.Width;
                    Height = _restoreBounds.Height;
                    Left = _restoreBounds.Left;
                    Top = _restoreBounds.Top;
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
            if (WindowState != WindowState.Normal) return;
            var safe = GetSafeShellBounds();
            MaxWidth = safe.Width;
            MaxHeight = safe.Height;
            if (_isSoftMaximized)
            {
                Left = safe.Left;
                Top = safe.Top;
                Width = safe.Width;
                Height = safe.Height;
            }
            else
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
                menu.Items.Add(MakeMenuItem(IsVirtualPath(p) ? new FmTab { CurrentPath = p }.Title : p, (_, _) =>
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
                var split = SplitZipVirtualPath(cur);
                string zipPath = split.ZipPath;
                string inner = split.Inner.TrimEnd('/');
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
            NavigateTo(GetParentFolder(cur) ?? ThisPcPath);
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

            menu.Items.Add(MakeMenuItem("Copy address", (_, _) =>
            {
                TxtStatusLeft.Text = ClipboardService.CopyToClipboard(cur)
                    ? $"Copied: {cur}"
                    : "Clipboard is in use by another app. Try again.";
            }, "fm-copy.png"));
            menu.Items.Add(MakeMenuItem("Copy address as quoted path (Ctrl+Shift+C)", (_, _) => CopyAsPath(true), "fm-copy.png"));
            menu.Items.Add(MakeMenuItem("Edit address (Ctrl+L)", (_, _) => EnterAddressEditMode(), "fm-rename.png"));

            if (SafeClipboardContainsText())
            {
                string clip = NormalizeUserPath(SafeClipboardGetText());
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
            TxtStatusLeft.Text = ClipboardService.CopyToClipboard(cur)
                ? $"Copied: {cur}"
                : "Clipboard is in use by another app. Try again.";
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
            if (_tabs.Count > 0) TxtAddress.Text = GetAddressText(CurrentTab.CurrentPath);
        }

        private void TxtAddress_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                string input = NormalizeUserPath(TxtAddress.Text);
                ExitAddressEditMode();
                FocusActiveFileView();
                e.Handled = true;
                if (string.Equals(input, "This PC", StringComparison.OrdinalIgnoreCase))
                    NavigateTo(ThisPcPath);
                else if (string.Equals(input, "Recycle Bin", StringComparison.OrdinalIgnoreCase))
                    NavigateTo(RecycleBinPath);
                else if (input is ThisPcPath or RecycleBinPath || input.StartsWith(ZipPrefix, StringComparison.Ordinal) ||
                         input.StartsWith(TagPrefix, StringComparison.Ordinal) || input.StartsWith(SmartPrefix, StringComparison.Ordinal))
                    NavigateTo(input);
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
                FocusActiveFileView();
                e.Handled = true;
            }
        }

        private void TxtAddress_LostFocus(object sender, RoutedEventArgs e) => ExitAddressEditMode();

        private void BtnBookmark_Click(object sender, RoutedEventArgs e) => TogglePinFolder(CurrentTab.CurrentPath);

        private void SetSearchTextSilently(string text)
        {
            _suppressSearchChanged = true;
            try { TxtSearch.Text = text; }
            finally { _suppressSearchChanged = false; }
            UpdateSearchChrome();
        }

        private void UpdateSearchChrome()
        {
            bool empty = string.IsNullOrEmpty(TxtSearch.Text);
            TxtSearchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            BtnClearSearch.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        }

        private bool IsRecursiveSearchActive() =>
            (_deepSearch || _contentSearch) && !string.IsNullOrWhiteSpace(TxtSearch.Text) &&
            _tabs.Count > 0 && !IsVirtualPath(CurrentTab.CurrentPath);

        private void StartSearch()
        {
            string q = (TxtSearch.Text ?? "").Trim();
            _searchPending = true;
            if (_contentSearch) _ = RunContentSearchAsync(CurrentTab.CurrentPath, q);
            else _ = RunDeepSearchAsync(CurrentTab.CurrentPath, q);
        }

        private void ShowSearchResults(List<FileItemEntry> found, string status)
        {
            _searchPending = false;
            _searchResults = found;
            _searchStatus = status;
            foreach (var entry in found) ApplyTagDisplay(entry);
            ApplySortAndFilter();
            ApplyPendingSelection();
            if (_isGridView) _ = LoadGridThumbnailsAsync();
        }

        private void ShowSearchError(string message)
        {
            _searchPending = false;
            _pendingSelection = null;
            UpdateEmptyState(VisibleEntries.Count);
            TxtStatusLeft.Text = message;
        }

        private void RefreshSearch()
        {
            _pendingSelection = null;
            if (IsRecursiveSearchActive())
            {
                StartSearch();
                return;
            }
            _searchCts?.Cancel();
            _searchPending = false;
            _searchResults = null;
            foreach (var entry in _allEntries) ApplyTagDisplay(entry);

            ApplySortAndFilter();
            if (_smartFilterCts != null) TxtStatusLeft.Text = $"Running Smart Filter \"{CurrentTab.Title}\"...";
            if (_isGridView) _ = LoadGridThumbnailsAsync();
        }

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressSearchChanged) return;
            UpdateSearchChrome();
            RefreshSearch();
        }

        private void BtnClearSearch_Click(object sender, RoutedEventArgs e)
        {
            _searchCts?.Cancel();
            TxtSearch.Text = string.Empty;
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

            RefreshSearch();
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

            RefreshSearch();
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
                                        DateModifiedText = FormatStamp(file.LastWriteTime),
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
                ShowSearchResults(found, $"Content matches: {found.Count}" + (found.Count >= 250 ? " (capped at 250)" : ""));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!ct.IsCancellationRequested) ShowSearchError($"Content search error: {ex.Message}"); }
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
                    foreach (var dir in new DirectoryInfo(rootPath).EnumerateDirectories("*", opts))
                    {
                        if (ct.IsCancellationRequested) break;
                        if (!dir.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                        results.Add(new FileItemEntry
                        {
                            Name = $"{dir.Name}  ({Path.GetRelativePath(rootPath, dir.Parent?.FullName ?? rootPath)})",
                            FullPath = dir.FullName,
                            IsDirectory = true,
                            SizeBytes = 0,
                            DateModified = dir.LastWriteTime,
                            DateModifiedText = FormatStamp(dir.LastWriteTime),
                            TypeText = "Folder",
                            SizeText = "",
                            IconSize = _gridIconSize,
                            Icon = GetFastIcon(dir.FullName, isDirectory: true)
                        });
                        if (results.Count >= 500) return results;
                    }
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
                                        DateModifiedText = FormatStamp(file.LastWriteTime),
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
                ShowSearchResults(found, $"Search: {found.Count} match(es)" + (found.Count >= 500 ? " (capped at 500)" : ""));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) ShowSearchError($"Search error: {ex.Message}");
            }
        }

        private void SetSortMode(string mode)
        {
            _sortMode = mode;
            UpdateSortLabel(mode);
            foreach (var entry in _allEntries) ApplyTagDisplay(entry);

            var selected = GetSelectedEntries().Select(x => x.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            ApplySortAndFilter();
            if (selected.Count > 0) RestoreSelection(selected);
        }

        private void UpdateSortLabel(string mode)
        {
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
            foreach (var item in _allEntries) item.IconSize = _gridIconSize;
            if (_searchResults != null)
                foreach (var item in _searchResults) item.IconSize = _gridIconSize;
        }

        private void BtnViewMode_Click(object sender, RoutedEventArgs e)
        {
            CancelInlineRename();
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
            var sel = GetSelectedEntries().FirstOrDefault(s => !s.IsDrive && !s.IsZipEntry);
            if (sel == null) return;
            OpenQuickLookForPath(sel.FullPath);
        }

        private void BtnBatchRename_Click(object sender, RoutedEventArgs e)
        {
            var files = GetSelectedEntries()
                .Where(s => s.IsFileSystemItem && !s.IsDirectory && File.Exists(s.FullPath))
                .Select(s => s.FullPath)
                .ToList();
            if (Application.Current is App app && !_isStandalone)
            {
                app.OpenBatchRename(files.Count > 0 ? files : null);
                return;
            }
            if (_standaloneBatchRename == null || !_standaloneBatchRename.IsLoaded)
            {
                _standaloneBatchRename = new BatchRenameWindow(isSingleton: false);
                _standaloneBatchRename.Closed += (_, _) => _standaloneBatchRename = null;
            }
            if (files.Count > 0) _standaloneBatchRename.OpenWindowWithFiles(files, replace: true);
            else _standaloneBatchRename.OpenWindow();
        }

        private void BtnTerminal_Click(object sender, RoutedEventArgs e)
        {
            string dir = IsVirtualPath(CurrentTab.CurrentPath)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : CurrentTab.CurrentPath;
            OpenTerminalIn(dir);
        }

        private static void OpenTerminalIn(string dir)
        {
            // A trailing backslash would escape the closing quote, and wt.exe
            // treats ';' as a command separator.
            string arg = dir.EndsWith('\\') ? dir + "." : dir;
            try { using var _ = Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{arg.Replace(";", "\\;")}\"") { UseShellExecute = true }); }
            catch { Win32ShellService.Launch("powershell.exe", $"-NoExit -Command \"Set-Location -LiteralPath '{dir.Replace("'", "''")}'\""); }
        }

        private static void OpenInWindowsExplorer(string arguments)
        {
            // Win32ShellService.Launch redirects explorer.exe back to this window
            // when Smart DE Files replaces Explorer.
            try
            {
                string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                using var _ = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true });
            }
            catch (Exception ex) { NotificationService.AddToast("Smart DE Files", "Could not open Windows Explorer", ex.Message); }
        }

        private void BtnProps_Click(object sender, RoutedEventArgs e)
        {
            var sel = GetSelectedEntries().FirstOrDefault();
            string target = sel != null ? sel.FullPath : CurrentTab.CurrentPath;
            if (!IsVirtualPath(target)) Win32ShellService.ShowFileProperties(target);
        }

        private void BtnSelOpen_Click(object sender, RoutedEventArgs e) => OpenSelectedItems(false);
        private void BtnSelCopyPath_Click(object sender, RoutedEventArgs e) => CopyAsPath(false);
        private void BtnSelDup_Click(object sender, RoutedEventArgs e) => DuplicateSelected();
        private void BtnClearSelection_Click(object sender, RoutedEventArgs e)
        {
            DetailsList.SelectedItems.Clear();
            GridIconsList.SelectedItems.Clear();
            OnSelectionUpdated();
        }

        private void FileView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_renamingEntry != null || e.ChangedButton != MouseButton.Left) return;
            var src = e.OriginalSource as DependencyObject;
            if (FindAncestor<ListBoxItem>(src) == null || FindAncestor<CheckBox>(src) != null)
                return;
            OpenSelectedItems(inNewTab: false);
        }

        private void FileView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingSelection) return;
            OnSelectionUpdated();
        }

        private void OnSelectionUpdated()
        {
            var sel = GetSelectedEntries();
            var selSet = sel.ToHashSet();
            foreach (var entry in _allEntries)
                entry.IsItemSelected = selSet.Contains(entry);
            if (_searchResults != null)
                foreach (var entry in _searchResults)
                    entry.IsItemSelected = selSet.Contains(entry);
            UpdateSelectionStatus();
            UpdateToolbarStates();
            UpdatePreview(sel.FirstOrDefault());
            var preview = sel.FirstOrDefault(s => !s.IsDrive && !s.IsZipEntry);
            string? follow = preview?.FullPath;
            if (follow == null && _tabs.Count > 0 && !string.IsNullOrWhiteSpace(CurrentTab.CurrentPath))
                follow = CurrentTab.CurrentPath;
            if (string.IsNullOrWhiteSpace(follow)) return;
            FollowOpenQuickLook(follow);
        }

        private void FollowOpenQuickLook(string path)
        {
            if (Application.Current is App app && !_isStandalone)
                app.FollowQuickLookSelection(path);
            else if (_standaloneQuickLook is { IsVisible: true })
                _standaloneQuickLook.PreviewPath(path);
        }

        private void SecondaryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SecondaryList.SelectedItem is not FileItemEntry entry) return;
            if (entry.IsDrive || entry.IsZipEntry || string.IsNullOrWhiteSpace(entry.FullPath)) return;
            FollowOpenQuickLook(entry.FullPath);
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
                entry.IsFileSystemItem)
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
                    extras.Add(NativeMenuExtraItem.Item("Copy Path", () =>
                    {
                        TxtStatusLeft.Text = ClipboardService.CopyToClipboard($"\"{entry.FullPath}\"")
                            ? "Copied path to clipboard"
                            : "Clipboard is in use by another app. Try again.";
                    }));
                    extras.Add(NativeMenuExtraItem.Item("Refresh Right Pane", () => LoadSecondaryDirectory(_secondaryPath)));
                    var host = new NativeMenuHost
                    {
                        OnRename = () => RenameSecondaryItem(entry),
                        OnOpen = entry.IsDirectory ? () => LoadSecondaryDirectory(entry.FullPath) : null
                    };
                    if (NativeShellContextMenuService.ShowForItems(this, new[] { entry.FullPath }, extras, clickPt, host))
                    {
                        if (host.ShellCommandInvoked) LoadSecondaryDirectory(_secondaryPath);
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
                    var host = new NativeMenuHost();
                    if (NativeShellContextMenuService.ShowForFolderBackground(this, _secondaryPath, extras, isTrueDesktop: false, screenPt: clickPt, host: host))
                    {
                        if (host.ShellCommandInvoked) LoadSecondaryDirectory(_secondaryPath);
                        return;
                    }
                    ShowFallbackSecondaryMenu();
                });
                return;
            }

            ShowFallbackSecondaryMenu();
        }

        private void RenameSecondaryItem(FileItemEntry entry)
        {
            string? name = PromptText("Rename", "New name:", entry.RealName);
            if (name != null) ApplyRename(entry.FullPath, entry.IsDirectory, entry.RealName, name.Trim(), selectResult: false);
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
                menu.Items.Add(MakeMenuItem("Copy Path", (_, _) =>
                {
                    TxtStatusLeft.Text = ClipboardService.CopyToClipboard($"\"{entry.FullPath}\"")
                        ? "Copied path to clipboard"
                        : "Clipboard is in use by another app. Try again.";
                }, "fm-copy.png"));
                menu.Items.Add(MakeMenuItem("Rename (F2)", (_, _) => RenameSecondaryItem(entry), "fm-rename.png"));
                menu.Items.Add(MakeMenuItem("Delete to Recycle Bin (Del)", (_, _) => DeleteEntries(GetSecondarySelection(), false), "fm-trash.png"));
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
                ? ((e.KeyStates & DragDropKeyStates.ShiftKey) == DragDropKeyStates.ShiftKey ? DragDropEffects.Move : DragDropEffects.Copy)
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

            var sel = GetSelectedEntries().Where(s => s.IsFileSystemItem).Select(s => s.FullPath).ToArray();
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
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && !IsVirtualPath(CurrentTab.CurrentPath)
                ? ((e.KeyStates & DragDropKeyStates.ShiftKey) == DragDropKeyStates.ShiftKey ? DragDropEffects.Move : DragDropEffects.Copy)
                : DragDropEffects.None;
            e.Handled = true;
        }

        private void FileArea_Drop(object sender, DragEventArgs e)
        {
            if (IsVirtualPath(CurrentTab.CurrentPath) || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped) return;

            bool move = (e.KeyStates & DragDropKeyStates.ShiftKey) == DragDropKeyStates.ShiftKey;
            var valid = dropped.Where(src =>
            {
                string? p = Path.GetDirectoryName(src.TrimEnd('\\'));
                return move || !string.Equals(p, NormalizeBookmarkPath(CurrentTab.CurrentPath), StringComparison.OrdinalIgnoreCase);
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
                bool isVirtualView = IsVirtualPath(curFolder);

                if ((selPaths.Count > 0 && ShareParentFolder(sel)) || (selPaths.Count == 0 && !isVirtualView && Directory.Exists(curFolder)))
                {
                    var clickPt = NativeShellContextMenuService.GetCurrentCursorPos();
                    Dispatcher.BeginInvoke(() =>
                    {
                        bool shown;
                        if (selPaths.Count > 0)
                        {
                            shown = ShowNativeItemMenu(sel, selPaths, BuildSmartDeFileNativeExtras(sel), clickPt);
                        }
                        else
                        {
                            var host = new NativeMenuHost();
                            var extras = BuildSmartDeFolderBgNativeExtras(curFolder);
                            shown = NativeShellContextMenuService.ShowForFolderBackground(this, curFolder, extras, isTrueDesktop: false, screenPt: clickPt, host: host);
                            if (host.ShellCommandInvoked) RefreshCurrentFolder(keepSelection: true);
                        }

                        if (shown) return;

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

        // The shell menu silently drops items from other folders, which can
        // happen in search, tag and smart filter results.
        private static bool ShareParentFolder(List<FileItemEntry> sel) =>
            sel.All(s => s.IsDrive) ||
            sel.Select(s => Path.GetDirectoryName(s.FullPath.TrimEnd('\\')) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).Count() <= 1;

        private bool ShowNativeItemMenu(List<FileItemEntry> sel, List<string> paths, List<NativeMenuExtraItem>? extras, NativeShellContextMenuService.POINT? pt)
        {
            var first = sel[0];
            var host = new NativeMenuHost
            {
                OnRename = first.IsDrive ? null : RenameSelected,
                OnOpen = first.IsDirectory || first.FullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    ? () => OpenSelectedItems(false) : null
            };
            bool shown = NativeShellContextMenuService.ShowForItems(this, paths, extras, pt, host);
            if (host.ShellCommandInvoked) RefreshCurrentFolder(keepSelection: true);
            return shown;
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
                if (first.FullPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    top.Add(NativeMenuExtraItem.Item("Browse Archive", () => NavigateTo($"{ZipPrefix}{first.FullPath}|")));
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
                            NativeMenuExtraItem.Item("Save Copies Without EXIF", () => _ = StripExifForSelectionAsync(sel))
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
                NativeMenuExtraItem.Item("Open in Windows Explorer", () => OpenInWindowsExplorer($"\"{curFolder}\""))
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
                menu.Items.Add(MakeMenuItem("Extract to Archive Folder", (_, _) => { foreach (var s in sel.Where(x => x.IsZipEntry)) ExtractZipEntryToHost(s); }, "fm-zip.png"));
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
                        menu.Items.Add(MakeMenuItem("Open in Terminal", (_, _) => OpenTerminalIn(first.FullPath), "fm-terminal.png"));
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
                        imgMenu.Items.Add(MakeMenuItem("Save Copies Without EXIF", (_, _) => _ = StripExifForSelectionAsync(sel), "fm-shred.png"));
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
                    menu.Items.Add(MakeMenuItem("Create Shortcut", (_, _) => CreateShortcut(first.FullPath, GetOutputFolder(first.FullPath)), "fm-move.png"));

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
                        OpenInWindowsExplorer($"/select,\"{first.FullPath}\""), "fm-folder.png"));
                    menu.Items.Add(new Separator());
                    menu.Items.Add(MakeMenuItem("Delete to Recycle Bin (Del)", (_, _) => DeleteSelected(false), "fm-trash.png"));
                    menu.Items.Add(MakeMenuItem("Delete Permanently (Shift+Del)", (_, _) => DeleteSelected(true), "fm-delete-perm.png"));
                    if (!first.IsDirectory)
                        menu.Items.Add(MakeMenuItem("Secure Shred (3-Pass Wipe)", (_, _) => _ = SecureShredSelectedAsync(sel), "fm-shred.png"));
                }

                menu.Items.Add(new Separator());
                var nativePaths = sel.Where(s => !s.IsRecycleItem && !s.IsZipEntry && !string.IsNullOrWhiteSpace(s.FullPath))
                    .Select(s => s.FullPath).ToList();
                if (nativePaths.Count > 0 && ShareParentFolder(sel))
                {
                    menu.Items.Add(MakeMenuItem("Windows Native Menu (Shift+Right-Click)...", (_, _) =>
                    {
                        Dispatcher.BeginInvoke(() => ShowNativeItemMenu(sel, nativePaths, null, null));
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

                if (IsVirtualPath(CurrentTab.CurrentPath))
                {
                    menu.Items.Add(new Separator());
                    menu.Items.Add(MakeMenuItem("Select All (Ctrl+A)", (_, _) => SelectAllItems(), "fm-grid.png"));
                    menu.Items.Add(MakeMenuItem("Invert Selection", (_, _) => InvertSelection(), "fm-sync.png"));
                    if (HasUndo())
                        menu.Items.Add(MakeMenuItem("Undo (Ctrl+Z)", (_, _) => UndoLastAction(), "fm-restore.png"));
                }
                else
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
                        OpenInWindowsExplorer($"\"{CurrentTab.CurrentPath}\""), "fm-folder.png"));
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

        private List<FileItemEntry> GetSecondarySelection() => SecondaryList.SelectedItems.OfType<FileItemEntry>().ToList();

        private bool HandleSecondaryPaneKey(KeyEventArgs e, Key key, bool ctrl, bool shift, bool alt)
        {
            var sel = GetSecondarySelection();
            var first = sel.FirstOrDefault();
            if (ctrl && shift && key == Key.C)
            {
                var paths = sel.Count > 0 ? sel.Select(s => s.FullPath) : new[] { _secondaryPath };
                TxtStatusLeft.Text = ClipboardService.CopyToClipboard(string.Join(Environment.NewLine, paths.Select(p => $"\"{p}\"")))
                    ? "Copied path to clipboard"
                    : "Clipboard is in use by another app. Try again.";
            }
            else if (ctrl && key == Key.C) CopyEntriesToClipboard(sel, cut: false);
            else if (ctrl && key == Key.X) CopyEntriesToClipboard(sel, cut: true);
            else if (ctrl && key == Key.V) PasteInto(_secondaryPath);
            else if (ctrl && key == Key.A) SecondaryList.SelectAll();
            else if (ctrl && key == Key.D)
            {
                if (sel.Count > 0) _ = TransferToFolderAsync(sel.Select(s => s.FullPath).ToList(), _secondaryPath, isMove: false);
            }
            else if (ctrl && shift && key == Key.N)
            {
                string? name = PromptText("New Folder", "Folder name:", "New Folder")?.Trim();
                if (!string.IsNullOrEmpty(name))
                {
                    try
                    {
                        if (!IsValidSingleSegmentName(name)) throw new IOException("Folder names cannot contain path separators or invalid characters.");
                        Directory.CreateDirectory(Path.Combine(_secondaryPath, name));
                        LoadSecondaryDirectory(_secondaryPath);
                    }
                    catch (Exception ex) { NotificationService.AddToast("Smart DE Files", "New Folder Failed", ex.Message); }
                }
            }
            else if (key == Key.Delete) DeleteEntries(sel, shift);
            else if (key == Key.F2) { if (first != null) RenameSecondaryItem(first); }
            else if (key == Key.F5) LoadSecondaryDirectory(_secondaryPath);
            else if (key == Key.Back || (alt && key == Key.Up)) BtnSecUp_Click(this, e);
            else if (key == Key.Enter && alt) Win32ShellService.ShowFileProperties(first?.FullPath ?? _secondaryPath);
            else if (key == Key.Enter) { if (first != null) OpenSecondaryItem(first); }
            else if (key == Key.Space) { if (first != null) OpenQuickLookForPath(first.FullPath); }
            else return false;

            // Reloading the list drops focus; keep it in this pane so the next
            // shortcut does not reach the left pane.
            if (!SecondaryList.IsKeyboardFocusWithin) SecondaryList.Focus();
            return true;
        }

        private void FileManagerWindow_KeyDown(object sender, KeyEventArgs e)
        {
            if (_renamingEntry != null) return;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
            bool typing = TxtSearch.IsFocused || TxtAddress.IsFocused || TxtSecondaryPath.IsFocused;

            if (_showSplitPane && !typing &&
                (SecondaryList.IsKeyboardFocusWithin || FindAncestor<ListView>(e.OriginalSource as DependencyObject) == SecondaryList) &&
                HandleSecondaryPaneKey(e, key, ctrl, shift, alt))
            {
                e.Handled = true;
                return;
            }

            if (ctrl && key == Key.T) { AddNewTab(CurrentTab.CurrentPath, true); e.Handled = true; }
            else if (ctrl && key == Key.N && !shift) { new FileManagerWindow(CurrentTab.CurrentPath, standalone: true).Show(); e.Handled = true; }
            else if (ctrl && key == Key.W) { CloseTab(_activeTabIndex); e.Handled = true; }
            else if ((ctrl && key == Key.L) || (alt && key == Key.D)) { EnterAddressEditMode(); e.Handled = true; }
            else if (ctrl && key == Key.F) { TxtSearch.Focus(); TxtSearch.SelectAll(); e.Handled = true; }
            else if (ctrl && shift && key == Key.N) { CreateNewFolder(); e.Handled = true; }
            else if (ctrl && shift && key == Key.C) { CopyAsPath(false); e.Handled = true; }
            else if (ctrl && key == Key.A && !typing) { SelectAllItems(); e.Handled = true; }
            else if (ctrl && key == Key.D && !typing) { DuplicateSelected(); e.Handled = true; }
            else if (ctrl && key == Key.Z && !typing) { UndoLastAction(); e.Handled = true; }
            else if (ctrl && key == Key.X && !typing) { CopySelectionToClipboard(true); e.Handled = true; }
            else if (ctrl && key == Key.C && !typing) { CopySelectionToClipboard(false); e.Handled = true; }
            else if (ctrl && key == Key.V && !typing) { PasteFromClipboard(); e.Handled = true; }
            else if (key == Key.F2 && !typing) { RenameSelected(); e.Handled = true; }
            else if (key == Key.F3) { BtnSplitPane_Click(sender, e); e.Handled = true; }
            else if (key == Key.F5) { RefreshCurrentFolder(true); e.Handled = true; }
            else if (key == Key.Escape && TxtSearch.IsFocused) { BtnClearSearch_Click(sender, e); FocusActiveFileView(); e.Handled = true; }
            else if (key == Key.Delete && !typing) { DeleteSelected(shift); e.Handled = true; }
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
                if (!GetSelectedEntries()[0].IsItemSelected)
                    throw new InvalidOperationException("Selection checkbox is out of sync.");

                // Inline rename commit check
                var entry = GetSelectedEntries()[0];
                BeginInlineRename(entry);
                entry.RenameDraft = "item2_renamed.txt";
                if (!CommitInlineRename(entry) || !File.Exists(Path.Combine(tempRoot, "item2_renamed.txt")))
                    throw new InvalidOperationException("Inline rename failed.");
                File.SetCreationTimeUtc(Path.Combine(tempRoot, "item2_renamed.txt"), DateTime.UtcNow.AddDays(-1));
                UndoLastAction();
                if (!File.Exists(f2))
                    throw new InvalidOperationException("UndoLastAction (Rename) failed.");

                var caseEntry = _allEntries.First(x => x.Name == "SubA");
                BeginInlineRename(caseEntry);
                caseEntry.RenameDraft = "suba";
                if (!CommitInlineRename(caseEntry))
                    throw new InvalidOperationException("Case-only folder rename failed.");
                UndoLastAction();
                if (!_allEntries.Any(x => x.Name == "SubA"))
                    throw new InvalidOperationException("UndoLastAction (case-only folder rename) failed.");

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
                SelectItemByPath(_allEntries[0].FullPath);
                RenameSelected();
                if (_renamingEntry != null || BtnRename.IsEnabled || BtnDelete.IsEnabled)
                    throw new InvalidOperationException("Archive entries must be read-only.");
                BtnUp_Click(this, new RoutedEventArgs());
                if (!string.Equals(CurrentTab.CurrentPath, tempRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Zip Up navigation failed.");

                // Smart Tag test
                SelectItemByPath(f2);
                var tagTarget = GetSelectedEntries()[0];
                SetItemTag(tagTarget, "Important");
                if (!tagTarget.HasTag || tagTarget.TagName != "Important")
                    throw new InvalidOperationException("SetItemTag failed.");
                BeginInlineRename(tagTarget);
                tagTarget.RenameDraft = "tagged.txt";
                CommitInlineRename(tagTarget);
                if (_allEntries.First(x => x.Name == "tagged.txt").TagName != "Important")
                    throw new InvalidOperationException("Tag did not follow rename.");
                UndoLastAction();
                tagTarget = _allEntries.First(x => x.Name == "item2.txt");
                if (tagTarget.TagName != "Important")
                    throw new InvalidOperationException("Tag did not follow undo.");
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

                AddNewTab(sub, selectAfter: false);
                int extraTab = _tabs.Count - 1;
                AddNewTab(ThisPcPath, selectAfter: true);
                CloseTab(extraTab);
                if (CurrentTab.CurrentPath != ThisPcPath)
                    throw new InvalidOperationException("Closing an earlier tab changed the active tab.");
                CloseTab(_activeTabIndex);
                if (GetParentFolder(@"C:\") != null)
                    throw new InvalidOperationException("Drive roots must have no parent folder.");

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

                string duplicate = Path.Combine(tempRoot, "duplicate.txt");
                File.WriteAllText(duplicate, "copy");
                var scanned = FileStamp.Read(duplicate) ?? throw new IOException("Missing duplicate ID.");
                string digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(duplicate)));
                using (var keeper = OpenVerifiedDuplicate(duplicate, scanned, digest, true))
                {
                    try { File.Delete(duplicate); throw new InvalidOperationException("Keeper was not protected."); }
                    catch (IOException) { }
                }
                File.WriteAllText(duplicate, "edit");
                File.SetLastWriteTimeUtc(duplicate, DateTime.FromFileTimeUtc(scanned.Written));
                try
                {
                    using var stale = OpenVerifiedDuplicate(duplicate, scanned, digest, false);
                    throw new InvalidOperationException("Edited duplicate passed verification.");
                }
                catch (IOException) { }
                AppLog.Write("StressTest: duplicate keeper lock and changed contents passed.");

                // Image export test
                string existing = Path.Combine(tempRoot, "existing.png");
                File.WriteAllText(existing, "keep");
                using (var testImage = new System.Drawing.Bitmap(2, 2))
                {
                    try { SaveNewImage(testImage, existing, System.Drawing.Imaging.ImageFormat.Png); }
                    catch (IOException) { }
                    if (File.ReadAllText(existing) != "keep")
                        throw new InvalidOperationException("Image export replaced an existing file.");
                    string saved = Path.Combine(tempRoot, "saved.png");
                    SaveNewImage(testImage, saved, System.Drawing.Imaging.ImageFormat.Png);
                    using var decoded = new System.Drawing.Bitmap(saved);
                    if (decoded.Width != 2) throw new InvalidOperationException("Image export failed.");
                }
                string shredTarget = Path.Combine(tempRoot, "shred_me.txt");
                File.WriteAllText(shredTarget, "sensitive-secret-data");
                var confirmed = FileStamp.Read(shredTarget) ?? throw new IOException("Missing temporary file ID.");
                File.Move(shredTarget, shredTarget + ".original");
                File.WriteAllText(shredTarget, "replacement");
                try { ShredFileCore(shredTarget, confirmed); }
                catch (InvalidDataException) { }
                if (File.ReadAllText(shredTarget) != "replacement")
                    throw new InvalidOperationException("Shredder modified a replacement.");
                var beforeEdit = FileStamp.Read(shredTarget) ?? throw new IOException("Missing replacement ID.");
                File.AppendAllText(shredTarget, "-edited");
                try { ShredFileCore(shredTarget, beforeEdit); }
                catch (InvalidDataException) { }
                if (File.ReadAllText(shredTarget) != "replacement-edited")
                    throw new InvalidOperationException("Shredder modified an edited file.");
                ShredFileCore(shredTarget, FileStamp.Read(shredTarget) ?? throw new IOException("Missing edited file ID."));
                if (File.Exists(shredTarget))
                    throw new InvalidOperationException("SecureShredFile failed.");

                // Smart Filter rule & Folder Emoji test
                if (!MatchesSmartRule(new FileInfo(f2), "ext:txt,md") || MatchesSmartRule(new FileInfo(f2), "size>100mb"))
                    throw new InvalidOperationException("MatchesSmartRule failed.");
                if (!MatchesSmartRule(new FileInfo(f2), "size>=3b") || MatchesSmartRule(new FileInfo(f2), "size>0.5kb"))
                    throw new InvalidOperationException("MatchesSmartRule size parsing failed.");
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

        // Tags, emoji badges and pins are keyed by path, so carry them along.
        private void MoveItemMetadata(string from, string to)
        {
            try
            {
                string oldRoot = from.TrimEnd('\\', '/');
                string newRoot = to.TrimEnd('\\', '/');
                string? Map(string p) =>
                    string.Equals(p, oldRoot, StringComparison.OrdinalIgnoreCase) ? newRoot
                    : p.StartsWith(oldRoot + "\\", StringComparison.OrdinalIgnoreCase) ? newRoot + p.Substring(oldRoot.Length)
                    : null;

                ConfigService.ReloadFileManagerStateIfChanged();
                var cfg = ConfigService.Current;
                bool changed = false;
                foreach (var map in new[] { cfg.FileManagerTags, cfg.FileManagerFolderEmojis })
                {
                    var moved = map.Where(kv => Map(kv.Key) != null).ToList();
                    foreach (var kv in moved) map.Remove(kv.Key);
                    foreach (var kv in moved) { map[Map(kv.Key)!] = kv.Value; changed = true; }
                }
                bool pinsMoved = false;
                for (int i = 0; i < cfg.FileManagerBookmarks.Count; i++)
                {
                    if (Map(cfg.FileManagerBookmarks[i]) is string mapped)
                    {
                        cfg.FileManagerBookmarks[i] = mapped;
                        pinsMoved = changed = true;
                    }
                }
                if (!changed) return;
                ConfigService.SaveFileManagerState();
                if (pinsMoved) BuildSidebar();
            }
            catch (Exception ex) { AppLog.Write($"File Manager metadata update failed: {ex.Message}"); }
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
            var m = SmartRulePattern.Match(rule);
            if (m.Success && double.TryParse(m.Groups["num"].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double val))
            {
                double actual;
                if (m.Groups["field"].Value == "size")
                {
                    actual = fi.Length;
                    val *= m.Groups["unit"].Value switch
                    {
                        "b" => 1d,
                        "mb" or "m" => 1024d * 1024,
                        "gb" or "g" => 1024d * 1024 * 1024,
                        "tb" or "t" => 1024d * 1024 * 1024 * 1024,
                        _ => 1024d
                    };
                }
                else actual = (DateTime.Now - fi.LastWriteTime).TotalDays;
                return m.Groups["op"].Value switch
                {
                    ">" => actual > val,
                    ">=" => actual >= val,
                    "<" => actual < val,
                    _ => actual <= val
                };
            }
            if (rule.StartsWith("size>")) return false;
            return fi.Name.Contains(rule, StringComparison.OrdinalIgnoreCase);
        }

        private static readonly System.Text.RegularExpressions.Regex SmartRulePattern = new(
            @"^(?<field>size|days)\s*(?<op>>=|<=|>|<)\s*(?<num>\d+(?:[.,]\d+)?)\s*(?<unit>[kmgt]?b|[kmgt]|d|days?)?$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private async Task LoadSmartFilterEntriesAsync(string filterName)
        {
            if (!ConfigService.Current.FileManagerSmartSearches.TryGetValue(filterName, out var rule)) return;
            var cts = new CancellationTokenSource();
            _smartFilterCts = cts;
            var ct = cts.Token;
            List<FileItemEntry> results;
            try
            {
                results = await Task.Run(() =>
                {
                    var list = new List<FileItemEntry>();
                    var roots = new[]
                    {
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                        SearchActionService.GetDownloadsFolder(),
                        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
                    };
                    var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
                    foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
                    {
                        try
                        {
                            foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", opts))
                            {
                                if (ct.IsCancellationRequested) return list;
                                if (!MatchesSmartRule(f, rule)) continue;
                                string ext = f.Extension.TrimStart('.').ToUpperInvariant();
                                list.Add(new FileItemEntry
                                {
                                    Name = f.Name,
                                    FullPath = f.FullName,
                                    IsDirectory = false,
                                    SizeBytes = f.Length,
                                    DateModified = f.LastWriteTime,
                                    DateModifiedText = FormatStamp(f.LastWriteTime),
                                    TypeText = string.IsNullOrEmpty(ext) ? "File" : $"{ext} File",
                                    SizeText = FormatSize(f.Length),
                                    IconSize = _gridIconSize,
                                    Icon = GetFastIcon(f.FullName, false)
                                });
                                if (list.Count >= 300) return list;
                            }
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    }
                    return list;
                });
            }
            catch (Exception ex)
            {
                AppLog.Write($"Smart filter failed: {ex.Message}");
                results = new List<FileItemEntry>();
            }
            finally
            {
                if (ReferenceEquals(_smartFilterCts, cts)) _smartFilterCts = null;
                cts.Dispose();
            }

            if (ct.IsCancellationRequested || !string.Equals(CurrentTab.CurrentPath, SmartPrefix + filterName, StringComparison.OrdinalIgnoreCase)) return;
            _allEntries = results;
            foreach (var entry in _allEntries) ApplyTagDisplay(entry);
            ApplySortAndFilter();
            ApplyPendingSelection();
            if (_isGridView) _ = LoadGridThumbnailsAsync();
        }

        private void ShareFileViaQr(string filePath)
        {
            if (!File.Exists(filePath)) return;
            var lanAddress = QuickLookService.FindLanAddress();
            if (lanAddress == null)
            {
                NotificationService.AddToast("Wi-Fi QR Share", "No Network", "Connect this PC to Wi-Fi or Ethernet before sharing a file.");
                return;
            }
            string ip = lanAddress.ToString();

            var tcp = new System.Net.Sockets.TcpListener(lanAddress, 0);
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
            string contentDisposition = LocalFileShare.BuildContentDisposition(fileName);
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
            var acceptLoop = Task.Run(async () =>
            {
                try
                {
                    // Connections are served independently: browsers often open an
                    // idle socket first, which must not block the real request.
                    using var slots = new SemaphoreSlim(16);
                    while (!token.IsCancellationRequested)
                    {
                        System.Net.Sockets.TcpClient accepted;
                        try
                        {
                            await slots.WaitAsync(token);
                            accepted = await tcp.AcceptTcpClientAsync(token);
                        }
                        catch { break; }
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                using var client = accepted;
                                client.ReceiveTimeout = 5000;
                                client.SendTimeout = 30000;
                                using var stream = client.GetStream();
                                byte[] reqBuf = new byte[2048];
                                int read = 0;
                                using (var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                                {
                                    headerTimeout.CancelAfter(5000);
                                    while (read < reqBuf.Length && Array.IndexOf(reqBuf, (byte)'\n', 0, read) < 0)
                                    {
                                        int n = await stream.ReadAsync(reqBuf.AsMemory(read), headerTimeout.Token);
                                        if (n <= 0) break;
                                        read += n;
                                    }
                                }
                                if (read <= 0) return;
                                string req = Encoding.ASCII.GetString(reqBuf, 0, read);
                                string firstLine = req.Split('\r', '\n')[0];
                                string[] parts = firstLine.Split(' ');
                                bool head = parts.Length >= 2 && parts[0].Equals("HEAD", StringComparison.Ordinal);
                                if (parts.Length < 2 || (!parts[0].Equals("GET", StringComparison.Ordinal) && !head) ||
                                    !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                                        Encoding.UTF8.GetBytes(parts[1]),
                                        Encoding.UTF8.GetBytes(expectedPath)))
                                {
                                    byte[] deny = Encoding.ASCII.GetBytes("HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                                    await stream.WriteAsync(deny, token);
                                    return;
                                }

                                using var fs = QuickLookService.OpenShared(filePath);
                                string hdr = $"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\nContent-Disposition: {contentDisposition}\r\nContent-Length: {fs.Length}\r\nConnection: close\r\n\r\n";
                                byte[] hdrBytes = Encoding.UTF8.GetBytes(hdr);
                                await stream.WriteAsync(hdrBytes, token);
                                if (head) return;
                                await fs.CopyToAsync(stream, token);
                                await stream.FlushAsync(token);
                                int total = Interlocked.Increment(ref hits);
                                _ = Dispatcher.BeginInvoke(() => txtHits.Text = $"Scan with your phone on the same Wi-Fi to download.\nDownloads: {total}");
                            }
                            catch { }
                            finally { try { slots.Release(); } catch (ObjectDisposedException) { } }
                        });
                    }
                }
                finally
                {
                    try { tcp.Stop(); } catch { }
                }
            });
            _ = acceptLoop.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.ExecuteSynchronously);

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
                        DateModified = modified,
                        DateModifiedText = FormatStamp(modified),
                        IconSize = _gridIconSize,
                        Icon = GetFastIcon(p, isDir)
                    });
                }
                catch { }
            }
        }

        private void LoadZipEntries(string virtualZipPath)
        {
            var split = SplitZipVirtualPath(virtualZipPath);
            string zipPath = split.ZipPath;
            string prefix = split.Inner.Replace('\\', '/').TrimStart('/');
            if (!string.IsNullOrEmpty(prefix) && !prefix.EndsWith('/')) prefix += "/";
            if (!File.Exists(zipPath)) { NavigateTo(Path.GetDirectoryName(zipPath) ?? ThisPcPath); return; }

            try
            {
                using var archive = ZipFile.OpenRead(zipPath);
                var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var entry in archive.Entries)
                {
                    string norm = NormalizeZipPath(entry.FullName);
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
                            DateModified = entry.LastWriteTime.DateTime,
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
                            DateModified = entry.LastWriteTime.DateTime,
                            DateModifiedText = FormatStamp(entry.LastWriteTime.DateTime),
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

        private static string NormalizeZipPath(string fullName)
        {
            string norm = fullName.Replace('\\', '/').TrimStart('/');
            while (norm.StartsWith("./", StringComparison.Ordinal)) norm = norm.Substring(2).TrimStart('/');
            return norm;
        }

        // ZipArchive.GetEntry is exact, so it misses backslash and "./" entries.
        private static ZipArchiveEntry? FindZipEntry(ZipArchive archive, string normalizedPath) =>
            archive.Entries.FirstOrDefault(e => NormalizeZipPath(e.FullName) == normalizedPath);

        private void OpenZipEntry(FileItemEntry item)
        {
            try
            {
                string zipPath = SplitZipVirtualPath(item.FullPath).ZipPath;
                using var archive = ZipFile.OpenRead(zipPath);
                var entry = FindZipEntry(archive, item.OriginalPath) ?? throw new FileNotFoundException("The entry is no longer in the archive.");
                string tmpDir = Directory.CreateTempSubdirectory("SmartDE_ZipPreview_").FullName;
                _zipPreviewDirs.Add(tmpDir);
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
                string zipPath = SplitZipVirtualPath(item.FullPath).ZipPath;
                string hostDir = Path.GetDirectoryName(zipPath) ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                SafeArchiveHelper.EnsureSafeDirectoryTree(hostDir, hostDir);
                using var archive = ZipFile.OpenRead(zipPath);
                if (!item.IsDirectory)
                {
                    var entry = FindZipEntry(archive, item.OriginalPath) ?? throw new FileNotFoundException("The entry is no longer in the archive.");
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
                    SafeArchiveHelper.PublishNewFolder(outFolder, ExtractSelection);
                    NotificationService.AddToast("Archive Browser", "Extracted Folder", Path.GetFileName(outFolder));

                    void ExtractSelection(string stage)
                    {
                        var filesToExtract = new List<(ZipArchiveEntry Entry, string Destination)>();
                        long remainingBytes = SafeArchiveHelper.DefaultMaxTotalUncompressedBytes;
                        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var dirsToCreate = new List<string>();
                        foreach (var e in archive.Entries)
                        {
                            string norm = NormalizeZipPath(e.FullName);
                            if (!norm.StartsWith(item.OriginalPath, StringComparison.OrdinalIgnoreCase)) continue;
                            string rel = norm.Substring(item.OriginalPath.Length);
                            if (norm.EndsWith("/"))
                            {
                                rel = rel.TrimEnd('/');
                                if (rel.Length == 0) continue;
                                if (dirsToCreate.Count >= SafeArchiveHelper.DefaultMaxEntryCount)
                                    throw new InvalidDataException("Archive selection exceeds the extraction limits.");
                                dirsToCreate.Add(SafeArchiveHelper.ValidateDestinationInsideRoot(stage, rel));
                                continue;
                            }
                            string destFile = SafeArchiveHelper.ValidateDestinationInsideRoot(stage, rel);
                            if (!destinations.Add(destFile))
                                throw new InvalidDataException($"Archive contains duplicate output paths: {e.FullName}");
                            if (filesToExtract.Count >= SafeArchiveHelper.DefaultMaxEntryCount ||
                                e.Length < 0 || e.Length > remainingBytes)
                                throw new InvalidDataException("Archive selection exceeds the extraction limits.");
                            remainingBytes -= e.Length;
                            filesToExtract.Add((e, destFile));
                        }

                        foreach (var dir in dirsToCreate) SafeArchiveHelper.EnsureSafeDirectoryTree(stage, dir);
                        foreach (var (entry, destFile) in filesToExtract)
                        {
                            SafeArchiveHelper.EnsureSafeDirectoryTree(stage, Path.GetDirectoryName(destFile) ?? stage);
                            SafeArchiveHelper.EnsureSafeFileDestination(destFile);
                            SafeArchiveHelper.ExtractNewFile(entry, destFile);
                        }
                    }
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

                long analyzed = rows.Sum(r => r.Bytes);
                long total = Math.Max(1, analyzed);
                TxtStatusLeft.Text = $"Storage analyzed: {FormatSize(analyzed)}";

                var dlg = CreateThemedToolWindow($"Storage Map — {new FmTab { CurrentPath = dir }.Title}", 520, 440, out var bodyPanel);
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

        private void BtnFindDupes_Click(object sender, RoutedEventArgs e) => FindDuplicates(CurrentTab.CurrentPath);

        // Keep an unchecked copy open without write/delete sharing until recycling finishes.
        private static FileStream OpenVerifiedDuplicate(string path, FileStamp expected, string hash, bool keep)
        {
            var file = new FileStream(path, FileMode.Open, FileAccess.Read,
                keep ? FileShare.Read : FileShare.Read | FileShare.Delete);
            try
            {
                if (FileStamp.ReadHandle(file.SafeFileHandle) != expected ||
                    Convert.ToHexString(SHA256.HashData(file)) != hash ||
                    FileStamp.Read(path) != expected)
                    throw new IOException("Duplicate scan is out of date.");
                return file;
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        internal async void FindDuplicates(string dir)
        {
            if (dir is ThisPcPath or RecycleBinPath || dir.StartsWith(ZipPrefix) || dir.StartsWith(TagPrefix) || !Directory.Exists(dir))
            {
                NotificationService.AddToast("Duplicate Finder", "Select a Folder", "Open a folder first.");
                return;
            }
            try
            {
                TxtStatusLeft.Text = "Scanning for duplicate files...";
                var stamps = new Dictionary<string, FileStamp>(StringComparer.Ordinal);
                var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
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
                                if (fs.Length != fileLength || FileStamp.ReadHandle(fs.SafeFileHandle) is not FileStamp stamp)
                                {
                                    limited = true;
                                    continue;
                                }
                                string h = Convert.ToHexString(SHA256.HashData(fs));
                                stamps[f.FullName] = stamp;
                                hashes[f.FullName] = h;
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
                btnDel.Click += async (_, _) =>
                {
                    var doomed = checks.Where(c => c.Cb.IsChecked == true).Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
                    if (groups.Any(g => g.All(doomed.Contains)))
                    {
                        EmberMessageDialog.Show(dlg, "Leave at least one copy unchecked in every group.", "Duplicate Finder",
                            MessageBoxButton.OK, MessageBoxImage.Warning, origin: "Smart DE Files");
                        return;
                    }
                    if (doomed.Count == 0) return;
                    btnDel.IsEnabled = stack.IsEnabled = false;
                    btnDel.Content = "Verifying copies…";
                    int count = 0;
                    try
                    {
                        foreach (var group in groups.Where(g => g.Any(doomed.Contains)))
                        {
                            if (!dlg.IsVisible) break;
                            string keeper = group.First(p => !doomed.Contains(p));
                            try
                            {
                                using var retained = await Task.Run(() =>
                                    OpenVerifiedDuplicate(keeper, stamps[keeper], hashes[keeper], true));
                                foreach (string path in group.Where(doomed.Contains))
                                {
                                    if (!dlg.IsVisible) break;
                                    if (!RecycleBinHelper.HasRecycleBin(path)) continue;
                                    using var candidate = await Task.Run(() =>
                                        OpenVerifiedDuplicate(path, stamps[path], hashes[keeper], false));
                                    if (!dlg.IsVisible) break;
                                    if (FileStamp.Read(keeper) != stamps[keeper] || FileStamp.Read(path) != stamps[path])
                                        break;
                                    RecycleBinHelper.Recycle(path);
                                    count++;
                                }
                            }
                            catch (OperationCanceledException) { break; }
                            catch (Exception ex) { AppLog.Write($"Duplicate group skipped: {ex.Message}"); }
                        }
                        if (dlg.IsVisible) dlg.Close();
                        RefreshCurrentFolder(false);
                        NotificationService.AddToast("Duplicate Finder", count == doomed.Count ? "Cleaned" : "Cleanup incomplete",
                            $"Removed {count} of {doomed.Count} duplicate(s)." +
                            (count == doomed.Count ? "" : " Rescan before retrying. Changed or unavailable files are skipped."));
                    }
                    catch (Exception ex) { NotificationService.AddToast("Duplicate Finder", "Cleanup stopped", ex.Message); }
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
                var newerRight = new List<string>();

                foreach (var kv in leftFiles)
                {
                    if (!rightFiles.TryGetValue(kv.Key, out var rf))
                        diffs.Add((kv.Key, "Missing in Right", kv.Value.FullName));
                    else if (rf.LastWriteTimeUtc > kv.Value.LastWriteTimeUtc.AddSeconds(2))
                        newerRight.Add(kv.Key);
                    else if (kv.Value.LastWriteTimeUtc > rf.LastWriteTimeUtc.AddSeconds(2) || kv.Value.Length != rf.Length)
                        diffs.Add((kv.Key, "Newer / Different in Left", kv.Value.FullName));
                }

                var dlg = CreateThemedToolWindow($"Compare: {Path.GetFileName(leftDir)} ↔ {Path.GetFileName(rightDir)}", 540, 420, out var bodyPanel);
                if (diffs.Count == 0)
                {
                    bodyPanel.Children.Add(EmptyStateCard.Create(
                        "Nothing to sync",
                        (newerRight.Count > 0 ? $"{newerRight.Count} file(s) are newer in {Path.GetFileName(rightDir)} and were left alone. " : "All top-level files match. ") +
                        $"Subfolders and files only in {Path.GetFileName(rightDir)} were excluded.",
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
                foreach (var n in newerRight)
                    stack.Children.Add(new TextBlock { Text = $"• {n}  —  Newer in Right (skipped)", Foreground = ThemeEngine.TextSecondaryBrush, FontSize = 15, Margin = new Thickness(0, 2, 0, 2) });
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

        private async Task<bool> TransformImageAsync(string filePath, string op)
        {
            bool ok = false;
            await Task.Run(() =>
            {
                try
                {
                    using var bmp = new System.Drawing.Bitmap(filePath);
                    ApplyExifOrientation(bmp);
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
                        SaveNewImage(bmp, outPath, fmt);
                    }
                    else if (op == "rotate90")
                    {
                        bmp.RotateFlip(System.Drawing.RotateFlipType.Rotate90FlipNone);
                        string outPath = GetUniqueDestinationPath(dir, $"{stem}_rot90{safeExt}");
                        SaveNewImage(bmp, outPath, safeFmt);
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
                        SaveNewImage(resized, outPath, safeFmt);
                    }
                    ok = true;
                }
                catch (Exception ex)
                {
                    Dispatcher.BeginInvoke(() => NotificationService.AddToast("Image Tools", "Failed", ex.Message));
                }
            });
            RefreshCurrentFolder(true);
            return ok;
        }

        // Re-encoding drops the EXIF orientation tag, so bake it into the pixels.
        private static void ApplyExifOrientation(System.Drawing.Bitmap bmp)
        {
            const int orientationId = 0x0112;
            if (!bmp.PropertyIdList.Contains(orientationId)) return;
            var value = bmp.GetPropertyItem(orientationId)?.Value;
            if (value == null || value.Length == 0) return;
            var flip = value[0] switch
            {
                2 => System.Drawing.RotateFlipType.RotateNoneFlipX,
                3 => System.Drawing.RotateFlipType.Rotate180FlipNone,
                4 => System.Drawing.RotateFlipType.Rotate180FlipX,
                5 => System.Drawing.RotateFlipType.Rotate90FlipX,
                6 => System.Drawing.RotateFlipType.Rotate90FlipNone,
                7 => System.Drawing.RotateFlipType.Rotate270FlipX,
                8 => System.Drawing.RotateFlipType.Rotate270FlipNone,
                _ => System.Drawing.RotateFlipType.RotateNoneFlipNone
            };
            if (flip != System.Drawing.RotateFlipType.RotateNoneFlipNone) bmp.RotateFlip(flip);
            bmp.RemovePropertyItem(orientationId);
        }

        private Window CreateThemedToolWindow(string title, double w, double h, out StackPanel bodyPanel)
        {
            var dlg = new Window
            {
                Title = title,
                Width = w,
                MinHeight = h,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this
            };
            ContentAwareWindowHelper.Attach(dlg);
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
                    string git = Path.Combine(dir.FullName, ".git");
                    if (Directory.Exists(git) || File.Exists(git))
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
                string gitPath = Path.Combine(root, ".git");
                string gitDir = gitPath;
                if (File.Exists(gitPath))
                {
                    string pointer = File.ReadAllText(gitPath).Trim();
                    const string prefix = "gitdir:";
                    if (!pointer.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
                    gitDir = pointer[prefix.Length..].Trim();
                    if (!Path.IsPathRooted(gitDir)) gitDir = Path.GetFullPath(Path.Combine(root, gitDir));
                }
                string headPath = Path.Combine(gitDir, "HEAD");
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
                            rel = rel.Trim('"').TrimEnd('/').Replace('/', Path.DirectorySeparatorChar);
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
            string? input = PromptText("Set Modified Date", "Date/time (yyyy-MM-dd HH:mm):", FormatStamp(DateTime.Now));
            if (string.IsNullOrWhiteSpace(input) ||
                !DateTime.TryParseExact(input.Trim(), "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt))
            {
                if (!string.IsNullOrWhiteSpace(input))
                    NotificationService.AddToast("Set Modified Date", "Invalid Date", "Use format yyyy-MM-dd HH:mm.");
                return;
            }
            int updated = 0;
            foreach (var item in items)
            {
                try
                {
                    if (item.IsDirectory) Directory.SetLastWriteTime(item.FullPath, dt);
                    else File.SetLastWriteTime(item.FullPath, dt);
                    updated++;
                }
                catch { }
            }
            RefreshCurrentFolder(true);
            NotificationService.AddToast("Timestamps Updated",
                updated == items.Count ? $"{updated} item(s)" : $"{updated} of {items.Count} item(s)",
                FormatStamp(dt));
        }

        private static void SaveNewImage(System.Drawing.Bitmap image, string destination, System.Drawing.Imaging.ImageFormat format)
        {
            string temp = Path.Combine(Path.GetDirectoryName(destination) ?? "", $".{Guid.NewGuid():N}.tmp");
            using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            try
            {
                image.Save(stream, format);
                stream.Dispose();
                File.Move(temp, destination);
            }
            catch
            {
                stream.Dispose();
                try { File.Delete(temp); } catch (IOException) { }
                throw;
            }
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
                        using var ms = File.OpenRead(img.FullPath);
                        using var src = new System.Drawing.Bitmap(ms);
                        ApplyExifOrientation(src);
                        using var clean = new System.Drawing.Bitmap(src.Width, src.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        using (var g = System.Drawing.Graphics.FromImage(clean))
                            g.DrawImage(src, 0, 0, src.Width, src.Height);
                        string ext = Path.GetExtension(img.FullPath).ToLowerInvariant();
                        var fmt = ext is ".jpg" or ".jpeg" ? System.Drawing.Imaging.ImageFormat.Jpeg : System.Drawing.Imaging.ImageFormat.Png;
                        string output = GetUniqueDestinationPath(Path.GetDirectoryName(img.FullPath)!,
                            $"{Path.GetFileNameWithoutExtension(img.FullPath)} - No EXIF{ext}");
                        SaveNewImage(clean, output, fmt);
                        done++;
                    }
                    catch (Exception ex) { AppLog.Write($"EXIF copy failed: {ex.Message}"); }
                }
                return done;
            });
            RefreshCurrentFolder(true);
            NotificationService.AddToast("Copies Without EXIF", $"Saved {count} of {imgs.Count}",
                "Originals unchanged. Share only the new copies marked ‘No EXIF’.");
        }

        private void CreateSymlinkOrJunction()
        {
            if (IsVirtualPath(CurrentTab.CurrentPath)) return;

            string defTarget = SafeClipboardGetText().Trim().Trim('"');
            string? target = PromptText("Create Symlink / Junction", "Target folder or file path:", defTarget);
            if (target != null) target = NormalizeUserPath(target);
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

        private static void ShredFileCore(string path, FileStamp confirmed)
        {
            // Open the entry itself and keep exclusive access through deletion.
            const uint writeAndDelete = 0x40000000 | 0x10000 | 0x80;
            const uint openExisting = 3, openReparsePoint = 0x00200000;
            using var handle = CreateFileW(path, writeAndDelete, 0, IntPtr.Zero, openExisting, openReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (FileStamp.ReadHandle(handle) != confirmed)
                throw new InvalidDataException("The file changed after selection. Shredding skipped.");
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
            var paths = sel.Where(s => !s.IsDirectory && !s.IsDrive && !s.IsRecycleItem && !s.IsZipEntry)
                .Select(s => s.FullPath).ToArray();
            var files = await Task.Run(() => paths.Select(path => (Path: path, Stamp: FileStamp.Read(path))).ToList());
            if (files.Count == 0) return;

            var res = EmberMessageDialog.Show(
                this,
                $"Overwrite {files.Count} file(s) three times and delete them? This cannot be undone. Linked, read-only, changed or unverifiable files will be skipped.\n\n" +
                string.Join("\n", paths.Take(4)) + (paths.Length > 4 ? $"\n… and {paths.Length - 4} more" : ""),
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
                    if (f.Stamp is not FileStamp stamp) continue;
                    try { ShredFileCore(f.Path, stamp); done++; }
                    catch (Exception ex) { AppLog.Write($"Shredder skipped or failed: {ex.Message}"); }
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
            int done = 0;
            foreach (var p in paths)
                if (await TransformImageAsync(p, op)) done++;
            NotificationService.AddToast("Image Tools", done == paths.Count ? "Batch Complete" : "Batch Incomplete",
                $"Processed {done} of {paths.Count} image(s).");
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

        private static string FormatStamp(DateTime value) =>
            value.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        internal static (string ZipPath, string Inner) SplitZipVirtualPath(string virtualPath)
        {
            string rest = virtualPath.StartsWith(ZipPrefix, StringComparison.Ordinal)
                ? virtualPath.Substring(ZipPrefix.Length)
                : virtualPath;
            int bar = rest.IndexOf('|');
            return bar < 0 ? (rest, "") : (rest[..bar], rest[(bar + 1)..]);
        }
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
