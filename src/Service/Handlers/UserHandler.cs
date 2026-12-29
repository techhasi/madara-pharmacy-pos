using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using Madara.Shared;
using BCrypt.Net;

namespace Madara.Service.Handlers
{
    public static class UserHandler
    {
        // ── GET /api/v1/users ────────────────────────────────────────────────
        public static object List(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open())
            {
                var users = new List<UserDto>();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT id,username,display_name,role,active,created_at FROM users ORDER BY id";
                    using (var r = cmd.ExecuteReader())
                        while (r.Read())
                            users.Add(new UserDto { Id=r.GetInt32(0), Username=r.GetString(1),
                                DisplayName=r.GetString(2), Role=r.GetString(3),
                                Active=r.GetBoolean(4), CreatedAt=r.IsDBNull(5)?null:r.GetString(5) });
                }
                return new { users };
            }
        }

        // ── POST /api/v1/users ───────────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("owner");
            var req  = rc.Body<UserDto>();
            if (req == null || string.IsNullOrWhiteSpace(req.Username)) throw new HttpException(400, "username required");
            if (string.IsNullOrWhiteSpace(req.Role)) throw new HttpException(400, "role required");

            // pin is passed in the Role field hack — we need a proper object; use dynamic body
            var body = Newtonsoft.Json.Linq.JObject.Parse(
                new System.IO.StreamReader(rc.Request.InputStream, rc.Request.ContentEncoding).ReadToEnd());
            string pin = body["pin"]?.ToString();
            if (string.IsNullOrWhiteSpace(pin)) throw new HttpException(400, "pin required");

            string hash = BCrypt.Net.BCrypt.HashPassword(pin, workFactor: 12);

            using (var conn = Db.Open())
            {
                bool conflict = false;
                long userId   = 0;
                Db.WithImmediate(conn, tx =>
                {
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT id FROM users WHERE username=@u";
                        cmd.Parameters.Add(new SQLiteParameter("@u", body["username"]?.ToString()));
                        if (cmd.ExecuteScalar() != null) { conflict = true; return; }
                    }
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = @"INSERT INTO users(username,display_name,pin_hash,role,active)
                                            VALUES(@u,@d,@p,@r,1); SELECT last_insert_rowid();";
                        cmd.Parameters.Add(new SQLiteParameter("@u", body["username"]?.ToString()));
                        cmd.Parameters.Add(new SQLiteParameter("@d", body["display_name"]?.ToString() ?? body["username"]?.ToString()));
                        cmd.Parameters.Add(new SQLiteParameter("@p", hash));
                        cmd.Parameters.Add(new SQLiteParameter("@r", body["role"]?.ToString()));
                        userId = (long)cmd.ExecuteScalar();
                    }
                    AuthHandler.AuditLog(conn, info.UserId, "user_create", null, $"{{\"user_id\":{userId}}}");
                });
                if (conflict) throw new HttpException(409, "username taken");
                return new UserDto { Id=(int)userId, Username=body["username"]?.ToString(),
                    DisplayName=body["display_name"]?.ToString() ?? body["username"]?.ToString(),
                    Role=body["role"]?.ToString(), Active=true };
            }
        }

        // ── PATCH /api/v1/users/{id} ─────────────────────────────────────────
        public static object Patch(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id   = rc.RouteId();

            var body = Newtonsoft.Json.Linq.JObject.Parse(
                new System.IO.StreamReader(rc.Request.InputStream, rc.Request.ContentEncoding).ReadToEnd());

            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, tx =>
                {
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT id FROM users WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        if (cmd.ExecuteScalar() == null) throw new HttpException(404, "user not found");
                    }

                    if (body["pin"] != null)
                    {
                        string hash = BCrypt.Net.BCrypt.HashPassword(body["pin"].ToString(), workFactor: 12);
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "UPDATE users SET pin_hash=@h WHERE id=@id";
                            cmd.Parameters.Add(new SQLiteParameter("@h",  hash));
                            cmd.Parameters.Add(new SQLiteParameter("@id", id));
                            cmd.ExecuteNonQuery();
                        }
                    }
                    if (body["display_name"] != null)
                    {
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "UPDATE users SET display_name=@d WHERE id=@id";
                            cmd.Parameters.Add(new SQLiteParameter("@d",  body["display_name"].ToString()));
                            cmd.Parameters.Add(new SQLiteParameter("@id", id));
                            cmd.ExecuteNonQuery();
                        }
                    }
                    if (body["role"] != null)
                    {
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "UPDATE users SET role=@r WHERE id=@id";
                            cmd.Parameters.Add(new SQLiteParameter("@r",  body["role"].ToString()));
                            cmd.Parameters.Add(new SQLiteParameter("@id", id));
                            cmd.ExecuteNonQuery();
                        }
                    }
                    if (body["active"] != null)
                    {
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "UPDATE users SET active=@a WHERE id=@id";
                            cmd.Parameters.Add(new SQLiteParameter("@a",  (bool)body["active"] ? 1 : 0));
                            cmd.Parameters.Add(new SQLiteParameter("@id", id));
                            cmd.ExecuteNonQuery();
                        }
                    }
                    AuthHandler.AuditLog(conn, info.UserId, "user_patch", null, $"{{\"user_id\":{id}}}");
                });

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT id,username,display_name,role,active,created_at FROM users WHERE id=@id";
                    cmd.Parameters.Add(new SQLiteParameter("@id", id));
                    using (var r = cmd.ExecuteReader())
                    {
                        if (!r.Read()) throw new HttpException(404, "user not found");
                        return new UserDto { Id=r.GetInt32(0), Username=r.GetString(1),
                            DisplayName=r.GetString(2), Role=r.GetString(3),
                            Active=r.GetBoolean(4), CreatedAt=r.IsDBNull(5)?null:r.GetString(5) };
                    }
                }
            }
        }
    }
}
