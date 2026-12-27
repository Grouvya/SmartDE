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
        private static bool _smtcRefreshInFlight;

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
                    try { await session.TryTogglePlayPauseAsync(); }
                    catch { SendMediaKey(VK_MEDIA_PLAY_PAUSE); }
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
                    try { await session.TrySkipNextAsync(); }
                    catch { SendMediaKey(VK_MEDIA_NEXT_TRACK); }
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
                    try { await session.TrySkipPreviousAsync(); }
                    catch { SendMediaKey(VK_MEDIA_PREV_TRACK); }
                });
                return;
            }
            SendMediaKey(VK_MEDIA_PREV_TRACK);
        }

        private static GlobalSystemMediaTransportControlsSession? TryGetCurrentSession()
        {
            try { return _sessionMgr?.GetCurrentSession(); }
            catch { return null; }
        }

        public static async Task<SmtcMediaInfo> RefreshSmtcAsync()
        {
            if (_smtcRefreshInFlight) return _cachedSmtc;
            _smtcRefreshInFlight = true;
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
                _lastSmtcRefreshUtc = DateTime.UtcNow;
                return _cachedSmtc;
            }
            catch
            {
                return _cachedSmtc;
            }
            finally
            {
                _smtcRefreshInFlight = false;
            }
        }

        public static SmtcMediaInfo GetCachedSmtc() => _cachedSmtc;

        public static (string Label, ImageSource? Icon, IntPtr Hwnd, bool HasMedia) GetNowPlayingInfo()
        {
            if ((DateTime.UtcNow - _lastSmtcRefreshUtc).TotalSeconds >= 2.0 && !_smtcRefreshInFlight)
                _ = RefreshSmtcAsync();

            if (_cachedSmtc.HasSession && !string.IsNullOrWhiteSpace(_cachedSmtc.Title))
            {
                string label = string.IsNullOrWhiteSpace(_cachedSmtc.Artist)
                    ? _cachedSmtc.Title
                    : $"{_cachedSmtc.Title} — {_cachedSmtc.Artist}";
                return (label, _cachedSmtc.Thumbnail, IntPtr.Zero, true);
            }

            var wins = Win32ShellService.GetOpenWindows();
            var media = wins.FirstOrDefault(w =>
                w.ProcessName.Contains("Spotify", StringComparison.OrdinalIgnoreCase) ||
                w.ProcessName.Contains("vlc", StringComparison.OrdinalIgnoreCase) ||
                w.ProcessName.Contains("foobar", StringComparison.OrdinalIgnoreCase) ||
                w.ProcessName.Contains("AppleMusic", StringComparison.OrdinalIgnoreCase) ||
                w.ProcessName.Contains("Tidal", StringComparison.OrdinalIgnoreCase) ||
                w.Title.Contains("YouTube", StringComparison.OrdinalIgnoreCase) ||
                w.Title.Contains("SoundCloud", StringComparison.OrdinalIgnoreCase));

            if (media != null)
                return (media.Title, media.Icon, media.Hwnd, true);

            return ("No media playing", null, IntPtr.Zero, false);
        }

        public static string GetNowPlayingLabel()
        {
            var info = GetNowPlayingInfo();
            return info.HasMedia ? info.Label : "Media Controls";
        }
    }
}
