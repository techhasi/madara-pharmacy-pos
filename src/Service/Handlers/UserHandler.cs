using System.Collections.Generic;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class UserHandler
    {
        private const string Select = "SELECT id,username,display_name,role,active,created_at,can_manage_stock,(SELECT group_concat(role) FROM user_roles WHERE user_id=users.id) FROM users";

        private static UserDto Map(System.Data.IDataRecord r) => new UserDto
        {
            Id = r.Int(0), Username = r.Str(1), DisplayName = r.Str(2), Role = r.Str(3), Active = r.Int(4) == 1, CreatedAt = r.Str(5), CanManageStock = r.Int(6) == 1,
            Roles = Credentials.Ordered((r.Str(7) ?? r.Str(3)).Split(','))
        };

        /// <summary>The roles asked for, or null when the request does not change them. "role" alone means just that one.</summary>
        private static List<string> Wanted(UserRequest req)
        {
            var asked = req.Roles ?? (req.Role == null ? null : new List<string> { req.Role });
            if (asked == null) return null;
            if (asked.Count == 0) throw new HttpException(400, "choose at least one role");
            if (asked.Exists(r => System.Array.IndexOf(Credentials.Roles, r) < 0)) throw new HttpException(400, "unknown role");
            return Credentials.Ordered(asked);
        }

        /// <summary>users.role: owner whenever held (owner checks and backup keys read it), else the old one if kept.</summary>
        private static string MainRole(List<string> roles, string current = null)
            => roles.Contains("owner") ? "owner" : roles.Contains(current) ? current : roles[0];

        private static void SaveRoles(System.Data.SQLite.SQLiteConnection conn, long userId, List<string> roles)
        {
            conn.Exec("DELETE FROM user_roles WHERE user_id=@id", ("@id", userId));
            foreach (var role in roles)
                conn.Exec("INSERT INTO user_roles(user_id,role) VALUES(@id,@r)", ("@id", userId), ("@r", role));
        }

        public static object List(RequestContext rc)
        {
            rc.Auth("owner");
            using (var conn = Db.Open()) return new { users = conn.Rows(Select + " ORDER BY id", Map) };
        }

        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("owner");
            var req = rc.Required<UserRequest>();
            string username = req.Username?.Trim();
            if (string.IsNullOrEmpty(username)) throw new HttpException(400, "username required");
            var roles = Wanted(req) ?? throw new HttpException(400, "choose at least one role");
            string main = MainRole(roles);
            if (!Credentials.IsValidPin(req.Pin)) throw new HttpException(400, "pin must be 4-6 digits");
            string hash = Credentials.Hash(req.Pin);
            string display = string.IsNullOrWhiteSpace(req.DisplayName) ? username : req.DisplayName.Trim();

            using (var conn = Db.Open())
            {
                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    // names that differ only in capitals would be two people who look the same on every screen
                    var same = conn.Rows(Select + " WHERE username=@u COLLATE NOCASE", Map, ("@u", username));
                    // the same person added again comes back, with the new PIN and roles; old bills stay theirs
                    bool back = same.Count == 1 && !same[0].Active && string.Equals(same[0].DisplayName, display, System.StringComparison.OrdinalIgnoreCase);
                    if (same.Count > 0 && !back)
                        throw new HttpException(409, same[0].Active ? "username taken"
                            : $"this username belongs to the removed user {same[0].DisplayName}; enter that full name to bring them back");
                    if (back)
                    {
                        id = same[0].Id;
                        username = same[0].Username;
                        conn.Exec("UPDATE users SET active=1, pin_hash=@p, role=@r, can_manage_stock=@m, locked_until=NULL WHERE id=@id",
                            ("@p", hash), ("@r", main), ("@m", req.CanManageStock == true ? 1 : 0), ("@id", id));
                    }
                    else
                        id = conn.Insert("INSERT INTO users(username,display_name,pin_hash,role,active,can_manage_stock) VALUES(@u,@d,@p,@r,1,@m)",
                            ("@u", username), ("@d", display), ("@p", hash), ("@r", main), ("@m", req.CanManageStock == true ? 1 : 0));
                    SaveRoles(conn, id, roles);
                    Audit.Write(conn, info.UserId, back ? "user_restore" : "user_create", "user", id,
                        after: new { username, roles, can_manage_stock = req.CanManageStock == true });
                });
                if (main == "owner") OwnerKeys.Current.Refresh(conn, (int)id, req.Pin, hash);
                return new UserDto { Id = (int)id, Username = username, DisplayName = display, Role = main, Roles = roles, Active = true, CanManageStock = req.CanManageStock == true };
            }
        }

        public static object Patch(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            var req = rc.Required<UserRequest>();
            var roles = Wanted(req);
            if (req.Pin != null && !Credentials.IsValidPin(req.Pin)) throw new HttpException(400, "pin must be 4-6 digits");
            string hash = req.Pin == null ? null : Credentials.Hash(req.Pin);
            string display = req.DisplayName?.Trim();
            if (display == "") throw new HttpException(400, "display name required");

            using (var conn = Db.Open())
            {
                UserDto after = null;
                List<string> changed = null;
                bool stockChanged = false;
                Db.WithImmediate(conn, () =>
                {
                    var found = conn.Rows(Select + " WHERE id=@id", Map, ("@id", id));
                    if (found.Count == 0) throw new HttpException(404, "user not found");
                    var before = found[0];
                    // an old counter sends the one role it knows with every edit: unchanged, it keeps the others
                    changed = req.Roles == null && req.Role == before.Role ? null : roles;
                    // the edit form sends the ticked roles every time: the same ones are no change and sign nobody out
                    if (changed != null && System.Linq.Enumerable.SequenceEqual(changed, before.Roles)) changed = null;
                    conn.Exec(@"UPDATE users SET display_name=COALESCE(@d,display_name), role=COALESCE(@r,role),
                                  active=COALESCE(@a,active), can_manage_stock=COALESCE(@m,can_manage_stock), pin_hash=COALESCE(@h,pin_hash),
                                  locked_until=CASE WHEN @h IS NULL THEN locked_until ELSE NULL END
                                WHERE id=@id",
                        ("@d", display), ("@r", changed == null ? null : MainRole(changed, before.Role)),
                        ("@a", req.Active.HasValue ? (object)(req.Active.Value ? 1 : 0) : null), ("@h", hash), ("@id", id),
                        ("@m", req.CanManageStock.HasValue ? (object)(req.CanManageStock.Value ? 1 : 0) : null));
                    if (changed != null) SaveRoles(conn, id, changed);
                    if (conn.Long("SELECT COUNT(*) FROM users WHERE role='owner' AND active=1") == 0)
                        throw new HttpException(422, "there must be at least one active owner", "last_owner");
                    after = conn.Rows(Select + " WHERE id=@id", Map, ("@id", id))[0];
                    stockChanged = after.CanManageStock != before.CanManageStock;
                    Audit.Write(conn, info.UserId, "user_patch", "user", id,
                        new { before.DisplayName, before.Roles, before.Active, before.CanManageStock },
                        new { after.DisplayName, after.Roles, after.Active, after.CanManageStock, pin_changed = hash != null });
                });
                // chosen staff changes the menu and the cost columns, which the counter only reads at sign-in: it is told
                if (req.Pin != null || changed != null || req.Active == false) TokenStore.RevokeUser(id);
                else if (stockChanged) TokenStore.MarkStale(id);
                // the copy of the data key under the old PIN goes; without a PIN here a new one waits for the next sign-in
                if (req.Pin != null || after.Role != "owner" || !after.Active) OwnerKeys.Current.Remove(id);
                if (req.Pin != null && after.Role == "owner" && after.Active) OwnerKeys.Current.Refresh(conn, id, req.Pin, hash);
                return after;
            }
        }
    }
}
