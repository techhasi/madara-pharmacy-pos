using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class SlipHandler
    {
        // ── POST /api/v1/slips ───────────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("assistant", "preparer", "cashier");
            var req = rc.Required<CreateSlipRequest>();
            if (req.Lines == null || req.Lines.Count == 0) throw new HttpException(400, "lines required");
            if (req.Lines.Any(l => l.Qty <= 0 || l.Qty > 100000)) throw new HttpException(400, "qty must be a positive number");

            using (var conn = Db.Open())
            {
                long slipId = 0;
                Db.WithImmediate(conn, () =>
                {
                    if (req.PrescriptionId.HasValue &&
                        conn.Scalar("SELECT id FROM prescriptions WHERE id=@id", ("@id", req.PrescriptionId.Value)) == null)
                        throw new HttpException(422, "prescription not found");

                    // two lines may name the same batch, so check stock on the per-batch total
                    foreach (var group in req.Lines.GroupBy(l => new { l.ItemId, l.BatchId }))
                    {
                        var batch = conn.Rows(@"
                            SELECT b.expiry_date, b.remaining_qty - COALESCE((SELECT SUM(sr.qty) FROM stock_reservations sr
                                     WHERE sr.batch_id=b.id AND sr.released_at IS NULL),0), i.active
                            FROM batches b JOIN items i ON i.id=b.item_id WHERE b.id=@b AND b.item_id=@i",
                            r => new { Expiry = r.Str(0), Available = r.Num(1), Active = r.Int(2) == 1 },
                            ("@b", group.Key.BatchId), ("@i", group.Key.ItemId)).FirstOrDefault();
                        if (batch == null) throw new HttpException(400, $"batch {group.Key.BatchId} not found");
                        if (!batch.Active) throw new HttpException(422, "item is inactive");
                        if (string.CompareOrdinal(batch.Expiry, Db.Today) < 0) throw new HttpException(422, "expired batch");
                        if (batch.Available < group.Sum(l => (long)l.Qty)) throw new HttpException(409, "insufficient stock");

                        // the price is the shop's, never the counter's
                        var price = conn.Scalar("SELECT selling_price_cents FROM item_prices WHERE item_id=@i ORDER BY id DESC LIMIT 1",
                            ("@i", group.Key.ItemId));
                        if (price == null || Convert.ToInt64(price) <= 0) throw new HttpException(422, "item has no selling price", "no_price");
                        if (group.Any(l => l.UnitPriceCents != Convert.ToInt64(price)))
                            throw new HttpException(422, "price differs from the current selling price", "price_mismatch");
                    }

                    string expiry = $"+{Db.GetIntSetting(conn, "slip_expiry_minutes", 30)} minutes";
                    slipId = conn.Insert(@"INSERT INTO slips(slip_no,prescription_id,status,created_by,expires_at)
                                           VALUES('tmp-'||hex(randomblob(8)),@rx,'open',@u,datetime('now',@e))",
                        ("@rx", req.PrescriptionId), ("@u", info.UserId), ("@e", expiry));
                    conn.Exec("UPDATE slips SET slip_no=@n WHERE id=@id", ("@n", $"SL{slipId:D6}"), ("@id", slipId));

                    foreach (var l in req.Lines)
                    {
                        conn.Exec(@"INSERT INTO slip_lines(slip_id,item_id,batch_id,qty,unit_price_cents,line_total_cents)
                                    VALUES(@s,@i,@b,@q,@p,@t)",
                            ("@s", slipId), ("@i", l.ItemId), ("@b", l.BatchId), ("@q", l.Qty),
                            ("@p", l.UnitPriceCents), ("@t", checked(l.UnitPriceCents * l.Qty)));
                        conn.Exec("INSERT INTO stock_reservations(slip_id,batch_id,qty,expires_at) VALUES(@s,@b,@q,datetime('now',@e))",
                            ("@s", slipId), ("@b", l.BatchId), ("@q", l.Qty), ("@e", expiry));
                    }
                });
                return Load(conn, slipId);
            }
        }

        // ── GET /api/v1/slips/{id} ───────────────────────────────────────────
        public static object Get(RequestContext rc)
        {
            rc.Auth("assistant", "preparer", "cashier", "pharmacist", "owner");
            using (var conn = Db.Open()) return Load(conn, rc.RouteId());
        }

        // ── GET /api/v1/slips?status=open | ?slip_no=SL000001 ────────────────
        public static object List(RequestContext rc)
        {
            rc.Auth("cashier", "owner");
            using (var conn = Db.Open())
                return new
                {
                    slips = conn.Rows(@"SELECT s.id,s.slip_no,s.status,s.expires_at,s.created_at,u.display_name,
                                               COALESCE((SELECT SUM(l.qty*l.unit_price_cents) FROM slip_lines l WHERE l.slip_id=s.id),0)
                                        FROM slips s JOIN users u ON u.id=s.created_by
                                        WHERE (@st='' OR s.status=@st) AND (@no='' OR s.slip_no=@no COLLATE NOCASE)
                                        ORDER BY s.id DESC LIMIT 100",
                        r => new { id = r.Int(0), slip_no = r.Str(1), status = r.Str(2), expires_at = r.Str(3), created_at = r.Str(4), created_by = r.Str(5), total_cents = r.Num(6) },
                        ("@st", rc.Q("status")), ("@no", rc.Q("slip_no").Trim()))
                };
        }

        // ── POST /api/v1/slips/{id}/cancel ───────────────────────────────────
        public static object Cancel(RequestContext rc)
        {
            var info = rc.Auth("preparer", "cashier", "owner");
            int id = rc.RouteId();
            var req = rc.Body<CancelRequest>();
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    string status = conn.Text("SELECT status FROM slips WHERE id=@id", ("@id", id))
                                    ?? throw new HttpException(404, "slip not found");
                    if (status == "paid") throw new HttpException(409, "slip already paid");
                    if (status != "open") return;
                    conn.Exec("UPDATE slips SET status='cancelled' WHERE id=@id", ("@id", id));
                    ReleaseReservations(conn, id);
                    Audit.Write(conn, info.UserId, "slip_cancel", "slip", id, after: new { reason = req?.Reason });
                });
                return new { status = "cancelled" };
            }
        }

        // ── POST /internal/slips/expire ──────────────────────────────────────
        public static object Expire(RequestContext rc)
        {
            rc.RequireLoopback();
            return new { expired_count = ExpireDue() };
        }

        /// <summary>Releases the stock held by unpaid slips past their time limit.</summary>
        public static int ExpireDue()
        {
            using (var conn = Db.Open())
            {
                int count = 0;
                Db.WithImmediate(conn, () =>
                {
                    var due = conn.Rows("SELECT id FROM slips WHERE status='open' AND expires_at <= datetime('now')", r => r.Int(0));
                    foreach (int id in due)
                    {
                        conn.Exec("UPDATE slips SET status='expired' WHERE id=@id", ("@id", id));
                        ReleaseReservations(conn, id);
                    }
                    count = due.Count;
                });
                return count;
            }
        }

        internal static void ReleaseReservations(SQLiteConnection conn, long slipId)
            => conn.Exec("UPDATE stock_reservations SET released_at=datetime('now') WHERE slip_id=@s AND released_at IS NULL", ("@s", slipId));

        private static SlipResponse Load(SQLiteConnection conn, long id)
        {
            var slip = conn.Rows("SELECT id,slip_no,status,expires_at FROM slips WHERE id=@id",
                r => new SlipResponse { Id = r.Int(0), SlipNo = r.Str(1), Status = r.Str(2), ExpiresAt = r.Str(3) }, ("@id", id))
                .FirstOrDefault() ?? throw new HttpException(404, "slip not found");
            slip.Lines = conn.Rows(@"
                SELECT l.id,l.item_id,l.batch_id,l.qty,l.unit_price_cents,i.name,b.batch_no,b.expiry_date
                FROM slip_lines l JOIN items i ON i.id=l.item_id JOIN batches b ON b.id=l.batch_id
                WHERE l.slip_id=@id ORDER BY l.id",
                r => new SlipLineDto
                {
                    Id = r.Int(0), ItemId = r.Int(1), BatchId = r.Int(2), Qty = r.Int(3), UnitPriceCents = r.Num(4),
                    Name = r.Str(5), BatchNo = r.Str(6), ExpiryDate = r.Str(7)
                }, ("@id", id));
            return slip;
        }
    }
}
