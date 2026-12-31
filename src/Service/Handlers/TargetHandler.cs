using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    /// <summary>
    /// Sales targets and commission (US-42, OQ-123, OQ-124). A sale counts for the cashier who took payment, less their
    /// returns (OQ-32), as in the sales report. Nothing here changes money; it is a report.
    /// </summary>
    public static class TargetHandler
    {
        private const long MaxTarget = 1_000_000_000_000;

        /// <summary>Net x rate in basis points, rounded half-up to the cent (away from zero when returns exceed sales).</summary>
        internal static long CommissionOf(long netCents, int rateBps)
            => Math.Sign(netCents) * (long)Math.Round(Math.Abs((decimal)netCents) * rateBps / 10000m, 0, MidpointRounding.AwayFromZero);

        private static string Iso(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private static string Month(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return DateTime.Today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            if (!DateTime.TryParseExact(text.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw new HttpException(400, "month must be yyyy-MM");
            return text.Trim();
        }

        /// <summary>A target stays in force in later months until another one is set. 0 means none.</summary>
        private static long TargetFor(SQLiteConnection conn, string month, int user)
            => conn.Long("SELECT amount_cents FROM sales_targets WHERE user_id=@u AND month<=@m ORDER BY month DESC LIMIT 1", ("@u", user), ("@m", month));

        /// <summary>Sales and returns of each person between two local dates.</summary>
        private static Dictionary<int, (long Sales, long Returns)> Figures(SQLiteConnection conn, string from, string to)
        {
            var p = new (string, object)[] { ("@from", from), ("@to", to) };
            var figures = new Dictionary<int, (long Sales, long Returns)>();
            // the plain paid_at bounds let SQLite use the index
            foreach (var s in conn.Rows(@"SELECT cashier_id, SUM(net_cents) FROM bills
                                          WHERE paid_at >= date(@from,'-1 day') AND paid_at < date(@to,'+2 day')
                                            AND date(paid_at,'localtime') BETWEEN @from AND @to GROUP BY 1",
                         r => new { User = r.Int(0), Total = r.Num(1) }, p))
                figures[s.User] = (s.Total, 0);
            foreach (var x in conn.Rows(@"SELECT COALESCE(b.cashier_id, c.issued_by), SUM(c.total_cents)
                                          FROM credit_notes c LEFT JOIN bills b ON b.id=c.original_bill_id
                                          WHERE c.status<>'cancelled' AND date(c.issued_at,'localtime') BETWEEN @from AND @to GROUP BY 1",
                         r => new { User = r.Int(0), Total = r.Num(1) }, p))
                figures[x.User] = (figures.TryGetValue(x.User, out var f) ? f.Sales : 0, x.Total);
            return figures;
        }

        /// <summary>People who sell (cashiers and the owner), plus anyone with figures in the period.</summary>
        private static List<(int Id, string Name, int Rate)> Staff(SQLiteConnection conn, ICollection<int> withFigures)
            => conn.Rows(@"SELECT u.id, u.display_name, COALESCE(c.rate_bps,0),
                                  u.active=1 AND EXISTS(SELECT 1 FROM user_roles r WHERE r.user_id=u.id AND r.role IN ('cashier','owner'))
                           FROM users u LEFT JOIN staff_commission c ON c.user_id=u.id ORDER BY u.display_name",
                    r => new { Id = r.Int(0), Name = r.Str(1), Rate = r.Int(2), Sells = r.Num(3) != 0 })
                .Where(u => u.Sells || withFigures.Contains(u.Id)).Select(u => (u.Id, u.Name, u.Rate)).ToList();

        // ── GET /api/v1/targets?month= ───────────────────────────────────────
        public static object Targets(RequestContext rc)
        {
            rc.Auth("owner");
            string month = Month(rc.Q("month"));
            using (var conn = Db.Open())
                return new TargetList
                {
                    Month = month,
                    ShopCents = TargetFor(conn, month, 0),
                    Staff = Staff(conn, new int[0]).Select(u => new StaffTarget
                    {
                        UserId = u.Id, Name = u.Name, RateBps = u.Rate, TargetCents = TargetFor(conn, month, u.Id)
                    }).ToList()
                };
        }

        // ── PUT /api/v1/targets ──────────────────────────────────────────────
        public static object PutTarget(RequestContext rc)
        {
            var info = rc.Auth("owner");
            var req = rc.Required<TargetRequest>();
            string month = Month(req.Month);
            if (req.AmountCents < 0 || req.AmountCents > MaxTarget) throw new HttpException(400, "enter a target amount of 0 or more");
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    if (req.UserId != 0) RequireUser(conn, req.UserId);
                    long before = TargetFor(conn, month, req.UserId);
                    conn.Exec(@"INSERT OR REPLACE INTO sales_targets(month,user_id,amount_cents,updated_by) VALUES(@m,@u,@a,@by)",
                        ("@m", month), ("@u", req.UserId), ("@a", req.AmountCents), ("@by", info.UserId));
                    Audit.Write(conn, info.UserId, "target_set", "target", req.UserId,
                        before: new { month, amount_cents = before }, after: new { month, amount_cents = req.AmountCents });
                });
                return new { month, user_id = req.UserId, amount_cents = req.AmountCents };
            }
        }

        private static void RequireUser(SQLiteConnection conn, int id)
        {
            if (conn.Long("SELECT COUNT(*) FROM users WHERE id=@id", ("@id", id)) == 0) throw new HttpException(404, "staff member not found");
        }

        // ── PUT /api/v1/commission/rates ─────────────────────────────────────
        public static object PutRate(RequestContext rc)
        {
            var info = rc.Auth("owner");
            var req = rc.Required<CommissionRateRequest>();
            if (req.RateBps < 0 || req.RateBps > 10000) throw new HttpException(400, "the rate must be between 0% and 100%");
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    RequireUser(conn, req.UserId);
                    long before = conn.Long("SELECT rate_bps FROM staff_commission WHERE user_id=@u", ("@u", req.UserId));
                    conn.Exec("INSERT OR REPLACE INTO staff_commission(user_id,rate_bps,updated_by) VALUES(@u,@r,@by)",
                        ("@u", req.UserId), ("@r", req.RateBps), ("@by", info.UserId));
                    Audit.Write(conn, info.UserId, "commission_rate_set", "user", req.UserId,
                        before: new { rate_bps = before }, after: new { rate_bps = req.RateBps });
                });
                return new { user_id = req.UserId, rate_bps = req.RateBps };
            }
        }

        // ── GET /api/v1/commission?from=&to= ─────────────────────────────────
        public static object Commission(RequestContext rc)
        {
            rc.Auth("owner");
            string from = rc.Q("from"), to = rc.Q("to");
            if (to == "") to = Db.Today;
            if (from == "") from = to.Length >= 7 ? to.Substring(0, 7) + "-01" : to;
            if (!GrnHandler.IsDate(from) || !GrnHandler.IsDate(to)) throw new HttpException(400, "from and to must be yyyy-MM-dd");
            if (string.CompareOrdinal(from, to) > 0) throw new HttpException(400, "from is after to");
            using (var conn = Db.Open())
            {
                var figures = Figures(conn, from, to);
                return new CommissionReport
                {
                    From = from,
                    To = to,
                    Staff = Staff(conn, figures.Keys).Select(u =>
                    {
                        figures.TryGetValue(u.Id, out var f);
                        return new CommissionRow
                        {
                            UserId = u.Id, Name = u.Name, SalesCents = f.Sales, ReturnsCents = f.Returns, NetCents = f.Sales - f.Returns,
                            RateBps = u.Rate, CommissionCents = CommissionOf(f.Sales - f.Returns, u.Rate)
                        };
                    }).ToList()
                };
            }
        }

        /// <summary>The dashboard card: the shop's month so far and today.</summary>
        internal static void Fill(SQLiteConnection conn, DashboardDto d)
        {
            var today = DateTime.Today;
            string month = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var figures = Figures(conn, month + "-01", Iso(today));
            long target = TargetFor(conn, month, 0);
            int days = DateTime.DaysInMonth(today.Year, today.Month);
            d.Targets = new TargetProgress
            {
                Month = month,
                MonthTargetCents = target,
                MonthNetCents = figures.Values.Sum(f => f.Sales - f.Returns),
                TodayTargetCents = (target * 2 + days) / (days * 2),
                TodayNetCents = d.NetTodayCents - d.ReturnsTodayCents
            };
        }
    }
}
