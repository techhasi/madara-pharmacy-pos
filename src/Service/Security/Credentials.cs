using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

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

        // checked against when there is no such user, so that the answer takes as long
        private static readonly string NoUser = Hash(Guid.NewGuid().ToString("N"));

        // a name always takes the same gate: PINs sent side by side would all pass the lock check before any was counted
        private static readonly object[] Gates = Enumerable.Range(0, 64).Select(_ => new object()).ToArray();

        // makes NoUser before the first sign-in is looked at, whoever it names
        static Credentials() { }

        /// <summary>Call outside any transaction so that a failed attempt is never rolled back.</summary>
        /// <param name="from">The sender's network address, which limits the audit rows of refused attempts.</param>
        public static UserRecord Verify(SQLiteConnection conn, string username, string pin, string station, string from)
        {
            username = username ?? "";
            lock (Gates[(username.GetHashCode() & int.MaxValue) % Gates.Length])
                return Check(conn, username, pin, station, from);
        }

        private static UserRecord Check(SQLiteConnection conn, string username, string pin, string station, string from)
        {
            var user = conn.Rows("SELECT id,username,display_name,role,pin_hash,active FROM users WHERE username=@u",
                r => new UserRecord { Id = r.Int(0), Username = r.Str(1), DisplayName = r.Str(2), Role = r.Str(3), PinHash = r.Str(4), Active = r.Int(5) == 1 },
                ("@u", username)).FirstOrDefault();
            string unknown = user == null ? UnknownNames.Key(conn, username) : null;

            // not auth_login_fail: those are counted towards the next lock
            void Refused() => Limited(conn, user?.Id, "auth_login_refused", station, from);
            RefusalLog.Flush(conn);
            bool locked = user == null ? UnknownNames.Locked(unknown)
                : conn.Long("SELECT COUNT(*) FROM users WHERE id=@id AND locked_until > datetime('now')", ("@id", user.Id)) > 0;
            if (locked)
            {
                Refused();
                throw new HttpException(403, "Sign-in is locked for 15 minutes after 5 wrong PINs.", "locked");
            }

            if (!BCrypt.Net.BCrypt.Verify(pin ?? "", user?.PinHash ?? NoUser) || user == null)
            {
                int failures;
                if (user == null)
                {
                    Limited(conn, null, "auth_login_fail", station, from);
                    failures = UnknownNames.Failed(unknown);
                }
                else
                {
                    // never limited: the lock is counted from these rows, and the lock itself keeps them few
                    Audit.Write(conn, user.Id, "auth_login_fail", "auth", user.Id, after: new { from }, station: station);
                    long recent = conn.Long(@"SELECT COUNT(*) FROM audit_log
                        WHERE user_id=@id AND action='auth_login_fail'
                          AND logged_at >= strftime('%Y-%m-%dT%H:%M:%fZ','now','-10 minutes')
                          AND id > COALESCE((SELECT MAX(id) FROM audit_log WHERE user_id=@id AND action IN ('auth_login','auth_unlock')),0)", ("@id", user.Id));
                    failures = (int)recent;
                    if (recent >= MaxFailures)
                        conn.Exec("UPDATE users SET locked_until=datetime('now','+15 minutes') WHERE id=@id", ("@id", user.Id));
                }
                throw WrongPin(failures);
            }
            // only said to someone who knows the PIN, so that it does not tell a stranger the name exists
            if (!user.Active)
            {
                Refused();
                throw new HttpException(403, "inactive user");
            }
            conn.Exec("UPDATE users SET locked_until=NULL WHERE id=@id", ("@id", user.Id));
            // the main role and the set come from one read, so a change made while the PIN was checked cannot split them
            var now = conn.Rows("SELECT role,(SELECT group_concat(role) FROM user_roles WHERE user_id=users.id) FROM users WHERE id=@id",
                r => new { Main = r.Str(0), All = r.Str(1) }, ("@id", user.Id)).First();
            user.Roles = Ordered((now.All ?? now.Main).Split(','));
            user.Role = user.Roles.Contains("owner") ? "owner" : user.Roles.Contains(now.Main) ? now.Main : user.Roles[0];
            return user;
        }

        private const int MaxFailures = 5;

        /// <summary>
        /// The answer to a wrong PIN, warning from the third that a lock is near (owner, OQ-324). It depends only on how
        /// many there have been, which is counted the same way for a name that does not exist.
        /// </summary>
        private static HttpException WrongPin(int failures)
        {
            int left = MaxFailures - failures;
            if (left > 2) return new HttpException(401, "bad credentials");
            if (left <= 0)
                return new HttpException(401, "Wrong username or PIN. Sign-in is locked for 15 minutes.", "locked");
            return new HttpException(401, $"Wrong username or PIN. {left} {(left == 1 ? "try" : "tries")} left before sign-in is locked for 15 minutes.",
                "bad_credentials");
        }

        private static void Limited(SQLiteConnection conn, int? userId, string action, string station, string from)
        {
            if (RefusalLog.Next(from))
                Audit.Write(conn, userId, action, "auth", userId, after: new { from }, station: station);
        }

        /// <summary>
        /// For whoever is at the main PC (MadaraService --unlock): ends a user's lock and starts the count of wrong PINs
        /// again. There is no request that does this. False when there is no such user.
        /// </summary>
        internal static bool Unlock(SQLiteConnection conn, string username)
        {
            var id = conn.Scalar("SELECT id FROM users WHERE username=@u", ("@u", username));
            if (id == null) return false;
            int userId = Convert.ToInt32(id);
            Db.WithImmediate(conn, () =>
            {
                conn.Exec("UPDATE users SET locked_until=NULL WHERE id=@id", ("@id", userId));
                Audit.Write(conn, userId, "auth_unlock", "user", userId,
                    after: new { by = "command on the main PC", windows_user = Environment.UserName }, station: Environment.MachineName);
            });
            return true;
        }

        /// <summary>A name nobody has locks as a real one does, or the difference would show which names exist.</summary>
        private static class UnknownNames
        {
            private sealed class Tries { public readonly List<DateTime> Failures = new List<DateTime>(); public DateTime LockedUntil, Last; }
            internal const int Most = 1000;
            private static readonly Dictionary<string, Tries> All = new Dictionary<string, Tries>();
            private static readonly TimeSpan Window = TimeSpan.FromMinutes(10), Lock = TimeSpan.FromMinutes(15);

            /// <summary>Per database, and of one size however long the name is.</summary>
            public static string Key(SQLiteConnection conn, string username)
            {
                using (var sha = SHA256.Create())
                    return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(conn.DataSource + "|" + conn.FileName + "|" + username)));
            }

            public static bool Locked(string key)
            {
                lock (All) return All.TryGetValue(key, out var t) && t.LockedUntil > DateTime.UtcNow;
            }

            /// <returns>The wrong PINs of the last 10 minutes, this one included.</returns>
            public static int Failed(string key)
            {
                var now = DateTime.UtcNow;
                lock (All)
                {
                    if (!All.TryGetValue(key, out var t))
                    {
                        // never more than so many, whatever names are sent: the one longest left alone makes room
                        if (All.Count >= Most) All.Remove(All.Aggregate((a, b) => b.Value.Last < a.Value.Last ? b : a).Key);
                        All[key] = t = new Tries();
                    }
                    t.Last = now;
                    t.Failures.RemoveAll(f => now - f > Window);
                    t.Failures.Add(now);
                    if (t.Failures.Count >= MaxFailures) t.LockedUntil = now + Lock;
                    return t.Failures.Count;
                }
            }
        }
    }
}
