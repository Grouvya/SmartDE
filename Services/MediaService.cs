using System;
using System.Linq;
using System.Runtime.InteropServices;

namespace GrouvyaDesktop.Services
{
    public static class MediaService
    {
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private const byte VK_MEDIA_NEXT_TRACK = 0xB0;
        private const byte VK_MEDIA_PREV_TRACK = 0xB1;
        private const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        private static void SendMediaKey(byte vk)
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        public static void PlayPause() => SendMediaKey(VK_MEDIA_PLAY_PAUSE);
        public static void NextTrack() => SendMediaKey(VK_MEDIA_NEXT_TRACK);
        public static void PrevTrack() => SendMediaKey(VK_MEDIA_PREV_TRACK);

        public static (string Label, System.Windows.Media.ImageSource? Icon, IntPtr Hwnd, bool HasMedia) GetNowPlayingInfo()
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
