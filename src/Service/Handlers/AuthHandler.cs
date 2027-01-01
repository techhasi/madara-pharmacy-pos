using System;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class AuthHandler
    {
        // ── POST /api/v1/auth/login ──────────────────────────────────────────
        public static object Login(RequestContext rc)
        {
            var req = rc.Required<LoginRequest>();
            if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Pin))
                throw new HttpException(400, "username and pin required");
            if (string.IsNullOrWhiteSpace(req.Station))
                throw new HttpException(400, "station required");
            // written to the audit log before the PIN is checked
            if (req.Station.Length > Audit.MaxStation) throw new HttpException(400, "station name is too long");

            using (var conn = Db.Open())
            {
                var user = Credentials.Verify(conn, req.Username.Trim(), req.Pin, req.Station, rc.From);
                var shift = conn.Scalar("SELECT id FROM shifts WHERE opened_by=@u AND closed_at IS NULL", ("@u", user.Id));
                int? shiftId = shift == null ? (int?)null : Convert.ToInt32(shift);
                string token = TokenStore.Issue(user.Id, user.Username, user.DisplayName, user.Role, user.Roles.ToArray(), req.Station, shiftId);
                Audit.Write(conn, user.Id, "auth_login", "auth", user.Id, station: req.Station);
                AttendanceHandler.ClockInAtLogin(conn, user.Id, req.Station);
                if (user.Roles.Contains("owner")) OwnerKeys.Current.Refresh(conn, user.Id, req.Pin, user.PinHash);
                return new LoginResponse
                {
                    Token = token,
                    User = new UserDto { Id = user.Id, Username = user.Username, DisplayName = user.DisplayName, Role = user.Role, Roles = user.Roles, Active = true, CanManageStock = StockAccess.Allowed(conn, user.Id, user.Role) },
                    ShiftId = shiftId,
                    ExpiresAt = DateTime.UtcNow.AddHours(12).ToString("o")
                };
            }
        }

        // ── POST /api/v1/auth/logout ─────────────────────────────────────────
        public static object Logout(RequestContext rc)
        {
            rc.Auth();
            TokenStore.Revoke(rc.Request.Headers["Authorization"].Substring(7).Trim());
            return null;
        }

        // ── GET /healthz ─────────────────────────────────────────────────────
        public static object Health(RequestContext rc) => new { ok = true, ts = DateTime.UtcNow.ToString("o") };
    }
}
