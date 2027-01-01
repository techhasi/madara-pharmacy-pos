using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using Madara.Service.Handlers;

namespace Madara.Service
{
    public class Router
    {
        private readonly List<Route> _routes = new List<Route>();

        private readonly LoginLimiter _logins = new LoginLimiter();

        public void Add(string method, string pattern, Func<RequestContext, object> handler, int successStatus = 200)
        {
            _routes.Add(new Route(method, pattern, handler, successStatus));
        }

        public void Dispatch(HttpListenerContext ctx)
        {
            string method = ctx.Request.HttpMethod.ToUpperInvariant();
            string path   = ctx.Request.Url.AbsolutePath.TrimEnd('/');

            foreach (var route in _routes)
            {
                var m = route.Pattern.Match(path);
                if (route.Method != method || !m.Success) continue;

                var rc = new RequestContext(ctx, m) { Logins = _logins };
                MobileHandler.DemandPhoneAccess(rc.Station, path);
                bool login = path == "/api/v1/auth/login";
                var from = ctx.Request.RemoteEndPoint?.Address.ToString() ?? "";
                var attempt = login ? _logins.Begin(from) : default;
                bool refused = false;
                object result;
                try { result = route.Handler(rc); }
                catch (HttpException ex) when (ex.StatusCode == 401 || ex.StatusCode == 403)
                {
                    refused = true;
                    if (!login) AuditDenied(rc, method, path, ex.StatusCode);
                    throw;
                }
                finally
                {
                    if (login && !refused) _logins.Forget(from, attempt);      // only refused sign-ins count
                }
                if (result is RawResponse raw) HttpServer.WriteRaw(ctx.Response, route.SuccessStatus, raw);
                else HttpServer.WriteJson(ctx.Response, route.SuccessStatus, result);
                return;
            }
            HttpServer.WriteJson(ctx.Response, 404,
                new Madara.Shared.ErrorResponse { Error = "not found", Code = "not_found" });
        }

        private static void AuditDenied(RequestContext rc, string method, string path, int status)
        {
            try
            {
                // anyone can send these, so only so many get a row; what a signed-in user was refused is always written
                bool write = (status == 403 && rc.Token != null) || RefusalLog.Next(rc.From);
                if (path.Length > 200) path = path.Substring(0, 200);
                using (var conn = Db.Open())
                {
                    RefusalLog.Flush(conn);
                    // the station is what the sender says it is; the address is where the request came from
                    if (write)
                        Audit.Write(conn, rc.Token?.UserId, "auth_denied", "auth",
                            after: new { method, path, status, from = rc.From }, station: rc.Station ?? rc.From);
                }
            }
            catch (Exception ex) { Logger.Error("audit: " + ex.Message); }
        }
    }

    /// <summary>
    /// Refused sign-ins from one address, whoever they name: after 20 in 10 minutes that address must wait. The
    /// per-user lock in Credentials still applies; this stops one device trying a few PINs on every name (OQ-163).
    /// </summary>
    internal sealed class LoginLimiter
    {
        internal const int Limit = 20;
        private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
        private readonly Dictionary<string, List<DateTime>> _tries = new Dictionary<string, List<DateTime>>();

        /// <summary>Counted before the PIN is checked, so requests sent side by side cannot get past the limit.</summary>
        public DateTime Begin(string from)
        {
            var now = DateTime.UtcNow;
            lock (_tries)
            {
                if (!_tries.TryGetValue(from, out var list)) _tries[from] = list = new List<DateTime>();
                list.RemoveAll(t => now - t > Window);
                if (list.Count >= Limit)
                    throw new HttpException(429, "too many wrong sign-ins from this device; wait 10 minutes", "too_many_attempts");
                list.Add(now);
            }
            return now;
        }

        public void Forget(string from, DateTime attempt)
        {
            lock (_tries)
                if (_tries.TryGetValue(from, out var list)) list.Remove(attempt);
        }
    }

    /// <summary>A handler's answer that is not JSON: the phone pages.</summary>
    public sealed class RawResponse
    {
        public string ContentType;
        public byte[] Body;
    }

    public class Route
    {
        public string Method;
        public Regex  Pattern;
        public Func<RequestContext, object> Handler;
        public int    SuccessStatus;

        public Route(string method, string pattern, Func<RequestContext, object> handler, int successStatus)
        {
            Method        = method;
            Pattern       = new Regex("^" + pattern + "$", RegexOptions.Compiled);
            Handler       = handler;
            SuccessStatus = successStatus;
        }
    }

    public class RequestContext
    {
        public HttpListenerContext Http;
        public Match               RouteMatch;
        public TokenInfo           Token;    // set after auth check
        internal LoginLimiter      Logins;   // a PIN given to approve something counts as a sign-in does

        public RequestContext(HttpListenerContext http, Match match)
        {
            Http       = http;
            RouteMatch = match;
        }

        public HttpListenerRequest  Request  => Http.Request;
        public HttpListenerResponse Response => Http.Response;
        public string Station => Request.Headers["X-Station"];
        /// <summary>The sender's network address.</summary>
        public string From => Request.RemoteEndPoint?.Address.ToString() ?? "";

        /// <summary>
        /// Read from the raw address as UTF-8. Request.QueryString decodes a GET with the PC's ANSI code page,
        /// which garbles Sinhala.
        /// </summary>
        public string Q(string name)
        {
            string url = Request.RawUrl;
            int start = url.IndexOf('?');
            if (start < 0) return "";
            return string.Join(",", url.Substring(start + 1).Split('&').Select(pair => pair.Split(new[] { '=' }, 2))
                .Where(p => p.Length == 2 && string.Equals(Decode(p[0]), name, StringComparison.OrdinalIgnoreCase))
                .Select(p => Decode(p[1])));
        }

        private static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));

        public int    QInt(string name, int def = 0) => int.TryParse(Q(name), out var v) ? v : def;
        public bool   QBool(string name, bool def = false) => Q(name) == "true" ? true : Q(name) == "false" ? false : def;

        public string RouteParam(string name) => RouteMatch.Groups[name].Value;
        public int    RouteId(string name = "id")
        {
            if (!int.TryParse(RouteParam(name), out var id))
                throw new HttpException(400, "invalid id");
            return id;
        }

        public T Body<T>() => HttpServer.ReadJson<T>(Request);
        public T Required<T>() where T : class => Body<T>() ?? throw new HttpException(400, "body required");

        /// <summary>Require a token issued to this station and, if given, one of the roles.</summary>
        public TokenInfo Auth(params string[] roles)
        {
            string header = Request.Headers["Authorization"] ?? "";
            if (!header.StartsWith("Bearer ")) throw new HttpException(401, "missing token");
            var info = TokenStore.Validate(header.Substring(7).Trim());
            if (info == null) throw new HttpException(401, "invalid or expired token");
            if (!string.Equals(info.Station, Station, StringComparison.Ordinal))
                throw new HttpException(401, "token was issued to another station");
            Token = info;
            if (info.Stale) Response.AddHeader("X-Permissions-Changed", "1");
            if (roles.Length > 0 && !info.HasRole(roles))
                throw new HttpException(403, "forbidden");
            return info;
        }

        /// <summary>Must be called from the main PC itself; no token required.</summary>
        public void RequireLoopback()
        {
            var ep = Request.RemoteEndPoint?.Address;
            if (ep == null || !IPAddress.IsLoopback(ep))
                throw new HttpException(403, "loopback only");
        }
    }
}
