using System;
using System.Net;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace Madara.Service
{
    public class HttpServer
    {
        private readonly HttpListener _listener;
        private readonly Router       _router;

        public HttpServer(string prefix, Router router)
        {
            _router   = router;
            _listener = new HttpListener();
            _listener.Prefixes.Add(prefix);
        }

        public void Start()
        {
            _listener.Start();
            new Thread(Accept) { IsBackground = true, Name = "http-accept" }.Start();
        }

        public void Stop() => _listener.Close();

        private void Accept()
        {
            while (true)
            {
                try
                {
                    var ctx = _listener.GetContext();
                    ThreadPool.QueueUserWorkItem(_ => Handle(ctx));
                }
                catch (HttpListenerException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (InvalidOperationException) { break; }
            }
        }

        private void Handle(HttpListenerContext ctx)
        {
            try
            {
                if (ctx.Request.ContentLength64 > MaxBody) throw new HttpException(413, "request too large");
                _router.Dispatch(ctx);
            }
            catch (HttpException ex)
            {
                SafeWrite(ctx.Response, ex.StatusCode, new Madara.Shared.ErrorResponse { Error = ex.Message, Code = ex.Code });
            }
            catch (JsonException)
            {
                SafeWrite(ctx.Response, 400, new Madara.Shared.ErrorResponse { Error = "invalid JSON body", Code = "bad_json" });
            }
            catch (OverflowException)
            {
                SafeWrite(ctx.Response, 400, new Madara.Shared.ErrorResponse { Error = "number out of range", Code = "out_of_range" });
            }
            catch (Exception ex)
            {
                Logger.Error("unhandled: " + ex);
                SafeWrite(ctx.Response, 500, new Madara.Shared.ErrorResponse { Error = "internal error", Code = "internal" });
            }
        }

        private static void SafeWrite(HttpListenerResponse resp, int status, object body)
        {
            try { WriteJson(resp, status, body); }
            catch (Exception ex) { Logger.Error("response: " + ex.Message); }   // client went away
        }

        public static void WriteJson(HttpListenerResponse resp, int status, object body)
        {
            resp.StatusCode = status;
            if (status == 204) { resp.Close(); return; }
            resp.ContentType = "application/json; charset=utf-8";
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(
                body == null ? "{}" : JsonConvert.SerializeObject(body, Formatting.None,
                    new JsonSerializerSettings
                {
                    NullValueHandling = NullValueHandling.Ignore,
                    // docs/api-contract.md uses lower-case names; [JsonProperty] names are left as written
                    ContractResolver = new CamelCasePropertyNamesContractResolver { NamingStrategy = new CamelCaseNamingStrategy() }
                }));
            resp.ContentLength64 = bytes.Length;
            resp.OutputStream.Write(bytes, 0, bytes.Length);
            resp.OutputStream.Close();
        }

        /// <summary>A page, script or style sheet of the phone pages, with the headers that keep it to itself.</summary>
        public static void WriteRaw(HttpListenerResponse resp, int status, RawResponse raw)
        {
            resp.StatusCode = status;
            resp.ContentType = raw.ContentType;
            resp.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; " +
                                                      "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            resp.Headers["X-Content-Type-Options"] = "nosniff";
            resp.Headers["X-Frame-Options"] = "DENY";
            resp.Headers["Referrer-Policy"] = "no-referrer";
            resp.Headers["Cache-Control"] = "no-store";
            resp.ContentLength64 = raw.Body.Length;
            resp.OutputStream.Write(raw.Body, 0, raw.Body.Length);
            resp.OutputStream.Close();
        }

        private const int MaxBody = 1024 * 1024;

        public static T ReadJson<T>(HttpListenerRequest req)
        {
            using (var copy = new System.IO.MemoryStream())
            {
                // counted as it arrives: a chunked request states no length
                var buffer = new byte[8192];
                for (int n; (n = req.InputStream.Read(buffer, 0, buffer.Length)) > 0; copy.Write(buffer, 0, n))
                    if (copy.Length + n > MaxBody) throw new HttpException(413, "request too large");
                copy.Position = 0;
                string body = new System.IO.StreamReader(copy, System.Text.Encoding.UTF8).ReadToEnd();
                if (string.IsNullOrWhiteSpace(body)) return default;
                return JsonConvert.DeserializeObject<T>(body,
                    new JsonSerializerSettings { MissingMemberHandling = MissingMemberHandling.Ignore });
            }
        }
    }

    public class HttpException : Exception
    {
        public int    StatusCode { get; }
        public string Code       { get; }
        public HttpException(int status, string message, string code = null)
            : base(message) { StatusCode = status; Code = code ?? message.ToLowerInvariant().Replace(' ', '_'); }
    }

    public static class Logger
    {
        private static readonly object Gate = new object();
        private static string _file;

        /// <summary>A Windows service has no console, so also append to a log file.</summary>
        public static void ToFile(string path) => _file = path;

        public static void Info(string msg)  => Write("INF", msg, Console.Out);
        public static void Warn(string msg)  => Write("WRN", msg, Console.Error);
        public static void Error(string msg) => Write("ERR", msg, Console.Error);

        private static void Write(string level, string msg, System.IO.TextWriter console)
        {
            string line = $"[{level} {DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}";
            console.WriteLine(line);
            if (_file == null) return;
            lock (Gate)
            {
                try
                {
                    var f = new System.IO.FileInfo(_file);
                    if (f.Exists && f.Length > 5 * 1024 * 1024) { System.IO.File.Copy(_file, _file + ".1", true); f.Delete(); }
                    System.IO.File.AppendAllText(_file, line + Environment.NewLine);
                }
                catch (System.IO.IOException) { }
            }
        }
    }
}
