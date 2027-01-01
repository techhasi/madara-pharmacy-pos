using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class SlipHandler
    {
        /// <summary>Who may sell at wholesale prices (OQ-25): the owner and the staff the owner has chosen.</summary>
        internal static void RequireWholesale(SQLiteConnection conn, TokenInfo info)
        {
            if (!StockAccess.Allowed(conn, info.UserId, info.Role))
                throw new HttpException(403, "only the owner or chosen staff can make a wholesale sale", "wholesale_not_allowed");
        }

        /// <summary>The wholesale buyer's name, which a wholesale sale or quotation must carry; null for retail.</summary>
        internal static string Buyer(SQLiteConnection conn, TokenInfo info, bool wholesale, string name)
        {
            if (!wholesale) return null;
            RequireWholesale(conn, info);
            name = name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 80) throw new HttpException(400, "enter the buyer's name (up to 80 characters)");
            return name;
        }

        /// <summary>The shop's current price for the item; 422 when it has none.</summary>
        internal static long Price(SQLiteConnection conn, int itemId, bool wholesale)
        {
            string column = wholesale ? "wholesale_price_cents" : "selling_price_cents";
            var price = conn.Scalar($"SELECT {column} FROM item_prices WHERE item_id=@i ORDER BY id DESC LIMIT 1", ("@i", itemId));
            if (price == null || Convert.ToInt64(price) <= 0)
                throw new HttpException(422, wholesale ? "item has no wholesale price" : "item has no selling price", "no_price");
            return Convert.ToInt64(price);
        }

        // ── POST /api/v1/slips ───────────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth(Sellers);
            var req = rc.Required<CreateSlipRequest>();
            if (req.Lines == null || req.Lines.Count == 0) throw new HttpException(400, "lines required");
            if (req.Lines.Any(l => l == null)) throw new HttpException(400, "a line is empty");
            if (req.Lines.Any(l => l.Qty <= 0 || l.Qty > 100000)) throw new HttpException(400, "qty must be a positive number");

            string held = req.Hold ? (req.HoldName ?? "").Trim() : null;
            if (held?.Length > 30) throw new HttpException(400, "the name can be up to 30 characters");

            using (var conn = Db.Open())
            {
                string buyer = Buyer(conn, info, req.Wholesale, req.BuyerName);
                long slipId = 0;
                Db.WithImmediate(conn, () =>
                {
                    // the resumed sale's own reservation is swapped for the new one; a failure rolls both back
                    if (req.ResumedSlipId.HasValue) Replace(conn, req.ResumedSlipId.Value);
                    if (req.PrescriptionId.HasValue &&
                        conn.Scalar("SELECT id FROM prescriptions WHERE id=@id AND deleted_at IS NULL", ("@id", req.PrescriptionId.Value)) == null)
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
                        long price = Price(conn, group.Key.ItemId, req.Wholesale);
                        if (group.Any(l => l.UnitPriceCents != price))
                            throw new HttpException(422, "price differs from the current selling price", "price_mismatch");
                    }

                    int? customer = req.CustomerId > 0 ? req.CustomerId : null;
                    if (customer != null) CustomerHandler.ForBill(conn, customer.Value);

                    string expiry = $"+{Db.GetIntSetting(conn, "slip_expiry_minutes", 30)} minutes";
                    slipId = conn.Insert(@"INSERT INTO slips(slip_no,prescription_id,status,created_by,expires_at,sale_type,buyer_name)
                                           VALUES('tmp-'||hex(randomblob(8)),@rx,'open',@u,datetime('now',@e),@t,@bn)",
                        ("@rx", req.PrescriptionId), ("@u", info.UserId), ("@e", expiry),
                        ("@t", req.Wholesale ? "wholesale" : "retail"), ("@bn", buyer));
                    string slipNo = $"SL{slipId:D6}";
                    conn.Exec("UPDATE slips SET slip_no=@n, held_name=@h WHERE id=@id",
                        ("@n", slipNo), ("@h", held == "" ? slipNo : held), ("@id", slipId));
                    if (customer != null) conn.Exec("UPDATE slips SET customer_id=@c WHERE id=@id", ("@c", customer), ("@id", slipId));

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

        private static void Replace(SQLiteConnection conn, int id)
        {
            var old = conn.Rows("SELECT status, held_name FROM slips WHERE id=@id",
                r => new { Status = r.Str(0), Held = r.Str(1) }, ("@id", id)).FirstOrDefault();
            if (old?.Held != "") throw new HttpException(404, "resumed sale not found");
            if (old.Status == "expired") return;        // its stock is already free; the new slip is checked like any other
            if (old.Status != "open") throw new HttpException(409, "this held sale was already saved or discarded", "hold_gone");
            conn.Exec("UPDATE slips SET status='cancelled' WHERE id=@id", ("@id", id));
            ReleaseReservations(conn, id);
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
            string status = rc.Q("status"), number = rc.Q("slip_no").Trim();
            // QP-6: only the filters asked for go into the query, so each can use its index; "@x='' OR" read every slip ever made.
            // CROSS JOIN keeps the slips outside: with row counts SQLite otherwise starts from the few users and sorts.
            string where = "s.held_name IS NULL" + (status == "" ? "" : " AND s.status=@st") + (number == "" ? "" : " AND s.slip_no=@no COLLATE NOCASE");
            using (var conn = Db.Open())
                return new
                {
                    slips = conn.Rows(@"SELECT s.id,s.slip_no,s.status,s.expires_at,s.created_at,u.display_name,
                                               COALESCE((SELECT SUM(l.qty*l.unit_price_cents) FROM slip_lines l WHERE l.slip_id=s.id),0)
                                        FROM slips s CROSS JOIN users u ON u.id=s.created_by
                                        WHERE " + where + " ORDER BY s.id DESC LIMIT 100",
                        r => new { id = r.Int(0), slip_no = r.Str(1), status = r.Str(2), expires_at = r.Str(3), created_at = r.Str(4), created_by = r.Str(5), total_cents = r.Num(6) },
                        ("@st", status), ("@no", number))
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

        // ── held sales: a slip parked under a name, its stock still reserved until it expires ──
        private static readonly string[] Sellers = { "assistant", "preparer", "cashier", "owner" };

        // ── GET /api/v1/holds ────────────────────────────────────────────────
        public static object Holds(RequestContext rc)
        {
            rc.Auth(Sellers);
            using (var conn = Db.Open())
                return new HoldListResponse
                {
                    Holds = conn.Rows(@"SELECT s.id,s.slip_no,s.held_name,s.expires_at,u.display_name,s.sale_type,s.buyer_name,
                                               COALESCE((SELECT SUM(l.qty*l.unit_price_cents) FROM slip_lines l WHERE l.slip_id=s.id),0)
                                        FROM slips s JOIN users u ON u.id=s.created_by
                                        WHERE s.status='open' AND s.held_name <> '' AND s.expires_at > datetime('now')
                                        ORDER BY s.id",
                        r => new HoldRow
                        {
                            Id = r.Int(0), SlipNo = r.Str(1), Name = r.Str(2), ExpiresAt = r.Str(3), CreatedBy = r.Str(4),
                            Wholesale = r.Str(5) == "wholesale", BuyerName = r.Str(6), TotalCents = r.Num(7)
                        })
                };
        }

        // ── POST /api/v1/holds/{id}/resume and /discard ──────────────────────
        /// <summary>
        /// Resume hands the held lines to one counter. Their stock stays reserved, with the time limit started again,
        /// until that counter saves the sale (CreateSlipRequest.ResumedSlipId) or discards it. A resumed slip has an
        /// empty held_name: still not payable, and no longer offered to other counters.
        /// </summary>
        public static object Resume(RequestContext rc) => CloseHold(rc, resume: true);

        public static object Discard(RequestContext rc) => CloseHold(rc, resume: false);

        private static object CloseHold(RequestContext rc, bool resume)
        {
            var info = rc.Auth(Sellers);
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                Db.WithImmediate(conn, () =>
                {
                    var slip = conn.Rows("SELECT status, held_name, sale_type, expires_at <= datetime('now') FROM slips WHERE id=@id",
                        r => new { Status = r.Str(0), Held = r.Str(1), Wholesale = r.Str(2) == "wholesale", Expired = r.Int(3) == 1 }, ("@id", id))
                        .FirstOrDefault();
                    if (slip?.Held == null) throw new HttpException(404, "held sale not found");
                    if (slip.Status != "open" || slip.Expired || (resume && slip.Held == ""))
                        throw new HttpException(409, "this held sale was already taken up or has expired", "hold_gone");
                    if (resume)
                    {
                        if (slip.Wholesale) RequireWholesale(conn, info);
                        string expiry = $"+{Db.GetIntSetting(conn, "slip_expiry_minutes", 30)} minutes";
                        conn.Exec("UPDATE slips SET held_name='', expires_at=datetime('now',@e) WHERE id=@id", ("@e", expiry), ("@id", id));
                        conn.Exec("UPDATE stock_reservations SET expires_at=datetime('now',@e) WHERE slip_id=@id AND released_at IS NULL",
                            ("@e", expiry), ("@id", id));
                    }
                    else
                    {
                        conn.Exec("UPDATE slips SET status='cancelled' WHERE id=@id", ("@id", id));
                        ReleaseReservations(conn, id);
                    }
                    Audit.Write(conn, info.UserId, resume ? "hold_resume" : "hold_discard", "slip", id);
                });
                return Load(conn, id);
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
            var slip = conn.Rows("SELECT id,slip_no,status,expires_at,sale_type,buyer_name FROM slips WHERE id=@id",
                r => new SlipResponse
                {
                    Id = r.Int(0), SlipNo = r.Str(1), Status = r.Str(2), ExpiresAt = r.Str(3),
                    Wholesale = r.Str(4) == "wholesale", BuyerName = r.Str(5)
                }, ("@id", id))
                .FirstOrDefault() ?? throw new HttpException(404, "slip not found");
            if (conn.Scalar("SELECT customer_id FROM slips WHERE id=@id", ("@id", id)) is object customer)
            {
                slip.CustomerId = Convert.ToInt32(customer);
                slip.CustomerName = CustomerHandler.Name(conn, slip.CustomerId.Value);
            }
            slip.Lines = conn.Rows(@"
                SELECT l.id,l.item_id,l.batch_id,l.qty,l.unit_price_cents,i.name,b.batch_no,b.expiry_date
                FROM slip_lines l JOIN items i ON i.id=l.item_id JOIN batches b ON b.id=l.batch_id
                WHERE l.slip_id=@id ORDER BY l.id",
                r => new SlipLineDto
                {
                    Id = r.Int(0), ItemId = r.Int(1), BatchId = r.Int(2), Qty = r.Int(3), UnitPriceCents = r.Num(4),
                    Name = r.Str(5), BatchNo = r.Str(6), ExpiryDate = r.Str(7)
                }, ("@id", id));
            foreach (var l in slip.Lines) l.MrpCents = PrintedRetail.Unit(conn, l.BatchId, null);
            return slip;
        }
    }
}
