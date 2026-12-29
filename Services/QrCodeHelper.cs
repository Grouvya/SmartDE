using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GrouvyaDesktop.Services
{
    /// <summary>
    /// Compact pure-C# QR Code generator (Byte mode, Error Correction L, Versions 1..6)
    /// for generating scannable QR codes from clipboard URLs and text snippets.
    /// </summary>
    public static class QrCodeHelper
    {
        // Version 1..6 (21, 25, 29, 33, 37, 41) capacities for EC Level L (data codewords, ecc codewords)
        private static readonly (int Ver, int Size, int DataBytes, int EccBytes, int[] Align)[] Specs =
        {
            (1, 21, 19, 7, Array.Empty<int>()),
            (2, 25, 34, 10, new[] { 6, 18 }),
            (3, 29, 55, 15, new[] { 6, 22 }),
            (4, 33, 80, 20, new[] { 6, 26 }),
            (5, 37, 108, 26, new[] { 6, 30 }),
            (6, 41, 136, 36, new[] { 6, 34 }) // single-block up to v4; v5-6 split into 2 blocks in standard, so we'll use v1..v4 (up to 78 chars) or v5/6 single-block? Wait: standard v1..v4 are 1-block! Let's stick to standard 1-block v1..v4 + v5(1 block? no, v5 is 1 block 108+26!). Actually in QR spec: v1-L=1(19,7), v2-L=1(34,10), v3-L=1(55,15), v4-L=1(80,20), v5-L=1(108,26)!
        };

        public static BitmapSource? GenerateQr(string text, int pixelSize = 180)
        {
            if (string.IsNullOrEmpty(text)) return null;
            byte[] utf8 = TruncateUtf8Safely(text, 106);

            int specIdx = -1;
            for (int i = 0; i < 5; i++) // v1..v5 are all 1-block in EC-L
            {
                if (utf8.Length + 2 <= Specs[i].DataBytes)
                {
                    specIdx = i;
                    break;
                }
            }
            if (specIdx < 0) specIdx = 4;

            var spec = Specs[specIdx];
            int maxData = Math.Min(utf8.Length, spec.DataBytes - 2);
            byte[] payload = utf8[..maxData];

            // Build bit stream: Mode 0100 (Byte), 8-bit length, data, terminator, pad
            var bits = new List<int>();
            AddBits(bits, 0b0100, 4);
            AddBits(bits, payload.Length, 8);
            foreach (byte b in payload) AddBits(bits, b, 8);
            for (int i = 0; i < 4 && bits.Count < spec.DataBytes * 8; i++) bits.Add(0);
            while (bits.Count % 8 != 0) bits.Add(0);

            byte[] data = new byte[spec.DataBytes];
            for (int i = 0; i < bits.Count / 8; i++)
            {
                int val = 0;
                for (int b = 0; b < 8; b++) val = (val << 1) | bits[i * 8 + b];
                data[i] = (byte)val;
            }
            int padToggle = 0;
            for (int i = bits.Count / 8; i < spec.DataBytes; i++)
            {
                data[i] = (padToggle++ % 2 == 0) ? (byte)0xEC : (byte)0x11;
            }

            byte[] ecc = ComputeReedSolomon(data, spec.EccBytes);
            var allBits = new List<int>((data.Length + ecc.Length) * 8);
            foreach (byte b in data) AddBits(allBits, b, 8);
            foreach (byte b in ecc) AddBits(allBits, b, 8);

            int n = spec.Size;
            bool[,] modules = new bool[n, n];
            bool[,] isFunc = new bool[n, n];

            PlaceFinder(modules, isFunc, 0, 0);
            PlaceFinder(modules, isFunc, n - 7, 0);
            PlaceFinder(modules, isFunc, 0, n - 7);

            // Timing patterns
            for (int i = 8; i < n - 8; i++)
            {
                bool dark = (i % 2 == 0);
                modules[6, i] = dark; isFunc[6, i] = true;
                modules[i, 6] = dark; isFunc[i, 6] = true;
            }

            // Alignment patterns
            foreach (int cy in spec.Align)
            {
                foreach (int cx in spec.Align)
                {
                    if ((cx == 6 && cy == 6) || (cx == 6 && cy == n - 7) || (cx == n - 7 && cy == 6)) continue;
                    PlaceAlignment(modules, isFunc, cx, cy);
                }
            }

            // Reserve format info + dark module
            for (int i = 0; i <= 8; i++)
            {
                if (i != 6) { isFunc[8, i] = true; isFunc[i, 8] = true; }
            }
            for (int i = n - 8; i < n; i++) { isFunc[8, i] = true; isFunc[i, 8] = true; }
            modules[4 * spec.Ver + 9, 8] = true;
            isFunc[4 * spec.Ver + 9, 8] = true;

            // Place data bits (zig-zag upward/downward)
            int bitIdx = 0;
            bool up = true;
            for (int col = n - 1; col >= 1; col -= 2)
            {
                if (col == 6) col--;
                for (int r = 0; r < n; r++)
                {
                    int row = up ? (n - 1 - r) : r;
                    for (int dc = 0; dc < 2; dc++)
                    {
                        int c = col - dc;
                        if (isFunc[row, c]) continue;
                        bool bit = bitIdx < allBits.Count && allBits[bitIdx++] == 1;
                        // Mask 0: (row + c) % 2 == 0
                        if ((row + c) % 2 == 0) bit = !bit;
                        modules[row, c] = bit;
                    }
                }
                up = !up;
            }

            // Format bits for EC Level L (01) + Mask 0 (000) -> 0b01000 -> BCH+mask = 0x77C4 (111011111000100)
            // Per ISO/IEC 18004 Figure 25, bit 14 (MSB) sits at (row 8, col 0) and (row n-1, col 8),
            // descending to bit 0 (LSB) at (row 0, col 8) and (row 8, col n-1).
            const int formatBits = 0x77C4;
            for (int i = 0; i < 6; i++)
            {
                bool b = ((formatBits >> (14 - i)) & 1) == 1;
                modules[8, i] = b;
                modules[n - 1 - i, 8] = b;
            }
            modules[8, 7] = ((formatBits >> 8) & 1) == 1; modules[n - 7, 8] = modules[8, 7];
            modules[8, 8] = ((formatBits >> 7) & 1) == 1; modules[8, n - 8] = modules[8, 8];
            modules[7, 8] = ((formatBits >> 6) & 1) == 1; modules[8, n - 7] = modules[7, 8];
            for (int b = 0; b < 6; b++)
            {
                bool dark = ((formatBits >> b) & 1) == 1;
                modules[b, 8] = dark;
                modules[8, n - 1 - b] = dark;
            }

            // Render to crisp WriteableBitmap with ISO standard quiet zone = 4
            int qz = 4;
            int total = n + qz * 2;
            int scale = Math.Max(3, pixelSize / total);
            int imgSize = total * scale;

            var wb = new WriteableBitmap(imgSize, imgSize, 96, 96, PixelFormats.Bgra32, null);
            byte[] pixels = new byte[imgSize * imgSize * 4];
            for (int y = 0; y < imgSize; y++)
            {
                int my = (y / scale) - qz;
                for (int x = 0; x < imgSize; x++)
                {
                    int mx = (x / scale) - qz;
                    bool dark = mx >= 0 && mx < n && my >= 0 && my < n && modules[my, mx];
                    byte v = dark ? (byte)0 : (byte)255;
                    int idx = (y * imgSize + x) * 4;
                    pixels[idx] = v; pixels[idx + 1] = v; pixels[idx + 2] = v; pixels[idx + 3] = 255;
                }
            }
            wb.WritePixels(new Int32Rect(0, 0, imgSize, imgSize), pixels, imgSize * 4, 0);
            wb.Freeze();
            return wb;
        }

        private static byte[] TruncateUtf8Safely(string text, int maxBytes)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(text);
            if (utf8.Length <= maxBytes) return utf8;
            int len = maxBytes;
            // Walk back past UTF-8 continuation bytes (10xxxxxx) and any incomplete lead byte
            while (len > 0 && (utf8[len] & 0xC0) == 0x80) len--;
            return utf8[..len];
        }

        private static void AddBits(List<int> bits, int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
                bits.Add((value >> i) & 1);
        }

        private static void PlaceFinder(bool[,] m, bool[,] f, int r0, int c0)
        {
            int n = m.GetLength(0);
            for (int r = -1; r <= 7; r++)
            {
                for (int c = -1; c <= 7; c++)
                {
                    int rr = r0 + r, cc = c0 + c;
                    if (rr < 0 || rr >= n || cc < 0 || cc >= n) continue;
                    bool dark = r >= 0 && r <= 6 && c >= 0 && c <= 6 &&
                                (r == 0 || r == 6 || c == 0 || c == 6 || (r >= 2 && r <= 4 && c >= 2 && c <= 4));
                    m[rr, cc] = dark;
                    f[rr, cc] = true;
                }
            }
        }

        private static void PlaceAlignment(bool[,] m, bool[,] f, int cx, int cy)
        {
            for (int r = -2; r <= 2; r++)
            {
                for (int c = -2; c <= 2; c++)
                {
                    bool dark = Math.Max(Math.Abs(r), Math.Abs(c)) != 1;
                    m[cy + r, cx + c] = dark;
                    f[cy + r, cx + c] = true;
                }
            }
        }

        private static byte[] ComputeReedSolomon(byte[] data, int eccLen)
        {
            byte[] gen = BuildGenerator(eccLen);
            byte[] res = new byte[eccLen];
            foreach (byte b in data)
            {
                byte factor = (byte)(b ^ res[0]);
                Array.Copy(res, 1, res, 0, eccLen - 1);
                res[eccLen - 1] = 0;
                for (int i = 0; i < eccLen; i++)
                    res[i] ^= GfMul(gen[i], factor);
            }
            return res;
        }

        private static byte[] BuildGenerator(int degree)
        {
            byte[] gen = new byte[degree];
            gen[degree - 1] = 1;
            byte root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < degree; j++)
                {
                    gen[j] = GfMul(gen[j], root);
                    if (j + 1 < degree) gen[j] ^= gen[j + 1];
                }
                root = GfMul(root, 2);
            }
            return gen;
        }

        private static byte GfMul(byte x, byte y)
        {
            int r = 0;
            for (int i = 0; i < 8; i++)
            {
                if ((y & 1) != 0) r ^= x;
                bool hi = (x & 0x80) != 0;
                x <<= 1;
                if (hi) x ^= 0x1D;
                y >>= 1;
            }
            return (byte)r;
        }
    }
}
