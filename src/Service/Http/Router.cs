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
            string method = ctx.Request.HttpMethod.ToUpper();
            string path   = ctx.Request.Url.AbsolutePath.TrimEnd('/');

            foreach (var route in _routes)
            {
                var m = route.Pattern.Match(path);
                if (route.Method == method && m.Success)
                {
                    var rc = new RequestContext(ctx, m);
                    var result = route.Handler(rc);
                    HttpServer.WriteJson(ctx.Response, route.SuccessStatus, result);
                    return;
                }
            }
            HttpServer.WriteJson(ctx.Response, 404,
                new Madara.Shared.ErrorResponse { Error = "not found", Code = "not_found" });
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

        /// <summary>Require the token and check roles. Returns token info.</summary>
        public TokenInfo Auth(params string[] roles)
        {
            string header = Request.Headers["Authorization"] ?? "";
            if (!header.StartsWith("Bearer ")) throw new HttpException(401, "missing token");
            string raw = header.Substring(7).Trim();
            var info = TokenStore.Validate(raw);
            if (info == null) throw new HttpException(401, "invalid or expired token");
            if (roles.Length > 0 && !Array.Exists(roles, r => r == info.Role))
                throw new HttpException(403, "forbidden");
            Token = info;
            return info;
        }

        /// <summary>Must be called from loopback; no bearer required.</summary>
        public void RequireLoopback()
        {
            var ep = Request.RemoteEndPoint?.Address;
            if (ep == null || (!ep.Equals(System.Net.IPAddress.Loopback) && !ep.Equals(System.Net.IPAddress.IPv6Loopback)))
                throw new HttpException(403, "loopback only");
        }
    }
}
