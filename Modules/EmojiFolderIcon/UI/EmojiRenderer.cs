using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using EmojiFolderIcon.Core;

namespace EmojiFolderIcon.UI
{
    public static class EmojiRenderer
    {
        private static readonly EmojiConverter SharedConverter = new();

        /// <summary>Renders an emoji directly to a frozen WPF BitmapSource without PNG round-trip.</summary>
        public static BitmapSource RenderEmojiSource(string emoji, int size = 96)
        {
            ArgumentException.ThrowIfNullOrEmpty(emoji);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
            return SharedConverter.RenderBitmapSource(emoji, size);
        }

        /// <summary>Renders an emoji to a frozen BitmapSource if a visible color glyph exists, or null.</summary>
        public static BitmapSource? TryRenderEmojiSource(string emoji, int size = 96)
        {
            if (string.IsNullOrEmpty(emoji) || size <= 0)
                return null;
            return SharedConverter.TryRenderBitmapSource(emoji, size);
        }

        public static BitmapImage RenderEmojiToImage(string emoji, int size = 90)
        {
            ArgumentException.ThrowIfNullOrEmpty(emoji);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);

            var source = SharedConverter.RenderBitmapSource(emoji, size);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            stream.Position = 0;
            var result = new BitmapImage();
            result.BeginInit();
            result.StreamSource = stream;
            result.CacheOption = BitmapCacheOption.OnLoad;
            result.EndInit();
            result.Freeze();
            return result;
        }
    }

    public class EmojiItemWithImage : INotifyPropertyChanged
    {
        private BitmapSource _colorfulImage = null!;

        public string Emoji { get; set; } = "";
        public string? BaseEmoji { get; set; }
        public string? OnlineSvgPath { get; set; }
        public string? OnlineIconId { get; set; }
        public string Keyword { get; set; } = "";
        public string Category { get; set; } = "";

        public BitmapSource ColorfulImage
        {
            get => _colorfulImage;
            set
            {
                if (!ReferenceEquals(_colorfulImage, value))
                {
                    _colorfulImage = value;
                    OnPropertyChanged();
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
