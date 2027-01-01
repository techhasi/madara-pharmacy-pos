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
            _key = (byte[])master.Clone();
            Split(master, out _encKey, out _macKey);
        }

        private static void Split(byte[] master, out byte[] enc, out byte[] mac)
        {
            using (var h = new HMACSHA256(master))
            {
                enc = h.ComputeHash(Encoding.ASCII.GetBytes("madara-enc"));
                mac = h.ComputeHash(Encoding.ASCII.GetBytes("madara-mac"));
            }
        }

        /// <summary>A blind index for exact phone lookup: HMAC-SHA256 under a key derived from the data key.</summary>
        public static string PhoneHash(string normalised)
        {
            using (var root = new HMACSHA256(_key))
            using (var h = new HMACSHA256(root.ComputeHash(Encoding.ASCII.GetBytes("madara-phone"))))
                return Convert.ToBase64String(h.ComputeHash(Encoding.ASCII.GetBytes(normalised)));
        }

        // ── the data key under an owner's PIN (OwnerKeys) ──
        /// <summary>Names the data key without revealing it, to tell which key a backup needs.</summary>
        public static string KeyId
        {
            get
            {
                using (var h = new HMACSHA256(_key))
                    return Convert.ToBase64String(h.ComputeHash(Encoding.ASCII.GetBytes("madara-id")), 0, 12);
            }
        }

        public static byte[] WrapKey(byte[] kek)
        {
            Split(kek, out var enc, out var mac);
            return Seal(_key, enc, mac);
        }

        public static byte[] UnwrapKey(byte[] wrapped, byte[] kek)
        {
            Split(kek, out var enc, out var mac);
            return Open(wrapped, enc, mac);
        }

        /// <summary>Takes a recovered key into use; SaveKey then writes it as this PC's key file.</summary>
        public static void Adopt(byte[] master) => Use(master);
        public static void SaveKey(string keyFilePath) => Save(keyFilePath);

        /// <summary>False if the file is missing or was protected by another PC. Never creates a key.</summary>
        public static bool TryLoad(string keyFilePath)
        {
            if (!File.Exists(keyFilePath)) return false;
            try { InitOrGenerate(keyFilePath); return true; }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException) { return false; }
        }

        private static void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string text = Dpapi + Convert.ToBase64String(ProtectedData.Protect(_key, Entropy, DataProtectionScope.LocalMachine));
            AtomicFile.Write(path, Encoding.ASCII.GetBytes(text), hidden: true);
        }

        public static byte[] Encrypt(string plaintext)
            => plaintext == null ? null : Seal(Encoding.UTF8.GetBytes(plaintext), _encKey, _macKey);

        public static string Decrypt(byte[] blob)
            => blob == null ? null : Encoding.UTF8.GetString(Open(blob, _encKey, _macKey));

        /// <summary>
        /// Many values of the _enc columns at once, for a search through names. Same checks as <see cref="Decrypt"/>;
        /// the HMAC and AES objects are made once, which is most of the cost for short values.
        /// </summary>
        public static string[] DecryptAll(System.Collections.Generic.IReadOnlyList<byte[]> blobs)
        {
            var result = new string[blobs.Count];
            using (var h = new HMACSHA256(_macKey))
            using (var aes = new AesManaged { Key = _encKey })
                for (int n = 0; n < blobs.Count; n++)
                {
                    var blob = blobs[n];
                    int len = Verify(blob, h);
                    var iv = new byte[16];
                    Buffer.BlockCopy(blob, 0, iv, 0, 16);
                    using (var t = aes.CreateDecryptor(_encKey, iv))
                        result[n] = Encoding.UTF8.GetString(t.TransformFinalBlock(blob, 16, len));
                }
            return result;
        }

        /// <summary>The length of the cipher text, once the tag has been checked.</summary>
        private static int Verify(byte[] blob, HMACSHA256 h)
        {
            if (blob.Length < 16 + 16 + 32) throw new CryptographicException("ciphertext too short");
            int len = blob.Length - 48;
            byte[] tag = h.ComputeHash(blob, 0, 16 + len);
            int diff = 0;
            for (int i = 0; i < 32; i++) diff |= tag[i] ^ blob[16 + len + i];   // constant time
            if (diff != 0) throw new CryptographicException("data was altered or the key is wrong");
            return len;
        }

        /// <summary>Same key and format as the _enc columns, for backup files.</summary>
        public static byte[] EncryptBytes(byte[] plain) => Seal(plain, _encKey, _macKey);
        public static byte[] DecryptBytes(byte[] blob) => Open(blob, _encKey, _macKey);

        // ── the same layout as EncryptBytes, for a file too big to hold in memory ──
        /// <summary>
        /// Writes IV || ciphertext || tag at the output's position, encrypting what <paramref name="write"/> sends.
        /// The output is read back for the tag, so it must be readable and seekable.
        /// </summary>
        public static void EncryptTo(Stream output, Action<Stream> write)
        {
            long start = output.Position;
            byte[] iv = Random(16);
            output.Write(iv, 0, iv.Length);
            using (var aes = new AesCryptoServiceProvider { Key = _encKey, IV = iv })
            using (var t = aes.CreateEncryptor())
            using (var cipher = new CryptoStream(output, t, CryptoStreamMode.Write, true))
            {
                write(cipher);
                cipher.FlushFinalBlock();
            }
            long end = output.Position;
            output.Position = start;
            byte[] tag = Tag(output, end - start, _macKey);
            output.Position = end;
            output.Write(tag, 0, tag.Length);
        }

        /// <summary>True if everything from <paramref name="start"/> to the end carries the right tag for this key.</summary>
        public static bool Authentic(Stream sealedData, long start)
        {
            long length = sealedData.Length - start;
            if (length < 16 + 16 + 32) return false;
            sealedData.Position = start;
            byte[] tag = Tag(sealedData, length - 32, _macKey), stored = new byte[32];
            Fill(sealedData, stored);
            int diff = 0;
            for (int i = 0; i < 32; i++) diff |= tag[i] ^ stored[i];   // constant time
            return diff == 0;
        }

        /// <summary>The plain bytes of what <see cref="Authentic"/> has accepted; check that first.</summary>
        public static Stream DecryptFrom(Stream sealedData, long start)
        {
            sealedData.Position = start;
            var iv = new byte[16];
            Fill(sealedData, iv);
            var body = new Part(sealedData, sealedData.Length - start - 16 - 32);
            using (var aes = new AesCryptoServiceProvider { Key = _encKey, IV = iv })
                return new CryptoStream(body, aes.CreateDecryptor(), CryptoStreamMode.Read);
        }

        private static byte[] Tag(Stream data, long length, byte[] macKey)
        {
            var buffer = new byte[81920];
            using (var h = new HMACSHA256(macKey))
            {
                while (length > 0)
                {
                    int n = data.Read(buffer, 0, (int)Math.Min(buffer.Length, length));
                    if (n == 0) throw new EndOfStreamException();
                    h.TransformBlock(buffer, 0, n, null, 0);
                    length -= n;
                }
                h.TransformFinalBlock(buffer, 0, 0);
                return h.Hash;
            }
        }

        private static void Fill(Stream data, byte[] into)
        {
            for (int done = 0, n; done < into.Length; done += n)
                if ((n = data.Read(into, done, into.Length - done)) == 0) throw new EndOfStreamException();
        }

        /// <summary>The next <c>length</c> bytes of a stream, so the decryptor stops before the tag.</summary>
        private sealed class Part : Stream
        {
            private readonly Stream _inner;
            private long _left;
            public Part(Stream inner, long length) { _inner = inner; _left = length; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = _inner.Read(buffer, offset, (int)Math.Min(count, _left));
                _left -= n;
                return n;
            }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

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
            int len;
            using (var h = new HMACSHA256(macKey)) len = Verify(blob, h);

            var iv = new byte[16];
            Buffer.BlockCopy(blob, 0, iv, 0, 16);
            using (var aes = new AesCryptoServiceProvider { Key = encKey, IV = iv })
            using (var t = aes.CreateDecryptor())
                return t.TransformFinalBlock(blob, 16, len);
        }

        internal static byte[] Random(int n)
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
