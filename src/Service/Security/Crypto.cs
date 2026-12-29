using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Madara.Service
{
    /// <summary>
    /// AES-256-GCM encryption for patient data stored in _enc BLOB columns.
    /// Format: 12-byte nonce || ciphertext || 16-byte tag
    /// </summary>
    public static class Crypto
    {
        private static byte[] _key;

        public static void Init(string keyHex)
        {
            if (keyHex.Length != 64) throw new Exception("AES key must be 32 bytes (64 hex chars)");
            _key = HexToBytes(keyHex);
        }

        public static void InitOrGenerate(string keyFilePath)
        {
            if (File.Exists(keyFilePath))
            {
                string hex = File.ReadAllText(keyFilePath).Trim();
                Init(hex);
            }
            else
            {
                byte[] raw = new byte[32];
                using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(raw);
                string hex = BytesToHex(raw);
                Directory.CreateDirectory(Path.GetDirectoryName(keyFilePath));
                File.WriteAllText(keyFilePath, hex);
                File.SetAttributes(keyFilePath, FileAttributes.Hidden);
                Init(hex);
            }
        }

        // .NET 4.8 doesn't have AesGcm — use AesCryptoServiceProvider in CBC+HMAC-SHA256
        // as an authenticated encryption scheme (encrypt-then-MAC).
        // Format: 16-byte IV || ciphertext || 32-byte HMAC-SHA256
        public static byte[] Encrypt(string plaintext)
        {
            if (plaintext == null) return null;
            byte[] plain = Encoding.UTF8.GetBytes(plaintext);

            byte[] encKey = new byte[16];
            byte[] macKey = new byte[16];
            Buffer.BlockCopy(_key, 0,  encKey, 0, 16);
            Buffer.BlockCopy(_key, 16, macKey, 0, 16);

            byte[] iv = new byte[16];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(iv);

            byte[] ciphertext;
            using (var aes = new AesCryptoServiceProvider())
            {
                aes.Key  = encKey;
                aes.IV   = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using (var enc = aes.CreateEncryptor())
                    ciphertext = enc.TransformFinalBlock(plain, 0, plain.Length);
            }

            byte[] blob = new byte[16 + ciphertext.Length + 32];
            Buffer.BlockCopy(iv,         0,  blob, 0,                    16);
            Buffer.BlockCopy(ciphertext, 0,  blob, 16,                   ciphertext.Length);

            using (var mac = new HMACSHA256(macKey))
            {
                byte[] tag = mac.ComputeHash(blob, 0, 16 + ciphertext.Length);
                Buffer.BlockCopy(tag, 0, blob, 16 + ciphertext.Length, 32);
            }
            return blob;
        }

        public static string Decrypt(byte[] blob)
        {
            if (blob == null || blob.Length < 16 + 32) return null;

            byte[] encKey = new byte[16];
            byte[] macKey = new byte[16];
            Buffer.BlockCopy(_key, 0,  encKey, 0, 16);
            Buffer.BlockCopy(_key, 16, macKey, 0, 16);

            int cipherLen = blob.Length - 16 - 32;

            using (var mac = new HMACSHA256(macKey))
            {
                byte[] expected = mac.ComputeHash(blob, 0, 16 + cipherLen);
                for (int i = 0; i < 32; i++)
                    if (expected[i] != blob[16 + cipherLen + i])
                        throw new CryptographicException("HMAC verification failed");
            }

            byte[] iv         = new byte[16];
            byte[] ciphertext = new byte[cipherLen];
            Buffer.BlockCopy(blob, 0,  iv,         0, 16);
            Buffer.BlockCopy(blob, 16, ciphertext, 0, cipherLen);

            using (var aes = new AesCryptoServiceProvider())
            {
                aes.Key  = encKey;
                aes.IV   = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using (var dec = aes.CreateDecryptor())
                {
                    byte[] plain = dec.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
                    return Encoding.UTF8.GetString(plain);
                }
            }
        }

        private static string BytesToHex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (var x in b) sb.AppendFormat("{0:x2}", x);
            return sb.ToString();
        }

        private static byte[] HexToBytes(string hex)
        {
            byte[] b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++)
                b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }
    }
}
