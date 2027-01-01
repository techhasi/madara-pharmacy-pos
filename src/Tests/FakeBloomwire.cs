using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Madara.Service.Messaging;
using Newtonsoft.Json.Linq;

namespace Madara.Tests
{
    /// <summary>
    /// A stand-in for the Bloomwire API on a free localhost port. While it exists the service calls it instead of the
    /// real one. It records every request and answers with <see cref="Status"/> and <see cref="Reply"/>.
    /// </summary>
    public sealed class FakeBloomwire : IDisposable
    {
        public sealed class Call
        {
            public string Method, Path, Authorization, ContentType, Body;
            public JObject Json => JObject.Parse(Body);
        }

        private readonly HttpListener _listener = new HttpListener();
        private readonly string _wasUrl = BloomwireSms.BaseUrl;
        private readonly TimeSpan _wasTimeout = BloomwireSms.Timeout;
        private readonly List<Call> _calls = new List<Call>();

        public int Status = 200;
        public string Reply = "{\"message_id\":\"msg-1\"}";
        public int DelayMs;

        public FakeBloomwire()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            string url = $"http://localhost:{port}/";
            _listener.Prefixes.Add(url);
            _listener.Start();
            BloomwireSms.BaseUrl = url;
            new Thread(Serve) { IsBackground = true }.Start();
        }

        public Call[] Calls { get { lock (_calls) return _calls.ToArray(); } }

        private void Serve()
        {
            while (true)
            {
                HttpListenerContext ctx;
                try { ctx = _listener.GetContext(); }
                catch (Exception ex) when (ex is HttpListenerException || ex is ObjectDisposedException || ex is InvalidOperationException) { return; }
                var call = new Call
                {
                    Method = ctx.Request.HttpMethod, Path = ctx.Request.Url.AbsolutePath,
                    Authorization = ctx.Request.Headers["Authorization"], ContentType = ctx.Request.ContentType,
                    Body = new StreamReader(ctx.Request.InputStream, Encoding.UTF8).ReadToEnd()
                };
                lock (_calls) _calls.Add(call);
                if (DelayMs > 0) Thread.Sleep(DelayMs);
                try
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(Reply);
                    ctx.Response.StatusCode = Status;
                    ctx.Response.ContentType = "application/json";
                    ctx.Response.ContentLength64 = bytes.Length;
                    ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
                    ctx.Response.Close();
                }
                catch (Exception ex) when (ex is HttpListenerException || ex is ObjectDisposedException || ex is InvalidOperationException) { }
            }
        }

        public void Dispose()
        {
            BloomwireSms.BaseUrl = _wasUrl;
            BloomwireSms.Timeout = _wasTimeout;
            _listener.Close();
        }
    }
}
