using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class UserHandler
    {
        private const string Select = "SELECT id,username,display_name,role,active,created_at,can_manage_stock FROM users";

        private static UserDto Map(System.Data.IDataRecord r) => new UserDto
        {
            Id = r.Int(0), Username = r.Str(1), DisplayName = r.Str(2), Role = r.Str(3), Active = r.Int(4) == 1, CreatedAt = r.Str(5), CanManageStock = r.Int(6) == 1
        };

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
            if (System.Array.IndexOf(Credentials.Roles, req.Role) < 0) throw new HttpException(400, "unknown role");
            if (!Credentials.IsValidPin(req.Pin)) throw new HttpException(400, "pin must be 4-6 digits");
            string hash = Credentials.Hash(req.Pin);
            string display = string.IsNullOrWhiteSpace(req.DisplayName) ? username : req.DisplayName.Trim();

            using (var conn = Db.Open())
            {
                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    if (conn.Scalar("SELECT id FROM users WHERE username=@u", ("@u", username)) != null)
                        throw new HttpException(409, "username taken");
                    id = conn.Insert("INSERT INTO users(username,display_name,pin_hash,role,active,can_manage_stock) VALUES(@u,@d,@p,@r,1,@m)",
                        ("@u", username), ("@d", display), ("@p", hash), ("@r", req.Role), ("@m", req.CanManageStock == true ? 1 : 0));
                    Audit.Write(conn, info.UserId, "user_create", "user", id,
                        after: new { username, role = req.Role, can_manage_stock = req.CanManageStock == true });
                });
                if (req.Role == "owner") OwnerKeys.Current.Refresh(conn, (int)id, req.Pin, hash);
                return new UserDto { Id = (int)id, Username = username, DisplayName = display, Role = req.Role, Active = true, CanManageStock = req.CanManageStock == true };
            }
        }

        public static object Patch(RequestContext rc)
        {
            var info = rc.Auth("owner");
            int id = rc.RouteId();
            var req = rc.Required<UserRequest>();
            if (req.Role != null && System.Array.IndexOf(Credentials.Roles, req.Role) < 0) throw new HttpException(400, "unknown role");
            if (req.Pin != null && !Credentials.IsValidPin(req.Pin)) throw new HttpException(400, "pin must be 4-6 digits");
            string hash = req.Pin == null ? null : Credentials.Hash(req.Pin);

            using (var conn = Db.Open())
            {
                UserDto after = null;
                Db.WithImmediate(conn, () =>
                {
                    var found = conn.Rows(Select + " WHERE id=@id", Map, ("@id", id));
                    if (found.Count == 0) throw new HttpException(404, "user not found");
                    var before = found[0];
                    conn.Exec(@"UPDATE users SET display_name=COALESCE(@d,display_name), role=COALESCE(@r,role),
                                  active=COALESCE(@a,active), can_manage_stock=COALESCE(@m,can_manage_stock), pin_hash=COALESCE(@h,pin_hash),
                                  locked_until=CASE WHEN @h IS NULL THEN locked_until ELSE NULL END
                                WHERE id=@id",
                        ("@d", req.DisplayName), ("@r", req.Role),
                        ("@a", req.Active.HasValue ? (object)(req.Active.Value ? 1 : 0) : null), ("@h", hash), ("@id", id),
                        ("@m", req.CanManageStock.HasValue ? (object)(req.CanManageStock.Value ? 1 : 0) : null));
                    if (conn.Long("SELECT COUNT(*) FROM users WHERE role='owner' AND active=1") == 0)
                        throw new HttpException(422, "there must be at least one active owner", "last_owner");
                    after = conn.Rows(Select + " WHERE id=@id", Map, ("@id", id))[0];
                    Audit.Write(conn, info.UserId, "user_patch", "user", id,
                        new { before.DisplayName, before.Role, before.Active, before.CanManageStock },
                        new { after.DisplayName, after.Role, after.Active, after.CanManageStock, pin_changed = hash != null });
                });
                if (req.Pin != null || req.Role != null || req.Active == false) TokenStore.RevokeUser(id);
                // the copy of the data key under the old PIN goes; without a PIN here a new one waits for the next sign-in
                if (req.Pin != null || after.Role != "owner" || !after.Active) OwnerKeys.Current.Remove(id);
                if (req.Pin != null && after.Role == "owner" && after.Active) OwnerKeys.Current.Refresh(conn, id, req.Pin, hash);
                return after;
            }
        }
    }
}
