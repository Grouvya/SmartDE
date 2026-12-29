using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using GrouvyaDesktop.Services;

namespace GrouvyaDesktop.Views
{
    public partial class WebWallpaperWindow : Window
    {
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private static readonly IntPtr HWND_BOTTOM = new(1);
        private static bool _engineConfigured;

        private HttpListener? _localServer;
        private CancellationTokenSource? _serverCts;
        private string _servedRootDir = "";
        private string _inlineHtml = "";
        private int _targetScreenIndex = 0;

        public void SetTargetScreen(int screenIndex)
        {
            _targetScreenIndex = Math.Max(0, screenIndex);
            if (IsVisible) PositionFullScreen();
        }

        private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            [".html"] = "text/html; charset=utf-8",
            [".htm"] = "text/html; charset=utf-8",
            [".css"] = "text/css; charset=utf-8",
            [".js"] = "application/javascript; charset=utf-8",
            [".mjs"] = "application/javascript; charset=utf-8",
            [".json"] = "application/json; charset=utf-8",
            [".svg"] = "image/svg+xml",
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".gif"] = "image/gif",
            [".webp"] = "image/webp",
            [".ico"] = "image/x-icon",
            [".woff2"] = "font/woff2",
            [".woff"] = "font/woff",
            [".ttf"] = "font/ttf",
            [".mp4"] = "video/mp4",
            [".webm"] = "video/webm"
        };

        public WebWallpaperWindow()
        {
            ConfigureModernWebEngine();
            InitializeComponent();
            Closing += (_, e) => { if (!App.IsShuttingDown) { e.Cancel = true; Hide(); } else StopLocalServer(); };
            SourceInitialized += (_, _) =>
            {
                Win32ShellService.PinToAllWorkspaces(this);
                PositionFullScreen();
                SendToBottom();
            };
            Activated += (_, _) => SendToBottom();
            WallpaperWeb.Navigated += (_, _) => SuppressScriptErrors();
            WallpaperWeb.LoadCompleted += (_, _) => OnPageLoaded();
        }

        private static void ConfigureModernWebEngine()
        {
            if (_engineConfigured) return;
            _engineConfigured = true;
            try
            {
                string exeName = Path.GetFileName(Environment.ProcessPath ?? "GrouvyaDesktop.exe");
                SetFeatureKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_BROWSER_EMULATION", exeName, 11001);
                SetFeatureKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_GPU_RENDERING", exeName, 1);
                SetFeatureKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_LOCALMACHINE_LOCKDOWN", exeName, 0);
                SetFeatureKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_DISABLE_NAVIGATION_SOUNDS", exeName, 1);
                SetFeatureKey(@"Software\Microsoft\Internet Explorer\Main\FeatureControl\FEATURE_ENABLE_CLIPBOARD", exeName, 1);
            }
            catch { }
        }

        private static void SetFeatureKey(string subKey, string valueName, int data)
        {
            using var key = Registry.CurrentUser.CreateSubKey(subKey, writable: true);
            key?.SetValue(valueName, data, RegistryValueKind.DWord);
        }

        private void OnPageLoaded()
        {
            SuppressScriptErrors();
            // Hide desktop scrollbars cleanly without breaking page layout
            InjectCss("html, body { -ms-overflow-style: none !important; } body::-webkit-scrollbar { display: none; }");
        }

        public void InjectCss(string css)
        {
            if (string.IsNullOrWhiteSpace(css)) return;
            try
            {
                string escaped = css.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", "").Replace("\n", " ");
                string script = $"(function(){{var s=document.createElement('style');s.type='text/css';s.appendChild(document.createTextNode('{escaped}'));(document.head||document.documentElement).appendChild(s);}})();";
                WallpaperWeb.InvokeScript("eval", new object[] { script });
            }
            catch { }
        }

        public void ExecuteScript(string js)
        {
            if (string.IsNullOrWhiteSpace(js)) return;
            try { WallpaperWeb.InvokeScript("eval", new object[] { js }); } catch { }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        private void PositionFullScreen()
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            var screen = (_targetScreenIndex >= 0 && _targetScreenIndex < screens.Length)
                ? screens[_targetScreenIndex]
                : System.Windows.Forms.Screen.PrimaryScreen;
            var bounds = screen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);

            double sx = 1.0, sy = 1.0;
            try
            {
                IntPtr mon = MonitorFromPoint(new POINT { X = bounds.Left + bounds.Width / 2, Y = bounds.Top + bounds.Height / 2 }, 2);
                if (mon != IntPtr.Zero && GetDpiForMonitor(mon, 0, out uint dx, out uint dy) == 0 && dx >= 96 && dy >= 96)
                {
                    sx = dx / 96.0;
                    sy = dy / 96.0;
                }
                else
                {
                    var source = PresentationSource.FromVisual(this)
                        ?? (Application.Current?.MainWindow != null ? PresentationSource.FromVisual(Application.Current.MainWindow) : null);
                    sx = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                    sy = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
                }
            }
            catch { }

            Left = bounds.Left / sx;
            Top = bounds.Top / sy;
            Width = bounds.Width / sx;
            Height = bounds.Height / sy;
        }

        private void SendToBottom()
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
            }
            catch { }
        }

        private void SuppressScriptErrors()
        {
            try
            {
                var fi = typeof(System.Windows.Controls.WebBrowser).GetField("_axIWebBrowser2",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                object? comObj = fi?.GetValue(WallpaperWeb);
                comObj?.GetType().InvokeMember("Silent",
                    System.Reflection.BindingFlags.SetProperty, null, comObj, new object[] { true });
            }
            catch { }
        }

        public void LoadUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                StopAndHide();
                return;
            }

            string trimmed = url.Trim();
            string? presetHtml = WebWallpaperPresets.TryResolvePreset(trimmed);
            if (!string.IsNullOrEmpty(presetHtml))
                trimmed = presetHtml;

            try
            {
                // Raw HTML snippet support
                if (trimmed.StartsWith("<", StringComparison.Ordinal))
                {
                    _inlineHtml = trimmed;
                    _servedRootDir = "";
                    string localUrl = EnsureLocalServerStarted("__inline__.html");
                    NavigateWallpaper(localUrl);
                    return;
                }

                // Local HTML file path or file:// URI -> serve via local HTTP so CSS/JS/assets work cleanly
                string? localFile = null;
                if (trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
                    Uri.TryCreate(trimmed, UriKind.Absolute, out var fileUri))
                {
                    localFile = fileUri.LocalPath;
                }
                else if (File.Exists(trimmed))
                {
                    localFile = Path.GetFullPath(trimmed);
                }

                if (!string.IsNullOrEmpty(localFile) && File.Exists(localFile))
                {
                    _inlineHtml = "";
                    _servedRootDir = Path.GetDirectoryName(localFile) ?? "";
                    string fileName = Uri.EscapeDataString(Path.GetFileName(localFile));
                    string localUrl = EnsureLocalServerStarted(fileName);
                    NavigateWallpaper(localUrl);
                    return;
                }

                StopLocalServer();
                if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    trimmed = "https://" + trimmed;
                }

                NavigateWallpaper(trimmed);
            }
            catch { }
        }

        private void NavigateWallpaper(string targetUrl)
        {
            if (!Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri))
                return;
            Show();
            PositionFullScreen();
            SendToBottom();
            WallpaperWeb.Navigate(uri);
        }

        private string EnsureLocalServerStarted(string entryPath)
        {
            if (_localServer == null || !_localServer.IsListening)
            {
                StopLocalServer();
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    int port = 48720 + attempt + Random.Shared.Next(0, 200);
                    try
                    {
                        var listener = new HttpListener();
                        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
                        listener.Start();
                        _localServer = listener;
                        _serverCts = new CancellationTokenSource();
                        var token = _serverCts.Token;
                        _ = Task.Run(() => ServeLoopAsync(listener, token), token);
                        break;
                    }
                    catch { }
                }
            }

            if (_localServer != null)
            {
                foreach (var p in _localServer.Prefixes)
                    return p + entryPath;
            }
            return "about:blank";
        }

        private async Task ServeLoopAsync(HttpListener listener, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && listener.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch { break; }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        string rel = Uri.UnescapeDataString(ctx.Request.Url?.AbsolutePath ?? "/").TrimStart('/');
                        ctx.Response.Headers["Cache-Control"] = "no-store";

                        if (rel == "__inline__.html" && !string.IsNullOrEmpty(_inlineHtml))
                        {
                            byte[] bytes = Encoding.UTF8.GetBytes(_inlineHtml);
                            ctx.Response.ContentType = "text/html; charset=utf-8";
                            ctx.Response.ContentLength64 = bytes.Length;
                            await ctx.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length, ct);
                            ctx.Response.Close();
                            return;
                        }

                        if (!string.IsNullOrEmpty(_servedRootDir))
                        {
                            if (string.IsNullOrEmpty(rel)) rel = "index.html";
                            string rootFull = Path.GetFullPath(_servedRootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                            string full = Path.GetFullPath(Path.Combine(_servedRootDir, rel));
                            if (full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                            {
                                string ext = Path.GetExtension(full);
                                ctx.Response.ContentType = MimeTypes.TryGetValue(ext, out var mime) ? mime : "application/octet-stream";
                                await using var file = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read,
                                    bufferSize: 81920, useAsync: true);
                                ctx.Response.ContentLength64 = file.Length;
                                await file.CopyToAsync(ctx.Response.OutputStream, 81920, ct);
                                ctx.Response.Close();
                                return;
                            }
                        }

                        ctx.Response.StatusCode = 404;
                        ctx.Response.Close();
                    }
                    catch { try { ctx.Response.Abort(); } catch { } }
                }, ct);
            }
        }

        public void RefreshPosition()
        {
            if (IsVisible) PositionFullScreen();
        }

        private void StopLocalServer()
        {
            var cts = Interlocked.Exchange(ref _serverCts, null);
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
            var srv = Interlocked.Exchange(ref _localServer, null);
            if (srv != null)
            {
                try { srv.Stop(); srv.Close(); } catch { }
            }
        }

        public void StopAndHide()
        {
            StopLocalServer();
            try { WallpaperWeb.Navigate("about:blank"); } catch { }
            Hide();
        }
    }
}
