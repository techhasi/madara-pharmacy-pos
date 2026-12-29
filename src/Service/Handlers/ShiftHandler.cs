using System;
using System.Data;
using System.Data.SQLite;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class ShiftHandler
    {
        // ── POST /api/v1/shifts/open ─────────────────────────────────────────
        public static object Open(RequestContext rc)
        {
            var info = rc.Auth("cashier","pharmacist","owner");
            var req  = rc.Body<OpenShiftRequest>();
            if (req == null) throw new HttpException(400, "body required");

            using (var conn = Db.Open())
            {
                bool conflict = false;
                long shiftId  = 0;
                string openedAt = null;

                Db.WithImmediate(conn, tx =>
                {
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT id FROM shifts WHERE opened_by=@u AND closed_at IS NULL LIMIT 1";
                        cmd.Parameters.Add(new SQLiteParameter("@u", info.UserId));
                        if (cmd.ExecuteScalar() != null) { conflict = true; return; }
                    }

                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = @"INSERT INTO shifts(opened_by,opening_cash_cents,notes)
                                            VALUES(@u,@c,@n); SELECT last_insert_rowid();";
                        cmd.Parameters.Add(new SQLiteParameter("@u", info.UserId));
                        cmd.Parameters.Add(new SQLiteParameter("@c", req.OpeningCashCents));
                        cmd.Parameters.Add(new SQLiteParameter("@n", (object)req.Notes ?? DBNull.Value));
                        shiftId = (long)cmd.ExecuteScalar();
                    }
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT opened_at FROM shifts WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", shiftId));
                        openedAt = (string)cmd.ExecuteScalar();
                    }
                });

                if (conflict) throw new HttpException(409, "shift already open");
                return new { id = shiftId, opened_at = openedAt };
            }
        }

        // ── POST /api/v1/shifts/{id}/close ───────────────────────────────────
        public static object Close(RequestContext rc)
        {
            var info = rc.Auth("cashier","owner");
            int id   = rc.RouteId();
            var req  = rc.Body<CloseShiftRequest>();

            using (var conn = Db.Open())
            {
                bool conflict = false;
                object result = null;

                Db.WithImmediate(conn, tx =>
                {
                    int openedBy; string closedAt;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT opened_by, closed_at FROM shifts WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        using (var r = cmd.ExecuteReader())
                        {
                            if (!r.Read()) throw new HttpException(404, "shift not found");
                            openedBy = r.GetInt32(0);
                            closedAt = r.IsDBNull(1) ? null : r.GetString(1);
                        }
                    }
                    if (closedAt != null) { conflict = true; return; }
                    if (info.Role != "owner" && openedBy != info.UserId)
                        throw new HttpException(403, "forbidden");

                    // expected = opening + cash payments for this shift
                    long expectedCash;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = @"SELECT s.opening_cash_cents +
                                            COALESCE((SELECT SUM(bp.amount_cents)
                                                      FROM bill_payments bp
                                                      JOIN bills b ON b.id=bp.bill_id
                                                      WHERE b.shift_id=@id AND bp.method='cash' AND b.status IN ('paid','dispensed')),0)
                                            FROM shifts s WHERE s.id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        expectedCash = Convert.ToInt64(cmd.ExecuteScalar());
                    }
                    long varianceCents = req.CountedCashCents - expectedCash;

                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = @"UPDATE shifts SET closed_at=datetime('now'),closed_by=@cb,
                                            counted_cash_cents=@cc, expected_cash_cents=@ec, variance_cents=@vc,
                                            notes=COALESCE(notes,'')||@n
                                            WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@cb", info.UserId));
                        cmd.Parameters.Add(new SQLiteParameter("@cc", req.CountedCashCents));
                        cmd.Parameters.Add(new SQLiteParameter("@ec", expectedCash));
                        cmd.Parameters.Add(new SQLiteParameter("@vc", varianceCents));
                        cmd.Parameters.Add(new SQLiteParameter("@n",  string.IsNullOrEmpty(req.Notes) ? "" : " " + req.Notes));
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        cmd.ExecuteNonQuery();
                    }

                    string closedAtVal;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT closed_at FROM shifts WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        closedAtVal = (string)cmd.ExecuteScalar();
                    }

                    result = new { id, expected_cash_cents=expectedCash, counted_cash_cents=req.CountedCashCents,
                        variance_cents=varianceCents, closed_at=closedAtVal };
                });

                if (conflict) throw new HttpException(409, "shift already closed");
                return result;
            }
        }

        // ── GET /api/v1/shifts/current ───────────────────────────────────────
        public static object Current(RequestContext rc)
        {
            var info = rc.Auth("assistant","preparer","cashier","pharmacist","owner");
            using (var conn = Db.Open())
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"SELECT s.id, s.opened_by, s.opened_at, s.opening_cash_cents,
                                               COUNT(b.id) AS bills_count, COALESCE(SUM(b.net_cents),0) AS bills_net
                                        FROM shifts s
                                        LEFT JOIN bills b ON b.shift_id=s.id AND b.status IN ('paid','dispensed')
                                        WHERE s.opened_by=@u AND s.closed_at IS NULL
                                        GROUP BY s.id LIMIT 1";
                    cmd.Parameters.Add(new SQLiteParameter("@u", info.UserId));
                    using (var r = cmd.ExecuteReader())
                    {
                        if (!r.Read()) return new { current = (object)null };
                        return new { id=r.GetInt32(0), opened_by=r.GetInt32(1), opened_at=r.GetString(2),
                            opening_cash_cents=r.GetInt64(3), bills_count=r.GetInt32(4), bills_net_cents=r.GetInt64(5) };
                    }
                }
            }
        }
    }
}
