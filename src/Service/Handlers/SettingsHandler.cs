using System.Collections.Generic;
using System.Text.RegularExpressions;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class SettingsHandler
    {
        // value rules per key; keys not listed accept any text
        private static readonly Dictionary<string, string> Rules = new Dictionary<string, string>
        {
            { "slip_expiry_minutes", @"^([1-9]\d{0,3})$" },
            { "expiry_alert_days", @"^([1-9]\d{0,3})$" },
            { "max_discount_pct_bps", @"^(\d{1,4}|10000)$" },
            { "require_rx_for_schedule3", "^[01]$" },
            { "assistant_can_create_credit_notes", "^[01]$" },
            { "backup_rclone_remote", @"^$|^[A-Za-z0-9_][A-Za-z0-9_-]*:[A-Za-z0-9_./ -]*$" },
        };

        public static object GetAll(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open())
                return new
                {
                    settings = conn.Rows("SELECT key,value,updated_at,updated_by FROM settings ORDER BY key",
                        r => new SettingDto { Key = r.Str(0), Value = r.Str(1), UpdatedAt = r.Str(2), UpdatedBy = r.Int(3) })
                };
        }

        public static object Put(RequestContext rc)
        {
            var info = rc.Auth("owner");
            string key = rc.RouteParam("key");
            var req = rc.Required<UpdateSettingRequest>();
            if (req.Value == null) throw new HttpException(400, "value required");
            if (Rules.TryGetValue(key, out var rule) && !Regex.IsMatch(req.Value, rule))
                throw new HttpException(400, "invalid value for " + key);

            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    string before = conn.Text("SELECT value FROM settings WHERE key=@k", ("@k", key));
                    if (before == null) throw new HttpException(404, "setting not found");
                    conn.Exec("UPDATE settings SET value=@v, updated_at=datetime('now'), updated_by=@u WHERE key=@k",
                        ("@v", req.Value), ("@u", info.UserId), ("@k", key));
                    Audit.Write(conn, info.UserId, "settings_put", "settings",
                        before: new { key, value = before }, after: new { key, value = req.Value });
                });
                return new { key, value = req.Value };
            }
        }
    }
}
