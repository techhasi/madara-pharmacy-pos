using System;
using System.Data.SQLite;
using System.Data;
using Madara.Shared;
using BCrypt.Net;

namespace Madara.Service.Handlers
{
    public static class AuthHandler
    {
        // ── POST /api/v1/auth/login ──────────────────────────────────────────
        public static object Login(RequestContext rc)
        {
            var req = rc.Body<LoginRequest>();
            if (req == null || string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Pin))
                throw new HttpException(400, "username and pin required");
            if (string.IsNullOrWhiteSpace(req.Station))
                throw new HttpException(400, "station required");

            using (var conn = Db.Open())
            {
                // lockout check
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"SELECT id, username, display_name, role, active, pin_hash,
                                               failed_attempts, locked_until
                                        FROM users WHERE username=@u";
                    cmd.Parameters.Add(new SQLiteParameter("@u", req.Username));
                    using (var r = cmd.ExecuteReader())
                    {
                        if (!r.Read()) throw new HttpException(401, "bad credentials");

                        bool   active        = r.GetBoolean(4);
                        string pinHash       = r.IsDBNull(5) ? null : r.GetString(5);
                        int    failedAttempts = r.IsDBNull(6) ? 0 : r.GetInt32(6);
                        DateTime? lockedUntil = r.IsDBNull(7) ? (DateTime?)null
                                              : DateTime.Parse(r.GetString(7));

                        if (!active) throw new HttpException(403, "inactive user");

                        if (lockedUntil.HasValue && lockedUntil.Value > DateTime.UtcNow)
                            throw new HttpException(403, "account locked", "locked");

                        bool ok = pinHash != null && BCrypt.Net.BCrypt.Verify(req.Pin, pinHash);

                        int userId = r.GetInt32(0);

                        if (!ok)
                        {
                            int attempts = failedAttempts + 1;
                            string lockClause = attempts >= 5
                                ? ", locked_until=datetime('now','+15 minutes'), failed_attempts=0"
                                : "";
                            using (var upd = conn.CreateCommand())
                            {
                                upd.CommandText = $"UPDATE users SET failed_attempts=@a{lockClause} WHERE id=@id";
                                upd.Parameters.Add(new SQLiteParameter("@a", attempts));
                                upd.Parameters.Add(new SQLiteParameter("@id", userId));
                                upd.ExecuteNonQuery();
                            }
                            AuditLog(conn, userId, "auth_login_fail", null, null);
                            throw new HttpException(401, "bad credentials");
                        }

                        // reset failed attempts
                        using (var upd = conn.CreateCommand())
                        {
                            upd.CommandText = "UPDATE users SET failed_attempts=0, locked_until=NULL WHERE id=@id";
                            upd.Parameters.Add(new SQLiteParameter("@id", userId));
                            upd.ExecuteNonQuery();
                        }

                        string role        = r.GetString(3);
                        string displayName = r.GetString(2);
                        string username    = r.GetString(1);

                        // find open shift for this user
                        int? shiftId = null;
                        using (var sc = conn.CreateCommand())
                        {
                            sc.CommandText = "SELECT id FROM shifts WHERE opened_by=@u AND closed_at IS NULL LIMIT 1";
                            sc.Parameters.Add(new SQLiteParameter("@u", userId));
                            var sv = sc.ExecuteScalar();
                            if (sv != null && sv != DBNull.Value) shiftId = Convert.ToInt32(sv);
                        }

                        string token     = TokenStore.Issue(userId, username, displayName, role, req.Station, shiftId);
                        DateTime expires = DateTime.UtcNow.AddHours(12);

                        AuditLog(conn, userId, "auth_login", null, null);

                        return new LoginResponse
                        {
                            Token   = token,
                            User    = new UserDto { Id = userId, Username = username, DisplayName = displayName, Role = role },
                            ShiftId = shiftId,
                            ExpiresAt = expires.ToString("o")
                        };
                    }
                }
            }
        }

        // ── POST /api/v1/auth/logout ─────────────────────────────────────────
        public static object Logout(RequestContext rc)
        {
            string header = rc.Request.Headers["Authorization"] ?? "";
            if (header.StartsWith("Bearer "))
            {
                string token = header.Substring(7).Trim();
                TokenStore.Revoke(token);
            }
            rc.Response.StatusCode = 204;
            return null;
        }

        // ── GET /healthz ─────────────────────────────────────────────────────
        public static object Health(RequestContext rc)
        {
            return new { ok = true, ts = DateTime.UtcNow.ToString("o") };
        }

        internal static void AuditLog(SQLiteConnection conn, int userId, string action, string oldJson, string newJson)
        {
            // entity_type derived from action prefix (e.g. "bill_create" → "bill")
            string entityType = action.Contains("_") ? action.Substring(0, action.IndexOf("_", StringComparison.Ordinal)) : action;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"INSERT INTO audit_log(user_id,action,entity_type,old_json,new_json)
                                    VALUES(@u,@a,@et,@o,@n)";
                cmd.Parameters.Add(new SQLiteParameter("@u",  userId));
                cmd.Parameters.Add(new SQLiteParameter("@a",  action));
                cmd.Parameters.Add(new SQLiteParameter("@et", entityType));
                cmd.Parameters.Add(new SQLiteParameter("@o",  (object)oldJson ?? DBNull.Value));
                cmd.Parameters.Add(new SQLiteParameter("@n",  (object)newJson ?? DBNull.Value));
                cmd.ExecuteNonQuery();
            }
        }
    }
}
