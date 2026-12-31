using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// The phone pages at /m/: three fixed files built into the service. No data is written into them; the script
    /// reads it through /api/v1 with the same sign-in and role checks as the counters. Off until the owner turns
    /// them on (OQ-119).
    /// </summary>
    public static class MobileHandler
    {
        private static readonly Dictionary<string, (string File, string Type)> Files = new Dictionary<string, (string, string)>
        {
            { "", ("index.html", "text/html; charset=utf-8") },
            { "index.html", ("index.html", "text/html; charset=utf-8") },
            { "app.js", ("app.js", "application/javascript; charset=utf-8") },
            { "app.css", ("app.css", "text/css; charset=utf-8") },
        };

        public static bool Enabled()
        {
            using (var conn = Db.Open()) return Db.GetSetting(conn, "phone_access_enabled") == "1";
        }

        /// <summary>A phone that signed in earlier loses access as soon as the owner turns the pages off.</summary>
        internal static void DemandPhoneAccess(string station, string path)
        {
            if (station != null && station.StartsWith("phone-", StringComparison.OrdinalIgnoreCase)
                && path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) && !Enabled())
                throw new HttpException(403, "phone access is turned off", "phone_off");
        }

        // ── GET /m/ and /m/{file} ────────────────────────────────────────────
        public static object Serve(RequestContext rc)
        {
            if (!Enabled() || !Files.TryGetValue(rc.RouteParam("file"), out var file))
                throw new HttpException(404, "not found", "not_found");
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("mobile." + file.File))
            using (var copy = new MemoryStream())
            {
                if (stream == null) throw new InvalidOperationException(file.File + " is not embedded in the service");
                stream.CopyTo(copy);
                return new RawResponse { ContentType = file.Type, Body = copy.ToArray() };
            }
        }
    }
}
