using System;
using System.IO;
using System.Security.Cryptography;

namespace GrouvyaDesktop.Services
{
    public static class FileCryptoService
    {
        public static string EncryptFile(string inputPath, string password)
        {
            string outPath = inputPath + ".sde";
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            byte[] iv = RandomNumberGenerator.GetBytes(16);
            byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);

            try
            {
                using var aes = Aes.Create();
                aes.Key = key;
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;

                using var outFs = File.Create(outPath);
                outFs.Write(salt, 0, salt.Length);
                outFs.Write(iv, 0, iv.Length);
                using var cs = new CryptoStream(outFs, aes.CreateEncryptor(), CryptoStreamMode.Write);
                using var inFs = File.OpenRead(inputPath);
                inFs.CopyTo(cs);
                cs.FlushFinalBlock();
                return outPath;
            }
            catch
            {
                try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
                throw;
            }
        }

        public static string DecryptFile(string sdePath, string password)
        {
            string outPath = sdePath.EndsWith(".sde", StringComparison.OrdinalIgnoreCase)
                ? sdePath[..^4]
                : sdePath + ".decrypted";
            if (File.Exists(outPath))
                outPath = Path.Combine(Path.GetDirectoryName(outPath) ?? "", Path.GetFileNameWithoutExtension(outPath) + "_unlocked" + Path.GetExtension(outPath));

            try
            {
                using var inFs = File.OpenRead(sdePath);
                byte[] salt = new byte[16];
                byte[] iv = new byte[16];
                try
                {
                    inFs.ReadExactly(salt);
                    inFs.ReadExactly(iv);
                }
                catch (EndOfStreamException)
                {
                    throw new InvalidDataException("Invalid encrypted file.");
                }

                byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);
                using var aes = Aes.Create();
                aes.Key = key;
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;

                using var cs = new CryptoStream(inFs, aes.CreateDecryptor(), CryptoStreamMode.Read);
                using var outFs = File.Create(outPath);
                cs.CopyTo(outFs);
                return outPath;
            }
            catch (CryptographicException)
            {
                try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
                throw new CryptographicException("Incorrect password or corrupted encrypted file.");
            }
            catch
            {
                try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
                throw;
            }
        }
    }
}
