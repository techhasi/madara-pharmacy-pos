using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Text.RegularExpressions;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class SettingsHandler
    {
        // value rules per key; keys not listed accept any text
        private static readonly Dictionary<string, string> Rules = new Dictionary<string, string>
        {
            { "slip_expiry_minutes", @"^([1-9][0-9]{0,3})$" },
            { "quote_valid_days", @"^([1-9][0-9]{0,2})$" },
            { "expiry_alert_days", @"^([1-9][0-9]{0,3})$" },
            { "expiry_alert_bands", @"^[1-9][0-9]{0,3}(,[1-9][0-9]{0,3}){0,7}$" },
            { "max_discount_pct_bps", @"^([0-9]{1,4}|10000)$" },
            { "assistant_can_create_credit_notes", "^[01]$" },
            // letters only, so a card number can never be put in the list
            { "card_companies", @"^(?=[\s\S]*[A-Za-z])[A-Za-z .&'\-\r\n]{1,300}$" },
            { "backup_rclone_remote", @"^$|^[A-Za-z0-9_][A-Za-z0-9_-]*:[A-Za-z0-9_./ -]*$" },
            { "backup_drive_folder", @"^$|^([A-Za-z]:\\|\\\\)[^<>""|?*]*$" },
            { "backup_second_folder", @"^$|^([A-Za-z]:\\|\\\\)[^<>""|?*]*$" },
            { "backup_keep_days", @"^[1-9][0-9]{0,2}$" },
            // WP-E
            { "owner_phone", @"^$|^\+?[0-9][0-9 \-]{8,14}$" },
            { "non_moving_days", @"^[1-9][0-9]{0,3}$" },
            { "backup_hours", @"^([01][0-9]|2[0-3]):[0-5][0-9]-([01][0-9]|2[0-3]):[0-5][0-9]$" },
            // WP-B
            { "reorder_sales_days", @"^[1-9][0-9]{0,2}$" },
            { "reorder_cover_days", @"^[1-9][0-9]{0,2}$" },
            // WP-D
            { "phone_access_enabled", "^[01]$" },
            // WP-A
            { "loyalty_cents_per_point", @"^[0-9]{1,9}$" },
            { "loyalty_point_value_cents", @"^[0-9]{1,7}$" },
            { "receipt_show_customer", "^[01]$" },
        };

        // ── GET /api/v1/shop ─────────────────────────────────────────────────
        /// <summary>What is printed about the shop. Any signed-in user, as cashiers cannot read settings.</summary>
        public static object Shop(RequestContext rc)
        {
            rc.Auth();
            using (var conn = Db.Open()) return ShopDetails(conn);
        }

        internal static ShopDto ShopDetails(SQLiteConnection conn) => new ShopDto
        {
            Name = Db.GetSetting(conn, "shop_name"), Address = Db.GetSetting(conn, "shop_address"),
            Phone = Db.GetSetting(conn, "shop_phone"), Email = Db.GetSetting(conn, "shop_email"),
            ExpiryBands = Db.GetSetting(conn, "expiry_alert_bands")
        };

        // ── GET /api/v1/card-companies ───────────────────────────────────────
        public static object CardCompanies(RequestContext rc)
        {
            rc.Auth("cashier", "owner");
            using (var conn = Db.Open()) return new CardCompanyList { Companies = Companies(conn) };
        }

        internal static List<string> Companies(SQLiteConnection conn)
            => Db.GetSetting(conn, "card_companies").Split('\n').Select(c => c.Trim()).Where(c => c != "")
                 .Distinct(System.StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>Only the label phrase lists, for everyone who prints labels.</summary>
        public static object Labels(RequestContext rc)
        {
            rc.Auth("assistant", "preparer", "pharmacist", "owner");
            using (var conn = Db.Open())
                return new
                {
                    settings = conn.Rows(@"SELECT key,value FROM settings WHERE key LIKE 'label!_%' ESCAPE '!'",
                        r => new { Key = r.Str(0), Value = r.Str(1) }).ToDictionary(s => s.Key, s => s.Value)
                };
        }

        public static object GetAll(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open())
                return new
                {
                    settings = conn.Rows(// the SMS settings hold a secret and have their own endpoints (SmsHandler)
                        "SELECT key,value,updated_at,updated_by FROM settings WHERE key NOT LIKE 'sms!_%' ESCAPE '!' ORDER BY key",
                        r => new SettingDto { Key = r.Str(0), Value = r.Str(1), UpdatedAt = r.Str(2), UpdatedBy = r.Int(3) })
                };
        }

        public static object Put(RequestContext rc)
        {
            var info = rc.Auth("owner");
            string key = rc.RouteParam("key");
            var req = rc.Required<UpdateSettingRequest>();
            if (req.Value == null) throw new HttpException(400, "value required");
            if (key.StartsWith(SmsHandler.KeyPrefix)) throw new HttpException(404, "setting not found");
            // the whole value: "$" alone lets a final line break through, and "1\n" is not "1" to whoever reads it
            if (Rules.TryGetValue(key, out var rule) && Regex.Match(req.Value, rule) is var m && (!m.Success || m.Length != req.Value.Length))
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
