using System;
using System.IO;
using System.Threading;

namespace Madara.Service
{
    /// <summary>For small files that must never be left half written, such as the data key.</summary>
    internal static class AtomicFile
    {
        /// <summary>
        /// Writes beside the file, flushes to disk, then swaps. Retries while another program holds it; after that the
        /// error is thrown and the old content is still there.
        /// </summary>
        public static void Write(string path, byte[] bytes, bool hidden = false)
        {
            string temp = path + ".part";
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(temp)) { File.SetAttributes(temp, FileAttributes.Normal); File.Delete(temp); }
                    using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    {
                        f.Write(bytes, 0, bytes.Length);
                        f.Flush(true);
                    }
                    if (hidden) File.SetAttributes(temp, FileAttributes.Hidden);
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                    return;
                }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 5)
                {
                    Thread.Sleep(100);
                }
            }
        }
    }
}
