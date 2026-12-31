using System;
using System.IO;
using System.Security.Cryptography;

namespace GrouvyaDesktop.Services
{
    public static class FileCryptoService
    {
        // Authenticated format v2: "SDE2" (4B) || Salt (16B) || IV (16B) || Ciphertext || HMAC-SHA256 (32B)
        private static readonly byte[] MagicV2 = { (byte)'S', (byte)'D', (byte)'E', (byte)'2' };
        private const int SaltLen = 16;
        private const int IvLen = 16;
        private const int MacLen = 32;
        private const int Pbkdf2Iterations = 100_000;

        public static string EncryptFile(string inputPath, string password)
        {
            string outPath = GetUniqueOutputPath(inputPath + ".sde");
            byte[] salt = RandomNumberGenerator.GetBytes(SaltLen);
            byte[] iv = RandomNumberGenerator.GetBytes(IvLen);
            byte[] keyMaterial = Rfc2898DeriveBytes.Pbkdf2(password, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 64);
            byte[] encKey = new byte[32];
            byte[] macKey = new byte[32];
            Buffer.BlockCopy(keyMaterial, 0, encKey, 0, 32);
            Buffer.BlockCopy(keyMaterial, 32, macKey, 0, 32);
            bool createdOutput = false;

            try
            {
                using var aes = Aes.Create();
                aes.Key = encKey;
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using var encryptor = aes.CreateEncryptor();
                using var hmac = new HMACSHA256(macKey);

                using (var outFs = new FileStream(outPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    createdOutput = true;
                    outFs.Write(MagicV2, 0, MagicV2.Length);
                    outFs.Write(salt, 0, salt.Length);
                    outFs.Write(iv, 0, iv.Length);

                    using (var cs = new CryptoStream(outFs, encryptor, CryptoStreamMode.Write, leaveOpen: true))
                    using (var inFs = File.OpenRead(inputPath))
                    {
                        inFs.CopyTo(cs);
                        cs.FlushFinalBlock();
                    }

                    // Compute Encrypt-then-MAC tag over magic || salt || iv || ciphertext
                    outFs.Flush();
                    outFs.Position = 0;
                    byte[] tag = hmac.ComputeHash(outFs);
                    outFs.Position = outFs.Length;
                    outFs.Write(tag, 0, tag.Length);
                }

                return outPath;
            }
            catch
            {
                try { if (createdOutput && File.Exists(outPath)) File.Delete(outPath); } catch { }
                throw;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(keyMaterial);
                CryptographicOperations.ZeroMemory(encKey);
                CryptographicOperations.ZeroMemory(macKey);
            }
        }

        public static string DecryptFile(string sdePath, string password)
        {
            string outPath = sdePath.EndsWith(".sde", StringComparison.OrdinalIgnoreCase)
                ? sdePath[..^4]
                : sdePath + ".decrypted";
            outPath = GetUniqueOutputPath(outPath);
            string tempOut = outPath + $".{Guid.NewGuid():N}.tmp";
            bool createdTemp = false;

            byte[]? keyMaterial = null;
            byte[]? encKey = null;
            byte[]? macKey = null;

            try
            {
                using var inFs = File.OpenRead(sdePath);
                if (inFs.Length < SaltLen + IvLen + 16)
                    throw new InvalidDataException("Invalid encrypted file.");

                byte[] head = new byte[4];
                inFs.ReadExactly(head);
                bool hasV2Magic = head.AsSpan().SequenceEqual(MagicV2);
                if (hasV2Magic && inFs.Length < MagicV2.Length + SaltLen + IvLen + 16 + MacLen)
                    throw new InvalidDataException("Invalid encrypted file.");
                bool isV2 = hasV2Magic;

                byte[] salt = new byte[SaltLen];
                byte[] iv = new byte[IvLen];

                if (isV2)
                {
                    inFs.ReadExactly(salt);
                    inFs.ReadExactly(iv);
                    long payloadEnd = inFs.Length - MacLen;

                    keyMaterial = Rfc2898DeriveBytes.Pbkdf2(password, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 64);
                    encKey = new byte[32];
                    macKey = new byte[32];
                    Buffer.BlockCopy(keyMaterial, 0, encKey, 0, 32);
                    Buffer.BlockCopy(keyMaterial, 32, macKey, 0, 32);

                    // Read expected HMAC tag and verify BEFORE decrypting or writing any output
                    inFs.Position = payloadEnd;
                    byte[] expectedTag = new byte[MacLen];
                    inFs.ReadExactly(expectedTag);

                    inFs.Position = 0;
                    byte[] actualTag;
                    using (var hmac = new HMACSHA256(macKey))
                    {
                        byte[] buf = new byte[65536];
                        long remaining = payloadEnd;
                        while (remaining > 0)
                        {
                            int n = inFs.Read(buf, 0, (int)Math.Min(buf.Length, remaining));
                            if (n <= 0) throw new InvalidDataException("Truncated encrypted file.");
                            hmac.TransformBlock(buf, 0, n, null, 0);
                            remaining -= n;
                        }
                        hmac.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                        actualTag = hmac.Hash!;
                    }

                    if (!CryptographicOperations.FixedTimeEquals(actualTag, expectedTag))
                        throw new CryptographicException("Incorrect password or corrupted encrypted file.");

                    // Tag verified — now decrypt ciphertext region [Magic+Salt+IV .. payloadEnd)
                    long cipherOffset = MagicV2.Length + SaltLen + IvLen;
                    long cipherLen = payloadEnd - cipherOffset;
                    inFs.Position = cipherOffset;

                    using var aes = Aes.Create();
                    aes.Key = encKey;
                    aes.IV = iv;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    using var decryptor = aes.CreateDecryptor();
                    using var limited = new BoundedReadStream(inFs, cipherLen);
                    using var cs = new CryptoStream(limited, decryptor, CryptoStreamMode.Read);
                    using (var outFs = new FileStream(tempOut, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        createdTemp = true;
                        cs.CopyTo(outFs);
                    }
                }
                else
                {
                    // Legacy v1 format fallback (Salt || IV || Ciphertext)
                    inFs.Position = 0;
                    inFs.ReadExactly(salt);
                    inFs.ReadExactly(iv);
                    encKey = Rfc2898DeriveBytes.Pbkdf2(password, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);

                    using var aes = Aes.Create();
                    aes.Key = encKey;
                    aes.IV = iv;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    using var decryptor = aes.CreateDecryptor();
                    using var cs = new CryptoStream(inFs, decryptor, CryptoStreamMode.Read);
                    using (var outFs = new FileStream(tempOut, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        createdTemp = true;
                        cs.CopyTo(outFs);
                    }
                }

                File.Move(tempOut, outPath, overwrite: false);
                createdTemp = false;
                return outPath;
            }
            catch (CryptographicException)
            {
                try { if (createdTemp && File.Exists(tempOut)) File.Delete(tempOut); } catch { }
                throw new CryptographicException("Incorrect password or corrupted encrypted file.");
            }
            catch
            {
                try { if (createdTemp && File.Exists(tempOut)) File.Delete(tempOut); } catch { }
                throw;
            }
            finally
            {
                if (keyMaterial != null) CryptographicOperations.ZeroMemory(keyMaterial);
                if (encKey != null) CryptographicOperations.ZeroMemory(encKey);
                if (macKey != null) CryptographicOperations.ZeroMemory(macKey);
            }
        }

        private sealed class BoundedReadStream : Stream
        {
            private readonly Stream _inner;
            private long _remaining;

            public BoundedReadStream(Stream inner, long length)
            {
                _inner = inner;
                _remaining = length;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _remaining;
            public override long Position { get => 0; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_remaining <= 0) return 0;
                int toRead = (int)Math.Min(count, _remaining);
                int read = _inner.Read(buffer, offset, toRead);
                _remaining -= read;
                return read;
            }
        }

        private static string GetUniqueOutputPath(string requestedPath)
        {
            if (!File.Exists(requestedPath) && !Directory.Exists(requestedPath)) return requestedPath;

            string directory = Path.GetDirectoryName(requestedPath) ?? "";
            string stem = Path.GetFileNameWithoutExtension(requestedPath);
            string extension = Path.GetExtension(requestedPath);
            for (int index = 1; ; index++)
            {
                string candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
        }
    }
}
