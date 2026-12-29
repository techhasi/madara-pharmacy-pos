using System;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;

namespace Madara.Service
{
    public class Router
    {
        private readonly List<Route> _routes = new List<Route>();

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

                var rc = new RequestContext(ctx, m);
                object result;
                try { result = route.Handler(rc); }
                catch (HttpException ex) when (ex.StatusCode == 401 || ex.StatusCode == 403)
                {
                    if (path != "/api/v1/auth/login") AuditDenied(rc, method, path, ex.StatusCode);
                    throw;
                }
                HttpServer.WriteJson(ctx.Response, route.SuccessStatus, result);
                return;
            }
            HttpServer.WriteJson(ctx.Response, 404,
                new Madara.Shared.ErrorResponse { Error = "not found", Code = "not_found" });
        }

        private static void AuditDenied(RequestContext rc, string method, string path, int status)
        {
            try
            {
                using (var conn = Db.Open())
                    Audit.Write(conn, rc.Token?.UserId, "auth_denied", "auth",
                        after: new { method, path, status },
                        station: rc.Station ?? rc.Request.RemoteEndPoint?.Address.ToString());
            }
            catch (Exception ex) { Logger.Error("audit: " + ex.Message); }
        }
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

        public RequestContext(HttpListenerContext http, Match match)
        {
            Http       = http;
            RouteMatch = match;
        }

        public HttpListenerRequest  Request  => Http.Request;
        public HttpListenerResponse Response => Http.Response;
        public string Station => Request.Headers["X-Station"];

        public string Q(string name) => Request.QueryString[name] ?? "";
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
            if (roles.Length > 0 && !Array.Exists(roles, r => r == info.Role))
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
