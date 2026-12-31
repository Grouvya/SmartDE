using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GrouvyaDesktop.Services
{
    internal static class QuickLookService
    {
        public const int MaxPreviewChars = 65536;

        /// <summary>Opens a file for reading even while another program is writing to it.</summary>
        public static FileStream OpenShared(string path) =>
            new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.SequentialScan);

        public static string ComputeSha256(string path)
        {
            using var fs = OpenShared(path);
            return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
        }

        /// <summary>Reads the start of a text file. Returns null when sniffing finds binary content.</summary>
        public static string? ReadTextPreview(string path, bool sniff, out bool truncated)
        {
            truncated = false;
            using var fs = OpenShared(path);
            Encoding encoding = Encoding.UTF8;
            if (sniff)
            {
                var head = new byte[4096];
                int n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
                if (LooksBinary(head.AsSpan(0, n))) return null;
                encoding = DetectTextEncoding(head.AsSpan(0, n));
                fs.Position = 0;
            }
            using var reader = new StreamReader(fs, encoding, detectEncodingFromByteOrderMarks: true);
            var buffer = new char[MaxPreviewChars];
            int read = reader.ReadBlock(buffer, 0, buffer.Length);
            truncated = read == buffer.Length && reader.Peek() >= 0;
            return new string(buffer, 0, read);
        }

        internal static bool LooksBinary(ReadOnlySpan<byte> data)
        {
            if (data.Length >= 2 && ((data[0] == 0xFF && data[1] == 0xFE) || (data[0] == 0xFE && data[1] == 0xFF))) return false;
            if (LooksLikeUtf16(data)) return false;
            int control = 0;
            foreach (byte b in data)
            {
                if (b == 0) return true;
                if (b < 32 && b is not (9 or 10 or 12 or 13 or 27)) control++;
            }
            return control > data.Length / 10;
        }

        internal static Encoding DetectTextEncoding(ReadOnlySpan<byte> data)
        {
            if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) return Encoding.Unicode;
            if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) return Encoding.BigEndianUnicode;
            if (LooksLikeUtf16Le(data)) return Encoding.Unicode;
            if (LooksLikeUtf16Be(data)) return Encoding.BigEndianUnicode;
            return Encoding.UTF8;
        }

        private static bool LooksLikeUtf16(ReadOnlySpan<byte> data) =>
            LooksLikeUtf16Le(data) || LooksLikeUtf16Be(data);

        private static bool LooksLikeUtf16Le(ReadOnlySpan<byte> data)
        {
            if (data.Length < 8) return false;
            int pairs = data.Length / 2, oddZero = 0, evenZero = 0;
            for (int i = 0; i < pairs; i++)
            {
                if (data[i * 2] == 0) evenZero++;
                if (data[i * 2 + 1] == 0) oddZero++;
            }
            return oddZero > pairs * 0.7 && evenZero < pairs * 0.2;
        }

        private static bool LooksLikeUtf16Be(ReadOnlySpan<byte> data)
        {
            if (data.Length < 8) return false;
            int pairs = data.Length / 2, oddZero = 0, evenZero = 0;
            for (int i = 0; i < pairs; i++)
            {
                if (data[i * 2] == 0) evenZero++;
                if (data[i * 2 + 1] == 0) oddZero++;
            }
            return evenZero > pairs * 0.7 && oddZero < pairs * 0.2;
        }

        public static int CountLines(string text)
        {
            if (text.Length == 0) return 0;
            int lines = text.AsSpan().Count('\n');
            return text[^1] == '\n' ? lines : lines + 1;
        }

        /// <summary>Decodes an image without keeping the file open, honoring EXIF rotation.</summary>
        public static BitmapSource LoadImage(string path)
        {
            using var fs = OpenShared(path);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            BitmapFrame frame = decoder.Frames.OrderByDescending(f => (long)f.PixelWidth * f.PixelHeight).First();
            int orientation = 1;
            try
            {
                if (frame.Metadata is BitmapMetadata meta && meta.GetQuery("System.Photo.Orientation") is ushort o) orientation = o;
            }
            catch { }
            BitmapSource result = frame;
            double angle = orientation switch { 3 or 4 => 180, 5 or 6 => 90, 7 or 8 => 270, _ => 0 };
            if (angle != 0 || orientation is 2 or 4 or 5 or 7)
            {
                var group = new TransformGroup();
                if (angle != 0) group.Children.Add(new RotateTransform(angle));
                if (orientation is 2 or 4 or 5 or 7) group.Children.Add(new ScaleTransform(-1, 1));
                result = new TransformedBitmap(frame, group);
            }
            result.Freeze();
            return result;
        }

        public static Uri ToFileUri(string path) => new(Path.GetFullPath(path), UriKind.Absolute);

        /// <summary>Prefers the adapter that has a default gateway over virtual adapters such as WSL or Hyper-V.</summary>
        public static IPAddress? FindLanAddress()
        {
            try
            {
                return NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                    .Select(n => (Nic: n, Props: n.GetIPProperties()))
                    .SelectMany(x => x.Props.UnicastAddresses
                        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork &&
                                    !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                        .Select(a => (a.Address, Score:
                            (x.Props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) ? 10 : 0) +
                            (x.Nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 ? 2 : 0) -
                            (x.Nic.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                             x.Nic.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ? 5 : 0))))
                    .OrderByDescending(x => x.Score)
                    .Select(x => x.Address)
                    .FirstOrDefault();
            }
            catch { return null; }
        }
    }

    /// <summary>Serves one file over HTTP on the local network until disposed.</summary>
    internal sealed class LocalFileShare : IDisposable
    {
        private readonly string _filePath;
        private readonly string _requestPath;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly SemaphoreSlim _slots = new(8);
        private readonly Task _acceptLoop;
        private int _disposed;

        public string Url { get; }

        public LocalFileShare(string filePath, IPAddress address)
        {
            _filePath = filePath;
            using (QuickLookService.OpenShared(filePath)) { } // fail now if the file can't be read
            _requestPath = $"/{Convert.ToHexString(RandomNumberGenerator.GetBytes(16))}/download";
            _listener = new TcpListener(address, 0);
            _listener.Start();
            Url = $"http://{address}:{((IPEndPoint)_listener.LocalEndpoint).Port}{_requestPath}";
            _acceptLoop = Task.Run(AcceptLoop);
        }

        internal static string BuildContentDisposition(string fileName)
        {
            string ascii = new string(fileName.Select(c => c is >= ' ' and < (char)127 && c is not ('"' or '\\' or '%') ? c : '_').ToArray());
            if (string.IsNullOrWhiteSpace(ascii)) ascii = "download.bin";
            return $"attachment; filename=\"{ascii}\"; filename*=UTF-8''{Uri.EscapeDataString(fileName)}";
        }

        private async Task AcceptLoop()
        {
            var token = _cts.Token;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await _slots.WaitAsync(token);
                    TcpClient client;
                    try { client = await _listener.AcceptTcpClientAsync(token); }
                    catch (Exception) when (token.IsCancellationRequested || _disposed != 0)
                    {
                        try { _slots.Release(); } catch { }
                        break;
                    }
                    catch (SocketException)
                    {
                        try { _slots.Release(); } catch { }
                        await Task.Delay(100, token);
                        continue;
                    }
                    _ = Task.Run(async () =>
                    {
                        try { using (client) await Serve(client, token); }
                        catch { }
                        finally { try { _slots.Release(); } catch { } }
                    });
                }
            }
            catch { }
            finally { try { _listener.Stop(); } catch { } }
        }

        private async Task Serve(TcpClient client, CancellationToken token)
        {
            using var stream = client.GetStream();
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            requestTimeout.CancelAfter(TimeSpan.FromSeconds(10));

            var buffer = new byte[8192];
            int total = 0;
            while (total < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(total), requestTimeout.Token);
                if (read == 0) break;
                total += read;
                if (buffer.AsSpan(0, total).IndexOf("\r\n\r\n"u8) >= 0) break;
            }
            if (total == 0) return;

            string[] parts = Encoding.ASCII.GetString(buffer, 0, total).Split('\r', '\n')[0].Split(' ');
            bool head = parts.Length >= 2 && parts[0] == "HEAD";
            if (parts.Length < 2 || (parts[0] != "GET" && !head) ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(parts[1]), Encoding.UTF8.GetBytes(_requestPath)))
            {
                await Write(stream, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", token);
                return;
            }

            FileStream file;
            try { file = QuickLookService.OpenShared(_filePath); }
            catch
            {
                await Write(stream, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", token);
                return;
            }
            using (file)
            {
                long remaining = file.Length;
                await Write(stream, "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nX-Content-Type-Options: nosniff\r\n" +
                    $"Cache-Control: no-store\r\nContent-Length: {remaining}\r\nContent-Disposition: {BuildContentDisposition(Path.GetFileName(_filePath))}\r\nConnection: close\r\n\r\n", token);
                if (head) return;
                var chunk = new byte[81920];
                while (remaining > 0)
                {
                    int n = await file.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, remaining)), token);
                    if (n == 0) break;
                    using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
                    stall.CancelAfter(TimeSpan.FromMinutes(2));
                    await stream.WriteAsync(chunk.AsMemory(0, n), stall.Token);
                    remaining -= n;
                }
            }
        }

        private static ValueTask Write(Stream stream, string text, CancellationToken token) =>
            stream.WriteAsync(Encoding.ASCII.GetBytes(text), token);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { _cts.Cancel(); } catch { }
            try { _listener.Stop(); } catch { }
            // Observe the accept loop without blocking the UI; in-flight serves still use the token.
            _ = _acceptLoop.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.ExecuteSynchronously);
        }
    }
}
