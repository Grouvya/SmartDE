using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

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

        private static GlobalSystemMediaTransportControlsSessionManager? _sessionMgr;
        private static SmtcMediaInfo _cachedSmtc = new();
        private static DateTime _lastSmtcRefreshUtc = DateTime.MinValue;
        private static int _smtcRefreshInFlight;
        private static (string Label, ImageSource? Icon, IntPtr Hwnd, bool HasMedia) _cachedWindowFallback = ("No media playing", null, IntPtr.Zero, false);
        private static DateTime _lastWindowFallbackUtc = DateTime.MinValue;
        private static int _windowFallbackInFlight;

        private static void SendMediaKey(byte vk)
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        public static void PlayPause()
        {
            var session = TryGetCurrentSession();
            if (session != null)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (!await session.TryTogglePlayPauseAsync())
                            SendMediaKey(VK_MEDIA_PLAY_PAUSE);
                    }
                    catch
                    {
                        _sessionMgr = null;
                        SendMediaKey(VK_MEDIA_PLAY_PAUSE);
                    }
                });
                return;
            }
            SendMediaKey(VK_MEDIA_PLAY_PAUSE);
        }

        public static void NextTrack()
        {
            var session = TryGetCurrentSession();
            if (session != null)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (!await session.TrySkipNextAsync())
                            SendMediaKey(VK_MEDIA_NEXT_TRACK);
                    }
                    catch
                    {
                        _sessionMgr = null;
                        SendMediaKey(VK_MEDIA_NEXT_TRACK);
                    }
                });
                return;
            }
            SendMediaKey(VK_MEDIA_NEXT_TRACK);
        }

        public static void PrevTrack()
        {
            var session = TryGetCurrentSession();
            if (session != null)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (!await session.TrySkipPreviousAsync())
                            SendMediaKey(VK_MEDIA_PREV_TRACK);
                    }
                    catch
                    {
                        _sessionMgr = null;
                        SendMediaKey(VK_MEDIA_PREV_TRACK);
                    }
                });
                return;
            }
            SendMediaKey(VK_MEDIA_PREV_TRACK);
        }

        private static GlobalSystemMediaTransportControlsSession? TryGetCurrentSession()
        {
            try { return _sessionMgr?.GetCurrentSession(); }
            catch
            {
                _sessionMgr = null;
                return null;
            }
        }

        public static async Task<SmtcMediaInfo> RefreshSmtcAsync()
        {
            if (System.Threading.Interlocked.CompareExchange(ref _smtcRefreshInFlight, 1, 0) != 0)
                return _cachedSmtc;
            try
            {
                _sessionMgr ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
                var session = _sessionMgr?.GetCurrentSession();
                if (session == null)
                {
                    _cachedSmtc = new SmtcMediaInfo();
                    return _cachedSmtc;
                }

                var props = await session.TryGetMediaPropertiesAsync();
                var playback = session.GetPlaybackInfo();
                BitmapSource? thumbBmp = null;

                if (props?.Thumbnail != null)
                {
                    try
                    {
                        using var ras = await props.Thumbnail.OpenReadAsync();
                        using var netStream = ras.AsStreamForRead();
                        using var ms = new MemoryStream();
                        await netStream.CopyToAsync(ms);
                        ms.Position = 0;
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.StreamSource = ms;
                        bi.EndInit();
                        bi.Freeze();
                        thumbBmp = bi;
                    }
                    catch { }
                }

                _cachedSmtc = new SmtcMediaInfo
                {
                    HasSession = true,
                    Title = props?.Title ?? "",
                    Artist = props?.Artist ?? "",
                    AlbumTitle = props?.AlbumTitle ?? "",
                    AppId = session.SourceAppUserModelId ?? "",
                    IsPlaying = playback?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                    Thumbnail = thumbBmp
                };
                return _cachedSmtc;
            }
            catch
            {
                _sessionMgr = null;
                return _cachedSmtc;
            }
            finally
            {
                _lastSmtcRefreshUtc = DateTime.UtcNow;
                System.Threading.Interlocked.Exchange(ref _smtcRefreshInFlight, 0);
            }
        }

        public static SmtcMediaInfo GetCachedSmtc() => _cachedSmtc;

        public static (string Label, ImageSource? Icon, IntPtr Hwnd, bool HasMedia) GetNowPlayingInfo()
        {
            if ((DateTime.UtcNow - _lastSmtcRefreshUtc).TotalSeconds >= 2.0 &&
                System.Threading.Volatile.Read(ref _smtcRefreshInFlight) == 0)
                _ = RefreshSmtcAsync();

            var smtc = _cachedSmtc;
            if (smtc.HasSession && !string.IsNullOrWhiteSpace(smtc.Title))
            {
                string label = string.IsNullOrWhiteSpace(smtc.Artist)
                    ? smtc.Title
                    : $"{smtc.Title} — {smtc.Artist}";
                return (label, smtc.Thumbnail, IntPtr.Zero, true);
            }

            // Refresh window-title fallback asynchronously so UI callers never block on GetOpenWindows().
            if ((DateTime.UtcNow - _lastWindowFallbackUtc).TotalSeconds >= 2.0 &&
                System.Threading.Interlocked.CompareExchange(ref _windowFallbackInFlight, 1, 0) == 0)
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        var wins = Win32ShellService.GetOpenWindows();
                        var media = wins.FirstOrDefault(w =>
                            w.ProcessName.Contains("Spotify", StringComparison.OrdinalIgnoreCase) ||
                            w.ProcessName.Contains("vlc", StringComparison.OrdinalIgnoreCase) ||
                            w.ProcessName.Contains("foobar", StringComparison.OrdinalIgnoreCase) ||
                            w.ProcessName.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase) ||
                            w.ProcessName.Contains("Tidal", StringComparison.OrdinalIgnoreCase) ||
                            w.Title.Contains("YouTube", StringComparison.OrdinalIgnoreCase) ||
                            w.Title.Contains("SoundCloud", StringComparison.OrdinalIgnoreCase));

                        _cachedWindowFallback = media != null
                            ? (media.Title, media.Icon, media.Hwnd, true)
                            : ("No media playing", null, IntPtr.Zero, false);
                    }
                    catch
                    {
                        _cachedWindowFallback = ("No media playing", null, IntPtr.Zero, false);
                    }
                    finally
                    {
                        _lastWindowFallbackUtc = DateTime.UtcNow;
                        System.Threading.Interlocked.Exchange(ref _windowFallbackInFlight, 0);
                    }
                });
            }

            return _cachedWindowFallback;
        }

        public static string GetNowPlayingLabel()
        {
            var info = GetNowPlayingInfo();
            return info.HasMedia ? info.Label : "Media Controls";
        }
    }
}
