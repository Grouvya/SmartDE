using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Foundation;
using Windows.Media.Control;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace GrouvyaDesktop.Services
{
    public sealed class SmtcMediaInfo
    {
        public string Title { get; set; } = "";
        public string Artist { get; set; } = "";
        public string AlbumTitle { get; set; } = "";
        public string AppId { get; set; } = "";
        public bool IsPlaying { get; set; }
        public bool HasSession { get; set; }
        public BitmapSource? Thumbnail { get; set; }
    }

    public static class MediaService
    {
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private const byte VK_MEDIA_NEXT_TRACK = 0xB0;
        private const byte VK_MEDIA_PREV_TRACK = 0xB1;
        private const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(4);

        private static volatile GlobalSystemMediaTransportControlsSessionManager? _sessionMgr;
        private static volatile SmtcMediaInfo _cachedSmtc = new();
        private static long _lastSmtcRefreshTicks;
        private static int _smtcRefreshInFlight;
        private static int _failures;
        private static string _thumbKey = "";
        private static int _thumbReads;
        private static (string Label, ImageSource? Icon, IntPtr Hwnd, bool HasMedia) _cachedWindowFallback = ("No media playing", null, IntPtr.Zero, false);
        private static readonly object _fallbackLock = new();
        private static long _lastWindowFallbackTicks;
        private static int _windowFallbackInFlight;

        /// <summary>Raised on a background thread after a media command has taken effect.</summary>
        public static event Action? Changed;

        private static void SendMediaKey(byte vk)
        {
            keybd_event(vk, 0, 1 /* extended */, UIntPtr.Zero);
            keybd_event(vk, 0, 1 | KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static Task<T> Bounded<T>(IAsyncOperation<T> op) => op.AsTask().WaitAsync(CallTimeout);

        public static void PlayPause() => Send(s => s.TryTogglePlayPauseAsync(), VK_MEDIA_PLAY_PAUSE);
        public static void NextTrack() => Send(s => s.TrySkipNextAsync(), VK_MEDIA_NEXT_TRACK);
        public static void PrevTrack() => Send(s => s.TrySkipPreviousAsync(), VK_MEDIA_PREV_TRACK);

        private static void Send(Func<Session, IAsyncOperation<bool>> command, byte fallbackKey)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var session = TryGetCurrentSession();
                    if (session == null)
                    {
                        await RefreshSmtcAsync().ConfigureAwait(false);
                        session = TryGetCurrentSession();
                    }
                    bool done = false;
                    if (session != null)
                    {
                        try { done = await Bounded(command(session)); }
                        // A slow player may still act on the command; a second one would undo it.
                        catch (TimeoutException) { done = true; }
                        catch { _sessionMgr = null; }
                    }
                    if (!done) SendMediaKey(fallbackKey);
                    await Task.Delay(350);
                    Interlocked.Exchange(ref _lastSmtcRefreshTicks, 0);
                    await RefreshSmtcAsync();
                    Changed?.Invoke();
                }
                catch (Exception ex) { AppLog.Write($"Media command failed: {ex.Message}"); }
            });
        }

        private static bool IsPlaying(Session s)
        {
            try { return s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
            catch { return false; }
        }

        private static Session? PickSession(GlobalSystemMediaTransportControlsSessionManager mgr)
        {
            var current = mgr.GetCurrentSession();
            if (current != null && IsPlaying(current)) return current;
            // Windows can keep a paused player as "current" while another one is playing.
            var all = mgr.GetSessions();
            return all.FirstOrDefault(IsPlaying) ?? current ?? all.FirstOrDefault();
        }

        private static Session? TryGetCurrentSession()
        {
            try { return _sessionMgr is { } mgr ? PickSession(mgr) : null; }
            catch
            {
                _sessionMgr = null;
                return null;
            }
        }

        public static async Task<SmtcMediaInfo> RefreshSmtcAsync()
        {
            long waitStarted = Environment.TickCount64;
            while (Interlocked.CompareExchange(ref _smtcRefreshInFlight, 1, 0) != 0)
            {
                if (Environment.TickCount64 - waitStarted > 4500) return _cachedSmtc;
                await Task.Delay(40).ConfigureAwait(false);
            }
            try
            {
                var mgr = _sessionMgr ??= await Bounded(GlobalSystemMediaTransportControlsSessionManager.RequestAsync()).ConfigureAwait(false);
                var session = mgr == null ? null : PickSession(mgr);
                if (session == null)
                {
                    _failures = 0;
                    _thumbKey = "";
                    _cachedSmtc = new SmtcMediaInfo();
                    return _cachedSmtc;
                }

                var props = await Bounded(session.TryGetMediaPropertiesAsync()).ConfigureAwait(false);
                bool playing = IsPlaying(session);
                string appId = session.SourceAppUserModelId ?? "";
                string title = props?.Title?.Trim() ?? "";
                string artist = (string.IsNullOrWhiteSpace(props?.Artist) ? props?.AlbumArtist : props.Artist)?.Trim() ?? "";
                string album = props?.AlbumTitle?.Trim() ?? "";

                // Players often publish artwork a moment after the title, so re-read it a few times per track.
                string key = $"{appId}|{title}|{artist}|{album}";
                if (key != _thumbKey) { _thumbKey = key; _thumbReads = 0; }
                BitmapSource? thumb = _thumbReads > 0 ? _cachedSmtc.Thumbnail : null;
                if (props?.Thumbnail != null && (_thumbReads < 3 || thumb == null) && _thumbReads < 10)
                {
                    _thumbReads++;
                    thumb = await LoadThumbnailAsync(props.Thumbnail).ConfigureAwait(false) ?? thumb;
                }
                else if (props?.Thumbnail == null && _thumbReads == 0) _thumbKey = "";

                _failures = 0;
                _cachedSmtc = new SmtcMediaInfo
                {
                    HasSession = true,
                    Title = title,
                    Artist = artist,
                    AlbumTitle = album,
                    AppId = appId,
                    IsPlaying = playing,
                    Thumbnail = thumb
                };
                return _cachedSmtc;
            }
            catch
            {
                _sessionMgr = null;
                // Don't keep showing a track from a player that is gone.
                if (++_failures >= 2) { _cachedSmtc = new SmtcMediaInfo(); _thumbKey = ""; }
                return _cachedSmtc;
            }
            finally
            {
                Interlocked.Exchange(ref _lastSmtcRefreshTicks, Environment.TickCount64);
                Interlocked.Exchange(ref _smtcRefreshInFlight, 0);
            }
        }

        private static async Task<BitmapSource?> LoadThumbnailAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
        {
            try
            {
                using var ras = await Bounded(reference.OpenReadAsync()).ConfigureAwait(false);
                if (ras.Size == 0 || ras.Size > 16 * 1024 * 1024) return null;
                using var netStream = ras.AsStreamForRead();
                using var ms = new MemoryStream();
                using var cts = new CancellationTokenSource(CallTimeout);
                await netStream.CopyToAsync(ms, cts.Token).ConfigureAwait(false);
                ms.Position = 0;
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.DecodePixelWidth = 256;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        public static SmtcMediaInfo GetCachedSmtc() => _cachedSmtc;

        private static bool Due(ref long last)
        {
            long t = Interlocked.Read(ref last);
            return t == 0 || Environment.TickCount64 - t >= 2000;
        }

        public static (string Label, ImageSource? Icon, IntPtr Hwnd, bool HasMedia) GetNowPlayingInfo()
        {
            if (Due(ref _lastSmtcRefreshTicks) && Volatile.Read(ref _smtcRefreshInFlight) == 0)
                _ = Task.Run(RefreshSmtcAsync);

            var smtc = _cachedSmtc;
            if (smtc.HasSession)
            {
                string title = !string.IsNullOrWhiteSpace(smtc.Title) ? smtc.Title
                    : !string.IsNullOrWhiteSpace(smtc.Artist) ? smtc.Artist
                    : !string.IsNullOrWhiteSpace(smtc.AlbumTitle) ? smtc.AlbumTitle
                    : "Media playing";
                string label = string.IsNullOrWhiteSpace(smtc.Artist) || string.Equals(title, smtc.Artist, StringComparison.Ordinal)
                    ? title
                    : $"{title} — {smtc.Artist}";
                return (label, smtc.Thumbnail, IntPtr.Zero, true);
            }

            // Refresh window-title fallback asynchronously so UI callers never block on GetOpenWindows().
            if (Due(ref _lastWindowFallbackTicks) &&
                Interlocked.CompareExchange(ref _windowFallbackInFlight, 1, 0) == 0)
            {
                _ = Task.Run(() =>
                {
                    (string, ImageSource?, IntPtr, bool) next = ("No media playing", null, IntPtr.Zero, false);
                    try
                    {
                        var media = Win32ShellService.GetOpenWindows().FirstOrDefault(w => LooksLikeMediaWindow(w.ProcessName, w.Title));
                        if (media != null) next = (media.Title, media.Icon, media.Hwnd, true);
                    }
                    catch { }
                    lock (_fallbackLock) _cachedWindowFallback = next;
                    Interlocked.Exchange(ref _lastWindowFallbackTicks, Environment.TickCount64);
                    Interlocked.Exchange(ref _windowFallbackInFlight, 0);
                });
            }

            lock (_fallbackLock) return _cachedWindowFallback;
        }

        private static readonly string[] MediaProcesses = { "spotify", "vlc", "foobar2000", "applemusic", "tidal", "musicbee", "aimp", "mpv", "winamp" };
        private static readonly string[] Browsers = { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen", "librewolf", "waterfox" };

        internal static bool LooksLikeMediaWindow(string? process, string? title)
        {
            if (string.IsNullOrWhiteSpace(process) || string.IsNullOrWhiteSpace(title)) return false;
            string p = process.ToLowerInvariant();
            if (MediaProcesses.Contains(p))
                // Idle players show only their own name.
                return !(title.Equals("Spotify", StringComparison.OrdinalIgnoreCase) || title.StartsWith("Spotify ", StringComparison.OrdinalIgnoreCase) ||
                         title.Equals("VLC media player", StringComparison.OrdinalIgnoreCase));
            return Browsers.Contains(p) &&
                (title.Contains("- YouTube", StringComparison.OrdinalIgnoreCase) || title.Contains("YouTube Music", StringComparison.OrdinalIgnoreCase) ||
                 title.Contains("SoundCloud", StringComparison.OrdinalIgnoreCase));
        }

        public static string GetNowPlayingLabel()
        {
            var info = GetNowPlayingInfo();
            return info.HasMedia ? info.Label : "Media Controls";
        }

        public static bool TryFocusCurrent()
        {
            IntPtr hwnd = IntPtr.Zero;
            try
            {
                var windows = Win32ShellService.GetOpenWindows();
                var smtc = _cachedSmtc;
                if (smtc.HasSession && !string.IsNullOrWhiteSpace(smtc.AppId))
                {
                    var match = windows.FirstOrDefault(w =>
                        !string.IsNullOrWhiteSpace(w.ProcessName) &&
                        smtc.AppId.Contains(w.ProcessName, StringComparison.OrdinalIgnoreCase));
                    if (match != null) hwnd = match.Hwnd;
                }
                if (hwnd == IntPtr.Zero)
                {
                    lock (_fallbackLock) hwnd = _cachedWindowFallback.Hwnd;
                }
                if (hwnd == IntPtr.Zero)
                {
                    var media = windows.FirstOrDefault(w => LooksLikeMediaWindow(w.ProcessName, w.Title));
                    if (media != null) hwnd = media.Hwnd;
                }
            }
            catch { }
            if (hwnd == IntPtr.Zero) return false;
            Win32ShellService.FocusWindow(hwnd);
            return true;
        }
    }
}
