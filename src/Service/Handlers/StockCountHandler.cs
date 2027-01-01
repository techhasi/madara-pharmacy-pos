using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Madara.Shared;

namespace Madara.Service.Handlers
{
    public static class StockCountRoutes
    {
        /// <summary>Stock counts and the phone pages (WP-D).</summary>
        public static void Register(Router r)
        {
            r.Add("GET", "/api/v1/stock-counts", StockCountHandler.List);
            r.Add("POST", "/api/v1/stock-counts", StockCountHandler.Create, 201);
            r.Add("GET", "/api/v1/stock-counts/options", StockCountHandler.Options);
            r.Add("GET", @"/api/v1/stock-counts/(?<id>\d+)", StockCountHandler.Get);
            r.Add("GET", @"/api/v1/stock-counts/(?<id>\d+)/batches", StockCountHandler.Batches);
            r.Add("PUT", @"/api/v1/stock-counts/(?<id>\d+)/lines", StockCountHandler.PutLines);
            r.Add("POST", @"/api/v1/stock-counts/(?<id>\d+)/post", StockCountHandler.Post);
            r.Add("POST", @"/api/v1/stock-counts/(?<id>\d+)/cancel", StockCountHandler.Cancel);
            // the router drops a trailing slash, so this is both /m and /m/
            r.Add("GET", "/m(?<file>)", MobileHandler.Serve);
            r.Add("GET", "/m/(?<file>[^/]+)", MobileHandler.Serve);
        }
    }

    /// <summary>
    /// Stock count sessions (US-33). Counting changes no stock. Posting turns the difference between the figure counted
    /// and the system figure at that moment into a "counted" stock adjustment, so units sold since are not put back.
    /// </summary>
    public static class StockCountHandler
    {
        private const int BatchLimit = 100, MaxQty = 1000000;

        private const string Select = @"
            SELECT c.id, c.name, c.scope, c.rack, c.supplier_id, s.name, c.status, u.display_name, c.created_at, c.closed_at,
                   (SELECT COUNT(*) FROM stock_count_lines l WHERE l.count_id=c.id AND l.batch_id IS NOT NULL)
            FROM stock_counts c JOIN users u ON u.id=c.created_by LEFT JOIN suppliers s ON s.id=c.supplier_id ";

        private static StockCountDto Map(System.Data.IDataRecord r) => new StockCountDto
        {
            Id = r.Int(0), Name = r.Str(1), Scope = r.Str(2), Rack = r.Str(3), SupplierId = r.IsDBNull(4) ? (int?)null : r.Int(4),
            SupplierName = r.Str(5), Status = r.Str(6), CreatedBy = r.Str(7), CreatedAt = r.Str(8), ClosedAt = r.Str(9), Counted = r.Int(10)
        };

        private const string InScope = @"(c.scope='all' OR (c.scope='rack' AND i.rack_location=c.rack COLLATE NOCASE)
                                          OR (c.scope='supplier' AND (b.supplier_id=c.supplier_id
                                              -- a batch that two suppliers delivered names only the first
                                              OR EXISTS(SELECT 1 FROM grn_lines dl JOIN grns dg ON dg.id=dl.grn_id
                                                        WHERE dg.supplier_id=c.supplier_id AND dg.status='confirmed' AND dl.item_id=b.item_id
                                                          AND dl.batch_no=b.batch_no AND dl.expiry_date=b.expiry_date))))";

        private const string Held = "COALESCE((SELECT SUM(qty) FROM stock_reservations WHERE batch_id=b.id AND released_at IS NULL),0)";
        private const string LastAdjustment = "COALESCE((SELECT MAX(id) FROM stock_adjustments WHERE batch_id=b.id),0)";

        // changes whenever units of the batch are sold, returned, received or adjusted
        private const string Movement = "b.remaining_qty || '.' || " + LastAdjustment +
                                        " || '.' || COALESCE((SELECT MAX(id) FROM bill_lines WHERE batch_id=b.id),0)";

        /// <summary>Opaque, so that the list to count from does not show the system quantity.</summary>
        private static string Stamp(int countId, int batchId, string movement) => Hash($"{countId}:{batchId}:{movement}");

        private static string Hash(string text)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text)), 0, 12).Replace("-", "");
        }

        /// <summary>Changes when any figure or note of the count changes, so that only what was reviewed is posted.</summary>
        private static string Revision(SQLiteConnection conn, int countId)
            => Hash(string.Join("|", conn.Rows(@"SELECT id || ':' || counted_qty || ':' || expected_qty || ':' || held_qty || ':' ||
                                                        last_adjustment_id || ':' || (applied_at IS NOT NULL)
                                                 FROM stock_count_lines WHERE count_id=@id ORDER BY id", r => r.Str(0), ("@id", countId))));

        /// <summary>Preparer, pharmacist, owner and chosen staff count; only the owner and chosen staff post or cancel.</summary>
        private static TokenInfo Counter(RequestContext rc, SQLiteConnection conn, out bool canPost)
        {
            var info = rc.Auth();
            canPost = StockAccess.Allowed(conn, info.UserId, info.Role);
            if (!canPost && !info.HasRole("preparer", "pharmacist")) throw new HttpException(403, "forbidden");
            return info;
        }

        private static StockCountDto Find(SQLiteConnection conn, int id)
            => conn.Rows(Select + "WHERE c.id=@id", Map, ("@id", id)).FirstOrDefault()
               ?? throw new HttpException(404, "count not found");

        private static StockCountDto FindOpen(SQLiteConnection conn, int id)
        {
            var count = Find(conn, id);
            if (count.Status != "open") throw new HttpException(409, "this count is already " + count.Status, "count_closed");
            return count;
        }

        // ── GET /api/v1/stock-counts ─────────────────────────────────────────
        public static object List(RequestContext rc)
        {
            using (var conn = Db.Open())
            {
                Counter(rc, conn, out bool canPost);
                return new StockCountList
                {
                    CanPost = canPost,
                    Counts = conn.Rows(Select + "ORDER BY c.status<>'open', c.id DESC LIMIT 50", Map)
                };
            }
        }

        // ── GET /api/v1/stock-counts/options ─────────────────────────────────
        public static object Options(RequestContext rc)
        {
            using (var conn = Db.Open())
            {
                Counter(rc, conn, out _);
                return new StockCountOptions
                {
                    Racks = conn.Rows(@"SELECT MIN(rack_location) FROM items WHERE TRIM(COALESCE(rack_location,''))<>''
                                        GROUP BY rack_location COLLATE NOCASE ORDER BY 1", r => r.Str(0)),
                    Suppliers = conn.Rows("SELECT id, name FROM suppliers ORDER BY name", r => new CountSupplier { Id = r.Int(0), Name = r.Str(1) })
                };
            }
        }

        // ── POST /api/v1/stock-counts ────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            using (var conn = Db.Open())
            {
                var info = Counter(rc, conn, out _);
                var req = rc.Required<CreateStockCountRequest>();
                string name = (req.Name ?? "").Trim();
                if (name.Length == 0 || name.Length > 80) throw new HttpException(400, "a name of up to 80 characters is needed");
                if (req.Scope != "all" && req.Scope != "rack" && req.Scope != "supplier")
                    throw new HttpException(400, "scope must be all, rack or supplier");
                string rack = req.Scope == "rack" ? (req.Rack ?? "").Trim() : null;
                int? supplier = req.Scope == "supplier" ? req.SupplierId : null;

                long id = 0;
                Db.WithImmediate(conn, () =>
                {
                    if (rack != null && conn.Long("SELECT COUNT(*) FROM items WHERE rack_location=@r COLLATE NOCASE", ("@r", rack)) == 0)
                        throw new HttpException(400, "no product is on that rack");
                    if (req.Scope == "supplier" && conn.Long("SELECT COUNT(*) FROM suppliers WHERE id=@s", ("@s", supplier)) == 0)
                        throw new HttpException(400, "choose the supplier");
                    id = conn.Insert("INSERT INTO stock_counts(name,scope,rack,supplier_id,created_by) VALUES(@n,@s,@r,@p,@u)",
                        ("@n", name), ("@s", req.Scope), ("@r", rack), ("@p", supplier), ("@u", info.UserId));
                    Audit.Write(conn, info.UserId, "stock_count_create", "stock_count", id,
                        after: new { name, scope = req.Scope, rack, supplier_id = supplier }, station: rc.Station);
                });
                return Find(conn, (int)id);
            }
        }

        // ── GET /api/v1/stock-counts/{id}/batches?q=&uncounted= ──────────────
        public static object Batches(RequestContext rc)
        {
            using (var conn = Db.Open())
            {
                Counter(rc, conn, out _);
                int id = Find(conn, rc.RouteId()).Id;
                string q = rc.Q("q").Trim();
                string like = "%" + q.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_") + "%";
                // a search also shows empty batches, so that stock found on the shelf can be counted
                string from = @" FROM stock_counts c, batches b JOIN items i ON i.id=b.item_id
                                 LEFT JOIN stock_count_lines l ON l.count_id=@id AND l.batch_id=b.id
                                 WHERE c.id=@id AND " + InScope + (q.Length == 0
                    ? " AND (b.remaining_qty>0 OR l.id IS NOT NULL)"
                    : @" AND (i.code=@q COLLATE NOCASE OR i.name LIKE @like ESCAPE '!' OR b.batch_no=@q COLLATE NOCASE
                              OR EXISTS(SELECT 1 FROM item_barcodes bc WHERE bc.item_id=i.id AND bc.barcode=@q))")
                    + (rc.QBool("uncounted") ? " AND l.id IS NULL" : "");
                var args = new (string, object)[] { ("@id", id), ("@q", q), ("@like", like) };
                return new CountBatchList
                {
                    Total = (int)conn.Long("SELECT COUNT(*)" + from, args),
                    Batches = conn.Rows(@"SELECT b.id, i.code, i.name, i.rack_location, b.batch_no, b.expiry_date, l.counted_qty, l.applied_at, " + Movement +
                        from + $" ORDER BY COALESCE(i.rack_location,''), i.name, b.expiry_date, b.id LIMIT {BatchLimit}",
                        r => new CountBatch
                        {
                            BatchId = r.Int(0), Code = r.Str(1), Name = r.Str(2), Rack = r.Str(3), BatchNo = r.Str(4), ExpiryDate = r.Str(5),
                            CountedQty = r.IsDBNull(6) ? (int?)null : r.Int(6), Posted = !r.IsDBNull(7), Seen = Stamp(id, r.Int(0), r.Str(8))
                        }, args)
                };
            }
        }

        // ── GET /api/v1/stock-counts/{id}?review= ────────────────────────────
        public static object Get(RequestContext rc)
        {
            using (var conn = Db.Open())
            {
                Counter(rc, conn, out bool canPost);
                var count = Find(conn, rc.RouteId());
                bool review = canPost && rc.QBool("review");
                // one read transaction: the revision belongs to exactly the lines shown
                using var snapshot = conn.BeginTransaction(System.Data.IsolationLevel.ReadCommitted);
                var lines = conn.Rows($@"
                    SELECT l.id, l.batch_id, i.code, i.name, i.rack_location, b.batch_no, b.expiry_date, l.counted_qty, l.applied_at,
                           l.note, u.display_name, l.expected_qty, {Held},
                           EXISTS(SELECT 1 FROM bill_lines bl JOIN bills bb ON bb.id=bl.bill_id
                                  WHERE bl.batch_id=l.batch_id AND datetime(bb.paid_at) >= datetime(@since)
                                    AND datetime(bb.paid_at) <= datetime(l.counted_at))
                    FROM stock_count_lines l JOIN users u ON u.id=l.counted_by
                    LEFT JOIN batches b ON b.id=l.batch_id LEFT JOIN items i ON i.id=b.item_id
                    WHERE l.count_id=@id ORDER BY l.batch_id IS NULL, i.name, b.expiry_date, l.id",
                    r =>
                    {
                        var line = new StockCountLine
                        {
                            LineId = r.Int(0), BatchId = r.Int(1), Code = r.Str(2), Name = r.Str(3), Rack = r.Str(4), BatchNo = r.Str(5),
                            ExpiryDate = r.Str(6), CountedQty = r.Int(7), Posted = !r.IsDBNull(8), Note = r.Str(9), CountedBy = r.Str(10)
                        };
                        if (review && !r.IsDBNull(1))
                        {
                            line.Expected = r.Int(11);
                            line.Difference = line.CountedQty - line.Expected;
                            line.Held = r.Int(12);
                            line.SoldDuringCount = r.Int(13) == 1;
                        }
                        return line;
                    }, ("@id", count.Id), ("@since", count.CreatedAt));
                return new StockCountDetail
                {
                    Count = count, Lines = lines, CanPost = canPost, Revision = review ? Revision(conn, count.Id) : null,
                    Uncounted = (int)conn.Long(@"SELECT COUNT(*) FROM stock_counts c, batches b JOIN items i ON i.id=b.item_id
                        WHERE c.id=@id AND b.remaining_qty>0 AND " + InScope +
                        " AND NOT EXISTS(SELECT 1 FROM stock_count_lines l WHERE l.count_id=c.id AND l.batch_id=b.id)", ("@id", count.Id))
                };
            }
        }

        // ── PUT /api/v1/stock-counts/{id}/lines ──────────────────────────────
        public static object PutLines(RequestContext rc)
        {
            using (var conn = Db.Open())
            {
                var info = Counter(rc, conn, out _);
                var req = rc.Required<CountEntriesRequest>();
                if (req.Lines == null || req.Lines.Count == 0 || req.Lines.Count > 500 || req.Lines.Any(l => l == null))
                    throw new HttpException(400, "lines required");
                if (req.Lines.Any(l => l.CountedQty < 0 || l.CountedQty > MaxQty))
                    throw new HttpException(400, "the counted quantity is not a sensible number");

                StockCountDto count = null;
                Db.WithImmediate(conn, () =>
                {
                    count = FindOpen(conn, rc.RouteId());
                    foreach (var line in req.Lines)
                        if (line.BatchId.HasValue) SaveBatch(conn, count.Id, line, info.UserId, rc.Station);
                        else SaveNote(conn, count.Id, line, info.UserId, rc.Station);
                });
                return Find(conn, count.Id);
            }
        }

        private static void SaveBatch(SQLiteConnection conn, int countId, CountEntry line, int userId, string station)
        {
            var batch = conn.Rows($@"SELECT b.remaining_qty, {Held}, {LastAdjustment}, {InScope}, {Movement}
                                     FROM stock_counts c, batches b JOIN items i ON i.id=b.item_id WHERE c.id=@c AND b.id=@b",
                    r => new { Remaining = r.Int(0), Held = r.Int(1), Adjustment = r.Num(2), InScope = r.Int(3) == 1, Movement = r.Str(4) },
                    ("@c", countId), ("@b", line.BatchId)).FirstOrDefault()
                ?? throw new HttpException(404, "batch not found");
            if (!batch.InScope) throw new HttpException(400, "this batch is not part of this count", "out_of_scope");

            var old = conn.Rows("SELECT id, counted_qty, applied_at FROM stock_count_lines WHERE count_id=@c AND batch_id=@b",
                r => new { Id = r.Int(0), Counted = r.Int(1), Applied = !r.IsDBNull(2) }, ("@c", countId), ("@b", line.BatchId)).FirstOrDefault();
            if (old?.Applied == true) throw new HttpException(409, "this batch is already posted", "line_posted");

            // the system figure is read now, so it must still be what it was when the counter was given the batch (OQ-160)
            if (line.CountedQty != null && line.Seen != Stamp(countId, line.BatchId.Value, batch.Movement))
                throw new HttpException(409, "stock of this batch was sold or changed after it was listed; count it again", "stock_moved");

            if (line.CountedQty == null)
            {
                if (old == null) return;
                conn.Exec("DELETE FROM stock_count_lines WHERE id=@id", ("@id", old.Id));
            }
            else
                conn.Exec(old == null
                    ? @"INSERT INTO stock_count_lines(count_id,batch_id,counted_qty,expected_qty,held_qty,last_adjustment_id,counted_by)
                        VALUES(@c,@b,@q,@e,@h,@a,@u)"
                    : @"UPDATE stock_count_lines SET counted_qty=@q, expected_qty=@e, held_qty=@h, last_adjustment_id=@a, counted_by=@u,
                        counted_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE count_id=@c AND batch_id=@b",
                    ("@c", countId), ("@b", line.BatchId), ("@q", line.CountedQty), ("@e", batch.Remaining), ("@h", batch.Held),
                    ("@a", batch.Adjustment), ("@u", userId));
            Audit.Write(conn, userId, "stock_count_line", "stock_count", countId,
                old == null ? null : new { batch_id = line.BatchId, counted_qty = old.Counted },
                new { batch_id = line.BatchId, counted_qty = line.CountedQty }, station);
        }

        private static void SaveNote(SQLiteConnection conn, int countId, CountEntry line, int userId, string station)
        {
            if (line.CountedQty == null)
            {
                if (conn.Exec("DELETE FROM stock_count_lines WHERE id=@id AND count_id=@c AND batch_id IS NULL AND applied_at IS NULL",
                        ("@id", line.LineId), ("@c", countId)) == 0)
                    throw new HttpException(404, "note not found");
                Audit.Write(conn, userId, "stock_count_note_removed", "stock_count", countId, station: station);
                return;
            }
            string note = (line.Note ?? "").Trim();
            if (note.Length == 0 || note.Length > 200) throw new HttpException(400, "say what was found, in up to 200 characters");
            conn.Exec("INSERT INTO stock_count_lines(count_id,note,counted_qty,counted_by) VALUES(@c,@n,@q,@u)",
                ("@c", countId), ("@n", note), ("@q", line.CountedQty), ("@u", userId));
            Audit.Write(conn, userId, "stock_count_note", "stock_count", countId, after: new { note, counted_qty = line.CountedQty }, station: station);
        }

        // ── POST /api/v1/stock-counts/{id}/post ──────────────────────────────
        public static object Post(RequestContext rc)
        {
            using (var conn = Db.Open())
            {
                var info = Counter(rc, conn, out bool canPost);
                if (!canPost) throw new HttpException(403, "forbidden");
                string reviewed = rc.Required<PostStockCountRequest>().Revision;

                StockCountPostResult result = null;
                Db.WithImmediate(conn, () =>
                {
                    result = new StockCountPostResult();          // the body runs again if the database was busy
                    var count = FindOpen(conn, rc.RouteId());
                    if (reviewed != Revision(conn, count.Id))
                        throw new HttpException(409, "the count changed, review again", "count_changed");
                    var lines = conn.Rows($@"
                        SELECT l.id, b.id, i.name, b.batch_no, l.counted_qty, l.expected_qty, l.held_qty, l.last_adjustment_id,
                               b.remaining_qty, {Held}, {LastAdjustment}
                        FROM stock_count_lines l JOIN batches b ON b.id=l.batch_id JOIN items i ON i.id=b.item_id
                        WHERE l.count_id=@id AND l.applied_at IS NULL ORDER BY l.id",
                        r => new
                        {
                            Id = r.Int(0), Batch = r.Int(1), Name = r.Str(2), BatchNo = r.Str(3), Counted = r.Int(4), Expected = r.Int(5),
                            HeldThen = r.Int(6), AdjustmentThen = r.Num(7), Remaining = r.Int(8), HeldNow = r.Int(9), AdjustmentNow = r.Num(10)
                        }, ("@id", count.Id));
                    result.Noted = (int)conn.Long("SELECT COUNT(*) FROM stock_count_lines WHERE count_id=@id AND batch_id IS NULL", ("@id", count.Id));
                    // after a partial post, taking out the refused figures leaves nothing more to do: that closes it as posted
                    if (lines.Count == 0 && result.Noted == 0 && !AnyApplied(conn, count.Id))
                        throw new HttpException(400, "nothing has been counted");

                    foreach (var l in lines)
                    {
                        int change = l.Counted - l.Expected;
                        long? adjustment = null;
                        if (change == 0) result.Unchanged++;
                        else
                        {
                            string refused =
                                l.HeldNow > 0 ? $"{l.HeldNow} unit(s) are held by unpaid slips"
                                : l.HeldThen > 0 ? "units were held by an unpaid slip when it was counted; count it again"
                                : l.AdjustmentNow != l.AdjustmentThen ? "the batch was adjusted after it was counted; count it again"
                                : l.Remaining + change < 0 ? "more has left stock since it was counted; count it again"
                                : change > 0 && Removals.IsRemovedItem(conn, conn.Long("SELECT item_id FROM batches WHERE id=@b", ("@b", l.Batch))) ? Removals.RemovedItemWords
                                : null;
                            if (refused != null)
                            {
                                result.Refused.Add(new CountRefusal { BatchId = l.Batch, Name = l.Name, BatchNo = l.BatchNo, Reason = refused });
                                continue;
                            }
                            adjustment = StockAdjustmentHandler.Adjust(conn, new StockAdjustmentLine
                            {
                                BatchId = l.Batch, QtyChange = change, Reason = "counted", Note = $"Stock count {count.Id}: {count.Name}"
                            }, info.UserId).Id;
                            result.Posted++;
                        }
                        conn.Exec("UPDATE stock_count_lines SET applied_at=strftime('%Y-%m-%dT%H:%M:%fZ','now'), adjustment_id=@a WHERE id=@id",
                            ("@a", adjustment), ("@id", l.Id));
                    }

                    // refused batches keep the count open, to be counted again or given up
                    result.Status = result.Refused.Count == 0 ? "posted" : "open";
                    if (result.Status == "posted") Close(conn, count.Id, "posted", info.UserId);
                    Audit.Write(conn, info.UserId, "stock_count_post", "stock_count", count.Id,
                        after: new { posted = result.Posted, unchanged = result.Unchanged, refused = result.Refused.Select(x => x.BatchId), result.Status },
                        station: rc.Station);
                });
                return result;
            }
        }

        // ── POST /api/v1/stock-counts/{id}/cancel ────────────────────────────
        public static object Cancel(RequestContext rc)
        {
            using (var conn = Db.Open())
            {
                var info = Counter(rc, conn, out bool canPost);
                if (!canPost) throw new HttpException(403, "forbidden");
                int id = rc.RouteId();
                Db.WithImmediate(conn, () =>
                {
                    FindOpen(conn, id);
                    // adjustments already made stand, so such a count was posted, not cancelled
                    string status = AnyApplied(conn, id) ? "posted" : "cancelled";
                    Close(conn, id, status, info.UserId);
                    Audit.Write(conn, info.UserId, "stock_count_cancel", "stock_count", id, after: new { status }, station: rc.Station);
                });
                return Find(conn, id);
            }
        }

        private static bool AnyApplied(SQLiteConnection conn, int countId)
            => conn.Long("SELECT COUNT(*) FROM stock_count_lines WHERE count_id=@id AND applied_at IS NOT NULL", ("@id", countId)) > 0;

        private static void Close(SQLiteConnection conn, int id, string status, int userId)
            => conn.Exec("UPDATE stock_counts SET status=@s, closed_by=@u, closed_at=strftime('%Y-%m-%dT%H:%M:%fZ','now') WHERE id=@id",
                ("@s", status), ("@u", userId), ("@id", id));
    }
}
