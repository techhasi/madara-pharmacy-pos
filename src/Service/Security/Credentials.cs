using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;

namespace Madara.Service
{
    public class UserRecord
    {
        public int Id;
        public string Username, DisplayName, Role, PinHash;
        public bool Active;
        public List<string> Roles;
    }

    /// <summary>PIN rules and verification with lockout: 5 failures in 10 minutes lock for 15 minutes.</summary>
    public static class Credentials
    {
        public static bool IsValidPin(string pin) => pin != null && pin.Length >= 4 && pin.Length <= 6 && pin.All(c => c >= '0' && c <= '9');

        public static readonly string[] Roles = { "assistant", "preparer", "cashier", "pharmacist", "owner" };

        /// <summary>Every role the person holds, in the order of <see cref="Roles"/>.</summary>
        public static List<string> RolesOf(SQLiteConnection conn, int userId)
            => Ordered(conn.Rows("SELECT role FROM user_roles WHERE user_id=@id", r => r.Str(0), ("@id", userId)));

        public static List<string> Ordered(IEnumerable<string> roles) => Roles.Where(roles.Contains).ToList();

        public static string Hash(string pin) => BCrypt.Net.BCrypt.HashPassword(pin, workFactor: 12);

        /// <summary>Call outside any transaction so that a failed attempt is never rolled back.</summary>
        public static UserRecord Verify(SQLiteConnection conn, string username, string pin, string station)
        {
            var user = conn.Rows("SELECT id,username,display_name,role,pin_hash,active FROM users WHERE username=@u",
                r => new UserRecord { Id = r.Int(0), Username = r.Str(1), DisplayName = r.Str(2), Role = r.Str(3), PinHash = r.Str(4), Active = r.Int(5) == 1 },
                ("@u", username)).FirstOrDefault();

            if (user == null)
            {
                Audit.Write(conn, null, "auth_login_fail", "auth", station: station);
                throw new HttpException(401, "bad credentials");
            }
            // not auth_login_fail: those are counted towards the next lock
            void Refused() => Audit.Write(conn, user.Id, "auth_login_refused", "auth", user.Id, station: station);
            if (!user.Active)
            {
                Refused();
                throw new HttpException(403, "inactive user");
            }
            if (conn.Long("SELECT COUNT(*) FROM users WHERE id=@id AND locked_until > datetime('now')", ("@id", user.Id)) > 0)
            {
                Refused();
                throw new HttpException(403, "account locked", "locked");
            }

            if (!BCrypt.Net.BCrypt.Verify(pin ?? "", user.PinHash))
            {
                Audit.Write(conn, user.Id, "auth_login_fail", "auth", user.Id, station: station);
                long recent = conn.Long(@"SELECT COUNT(*) FROM audit_log
                    WHERE user_id=@id AND action='auth_login_fail'
                      AND logged_at >= strftime('%Y-%m-%dT%H:%M:%fZ','now','-10 minutes')
                      AND id > COALESCE((SELECT MAX(id) FROM audit_log WHERE user_id=@id AND action='auth_login'),0)", ("@id", user.Id));
                if (recent >= 5)
                    conn.Exec("UPDATE users SET locked_until=datetime('now','+15 minutes') WHERE id=@id", ("@id", user.Id));
                throw new HttpException(401, "bad credentials");
            }
            conn.Exec("UPDATE users SET locked_until=NULL WHERE id=@id", ("@id", user.Id));
            // the main role and the set come from one read, so a change made while the PIN was checked cannot split them
            var now = conn.Rows("SELECT role,(SELECT group_concat(role) FROM user_roles WHERE user_id=users.id) FROM users WHERE id=@id",
                r => new { Main = r.Str(0), All = r.Str(1) }, ("@id", user.Id)).First();
            user.Roles = Ordered((now.All ?? now.Main).Split(','));
            user.Role = user.Roles.Contains("owner") ? "owner" : user.Roles.Contains(now.Main) ? now.Main : user.Roles[0];
            return user;
        }
    }
}
