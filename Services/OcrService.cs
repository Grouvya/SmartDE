using System;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace GrouvyaDesktop.Services
{
    public static class OcrService
    {
        /// <summary>Reads text with the built-in Windows OCR engine. Returns "" when no text is found.</summary>
        public static async Task<string> ExtractTextFromImageAsync(BitmapSource image)
        {
            var engine = CreateEngine()
                ?? throw new InvalidOperationException("Windows has no OCR language installed. Add a language pack in Windows Settings.");

            double scale = ChooseScale(image.PixelWidth, image.PixelHeight, (int)OcrEngine.MaxImageDimension);
            BitmapSource src = image;
            if (Math.Abs(scale - 1) > 0.01) src = new TransformedBitmap(src, new ScaleTransform(scale, scale));
            src = new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
            int w = src.PixelWidth, h = src.PixelHeight;
            var pixels = new byte[w * h * 4];
            src.CopyPixels(pixels, w * 4, 0);

            // Flatten transparency onto white so dark text on a clear background stays readable.
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int a = pixels[i + 3];
                if (a == 255) continue;
                pixels[i] = (byte)Math.Min(255, pixels[i] + 255 - a);
                pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] + 255 - a);
                pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] + 255 - a);
                pixels[i + 3] = 255;
            }

            using var bmp = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
            var result = await engine.RecognizeAsync(bmp).AsTask().WaitAsync(TimeSpan.FromSeconds(20));
            return string.Join(Environment.NewLine, result.Lines.Select(l => l.Text)).Trim();
        }

        internal static OcrEngine? CreateEngine()
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine != null) return engine;
            var lang = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
            return lang == null ? null : OcrEngine.TryCreateFromLanguage(lang);
        }

        /// <summary>Small screen text reads better enlarged; oversized images must shrink to the engine limit.</summary>
        internal static double ChooseScale(int w, int h, int max)
        {
            int longest = Math.Max(w, h);
            if (longest <= 0 || max <= 0) return 1;
            if (longest > max) return (max - 1) / (double)longest;
            if (h <= 400 && longest * 2 <= max) return 2;
            return 1;
        }
    }
}
