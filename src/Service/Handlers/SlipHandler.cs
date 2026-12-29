using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using Madara.Shared;
using Newtonsoft.Json;

namespace Madara.Service.Handlers
{
    public static class SlipHandler
    {
        // ── POST /api/v1/slips ───────────────────────────────────────────────
        public static object Create(RequestContext rc)
        {
            var info = rc.Auth("assistant","preparer","cashier");
            var req  = rc.Body<CreateSlipRequest>();
            if (req?.Lines == null || req.Lines.Count == 0) throw new HttpException(400, "lines required");

            using (var conn = Db.Open())
            {
                SlipResponse result = null;
                bool conflict = false;

                Db.WithImmediate(conn, tx =>
                {
                    // validate prescription ref
                    if (req.PrescriptionId.HasValue)
                    {
                        using (var cmd = conn.CreateCommand()) {
                            cmd.Transaction = tx;
                            cmd.CommandText = "SELECT id FROM prescriptions WHERE id=@id";
                            cmd.Parameters.Add(new SQLiteParameter("@id", req.PrescriptionId.Value));
                            if (cmd.ExecuteScalar() == null) throw new HttpException(422, "prescription not found");
                        }
                    }

                    // validate each line: batch exists, not expired, enough available stock
                    foreach (var line in req.Lines)
                    {
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = @"
                                SELECT b.remaining_qty, b.expiry_date,
                                       b.remaining_qty - COALESCE(
                                         (SELECT SUM(sr.qty) FROM stock_reservations sr
                                           WHERE sr.batch_id=b.id AND sr.released_at IS NULL),0) AS avail
                                FROM batches b WHERE b.id=@bid AND b.item_id=@iid";
                            cmd.Parameters.Add(new SQLiteParameter("@bid", line.BatchId));
                            cmd.Parameters.Add(new SQLiteParameter("@iid", line.ItemId));
                            using (var r = cmd.ExecuteReader())
                            {
                                if (!r.Read()) throw new HttpException(400, $"batch {line.BatchId} not found");
                                string expiry = r.IsDBNull(1) ? null : r.GetString(1);
                                if (expiry != null && DateTime.Parse(expiry).Date < DateTime.UtcNow.Date)
                                    throw new HttpException(422, "expired batch");
                                int avail = r.GetInt32(2);
                                if (avail < line.Qty) { conflict = true; return; }
                            }
                        }
                    }
                    if (conflict) return;

                    // expiry minutes from settings
                    int expiryMin = int.TryParse(Db.GetSetting(conn, "slip_expiry_minutes", "30"), out var em) ? em : 30;

                    // insert slip (slip_no is NOT NULL; use temp then update)
                    long slipId;
                    string slipNo;
                    string tmpNo = "SL_T_" + Math.Abs(new Random().Next());
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = @"INSERT INTO slips(slip_no, prescription_id, status, created_by, expires_at)
                                            VALUES(@sn,@px,'open',@cb,datetime('now',@exp));
                                            SELECT last_insert_rowid();";
                        cmd.Parameters.Add(new SQLiteParameter("@sn",  tmpNo));
                        cmd.Parameters.Add(new SQLiteParameter("@px",  (object)req.PrescriptionId ?? DBNull.Value));
                        cmd.Parameters.Add(new SQLiteParameter("@cb",  info.UserId));
                        cmd.Parameters.Add(new SQLiteParameter("@exp", $"+{expiryMin} minutes"));
                        slipId = (long)cmd.ExecuteScalar();
                    }
                    slipNo = $"SL{slipId:D6}";
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE slips SET slip_no=@sn WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@sn", slipNo));
                        cmd.Parameters.Add(new SQLiteParameter("@id", slipId));
                        cmd.ExecuteNonQuery();
                    }

                    var linesDtos = new List<SlipLineDto>();
                    foreach (var line in req.Lines)
                    {
                        // insert slip_line
                        long lineId;
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = @"INSERT INTO slip_lines(slip_id,item_id,batch_id,qty,unit_price_cents,line_total_cents)
                                                VALUES(@s,@i,@b,@q,@p,@t); SELECT last_insert_rowid();";
                            cmd.Parameters.Add(new SQLiteParameter("@s", slipId));
                            cmd.Parameters.Add(new SQLiteParameter("@i", line.ItemId));
                            cmd.Parameters.Add(new SQLiteParameter("@b", line.BatchId));
                            cmd.Parameters.Add(new SQLiteParameter("@q", line.Qty));
                            cmd.Parameters.Add(new SQLiteParameter("@p", line.UnitPriceCents));
                            cmd.Parameters.Add(new SQLiteParameter("@t", line.UnitPriceCents * line.Qty));
                            lineId = (long)cmd.ExecuteScalar();
                        }
                        // insert reservation
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = @"INSERT INTO stock_reservations(slip_id,batch_id,qty,expires_at)
                                                VALUES(@s,@b,@q,datetime('now',@exp))";
                            cmd.Parameters.Add(new SQLiteParameter("@s", slipId));
                            cmd.Parameters.Add(new SQLiteParameter("@b", line.BatchId));
                            cmd.Parameters.Add(new SQLiteParameter("@q", line.Qty));
                            cmd.Parameters.Add(new SQLiteParameter("@exp", $"+{expiryMin} minutes"));
                            cmd.ExecuteNonQuery();
                        }
                        linesDtos.Add(new SlipLineDto { Id=(int)lineId, ItemId=line.ItemId, BatchId=line.BatchId, Qty=line.Qty, UnitPriceCents=line.UnitPriceCents });
                    }

                    // read back expires_at
                    string expiresAt;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT expires_at FROM slips WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", slipId));
                        expiresAt = (string)cmd.ExecuteScalar();
                    }

                    result = new SlipResponse { Id=(int)slipId, SlipNo=slipNo, Status="open", ExpiresAt=expiresAt, Lines=linesDtos };
                });

                if (conflict) throw new HttpException(409, "insufficient stock");
                return result;
            }
        }

        // ── GET /api/v1/slips/{id} ───────────────────────────────────────────
        public static object Get(RequestContext rc)
        {
            rc.Auth("assistant","preparer","cashier","pharmacist","owner");
            int id = rc.RouteId();
            using (var conn = Db.Open())
            {
                return GetSlipById(conn, id);
            }
        }

        // ── GET /api/v1/slips?status=open&cashier=unassigned ─────────────────
        public static object List(RequestContext rc)
        {
            rc.Auth("cashier","owner");
            string status  = rc.Q("status");
            string cashier = rc.Q("cashier");
            using (var conn = Db.Open())
            {
                using (var cmd = conn.CreateCommand())
                {
                    string where = "1=1";
                    if (!string.IsNullOrEmpty(status))  where += " AND s.status=@st";
                    cmd.CommandText = $"SELECT id,slip_no,status,expires_at FROM slips s WHERE {where} ORDER BY id DESC LIMIT 100";
                    if (!string.IsNullOrEmpty(status))  cmd.Parameters.Add(new SQLiteParameter("@st", status));
                    var slips = new List<object>();
                    using (var r = cmd.ExecuteReader())
                        while (r.Read())
                            slips.Add(new { id=r.GetInt32(0), slip_no=r.GetString(1), status=r.GetString(2), expires_at=r.IsDBNull(3)?null:r.GetString(3) });
                    return new { slips };
                }
            }
        }

        // ── POST /api/v1/slips/{id}/cancel ───────────────────────────────────
        public static object Cancel(RequestContext rc)
        {
            var info = rc.Auth("preparer","cashier","owner");
            int id   = rc.RouteId();
            var req  = rc.Body<CancelRequest>();

            using (var conn = Db.Open())
            {
                bool conflict = false;
                Db.WithImmediate(conn, tx =>
                {
                    string status;
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT status FROM slips WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        var v = cmd.ExecuteScalar();
                        if (v == null) throw new HttpException(404, "slip not found");
                        status = (string)v;
                    }
                    if (status == "paid") { conflict = true; return; }

                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE slips SET status='cancelled' WHERE id=@id";
                        cmd.Parameters.Add(new SQLiteParameter("@id", id));
                        cmd.ExecuteNonQuery();
                    }
                    ReleaseReservations(conn, tx, id);
                });
                if (conflict) throw new HttpException(409, "slip already paid");
                return new { status = "cancelled" };
            }
        }

        // ── POST /internal/slips/expire ──────────────────────────────────────
        public static object Expire(RequestContext rc)
        {
            rc.RequireLoopback();
            using (var conn = Db.Open())
            {
                int count = 0;
                Db.WithImmediate(conn, tx =>
                {
                    var expiredIds = new List<int>();
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "SELECT id FROM slips WHERE status='open' AND expires_at < datetime('now')";
                        using (var r = cmd.ExecuteReader())
                            while (r.Read()) expiredIds.Add(r.GetInt32(0));
                    }
                    foreach (int sid in expiredIds)
                    {
                        using (var cmd = conn.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "UPDATE slips SET status='expired' WHERE id=@id";
                            cmd.Parameters.Add(new SQLiteParameter("@id", sid));
                            cmd.ExecuteNonQuery();
                        }
                        ReleaseReservations(conn, tx, sid);
                        count++;
                    }
                });
                return new { expired_count = count };
            }
        }

        internal static void ReleaseReservations(SQLiteConnection conn, SQLiteTransaction tx, int slipId)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE stock_reservations SET released_at=datetime('now') WHERE slip_id=@sid AND released_at IS NULL";
                cmd.Parameters.Add(new SQLiteParameter("@sid", slipId));
                cmd.ExecuteNonQuery();
            }
        }

        internal static SlipResponse GetSlipById(SQLiteConnection conn, int id)
        {
            SlipResponse slip;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT id,slip_no,status,expires_at FROM slips WHERE id=@id";
                cmd.Parameters.Add(new SQLiteParameter("@id", id));
                using (var r = cmd.ExecuteReader())
                {
                    if (!r.Read()) throw new HttpException(404, "slip not found");
                    slip = new SlipResponse { Id=r.GetInt32(0), SlipNo=r.GetString(1), Status=r.GetString(2),
                        ExpiresAt=r.IsDBNull(3)?null:r.GetString(3) };
                }
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT id,item_id,batch_id,qty,unit_price_cents FROM slip_lines WHERE slip_id=@id";
                cmd.Parameters.Add(new SQLiteParameter("@id", id));
                using (var r = cmd.ExecuteReader())
                    while (r.Read())
                        slip.Lines.Add(new SlipLineDto { Id=r.GetInt32(0), ItemId=r.GetInt32(1), BatchId=r.GetInt32(2), Qty=r.GetInt32(3), UnitPriceCents=r.GetInt64(4) });
            }
            return slip;
        }
    }
}
