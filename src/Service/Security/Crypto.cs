using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Madara.Service
{
    /// <summary>
    /// Encryption for patient data in the _enc columns. .NET 4.8 has no AES-GCM, so this is
    /// AES-256-CBC with HMAC-SHA256 (encrypt-then-MAC): 16-byte IV || ciphertext || 32-byte tag.
    /// The master key file is protected with Windows DPAPI (machine scope).
    /// </summary>
    public static class Crypto
    {
        private const string Dpapi = "dpapi:";
        private static readonly byte[] Entropy = Encoding.ASCII.GetBytes("MadaraPOS.data.key");
        private static byte[] _key, _encKey, _macKey;

        public static void InitOrGenerate(string keyFilePath)
        {
            if (File.Exists(keyFilePath))
            {
                string text = File.ReadAllText(keyFilePath).Trim();
                if (text.StartsWith(Dpapi))
                {
                    Use(ProtectedData.Unprotect(Convert.FromBase64String(text.Substring(Dpapi.Length)), Entropy, DataProtectionScope.LocalMachine));
                }
                else
                {
                    Use(HexToBytes(text));   // key written by an earlier build: protect it now
                    Save(keyFilePath);
                }
            }
            else
            {
                Use(Random(32));
                Save(keyFilePath);
            }
        }

        private static void Use(byte[] master)
        {
            if (master.Length != 32) throw new CryptographicException("data key must be 32 bytes");
            _key = master;
            using (var h = new HMACSHA256(master))
            {
                _encKey = h.ComputeHash(Encoding.ASCII.GetBytes("madara-enc"));
                _macKey = h.ComputeHash(Encoding.ASCII.GetBytes("madara-mac"));
            }
        }

        private static void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
            File.WriteAllText(path, Dpapi + Convert.ToBase64String(ProtectedData.Protect(_key, Entropy, DataProtectionScope.LocalMachine)));
            File.SetAttributes(path, FileAttributes.Hidden);
        }

        public static byte[] Encrypt(string plaintext)
            => plaintext == null ? null : Seal(Encoding.UTF8.GetBytes(plaintext), _encKey, _macKey);

        public static string Decrypt(byte[] blob)
            => blob == null ? null : Encoding.UTF8.GetString(Open(blob, _encKey, _macKey));

        /// <summary>Same key and format as the _enc columns, for backup files.</summary>
        public static byte[] EncryptBytes(byte[] plain) => Seal(plain, _encKey, _macKey);
        public static byte[] DecryptBytes(byte[] blob) => Open(blob, _encKey, _macKey);

        // ── key backup: the DPAPI file is useless on a reinstalled PC, so export under a passphrase ──
        public static void ExportKey(string file, string passphrase)
        {
            if (passphrase == null || passphrase.Length < 8) throw new ArgumentException("passphrase must be at least 8 characters");
            byte[] salt = Random(16);
            DeriveBackupKeys(passphrase, salt, out var enc, out var mac);
            File.WriteAllText(file, Convert.ToBase64String(salt) + "\n" + Convert.ToBase64String(Seal(_key, enc, mac)));
        }

        public static void ImportKey(string file, string passphrase, string keyFilePath)
        {
            var lines = File.ReadAllLines(file);
            DeriveBackupKeys(passphrase, Convert.FromBase64String(lines[0]), out var enc, out var mac);
            Use(Open(Convert.FromBase64String(lines[1]), enc, mac));
            Save(keyFilePath);
        }

        private static void DeriveBackupKeys(string passphrase, byte[] salt, out byte[] enc, out byte[] mac)
        {
            using (var kdf = new Rfc2898DeriveBytes(passphrase, salt, 200000, HashAlgorithmName.SHA256))
            {
                enc = kdf.GetBytes(32);
                mac = kdf.GetBytes(32);
            }
        }

        private static byte[] Seal(byte[] plain, byte[] encKey, byte[] macKey)
        {
            byte[] iv = Random(16), cipher;
            using (var aes = new AesCryptoServiceProvider { Key = encKey, IV = iv })
            using (var t = aes.CreateEncryptor())
                cipher = t.TransformFinalBlock(plain, 0, plain.Length);

            var blob = new byte[16 + cipher.Length + 32];
            Buffer.BlockCopy(iv, 0, blob, 0, 16);
            Buffer.BlockCopy(cipher, 0, blob, 16, cipher.Length);
            using (var h = new HMACSHA256(macKey))
                Buffer.BlockCopy(h.ComputeHash(blob, 0, 16 + cipher.Length), 0, blob, 16 + cipher.Length, 32);
            return blob;
        }

        private static byte[] Open(byte[] blob, byte[] encKey, byte[] macKey)
        {
            if (blob.Length < 16 + 16 + 32) throw new CryptographicException("ciphertext too short");
            int len = blob.Length - 48;
            byte[] tag;
            using (var h = new HMACSHA256(macKey)) tag = h.ComputeHash(blob, 0, 16 + len);
            int diff = 0;
            for (int i = 0; i < 32; i++) diff |= tag[i] ^ blob[16 + len + i];   // constant time
            if (diff != 0) throw new CryptographicException("data was altered or the key is wrong");

            var iv = new byte[16];
            Buffer.BlockCopy(blob, 0, iv, 0, 16);
            using (var aes = new AesCryptoServiceProvider { Key = encKey, IV = iv })
            using (var t = aes.CreateDecryptor())
                return t.TransformFinalBlock(blob, 16, len);
        }

        private static byte[] Random(int n)
        {
            var b = new byte[n];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(b);
            return b;
        }

        private static byte[] HexToBytes(string hex)
        {
            var b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }
    }
}
