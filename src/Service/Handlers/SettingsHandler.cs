using System.Collections.Generic;
using System.Data.SQLite;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class SettingsHandler
    {
        public static object GetAll(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open())
            {
                var settings = new List<SettingDto>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT key,value,updated_at,updated_by FROM settings ORDER BY key";
                    using (var r = cmd.ExecuteReader())
                        while (r.Read())
                            settings.Add(new SettingDto { Key=r.GetString(0), Value=r.GetString(1),
                                UpdatedAt=r.IsDBNull(2)?null:r.GetString(2), UpdatedBy=r.IsDBNull(3)?0:r.GetInt32(3) });
                }
                return new { settings };
            }
        }

        public static object Put(RequestContext rc)
        {
            var info = rc.Auth("owner");
            string key = rc.RouteParam("key");
            var req    = rc.Body<UpdateSettingRequest>();
            if (req == null || req.Value == null) throw new HttpException(400, "value required");

            using (var conn = Db.Open())
            {
                string oldVal;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT value FROM settings WHERE key=@k";
                    cmd.Parameters.Add(new SQLiteParameter("@k", key));
                    var v = cmd.ExecuteScalar();
                    if (v == null) throw new HttpException(404, "setting not found");
                    oldVal = v.ToString();
                }

                Db.WithImmediate(conn, tx =>
                {
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE settings SET value=@v, updated_at=datetime('now'), updated_by=@u WHERE key=@k";
                        cmd.Parameters.Add(new SQLiteParameter("@v", req.Value));
                        cmd.Parameters.Add(new SQLiteParameter("@u", info.UserId));
                        cmd.Parameters.Add(new SQLiteParameter("@k", key));
                        cmd.ExecuteNonQuery();
                    }
                    AuthHandler.AuditLog(conn, info.UserId, "settings_put",
                        $"{{\"key\":\"{key}\",\"value\":\"{oldVal}\"}}",
                        $"{{\"key\":\"{key}\",\"value\":\"{req.Value}\"}}");
                });

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT key,value,updated_at FROM settings WHERE key=@k";
                    cmd.Parameters.Add(new SQLiteParameter("@k", key));
                    using (var r = cmd.ExecuteReader())
                    {
                        r.Read();
                        return new { key=r.GetString(0), value=r.GetString(1), updated_at=r.IsDBNull(2)?null:r.GetString(2) };
                    }
                }
            }
        }
    }
}
