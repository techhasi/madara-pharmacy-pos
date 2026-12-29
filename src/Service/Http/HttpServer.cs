using System;
using System.Net;
using System.Threading;
using Newtonsoft.Json;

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
            ThreadPool.QueueUserWorkItem(_ => Accept());
        }

        public void Stop() => _listener.Stop();

        private void Accept()
        {
            while (_listener.IsListening)
            {
                try
                {
                    var ctx = _listener.GetContext();
                    ThreadPool.QueueUserWorkItem(_ => Handle(ctx));
                }
                catch (HttpListenerException) { break; }
            }
        }

        private void Handle(HttpListenerContext ctx)
        {
            try
            {
                _router.Dispatch(ctx);
            }
            catch (HttpException ex)
            {
                WriteJson(ctx.Response, ex.StatusCode,
                    new Madara.Shared.ErrorResponse { Error = ex.Message, Code = ex.Code });
            }
            catch (Exception ex)
            {
                WriteJson(ctx.Response, 500,
                    new Madara.Shared.ErrorResponse { Error = "internal error", Code = "internal" });
                Logger.Error("unhandled: " + ex);
            }
        }

        public static void WriteJson(HttpListenerResponse resp, int status, object body)
        {
            resp.StatusCode  = status;
            resp.ContentType = "application/json; charset=utf-8";
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(
                body == null ? "{}" : JsonConvert.SerializeObject(body, Formatting.None,
                    new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
            resp.ContentLength64 = bytes.Length;
            resp.OutputStream.Write(bytes, 0, bytes.Length);
            resp.OutputStream.Close();
        }

        public static T ReadJson<T>(HttpListenerRequest req)
        {
            using (var reader = new System.IO.StreamReader(req.InputStream, req.ContentEncoding))
            {
                string body = reader.ReadToEnd();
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
        public static void Info(string msg)  => Console.WriteLine($"[INF {DateTime.Now:HH:mm:ss}] {msg}");
        public static void Error(string msg) => Console.Error.WriteLine($"[ERR {DateTime.Now:HH:mm:ss}] {msg}");
    }
}
